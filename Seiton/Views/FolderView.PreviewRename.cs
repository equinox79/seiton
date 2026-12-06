using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Seiton.Models;
using Seiton.Services;

namespace Seiton.Views;

/// <summary>プレビュー ペインの「名前の提案」。中身から名前を考え（ローカルの Ollama）、ペインの中でそのまま適用できる。</summary>
public sealed partial class FolderView
{
    private readonly Dictionary<string, string?> _previewAiNames = new(StringComparer.OrdinalIgnoreCase); // null は中身を読めない

    private static Brush ThemeBrush(string key) => (Brush)Application.Current.Resources[key];

    private static TextBlock Note(string text, bool error = false) => new()
    {
        Text = text,
        FontSize = 13,
        TextWrapping = TextWrapping.Wrap,
        Foreground = ThemeBrush(error ? "SystemFillColorCriticalBrush" : "TextFillColorSecondaryBrush"),
    };

    /// <summary>選んだファイル 1 つの名前の提案をペインに出す。コピーの印（「(1)」「- コピー」）はその場で、中身を読む提案はボタンを押したときに作る。</summary>
    private async Task ShowRenameSuggestionAsync(FileItem item, CancellationToken token)
    {
        PreviewRenameHost.Children.Clear();
        if (item.Kind != FileItemKind.File || IsVirtual(CurrentPath) || ShellNamespace.IsShellPath(item.FullPath)) return;

        var target = new RenameTarget(item.FullPath, false, item.Modified ?? DateTime.Now);
        var plan = BatchRenamer.Plan([target], new RenameOptions(RenameMode.RemoveCopy))[0];
        if (plan.Changes)
        {
            PreviewRenameHost.Children.Add(BuildSuggestionCard("コピーの印を取り除く", plan));
            return;
        }

        if (_previewAiNames.TryGetValue(item.FullPath, out var known))
        {
            ShowAiResult(item, target, known);
            return;
        }

        // 中身を読める形式のときだけ、考えるボタンを出す
        var readable = await Task.Run(() => ContentReader.Read(item.FullPath, 50) is not null, token);
        if (token.IsCancellationRequested || !readable) return;

        var button = new Button { Content = "中身から名前を考える", HorizontalAlignment = HorizontalAlignment.Left };
        button.Click += async (_, _) => await ThinkNameAsync(item, target, button);
        PreviewRenameHost.Children.Add(button);
    }

    private async Task ThinkNameAsync(FileItem item, RenameTarget target, Button button)
    {
        var path = item.FullPath;
        button.IsEnabled = false;
        var status = Note("AI（Ollama）が中身を読んでいます…");
        PreviewRenameHost.Children.Add(status);
        try
        {
            if (await OllamaClient.CheckAsync(CancellationToken.None) is { } problem)
            {
                status.Text = $"AI を使えません: {problem}";
                status.Foreground = ThemeBrush("SystemFillColorCriticalBrush");
                button.IsEnabled = true;
                return;
            }
            var name = await AiNamer.SuggestAsync(path, CancellationToken.None);
            _previewAiNames[path] = name;
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or IOException or OperationCanceledException)
        {
            status.Text = $"名前を考えられませんでした: {ex.Message}";
            status.Foreground = ThemeBrush("SystemFillColorCriticalBrush");
            button.IsEnabled = true;
            return;
        }

        // 考えている間に別のファイルへ移っていたら、何も出さない（結果は覚えてあるので、戻ってくると出る）
        if (SelectedFileItems() is not [{ } now] || !string.Equals(now.FullPath, path, StringComparison.OrdinalIgnoreCase)) return;
        PreviewRenameHost.Children.Clear();
        ShowAiResult(item, target, _previewAiNames[path]);
    }

    private void ShowAiResult(FileItem item, RenameTarget target, string? name)
    {
        PreviewRenameHost.Children.Clear();
        if (name is null)
        {
            PreviewRenameHost.Children.Add(Note("中身を読めない形式です（テキスト・Word・Excel・PowerPoint に対応）。"));
            return;
        }

        var names = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase) { [item.FullPath] = name };
        var plan = BatchRenamer.Plan([target], new RenameOptions(RenameMode.Ai, AiNames: names))[0];
        if (plan.Problem is not null)
        {
            PreviewRenameHost.Children.Add(Note($"提案は使えません: {plan.Problem}", error: true));
        }
        else if (!plan.Changes)
        {
            PreviewRenameHost.Children.Add(Note("いまの名前のままが良さそうです。"));
        }
        else
        {
            PreviewRenameHost.Children.Add(BuildSuggestionCard("中身から考えた名前", plan));
        }
    }

    /// <summary>提案の札: 見出し・新しい名前・「適用」ボタン。使えない案は理由を出してボタンを無効にする。</summary>
    private Border BuildSuggestionCard(string title, RenameProposal plan)
    {
        var apply = new Button { Content = "この名前に変更", Style = (Style)Application.Current.Resources["AccentButtonStyle"], HorizontalAlignment = HorizontalAlignment.Left };
        apply.Click += async (_, _) =>
        {
            apply.IsEnabled = false;
            try
            {
                await FileOperations.RenameManyAsync(Hwnd, [(plan.Target.Path, plan.NewName)], "名前の変更");
            }
            catch (Exception ex)
            {
                StatusText.Text = $"名前を変更できません: {ex.Message}";
            }
            _ = UpdatePreviewAsync(); // 変えたあとの名前で出し直す（Ctrl+Z で戻せる）
        };

        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(new TextBlock { Text = title, FontSize = 13, Foreground = ThemeBrush("AccentTextFillColorPrimaryBrush") });
        body.Children.Add(new TextBlock { Text = plan.NewName, FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
        body.Children.Add(apply);
        return new Border
        {
            Child = body,
            Padding = new Thickness(14, 12, 14, 12),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            BorderBrush = ThemeBrush("AccentTextFillColorPrimaryBrush"),
            Background = ThemeBrush("CardBackgroundFillColorDefaultBrush"),
        };
    }
}
