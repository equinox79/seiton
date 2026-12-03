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
    public bool ShowHidden { get; set; } = true;
    public bool HideExtensions { get; set; }

    public int? WindowX { get; set; }
    public int? WindowY { get; set; }
    public int? WindowWidth { get; set; }
    public int? WindowHeight { get; set; }
    public bool Maximized { get; set; }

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
