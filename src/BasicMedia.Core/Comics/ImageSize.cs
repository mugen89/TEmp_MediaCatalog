using System.Buffers.Binary;

namespace BasicMedia.Core.Comics;

/// <summary>
/// A picture's width and height from its first bytes, without decoding it: JPEG, PNG, GIF, WebP, BMP and AVIF.
/// The reader lays a chapter out from these before any picture has loaded.
/// </summary>
public static class ImageSize
{
    /// <summary>Reads up to 64 KB (more for a JPEG whose size comes after big metadata, up to 2 MB).</summary>
    public static (int W, int H)? Of(Stream s)
    {
        var buf = new byte[64 * 1024];
        var n = Fill(s, buf, 0);
        var r = Of(buf.AsSpan(0, n));
        if (r is not null || n < buf.Length || !IsJpeg(buf)) return r;
        // a JPEG with large EXIF or ICC blocks: read on
        var big = new byte[2 * 1024 * 1024];
        buf.AsSpan(0, n).CopyTo(big);
        n = Fill(s, big, n);
        return Of(big.AsSpan(0, n));
    }

    private static int Fill(Stream s, byte[] buf, int from)
    {
        var n = from;
        while (n < buf.Length)
        {
            var got = s.Read(buf, n, buf.Length - n);
            if (got <= 0) break;
            n += got;
        }
        return n;
    }

    private static bool IsJpeg(ReadOnlySpan<byte> b) => b.Length > 3 && b[0] == 0xFF && b[1] == 0xD8;

    /// <summary>The kind from the first bytes: ".jpg", ".png", ".gif", ".webp", ".bmp", ".avif", or null.</summary>
    public static string? Extension(ReadOnlySpan<byte> b)
    {
        if (IsJpeg(b)) return ".jpg";
        if (b.Length >= 8 && b[0] == 0x89 && b[1] == 'P' && b[2] == 'N' && b[3] == 'G') return ".png";
        if (b.Length >= 6 && b[0] == 'G' && b[1] == 'I' && b[2] == 'F' && b[3] == '8') return ".gif";
        if (b.Length >= 12 && b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F' && b[8] == 'W' && b[9] == 'E' && b[10] == 'B' && b[11] == 'P') return ".webp";
        if (b.Length >= 26 && b[0] == 'B' && b[1] == 'M') return ".bmp";
        if (b.Length >= 12 && b[4] == 'f' && b[5] == 't' && b[6] == 'y' && b[7] == 'p' && b[8] == 'a' && b[9] == 'v' && b[10] == 'i' && (b[11] == 'f' || b[11] == 's')) return ".avif";
        return null;
    }

    public static (int W, int H)? Of(ReadOnlySpan<byte> b)
    {
        try
        {
            switch (Extension(b))
            {
                case ".png" when b.Length >= 24:
                    return Ok(BinaryPrimitives.ReadInt32BigEndian(b[16..]), BinaryPrimitives.ReadInt32BigEndian(b[20..]));
                case ".gif" when b.Length >= 10:
                    return Ok(BinaryPrimitives.ReadUInt16LittleEndian(b[6..]), BinaryPrimitives.ReadUInt16LittleEndian(b[8..]));
                case ".bmp":
                    return Ok(BinaryPrimitives.ReadInt32LittleEndian(b[18..]), Math.Abs(BinaryPrimitives.ReadInt32LittleEndian(b[22..])));
                case ".webp":
                    return WebP(b);
                case ".jpg":
                    return Jpeg(b);
                case ".avif":
                    return Avif(b);
            }
        }
        catch (ArgumentOutOfRangeException) { }
        return null;
    }

    private static (int, int)? Ok(int w, int h) => w > 0 && h > 0 && w < 100_000 && h < 1_000_000 ? (w, h) : null;

    private static (int, int)? WebP(ReadOnlySpan<byte> b)
    {
        if (b.Length < 30) return null;
        var chunk = System.Text.Encoding.ASCII.GetString(b.Slice(12, 4));
        switch (chunk)
        {
            case "VP8 ": // lossy: the frame header after a 3-byte tag and the start code 9D 01 2A
                return Ok(BinaryPrimitives.ReadUInt16LittleEndian(b[26..]) & 0x3FFF, BinaryPrimitives.ReadUInt16LittleEndian(b[28..]) & 0x3FFF);
            case "VP8L": // lossless: 14-bit width-1 and height-1 after the signature byte 0x2F
            {
                int b0 = b[21], b1 = b[22], b2 = b[23], b3 = b[24];
                return Ok(1 + (((b1 & 0x3F) << 8) | b0), 1 + (((b3 & 0xF) << 10) | (b2 << 2) | ((b1 & 0xC0) >> 6)));
            }
            case "VP8X": // extended: 24-bit canvas width-1 and height-1
                return Ok(1 + (b[24] | (b[25] << 8) | (b[26] << 16)), 1 + (b[27] | (b[28] << 8) | (b[29] << 16)));
        }
        return null;
    }

    private static (int, int)? Jpeg(ReadOnlySpan<byte> b)
    {
        var i = 2;
        while (i + 9 < b.Length)
        {
            if (b[i] != 0xFF) { i++; continue; }
            var marker = b[i + 1];
            if (marker == 0xFF) { i++; continue; } // fill byte
            if (marker is 0xD8 or 0x01 or (>= 0xD0 and <= 0xD7)) { i += 2; continue; } // no length
            var len = BinaryPrimitives.ReadUInt16BigEndian(b[(i + 2)..]);
            // SOF0–SOF15 carry the size, except DHT (C4), JPG (C8) and DAC (CC)
            if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC)
                return Ok(BinaryPrimitives.ReadUInt16BigEndian(b[(i + 7)..]), BinaryPrimitives.ReadUInt16BigEndian(b[(i + 5)..]));
            if (marker == 0xDA) return null; // the picture data starts and no size came first
            i += 2 + len;
        }
        return null;
    }

    private static (int, int)? Avif(ReadOnlySpan<byte> b)
    {
        // the "ispe" property: size, "ispe", version and flags, width, height (all big-endian)
        for (var i = 4; i + 16 <= b.Length; i++)
            if (b[i] == 'i' && b[i + 1] == 's' && b[i + 2] == 'p' && b[i + 3] == 'e')
                return Ok(BinaryPrimitives.ReadInt32BigEndian(b[(i + 8)..]), BinaryPrimitives.ReadInt32BigEndian(b[(i + 12)..]));
        return null;
    }
}
