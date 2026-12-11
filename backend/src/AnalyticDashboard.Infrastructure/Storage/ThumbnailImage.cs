using System.Buffers.Binary;

using SkiaSharp;

namespace AnalyticDashboard.Infrastructure.Storage;

public static class ThumbnailImage
{
    public const int MaxBytes = 512 * 1024;
    public const string ContentType = "image/webp";
    private const int Width = 960;
    private const int Height = 540;

    public static bool IsValid(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length is < 20 or > MaxBytes
            || !bytes[..4].SequenceEqual("RIFF"u8)
            || !bytes.Slice(8, 4).SequenceEqual("WEBP"u8)
            || BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..]) != bytes.Length - 8)
        {
            return false;
        }

        // Even a single-frame animated WebP is out of contract.
        var imageChunks = 0;
        var remaining = bytes[12..];
        while (!remaining.IsEmpty)
        {
            if (remaining.Length < 8)
            {
                return false;
            }

            var kind = remaining[..4];
            var size = BinaryPrimitives.ReadUInt32LittleEndian(remaining[4..]);
            var paddedSize = (ulong)size + (size & 1);
            if (paddedSize > (ulong)(remaining.Length - 8)
                || kind.SequenceEqual("ANIM"u8)
                || kind.SequenceEqual("ANMF"u8)
                || kind.SequenceEqual("VP8X"u8) && (size != 10 || (remaining[8] & 2) != 0))
            {
                return false;
            }

            if (kind.SequenceEqual("VP8 "u8) || kind.SequenceEqual("VP8L"u8))
            {
                imageChunks++;
            }
            remaining = remaining[(8 + (int)paddedSize)..];
        }

        if (imageChunks != 1)
        {
            return false;
        }

        using var data = SKData.CreateCopy(bytes);
        using var codec = SKCodec.Create(data);
        if (codec is null || codec.EncodedFormat != SKEncodedImageFormat.Webp
            || codec.Info.Width != Width || codec.Info.Height != Height)
        {
            return false;
        }

        using var bitmap = new SKBitmap(codec.Info);
        return codec.GetPixels(bitmap.Info, bitmap.GetPixels()) == SKCodecResult.Success;
    }
}
