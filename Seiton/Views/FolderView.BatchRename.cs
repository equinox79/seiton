using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Seiton.Models;
using Seiton.Services;

namespace Seiton.Views;

/// <summary>
/// 名前の一括変更（整頓）：仮の場所 <see cref="RenamePath"/> の一覧に、新しい名前の案を「古い名前 → 新しい名前」で出す。
/// 新しい名前は「変更案」の列（この画面だけ出る）に、名前の列は元の名前のまま。変えるものは選択した行（案のある行は最初から選択）。「改名」ボタンで実行し、Ctrl+Z でまとめて戻せる。
/// やり方と文字は、ツールバーの 3 段目（<c>RenameBar</c>）で変えると、一覧の案がその場で作り直される。
/// </summary>
public sealed partial class FolderView
{
    private const string RenameLabel = "改名";

    private List<RenameTarget> _renameTargets = new();
    private List<RenameProposal> _renameProposals = new();
    private bool _renameBarSync;                      // 設定欄を書き換えている間は、案を作り直さない

    private void BatchRename_Click(object sender, RoutedEventArgs e)
    {
        if (CurrentPath != RenamePath)
        {
            if (IsVirtual(CurrentPath) || ShellNamespace.IsShellPath(CurrentPath)) return;

            // 選んだ項目。選んでいなければ、いま見えている項目すべて
            var chosen = SelectedFileItems();
            var source = chosen.Count > 0 ? chosen : _items.Where(i => i.Kind != FileItemKind.Drive).ToList();
            _renameTargets = source
                .Where(i => i.Kind is FileItemKind.File or FileItemKind.Folder && !string.IsNullOrEmpty(i.FullPath))
                .Select(i => new RenameTarget(i.FullPath, i.Kind == FileItemKind.Folder, i.Modified ?? DateTime.Now))
                .ToList();
            if (_renameTargets.Count == 0) return;

            _renameBarSync = true;
            RenameModeBox.SelectedIndex = (int)RenameMode.RemoveCopy; // ComboBox の並びは RenameMode の定義順
            RenameFindBox.Text = RenameReplaceBox.Text = RenameBaseBox.Text = "";
            _renameBarSync = false;
            StartTidyScan(RenamePath);
        }
        else
        {
            _ = LoadAsync();
        }
    }

    private RenameOptions CurrentRenameOptions() => new(
        (RenameMode)Math.Max(0, RenameModeBox.SelectedIndex),
        RenameFindBox.Text, RenameReplaceBox.Text, RenameBaseBox.Text.Trim());

    private void UpdateRenameBar()
    {
        var mode = (RenameMode)Math.Max(0, RenameModeBox.SelectedIndex);
        RenameBar.Visibility = CurrentPath == RenamePath ? Visibility.Visible : Visibility.Collapsed;
        RenameFindBox.Visibility = RenameReplaceBox.Visibility = mode == RenameMode.Replace ? Visibility.Visible : Visibility.Collapsed;
        RenameBaseBox.Visibility = mode == RenameMode.Numbering ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>設定が変わったら、案を作り直して一覧に反映する（選択も「変わるもの」に取り直す）。</summary>
    private void RenameOptions_Changed(object sender, object e)
    {
        if (_renameBarSync) return;
        UpdateRenameBar();
        if (CurrentPath != RenamePath) return;
        _renameProposals = BatchRenamer.Plan(_renameTargets, CurrentRenameOptions());
        _allItems = BuildRenameItems();
        SetItems(Sort(Filter(_allItems)));
        SelectTidyCandidates();
        UpdateEmptyText();
        UpdateStatus();
    }

    private Task<List<FileItem>> PlanRenameAsync(CancellationToken token)
    {
        _renameProposals = BatchRenamer.Plan(_renameTargets, CurrentRenameOptions());
        return Task.FromResult(BuildRenameItems());
    }

    /// <summary>「変更案」の列に新しい名前、「整理案」の列に 改名／変わりません／✕ 理由 を出す。</summary>
    private List<FileItem> BuildRenameItems() => _renameProposals.Select(p =>
    {
        var info = p.Target.IsFolder ? (FileSystemInfo)new DirectoryInfo(p.Target.Path) : new FileInfo(p.Target.Path);
        return new FileItem
        {
            Name = p.Target.Name,
            Proposal = p.Changes ? p.NewName : "",
            FullPath = p.Target.Path,
            Kind = p.Target.IsFolder ? FileItemKind.Folder : FileItemKind.File,
            Modified = p.Target.Modified,
            Created = info.Exists ? info.CreationTime : null,
            Size = info is FileInfo fi && fi.Exists ? fi.Length : null,
            TypeName = p.Problem is not null ? $"✕ {p.Problem}" : p.Changes ? RenameLabel : "変わりません",
        };
    }).ToList();

    /// <summary>選択している行のうち、実際に名前が変わる案。</summary>
    private List<RenameProposal> SelectedRenameProposals()
    {
        var selected = SelectedFileItems().Select(i => i.FullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return _renameProposals.Where(p => p.Changes && selected.Contains(p.Target.Path)).ToList();
    }

    private async Task ApplyRenameAsync()
    {
        var plan = SelectedRenameProposals().Select(p => (p.Target.Path, p.NewName)).ToList();
        if (plan.Count == 0) return;

        ApplyPlanButton.IsEnabled = false;
        try
        {
            await FileOperations.RenameManyAsync(Hwnd, plan, $"{plan.Count:N0} 個の名前の変更");
        }
        catch (Exception ex)
        {
            StatusText.Text = $"名前を変更できません: {ex.Message}";
        }
        ApplyPlanButton.IsEnabled = true;
        Navigate(_scanRoot); // 変えたあとのフォルダーを見せる（Ctrl+Z でまとめて戻せる）
    }
}
