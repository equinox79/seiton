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
        // Seiton.exe "C:\path" ならそのフォルダーだけを開く。指定が無ければ前回のタブを復元する
        var cmdArgs = Environment.GetCommandLineArgs();
        List<string> paths;
        var selected = 0;
        if (cmdArgs.Length > 1 && Directory.Exists(cmdArgs[1]))
        {
            paths = [cmdArgs[1]];
        }
        else
        {
            var settings = Services.AppSettings.Current;
            paths = settings.Tabs.Where(p => p == Views.FolderView.ComputerPath || Directory.Exists(p)).ToList();
            selected = settings.SelectedTab;
            if (paths.Count == 0)
            {
                paths = [Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)];
            }
        }

        _window = new MainWindow(paths, selected);
        _window.Activate();
    }
}
