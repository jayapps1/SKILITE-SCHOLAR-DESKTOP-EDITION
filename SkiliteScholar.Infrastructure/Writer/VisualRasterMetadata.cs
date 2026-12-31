using System.Buffers.Binary;

namespace SkiliteScholar.Infrastructure.Writer;

/// <summary>Reads bounded raster metadata without decoding pixels or changing original bytes.</summary>
public static class VisualRasterMetadata
{
    public const long MaximumPixels = 16_000_000;
    public static bool IsPdfCompatiblePng(ReadOnlySpan<byte> bytes) => bytes.Length >= 33
        && bytes[..8].SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })
        && bytes[24] == 8 && bytes[25] is 2 or 6 && bytes[28] == 0;

    public static bool TryReadWebP(ReadOnlySpan<byte> bytes, out int width, out int height)
    {
        width = height = 0;
        if (bytes.Length < 25 || !bytes[..4].SequenceEqual("RIFF"u8) || !bytes.Slice(8, 4).SequenceEqual("WEBP"u8)) return false;
        if (bytes.Slice(12, 4).SequenceEqual("VP8X"u8) && bytes.Length >= 30)
        { width = 1 + bytes[24] + (bytes[25] << 8) + (bytes[26] << 16); height = 1 + bytes[27] + (bytes[28] << 8) + (bytes[29] << 16); }
        else if (bytes.Slice(12, 4).SequenceEqual("VP8L"u8) && bytes[20] == 0x2f)
        { var bits = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(21, 4)); width = (int)(bits & 0x3fff) + 1; height = (int)((bits >> 14) & 0x3fff) + 1; }
        else if (bytes.Slice(12, 4).SequenceEqual("VP8 "u8) && bytes.Length >= 30 && bytes.Slice(23, 3).SequenceEqual(new byte[] { 0x9d, 0x01, 0x2a }))
        { width = BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(26, 2)) & 0x3fff; height = BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(28, 2)) & 0x3fff; }
        return width > 0 && height > 0 && width <= 10_000 && height <= 10_000 && (long)width * height <= MaximumPixels;
    }

    public static bool TryReadTiff(byte[] bytes, out int width, out int height)
    {
        width = height = 0;
        if (bytes.Length < 8) return false;
        var little = bytes[0] == 0x49 && bytes[1] == 0x49;
        if (!little && !(bytes[0] == 0x4d && bytes[1] == 0x4d)) return false;
        ushort U16(int index) => little ? BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(index, 2)) : BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(index, 2));
        uint U32(int index) => little ? BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(index, 4)) : BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(index, 4));
        if (U16(2) != 42 || U32(4) > bytes.Length - 2) return false;
        var offset = (int)U32(4); var count = U16(offset);
        if (count > 4096 || (long)offset + 2 + count * 12 > bytes.Length) return false;
        for (var i = 0; i < count; i++)
        {
            var entry = offset + 2 + i * 12; var tag = U16(entry);
            if (tag is not (256 or 257) || U32(entry + 4) != 1) continue;
            var type = U16(entry + 2); var value = type == 3 ? U16(entry + 8) : type == 4 ? U32(entry + 8) : 0u;
            if (value > 10_000) return false;
            if (tag == 256) width = (int)value; else height = (int)value;
        }
        return width > 0 && height > 0 && (long)width * height <= MaximumPixels;
    }

    public static bool TryReadJpeg(ReadOnlySpan<byte> bytes, out int width, out int height, out int components)
    {
        width = height = components = 0;
        if (bytes.Length < 12 || bytes[0] != 0xff || bytes[1] != 0xd8 || bytes[^2] != 0xff || bytes[^1] != 0xd9) return false;
        var offset = 2;
        while (offset + 4 < bytes.Length)
        {
            if (bytes[offset++] != 0xff) return false;
            while (offset < bytes.Length && bytes[offset] == 0xff) offset++;
            if (offset >= bytes.Length) return false;
            var marker = bytes[offset++];
            if (marker is 0xda or 0xd9) break;
            if (marker is 0x01 or >= 0xd0 and <= 0xd7) continue;
            if (offset + 2 > bytes.Length) return false;
            var length = BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(offset, 2));
            if (length < 2 || offset + length > bytes.Length) return false;
            if (marker is 0xc0 or 0xc1 or 0xc2)
            {
                if (length < 8 || bytes[offset + 2] != 8) return false;
                height = BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(offset + 3, 2));
                width = BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(offset + 5, 2));
                components = bytes[offset + 7];
                return width > 0 && height > 0 && (long)width * height <= MaximumPixels && components is 1 or 3;
            }
            offset += length;
        }
        return false;
    }
}
