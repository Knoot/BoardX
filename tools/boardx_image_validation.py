"""Launch and collect an opt-in production BoardX image validation run."""

import csv
import datetime as dt
import hashlib
import http.server
import io
import json
import os
from pathlib import Path
import struct
import subprocess
import sys
import threading
import time
import urllib.parse
import urllib.request
import zipfile
import zlib


def digest(body):
    return hashlib.sha256(body).hexdigest()


def prepare(repo):
    fixture = repo / "tests/BoardX.Tests/Fixtures"
    assets = {ext: (fixture / f"image-probe.{ext}").read_bytes() for ext in ("png", "jpg", "gif")}
    handoff = repo / ".local/_prompts/BoardX_ImageSystem_Handoff.zip"
    with zipfile.ZipFile(handoff) as package:
        probe = package.read("reference_probes/BoardX_ImageProbe_0.8.0-1.zip")
    with zipfile.ZipFile(io.BytesIO(probe)) as reference:
        for ext, body in assets.items():
            if digest(body) != digest(reference.read(f"fixtures/test.{ext}")):
                raise ValueError(f"Unexpected {ext} fixture")
        assets["heavy"] = reference.read("fixtures/limit_gif1024.gif")
        samples = json.loads(reference.read("samples.json"))
    def png_chunk(tag, data):
        return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", zlib.crc32(tag + data))

    # Visible letterboxing and edges at every supported resolution.
    rows = [
        bytes(1) + bytes(component for x in range(256) for component in
                         ((25, 180, 215, 255) if (x // 16 + y // 16) % 2 else (190, 50, 130, 255)))
        for y in range(128)
    ]
    assets["visual-png"] = bytes([137, 80, 78, 71, 13, 10, 26, 10]) + png_chunk(
        b"IHDR", struct.pack(">IIBBBBB", 256, 128, 8, 6, 0, 0, 0)) + png_chunk(
        b"IDAT", zlib.compress(b"".join(rows))) + png_chunk(b"IEND", b"")
    data = b"\0" * (384 * 1024)
    assets["padded"] = assets["png"][:-12] + png_chunk(b"bpAD", data) + assets["png"][-12:]
    damaged = bytearray(assets["png"])
    start = damaged.index(b"IDAT")
    damaged[start + 4] ^= 255
    assets["decode-error"] = bytes(damaged)
    assets["recovery"] = assets["png"]
    return assets, samples


def start_server(assets, results):
    lock = threading.Lock()

    def append(file, *columns):
        with lock, (results / file).open("a", encoding="utf-8", newline="") as stream:
            csv.writer(stream).writerow(columns)

    class Handler(http.server.BaseHTTPRequestHandler):
        def log_message(self, *_):
            pass

        def do_GET(self):
            route = urllib.parse.urlsplit(self.path).path.strip("/")
            status, headers, body = 200, {}, assets.get(route, assets["png"])
            if route in ("redirect", "cross", "redirect-limit", "cookie-cross"):
                status = 302
                target = "cookie-check" if route == "cookie-cross" else "png"
                if route in ("cross", "cookie-cross"):
                    target = f"http://localhost:{self.server.server_port}/{target}"
                elif route == "redirect-limit":
                    target = "/redirect-limit"
                else:
                    target = "/" + target
                headers["Location"] = target
                body = b""
            elif route == "cookie-set":
                headers["Set-Cookie"] = "boardx_fixture=yes; Path=/"
            elif route == "cookie-check":
                append("cookies.csv", time.time(), "localhost" if self.headers.get("Host", "").startswith("localhost") else "ipv4",
                       str("boardx_fixture=yes" in self.headers.get("Cookie", "")).lower())
            elif route in ("hold", "timeout", "slow"):
                time.sleep(0.5 if route == "slow" else 18)
            elif route == "404" or route == "missing":
                status, body = 404, b""
            elif route == "error":
                status, body = 503, b""
            elif route == "bad":
                body = assets["png"][:30]
            elif route == "webp":
                body = b"RIFF\x04\0\0\0WEBP"
            elif route == "overflow":
                body = b"\0" * (4 * 1024 * 1024 + 1)
            elif route == "big-header":
                headers["Content-Length"] = str(5 * 1024 * 1024)
                body = b""
            elif route not in assets:
                status, body = 404, b""
            append("network.csv", time.time(), route, status, len(body))
            self.send_response(status)
            if route != "overflow":
                headers.setdefault("Content-Length", str(len(body)))
            for name, value in headers.items():
                self.send_header(name, value)
            self.end_headers()
            try:
                self.wfile.write(body)
            except (BrokenPipeError, ConnectionResetError, ConnectionAbortedError):
                pass

    server = http.server.ThreadingHTTPServer(("127.0.0.1", 0), Handler)
    threading.Thread(target=server.serve_forever, daemon=True).start()
    return server


def public_sources(samples, env):
    class HttpsRedirect(urllib.request.HTTPRedirectHandler):
        max_redirections = 3

        def redirect_request(self, req, fp, code, msg, headers, newurl):
            target = urllib.parse.urlsplit(newurl)
            if target.scheme != "https" or target.username is not None:
                raise ValueError("Non-HTTPS or credential-bearing redirect")
            return super().redirect_request(req, fp, code, msg, headers, newurl)

    opener = urllib.request.build_opener(HttpsRedirect())
    results = []
    for index, name in enumerate(("BL-PNG-1", "SS-PNG-1")):
        item = next(sample for sample in samples if sample["sample_id"] == name)
        try:
            with opener.open(item["url"], timeout=8) as response:
                valid = response.url.startswith("https://") and digest(response.read(4 * 1024 * 1024 + 1)) == item["sha256"]
            if valid:
                env[f"BOARDX_IMAGE_PUBLIC_{index}"] = item["url"]
        except (OSError, ValueError):
            valid = False
        results.append({"id": name, "status": "PASS" if valid else "SKIP", "sha256": item["sha256"]})
    return results


def collect(game, results, started):
    diagnostics = game / "UserData/BoardX/Diagnostics"
    with (results / "production-images.jsonl").open("w", encoding="utf-8") as output:
        for file in sorted(diagnostics.glob("*.jsonl")):
            if file.stat().st_mtime < started.timestamp():
                continue
            for line in file.read_text(encoding="utf-8-sig", errors="replace").splitlines():
                try:
                    event = json.loads(line)
                    stamp = event.get("utc") or event.get("timestamp")
                    if event.get("kind") == "images" and stamp and dt.datetime.fromisoformat(stamp.replace("Z", "+00:00")) >= started:
                        output.write(json.dumps(event, ensure_ascii=False) + "\n")
                except (ValueError, TypeError):
                    continue


def main(version, game, repo, resume=""):
    started = dt.datetime.now(dt.timezone.utc)
    name = f"BoardX_ImageValidation_{version}_{started:%Y%m%d_%H%M%S}"
    results = Path(resume).resolve() if resume else repo / ".local" / "image-validation" / name
    if resume:
        old = json.loads((results / "manifest.json").read_text(encoding="utf-8"))
        if old["game"] != version or old["boardx"] != "0.19.1":
            raise ValueError("Resume requires the same BoardX and game version")
    else:
        results.mkdir(parents=True)
    status = results / "status.txt"
    status.write_text("RUNNING", encoding="ascii")
    server = None
    try:
        assets, samples = prepare(repo)
        server = start_server(assets, results)
        env = dict(os.environ, BOARDX_IMAGE_TEST_RESULTS=str(results), BOARDX_IMAGE_TEST_PORT=str(server.server_port))
        manifest = {
            "game": version, "boardx": "0.19.1", "started": started.isoformat(),
            "commit": subprocess.check_output(["git", "-c", f"safe.directory={repo.as_posix()}", "rev-parse", "HEAD"],
                                              cwd=repo, text=True).strip(),
            "fixtures": {name: digest(body) for name, body in assets.items()},
            "publicSamples": public_sources(samples, env),
        }
        (results / "manifest.json").write_text(json.dumps(manifest, indent=2), encoding="utf-8")
        executable = game / "Beat Saber.exe"
        print("Open Mod Settings → BoardX → Image Diagnostics. Follow the on-screen steps.", flush=True)
        print(f"Results: {results}", flush=True)
        process = subprocess.Popen([str(executable), "--boardx-image-diagnostics"], cwd=game, env=env)
        while process.poll() is None and status.read_text(encoding="utf-8").strip() in ("", "RUNNING"):
            time.sleep(1)
    finally:
        if server:
            server.shutdown()
            server.server_close()
        if status.read_text(encoding="utf-8").strip() not in ("PASS", "FAIL", "INCOMPLETE"):
            status.write_text("INCOMPLETE", encoding="ascii")
        collect(game, results, started)
        archive = results.with_suffix(".zip")
        with zipfile.ZipFile(archive, "w", zipfile.ZIP_DEFLATED) as output:
            for path in sorted(results.iterdir()):
                if path.is_file():
                    output.write(path, path.name)
        print(f"FINAL {status.read_text(encoding='utf-8').strip()} {archive}", flush=True)


if __name__ == "__main__":
    main(sys.argv[1], Path(sys.argv[2]), Path(sys.argv[3]), *sys.argv[4:])
