using System.Text.Json;

namespace Seiton.Services;

/// <summary>
/// アプリの設定（表示・並べ替え・ウィンドウ位置・開いていたタブ）。
/// %LOCALAPPDATA%\Seiton\settings.json に保存する。
/// </summary>
internal sealed class AppSettings
{
    public string ViewMode { get; set; } = "Details";
    public string SortColumn { get; set; } = "Name";
    public bool SortDescending { get; set; }
    public bool PreviewPane { get; set; }

    /// <summary>アイコン表示のグループ化: None（なし）/ Type（種類）。</summary>
    public string GroupBy { get; set; } = "None";
    public bool ShowHidden { get; set; } = true;
    public bool HideExtensions { get; set; }

    /// <summary>名前が「.」で始まるファイル・フォルダー（.git など）を一覧に出すか。</summary>
    public bool ShowDotFiles { get; set; } = true;

    /// <summary>詳細表示の列の幅（キーは列名）。未設定の列は既定の幅。</summary>
    public Dictionary<string, double> ColumnWidths { get; set; } = new();

    /// <summary>詳細表示で出す列（名前は常に出す）。null なら既定の列。</summary>
    public List<string>? VisibleColumns { get; set; }

    /// <summary>お気に入りのフォルダー（並び順どおり）。</summary>
    public List<string> Favorites { get; set; } = new();

    /// <summary>中身を読んで名前を付けるときに使う Ollama のモデル。</summary>
    public string AiModel { get; set; } = "qwen2.5:3b";

    /// <summary>左ペイン（フォルダー ツリー）の幅。</summary>
    public double NavPaneWidth { get; set; } = 250;

    /// <summary>ツリーの「お気に入り」を畳んでいるか。</summary>
    public bool FavoritesCollapsed { get; set; }

    /// <summary>最近開いたフォルダー（新しい順）。</summary>
    public List<HistoryEntry> History { get; set; } = new();

    public int? WindowX { get; set; }
    public int? WindowY { get; set; }
    public int? WindowWidth { get; set; }
    public int? WindowHeight { get; set; }
    public bool Maximized { get; set; }

    /// <summary>起動時に開く場所: Last（前回の続き）・Default（初期値＝ユーザー フォルダー）・Custom（<see cref="StartupFolder"/>）。</summary>
    public string StartupMode { get; set; } = "Last";

    /// <summary>起動時に開くフォルダー（<see cref="StartupMode"/> が Custom のとき）。</summary>
    public string StartupFolder { get; set; } = "";

    public List<string> Tabs { get; set; } = new();
    public int SelectedTab { get; set; }

    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Seiton", "settings.json");

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static AppSettings Current { get; } = Load();

    private static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // 壊れていたら既定値で起動する
        }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var temp = FilePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(this, JsonOptions));
            File.Move(temp, FilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 保存できなくても動作は続ける
        }
    }
}
