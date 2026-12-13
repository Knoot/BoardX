using BoardX.Core;
using UnityEngine.Networking;

namespace BoardX.Images;

internal sealed class ImageDownload(byte[] scratch, byte[]? primary, ImageBlockPool pool) : DownloadHandlerScript(scratch)
{
    private readonly ImageBodyBuffer _body = new(primary, pool);
    internal int Length => _body.Length;
    internal bool TooLarge => _body.TooLarge;
    internal bool NeedsPrimary => _body.NeedsPrimary;

    protected override void ReceiveContentLengthHeader(ulong length) => _body.ReceiveContentLengthHeader(length);
    protected override bool ReceiveData(byte[] data, int length) => _body.ReceiveData(data, length);
    internal void CopyTo(byte[] target) => _body.CopyTo(target);
    internal void ReturnBlocks() => _body.ReturnBlocks();
}
