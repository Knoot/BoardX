using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace BoardX.Images;

internal static class PrivateDecoder
{
    private const string Identity = "BoardX.Images.Private.SkiaSharp";
    private const string NativeName = "BoardX_Images_Skia_4_159_0.dll";
    internal delegate void Decode(byte[] input, int length, int width, int height, int frames, int duration,
        int target, Func<int[], int[]> select, Action<IntPtr, int, int> upload, Action check,
        Action<double, double, double, long, long, int, int>? diagnostics);
    private static readonly Lazy<Decode> Binding = new(() => Load(IPA.Utilities.UnityGame.UserDataPath));
    internal static Decode Get() => Binding.Value;

    private static Decode Load(string userData)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows) || RuntimeInformation.ProcessArchitecture != Architecture.X64)
            throw new PlatformNotSupportedException();
        using var manifest = new StreamReader(Resource("hashes.txt"));
        var native = Verified("private.native.dll", manifest);
        var managed = Verified("private.managed.dll", manifest);
        var workerBytes = Verified("worker.dll", manifest);
        var folder = Path.Combine(userData, "BoardX", "ImageDependencies", "4.159.0", Hash(native));
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, NativeName);
        if (!File.Exists(path))
        {
            var temporary = path + "." + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllBytes(temporary, native);
                try { File.Move(temporary, path); }
                catch (IOException) when (File.Exists(path)) { }
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
        using (var file = File.OpenRead(path))
        using (var sha = SHA256.Create())
            if (!sha.ComputeHash(file).SequenceEqual(sha.ComputeHash(native))) throw new InvalidDataException("Native hash");
        var handle = LoadLibraryExW(path, IntPtr.Zero, 8);
        if (handle == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
        var loaded = new StringBuilder(32768);
        if (GetModuleFileNameW(handle, loaded, loaded.Capacity) == 0 ||
            !string.Equals(loaded.ToString(), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Native module path");
        var skia = Assembly.Load(managed);
        var worker = Assembly.Load(workerBytes);
        if (skia.GetName().Name != Identity || skia.GetName().Version != new Version(4, 159, 0, 0)
            || !worker.GetReferencedAssemblies().Any(item => item.Name == Identity))
            throw new InvalidDataException("Private assembly identity");
        AppDomain.CurrentDomain.AssemblyResolve += (_, args) =>
            ReferenceEquals(args.RequestingAssembly, worker) && args.Name == skia.FullName ? skia : null;
        var type = worker.GetType("BoardX.ImageDecoder.Decoder", true)!;
        if (type.GetMethod("Version")?.Invoke(null, null) as string != "159.0") throw new InvalidDataException("Native version");
        return (Decode)Delegate.CreateDelegate(typeof(Decode), type.GetMethod("Decode")!);
    }

    private static Stream Resource(string name) => typeof(PrivateDecoder).Assembly.GetManifestResourceStream("BoardX.Images." + name)
        ?? throw new InvalidDataException("Image payload missing");

    private static byte[] Verified(string name, StreamReader manifest)
    {
        using var stream = Resource(name);
        using var reader = new BinaryReader(stream);
        var bytes = reader.ReadBytes(checked((int)stream.Length));
        if (Hash(bytes) != manifest.ReadLine()) throw new InvalidDataException("Image payload hash");
        return bytes;
    }

    private static string Hash(byte[] bytes)
    {
        using var sha = SHA256.Create();
        return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "");
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr LoadLibraryExW(string filename, IntPtr file, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetModuleFileNameW(IntPtr module, StringBuilder filename, int capacity);
}
