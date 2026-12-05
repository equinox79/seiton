using MagikaNet;

namespace Seiton.Services;

/// <summary>Google の Magika（MagikaNet）による判定器。ネイティブ DLL を使うため、WinUI のアプリ側だけに置く（テストには含めない）。</summary>
internal sealed class MagikaDetector : IContentTypeDetector
{
    private readonly MagikaClient _client;

    public MagikaDetector()
    {
        _client = new MagikaClient();
    }

    public ContentType Detect(byte[] sample)
    {
        var result = _client.DetectBytes(sample);
        if (result is not { Status: "ok", Value: { Output: { } o } value }) return ContentType.Unknown;
        return new ContentType(o.Label ?? "unknown", o.Group ?? "unknown", o.Description ?? "", o.MimeType ?? "", [.. o.Extensions ?? []], value.Score, o.IsText);
    }
}

/// <summary>アプリ全体で共有する、中身の種類の判定。初めて使うときに判定器（約 130 ms）を用意する。</summary>
internal static class ContentTypes
{
    private static readonly Lazy<ContentTypeService> s_service = new(() => new ContentTypeService(
        new MagikaDetector(),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Seiton", "contenttypes.json")));

    public static ContentTypeService Service => s_service.Value;

    /// <summary>ファイルの種類。判定できない環境（DLL が読めないなど）でも例外は出さず null。</summary>
    public static Task<ContentType?> DetectAsync(string path) => Task.Run(() =>
    {
        try { return Service.Detect(path); }
        catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException or TypeInitializationException or EntryPointNotFoundException)
        {
            return null;
        }
    });

    private static int s_saveScheduled;

    /// <summary>少し待ってから保存する（判定が続く間は何度も書かない）。</summary>
    public static void ScheduleSave()
    {
        if (Interlocked.Exchange(ref s_saveScheduled, 1) == 1) return;
        _ = Task.Run(async () =>
        {
            await Task.Delay(5000);
            Interlocked.Exchange(ref s_saveScheduled, 0);
            Save();
        });
    }

    /// <summary>終了時に呼ぶ。</summary>
    public static void Save()
    {
        if (s_service.IsValueCreated) s_service.Value.Save();
    }
}
