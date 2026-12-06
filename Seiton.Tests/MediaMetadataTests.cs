using System.IO.Compression;
using System.Text;
using Seiton.Services;
using Xunit;

namespace Seiton.Tests;

public class MediaMetadataTests
{
    private static void Chunk(Stream s, string type, byte[] data)
    {
        var len = BitConverter.GetBytes(data.Length); Array.Reverse(len); s.Write(len);
        var body = Encoding.ASCII.GetBytes(type).Concat(data).ToArray();
        s.Write(body);
        var crc = Crc(body);
        var c = BitConverter.GetBytes(crc); Array.Reverse(c); s.Write(c);
    }

    private static uint Crc(byte[] data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data) { crc ^= b; for (var i = 0; i < 8; i++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1; }
        return ~crc;
    }

    [Fact]
    public void PngのテキストとPngの寸法を読める()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "日本語.png");
        using (var s = File.Create(path))
        {
            s.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
            var ihdr = new byte[13]; ihdr[3] = 4; ihdr[7] = 3; ihdr[8] = 8; ihdr[9] = 2; // 4×3、8 ビット、RGB
            Chunk(s, "IHDR", ihdr);
            Chunk(s, "tEXt", Encoding.Latin1.GetBytes("parameters\0a cat on a sofa"));
            var raw = new byte[3 * (1 + 12)];
            using var z = new MemoryStream();
            using (var d = new ZLibStream(z, CompressionLevel.Fastest, true)) d.Write(raw);
            Chunk(s, "IDAT", z.ToArray());
            Chunk(s, "IEND", []);
        }
        var info = MediaMetadata.Read(path);
        Assert.NotNull(info);
        Assert.Contains(info!.Facts, f => f.Label == "寸法" && f.Value.StartsWith("4 × 3"));
        Assert.Equal("a cat on a sofa", info.Generation);
    }

    [Fact]
    public void 画像でないファイルはnull()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "x.png");
        File.WriteAllText(path, "not an image");
        Assert.Null(MediaMetadata.Read(path));
    }
}
