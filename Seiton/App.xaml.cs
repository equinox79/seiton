using Microsoft.UI.Xaml;

namespace Seiton;

public partial class App : Application
{
    private Window? _window;

    public App()
    {
        InitializeComponent();
        // Shift_JIS のテキストをプレビューするため
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // Seiton.exe "C:\path" ならそのフォルダーだけを開く。指定が無ければ起動時の設定に従う
        var cmdArgs = Environment.GetCommandLineArgs();
        List<string> paths;
        var selected = 0;
        if (cmdArgs.Length > 1 && Directory.Exists(cmdArgs[1]))
        {
            paths = [cmdArgs[1]];
        }
        else
        {
            // 起動時の設定（前回の続き・初期値・指定したフォルダー）に従う
            var settings = Services.AppSettings.Current;
            (paths, selected) = Services.StartupPlan.Resolve(
                Services.StartupPlan.Parse(settings.StartupMode), settings.StartupFolder, settings.Tabs, settings.SelectedTab,
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Views.FolderView.ComputerPath, Directory.Exists);
        }

        _window = new MainWindow(paths, selected);
        _window.Activate();
    }
}
