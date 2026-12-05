using Seiton.Services;

namespace Seiton.Tests;

public class ContentTypeTests
{
    /// <summary>渡されたバイト列を覚えておき、先頭が "PNG" なら画像、それ以外はテキストと答える偽の判定器。</summary>
    private sealed class FakeDetector : IContentTypeDetector
    {
        public List<byte[]> Samples { get; } = [];

        public ContentType Detect(byte[] sample)
        {
            Samples.Add(sample);
            return sample.Length >= 3 && sample[0] == (byte)'P' && sample[1] == (byte)'N' && sample[2] == (byte)'G'
                ? new ContentType("png", "image", "PNG image", "image/png", ["png"], 0.99, false)
                : new ContentType("txt", "text", "Text", "text/plain", ["txt"], 0.98, true);
        }
    }

    [Fact]
    public void 日本語の名前のファイルも中身で判定できる()
    {
        using var t = new TempDir();
        var path = t.File("請求書（２０２６）.dat", "PNG....");
        var detector = new FakeDetector();
        var type = new ContentTypeService(detector).Detect(path);

        Assert.Equal("png", type?.Label);
        Assert.Equal("画像 (png)", type?.DisplayText);
    }

    /// <summary>実際の Magika で、日本語の名前のファイルを判定できる（パスをそのまま渡すと開けない不具合の再現）。</summary>
    [Fact]
    public void 実際のMagikaで日本語の名前のファイルを判定できる()
    {
        using var t = new TempDir();
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");
        var path = t.Combine("写真（２０２６）.dat");
        File.WriteAllBytes(path, png);
        var text = t.File("メモ　議事録.bin", "これは日本語のテキストです。会議の議事録をここに書きます。次回は来週です。");

        var service = new ContentTypeService(new MagikaDetector());
        Assert.Equal("png", service.Detect(path)?.Label);
        Assert.Equal("text", service.Detect(text)?.Group);
    }

    [Fact]
    public void 大きいファイルは先頭と末尾だけ読む()
    {
        using var t = new TempDir();
        var path = t.Combine("big.bin");
        var bytes = new byte[100_000];
        bytes[0] = 1;
        bytes[^1] = 2;
        File.WriteAllBytes(path, bytes);

        var detector = new FakeDetector();
        new ContentTypeService(detector).Detect(path);

        var sample = Assert.Single(detector.Samples);
        Assert.Equal(2 * ContentTypeService.SampleBytes, sample.Length);
        Assert.Equal(1, sample[0]);
        Assert.Equal(2, sample[^1]);
    }

    [Fact]
    public void 小さいファイルは全部を読む()
    {
        using var t = new TempDir();
        var path = t.File("small.txt", "hello");
        var detector = new FakeDetector();
        new ContentTypeService(detector).Detect(path);
        Assert.Equal(5, Assert.Single(detector.Samples).Length);
    }

    [Fact]
    public void 変わっていないファイルは判定し直さず_変わったら判定し直す()
    {
        using var t = new TempDir();
        var path = t.File("a.txt", "hello", modified: new DateTime(2026, 1, 1));
        var detector = new FakeDetector();
        var service = new ContentTypeService(detector);

        service.Detect(path);
        service.Detect(path);
        Assert.Single(detector.Samples);

        File.WriteAllText(path, "PNG changed");
        File.SetLastWriteTime(path, new DateTime(2026, 2, 2));
        Assert.Equal("png", service.Detect(path)?.Label);
        Assert.Equal(2, detector.Samples.Count);
    }

    [Fact]
    public void 空のファイルと無いファイルを扱える()
    {
        using var t = new TempDir();
        var empty = t.File("empty.txt", "");
        var detector = new FakeDetector();
        var service = new ContentTypeService(detector);

        Assert.Equal("空", service.Detect(empty)?.DisplayText);
        Assert.Null(service.Detect(t.Combine("missing.txt")));
        Assert.Empty(detector.Samples);
    }

    [Fact]
    public void 覚えた結果を保存して_次の起動で使える()
    {
        using var t = new TempDir();
        var path = t.File("p.dat", "PNG..");
        var cache = t.Combine("cache", "types.json");

        var first = new FakeDetector();
        var service = new ContentTypeService(first, cache);
        service.Detect(path);
        service.Save();
        Assert.True(File.Exists(cache));

        var second = new FakeDetector();
        var type = new ContentTypeService(second, cache).Detect(path);
        Assert.Equal("png", type?.Label);
        Assert.Empty(second.Samples); // 保存した結果を使い、判定器は呼ばれない
    }

    [Fact]
    public void 壊れた保存ファイルは無いものとして扱う()
    {
        using var t = new TempDir();
        var path = t.File("a.txt", "hello");
        var cache = t.File("types.json", "{ これはJSONではない");
        var detector = new FakeDetector();

        Assert.Equal("txt", new ContentTypeService(detector, cache).Detect(path)?.Label);
        Assert.Single(detector.Samples);
    }
}
