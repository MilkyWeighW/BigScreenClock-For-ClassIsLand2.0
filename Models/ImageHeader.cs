using System.IO;
using Avalonia;

namespace LargeScreenClockRevived.Models;

internal static class ImageHeader
{

    private static readonly byte[] PngSignature = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];

    private static readonly byte[] Vp8StartCode = [0x9D, 0x01, 0x2A];

    public static PixelSize? ReadSize(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            return ReadSize(stream);
        }
        catch
        {
            return null;
        }
    }

    public static PixelSize? ReadSize(Stream stream)
    {
        Span<byte> head = stackalloc byte[32];
        var got = ReadUpTo(stream, head);

        if (got >= 2 && head[0] == 0xFF && head[1] == 0xD8) return JpegSize(stream);

        if (got < head.Length) return null;

        if (head[..8].SequenceEqual(PngSignature)) return PngSize(head);
        if (head[..3].SequenceEqual("GIF"u8)) return GifSize(head);
        if (head[..2].SequenceEqual("BM"u8)) return BmpSize(head);
        if (head[..4].SequenceEqual("RIFF"u8) && head[8..12].SequenceEqual("WEBP"u8)) return WebpSize(head);

        return null;
    }

    private static PixelSize? PngSize(Span<byte> head)
    {
        if (!head[12..16].SequenceEqual("IHDR"u8)) return null;

        return Valid((int)ReadU32Be(head[16..20]), (int)ReadU32Be(head[20..24]));
    }

    private static PixelSize? GifSize(Span<byte> head)
            => Valid(head[6] | head[7] << 8, head[8] | head[9] << 8);

    private static PixelSize? BmpSize(Span<byte> head)
    {
        var dibSize = (int)ReadU32Le(head[14..18]);

        if (dibSize == 12)
            return Valid(head[18] | head[19] << 8, head[20] | head[21] << 8);

        if (dibSize < 40) return null;
        return Valid((int)ReadU32Le(head[18..22]), Math.Abs((int)ReadU32Le(head[22..26])));
    }

    private static PixelSize? WebpSize(Span<byte> head)
    {
        if (head[12..16].SequenceEqual("VP8X"u8))
            return Valid(ReadU24Le(head[24..]) + 1, ReadU24Le(head[27..]) + 1);

        if (head[12..16].SequenceEqual("VP8L"u8) && head[20] == 0x2F)
        {
            var bits = ReadU32Le(head[21..25]);
            return Valid((int)(bits & 0x3FFF) + 1, (int)((bits >> 14) & 0x3FFF) + 1);
        }

        if (head[12..16].SequenceEqual("VP8 "u8) && head[23..26].SequenceEqual(Vp8StartCode))
            return Valid((head[26] | head[27] << 8) & 0x3FFF, (head[28] | head[29] << 8) & 0x3FFF);

        return null;
    }

    private static PixelSize? JpegSize(Stream stream)
    {
        stream.Position = 2;

        while (true)
        {
            var marker = NextMarker(stream);
            if (marker is null) return null;
            var m = marker.Value;

            if (m == 0x01 || m is >= 0xD0 and <= 0xD8) continue;

            if (m is 0xD9 or 0xDA) return null;

            var length = ReadU16Be(stream);
            if (length < 2) return null;

            if (m is >= 0xC0 and <= 0xCF && m is not (0xC4 or 0xC8 or 0xCC))
            {
                Span<byte> sof = stackalloc byte[5];
                if (!ReadFull(stream, sof)) return null;
                return Valid(sof[3] << 8 | sof[4], sof[1] << 8 | sof[2]);
            }

            stream.Seek(length - 2, SeekOrigin.Current);
        }
    }

    private static int? NextMarker(Stream stream)
    {
        int b;
        do
        {
            b = stream.ReadByte();
            if (b < 0) return null;
        }
        while (b != 0xFF);

        do
        {
            b = stream.ReadByte();
            if (b < 0) return null;
        }
        while (b == 0xFF);

        return b;
    }

    private static PixelSize? Valid(int w, int h)
        => w > 0 && h > 0 ? new PixelSize(w, h) : null;

    private static bool ReadFull(Stream stream, Span<byte> buffer)
    {
        var read = 0;
        while (read < buffer.Length)
        {
            var n = stream.Read(buffer[read..]);
            if (n <= 0) return false;
            read += n;
        }

        return true;
    }

    private static int ReadUpTo(Stream stream, Span<byte> buffer)
    {
        var read = 0;
        while (read < buffer.Length)
        {
            var n = stream.Read(buffer[read..]);
            if (n <= 0) break;
            read += n;
        }

        return read;
    }

    private static ushort ReadU16Be(Stream stream)
    {
        var hi = stream.ReadByte();
        var lo = stream.ReadByte();
        return (ushort)(hi < 0 || lo < 0 ? 0 : hi << 8 | lo);
    }

    private static uint ReadU32Be(ReadOnlySpan<byte> b)
        => (uint)b[0] << 24 | (uint)b[1] << 16 | (uint)b[2] << 8 | b[3];

    private static uint ReadU32Le(ReadOnlySpan<byte> b)
        => (uint)b[3] << 24 | (uint)b[2] << 16 | (uint)b[1] << 8 | b[0];

    private static int ReadU24Le(ReadOnlySpan<byte> b)
        => b[0] | b[1] << 8 | b[2] << 16;
}
