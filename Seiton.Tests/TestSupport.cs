using System.Runtime.CompilerServices;
using System.Text;

namespace Seiton.Tests;

internal static class TestInit
{
    // Shift_JIS（コード ページ 932）を使うテストのため。アプリ本体は App.xaml.cs で登録している
    [ModuleInitializer]
    internal static void Init() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
}

/// <summary>テストごとの作業フォルダー。必ず一時ディレクトリの下に作り、終わったら消す（プロジェクト内には作らない）。</summary>
internal sealed class TempDir : IDisposable
{
    public string Path { get; }

    public TempDir()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "seiton-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Combine(params string[] parts) => System.IO.Path.Combine(new[] { Path }.Concat(parts).ToArray());

    /// <summary>ファイルを作る（途中のフォルダーも作る）。更新日時を指定できる。</summary>
    public string File(string relative, string content = "x", DateTime? modified = null)
    {
        var full = Combine(relative.Split('/'));
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        System.IO.File.WriteAllText(full, content);
        if (modified is { } m) System.IO.File.SetLastWriteTime(full, m);
        return full;
    }

    public string Dir(string relative)
    {
        var full = Combine(relative.Split('/'));
        Directory.CreateDirectory(full);
        return full;
    }

    /// <summary>このフォルダーの下の全項目の、相対パス（/ 区切り）。</summary>
    public List<string> Tree() => Directory
        .EnumerateFileSystemEntries(Path, "*", SearchOption.AllDirectories)
        .Select(p => System.IO.Path.GetRelativePath(Path, p).Replace(System.IO.Path.DirectorySeparatorChar, '/'))
        .OrderBy(p => p, StringComparer.Ordinal)
        .ToList();

    public void Dispose()
    {
        try { Directory.Delete(Path, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
