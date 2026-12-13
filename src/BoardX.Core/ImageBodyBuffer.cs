using System;
using System.Collections.Generic;


namespace BoardX.Core;

internal sealed class ImageBlockPool(int bytes)
{
    internal readonly byte[] Data = new byte[bytes];
    private readonly bool[] _used = new bool[bytes / ImageOptions.Chunk];

    internal int Rent()
    {
        var index = Array.IndexOf(_used, false);
        if (index >= 0) _used[index] = true;
        return index;
    }

    internal void Return(int index) => _used[index] = false;
}

internal sealed class ImageBodyBuffer(byte[]? primary, ImageBlockPool pool)
{
    private readonly List<int> _blocks = new(16);
    internal int Length { get; private set; }
    internal bool TooLarge { get; private set; }
    internal bool NeedsPrimary { get; private set; }

    internal void ReceiveContentLengthHeader(ulong length)
    {
        if (length > ImageInput.MaxInput) TooLarge = true;
        else if (primary == null && length > (ulong)pool.Data.Length) NeedsPrimary = true;
    }

    internal bool ReceiveData(byte[] data, int length)
    {
        if (data == null || length < 0 || length > data.Length) return false;
        if (length > ImageInput.MaxInput - Length) TooLarge = true;
        if (TooLarge || NeedsPrimary) return false;
        if (primary != null)
        {
            Buffer.BlockCopy(data, 0, primary, Length, length);
            Length += length;
            return true;
        }
        for (var offset = 0; offset < length;)
        {
            var block = Length / ImageOptions.Chunk;
            var within = Length % ImageOptions.Chunk;
            if (block == _blocks.Count)
            {
                var rented = pool.Rent();
                if (rented < 0)
                {
                    NeedsPrimary = true;
                    return false;
                }
                _blocks.Add(rented);
            }
            var count = Math.Min(length - offset, ImageOptions.Chunk - within);
            Buffer.BlockCopy(data, offset, pool.Data, _blocks[block] * ImageOptions.Chunk + within, count);
            offset += count;
            Length += count;
        }
        return true;
    }

    internal void CopyTo(byte[] target)
    {
        for (var i = 0; i < _blocks.Count; i++)
            Buffer.BlockCopy(pool.Data, _blocks[i] * ImageOptions.Chunk, target, i * ImageOptions.Chunk,
                Math.Min(ImageOptions.Chunk, Length - i * ImageOptions.Chunk));
    }

    internal void ReturnBlocks()
    {
        foreach (var block in _blocks) pool.Return(block);
        _blocks.Clear();
    }
}
