// A minimal PNG writer for the verification mode's screenshots (RGBA8, no filter, zlib).
using System.Buffers.Binary;
using System.IO.Compression;

namespace Tsuki.App.Play;

internal static class PngWriter
{
    private static readonly uint[] Table = BuildTable();

    /// <summary>Streams RGBA scanlines into the compressor in top-down order.</summary>
    public static void Write(string path, int width, int height, ReadOnlySpan<byte> rgba, bool bottomUp = false, bool opaque = false)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        int stride = checked(width * 4);
        byte[] line = new byte[stride + 1];   // PNG filter None followed by RGBA
        using var compressed = new MemoryStream();
        using (var z = new ZLibStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
        {
            for (int y = 0; y < height; y++)
            {
                int source = bottomUp ? height - y - 1 : y;
                rgba.Slice(source * stride, stride).CopyTo(line.AsSpan(1));
                if (opaque)
                {
                    for (int a = 4; a <= stride; a += 4)
                    {
                        line[a] = 255;
                    }
                }

                z.Write(line);
            }
        }

        using FileStream f = File.Create(path);
        f.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        Span<byte> ihdr = stackalloc byte[13];
        ihdr.Clear();
        BinaryPrimitives.WriteUInt32BigEndian(ihdr, (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(ihdr[4..], (uint)height);
        ihdr[8] = 8;
        ihdr[9] = 6;
        Chunk(f, "IHDR"u8, ihdr);
        Chunk(f, "IDAT"u8, compressed.GetBuffer().AsSpan(0, (int)compressed.Length));
        Chunk(f, "IEND"u8, []);
    }

    private static void Chunk(Stream s, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> len = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(len, (uint)data.Length);
        s.Write(len);
        s.Write(type);
        s.Write(data);
        uint crc = 0xFFFFFFFF;
        foreach (byte b in type)
        {
            crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }

        foreach (byte b in data)
        {
            crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }

        BinaryPrimitives.WriteUInt32BigEndian(len, ~crc);
        s.Write(len);
    }

    private static uint[] BuildTable()
    {
        var t = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            }

            t[n] = c;
        }

        return t;
    }
}
