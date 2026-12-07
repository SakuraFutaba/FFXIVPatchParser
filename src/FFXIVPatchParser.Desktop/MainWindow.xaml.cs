using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;

namespace FFXIVPatchParser.Desktop;

public partial class MainWindow : Window
{
    private bool ready;
    private CancellationTokenSource? operation;
    private LoadedPatch? patch;
    private ITableSource? patchBefore, patchAfter;
    private ITableSource? before => IsBenchmarkMode ? benchmarkBefore : patchBefore;
    private ITableSource? after => IsBenchmarkMode ? benchmarkAfter : patchAfter;
    private IReadOnlyList<SheetChange> sheets = [];
    private DiffResult? diff;
    private ChangedRow[] filteredRows = [];
    private readonly Dictionary<int, string> columnFilters = new();
    private int editingFilterColumn;

    public MainWindow()
    {
        InitializeComponent();
        WindowContent.SizeChanged += (_, _) => UpdateWindowFillClip();
        ready = true;
        activeNavigation = PatchNav;
        InitializeWorkspace();
        SqPackView.GameFunctionsView.DirectoryOptionsChanged += UpdateFilterButton;
        SqPackView.NavigationStarting += RememberNavigation;
        SqPackView.GameDirectoryRequested += () => LocalGameFilesTab.IsChecked = true;
        SqPackView.BuildComparisonRequested += OpenPatchCodeComparisonAsync;
        PatchFunctions.OpenCodeRequested += async (path, address, action) =>
        {
            try { await SqPackView.OpenPatchCodeLocationAsync(path, address, action); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            {
                SetStatus(error.Message, true);
            }
        };
        SqPackView.UldDetailsRequested += () =>
        {
            UldPageTab.IsChecked = true;
            LocalImagesNav.IsChecked = true;
        };
        MusicPlayer.AudioPageRequested += SqPackView.ShowAudioFromPlayerAsync;
        SqPackView.PageRequested += page =>
        {
            var destination = page switch
            {
                SqPackPage.Tables => SqPackNav,
                SqPackPage.Images => LocalImagesNav,
                SqPackPage.Models => LocalModelsNav,
                SqPackPage.Maps => LocalMapsNav,
                SqPackPage.Audio => LocalAudioNav,
                SqPackPage.Files => LocalFilesNav,
                SqPackPage.Code => LocalCodeNav,
                _ => null
            };
            if (destination != null) destination.IsChecked = true;
            if (page == SqPackPage.Tables) NativeTablePageTab.IsChecked = true;
            if (page == SqPackPage.Images) TexturePageTab.IsChecked = true;
            if (page == SqPackPage.Models && CharacterPageTab.IsChecked == true) ResourceModelTab.IsChecked = true;
        };
        SqPackView.CodeModeRequested += mode =>
        {
            CodeTab(mode).IsChecked = true;
            LocalCodeNav.IsChecked = true;
        };
        SqPackView.LocalModelsPanel.CatalogueModeChanged += mode =>
        {
            var tab = ModelPageTabs.Children.OfType<RadioButton>().First(item => (string)item.Tag == mode.ToString());
            tab.IsChecked = true;
            UpdateModelImportToolbar();
        };
        SqPackView.MediaControlsChanged += UpdateMediaControls;
        SqPackView.GameVersionChanged += () =>
        {
            ClearWorkspaceRecent(patchSource: false);
            SqPackVersion.Text = SqPackView.GameVersionLabel;
            ResourceHexView.RefreshLocalFiles();
            if (!benchmarkSwitching) UpdatePatchAssets();
            MusicPlayer.SetSource(SqPackView.ConnectedGame);
            UpdateModelImportToolbar();
        };
        ResourceHexView.GetTargetDirectory = () => SqPackView.ConnectedGamePath ?? SqPackBrowser.RememberedGamePath();
        ResourceHexView.OriginDirectoryChanged += UpdatePatchAssets;
        PatchAssets.ChooseOriginDirectory = ResourceHexView.ChooseOriginDirectoryAsync;
        PreviewMouseDown += DismissCellDetailsOnOutsideClick;
        PreviewKeyDown += DismissCellDetailsOnEscape;
        Deactivated += (_, _) => CloseCellDetails();
        LocationChanged += (_, _) => CloseCellDetails();
        SizeChanged += (_, _) => CloseCellDetails();
        Loaded += async (_, _) => await Work("正在读取本地工作空间…", async token =>
        {
            catalog = await Task.Run(PatchCatalog.Cached, token);
            ReadPathSettings();
            UpdateCatalog();
            await OpenLatestPatch(token);
        });
        Closed += async (_, _) =>
        {
            benchmarkClosing = true;
            MusicPlayer.Dispose();
            ResourceHexView.Dispose();
            PatchAssets.Dispose();
            PatchFunctions.CancelWork();
            operation?.Cancel();
            relationOperation?.Cancel();
            relationNavigation?.Cancel();
            diffCellRelationRequest?.Cancel();
            await ReleaseBenchmarkSourcesAsync();
        };
    }

    private static string[] PatchVersions(string path)
    {
        var match = Regex.Match(Path.GetFileName(path), @"_(\d+(?:\.\d+){3})-(\d+(?:\.\d+){3})(?:\.|_|$)");
        return match.Success ? [match.Groups[1].Value, match.Groups[2].Value] : [];
    }

    private void Navigate(object sender, RoutedEventArgs e)
    {
        if (!ready) return;
        if (sender is RadioButton next && next != activeNavigation)
        {
            SetWorkspaceDirectoryCollapsed(false);
            RememberNavigation();
            activeNavigation = next;
        }
        CloseCellDetails();
        relationNavigation?.Cancel();
        UpdatePatchFileSystemTab();
        CatalogView.Visibility = Visible(CatalogNav);
        if (sender == PatchNav || sender == DiffNav || sender == PatchCodeNav || sender == PatchImagesNav ||
            sender == PatchModelsNav || sender == PatchAudioNav) PatchNavigation.IsExpanded = true;
        DiffView.Visibility = Visible(DiffNav);
        SettingsView.Visibility = Visible(SettingsNav);
        if (sender == SettingsNav) RefreshPathSettings();

        bool benchmarkResources = IsBenchmarkResourcePage(sender);
        BenchmarkResources.Visibility = benchmarkResources ? Visibility.Visible : Visibility.Collapsed;
        if (benchmarkResources) BenchmarkResources.ShowPage(sender == PatchImagesNav ? SqPackPage.PatchImages :
            sender == PatchModelsNav ? SqPackPage.PatchModels : sender == PatchAudioNav ? SqPackPage.PatchAudio : SqPackPage.Files);

        (SqPackPage? page, string title) = sender switch
        {
            _ when sender == PatchNav => (null, "Patch · 文件系统"),
            _ when sender == DiffNav => (null, "Patch · 表格"),
            _ when sender == PatchCodeNav => (null, "Patch · 代码"),
            _ when sender == LocalFilesNav => (SqPackPage.Files, "SqPack · 文件系统"),
            _ when sender == LocalCodeNav => (SqPackPage.Code, "SqPack · 代码"),
            _ when sender == SqPackNav => (SqPackPage.Tables, "SqPack · 表格"),
            _ when sender == LocalImagesNav => (SqPackPage.Images, "SqPack · 图片"),
            _ when sender == LocalModelsNav => (SqPackPage.Models, "SqPack · 模型"),
            _ when sender == LocalMapsNav => (SqPackPage.Maps, "SqPack · 地图"),
            _ when sender == LocalAudioNav => (SqPackPage.Audio, "SqPack · 音频"),
            _ when sender == PatchImagesNav => (SqPackPage.PatchImages, "Patch · 图片"),
            _ when sender == PatchModelsNav => (SqPackPage.PatchModels, "Patch · 模型"),
            _ when sender == PatchAudioNav => (SqPackPage.PatchAudio, "Patch · 音频"),
            _ => ((SqPackPage?)null, ((RadioButton)sender).Content?.ToString() ?? "")
        };
        if (benchmarkResources) page = null;
        if (page is { } selected)
        {
            if (selected is not (SqPackPage.PatchImages or SqPackPage.PatchModels or SqPackPage.PatchAudio))
                LocalNavigation.IsExpanded = true;
            if (selected == SqPackPage.Files)
                SqPackView.ShowFileSystemMode(LocalGameFilesTab.IsChecked == true ? LocalFileSystemMode.Game : LocalFileSystemMode.Assets);
            if (selected == SqPackPage.Code) SqPackView.ShowCodeMode(SelectedCodeMode);
            SqPackView.ShowPage(selected);
            if (selected == SqPackPage.Code) _ = SqPackView.ShowCodeAsync();
        }
        else SqPackView.SuspendWorkspacePreview();
        SqPackView.Visibility = page != null ? Visibility.Visible : Visibility.Collapsed;
        PageTitle.Text = title;
        DiffTableHeader.Visibility = DiffView.Visibility;
        ModelPageTabs.Visibility = page == SqPackPage.Models ? Visibility.Visible : Visibility.Collapsed;
        UpdateModelImportToolbar();
        ImagePageTabs.Visibility = page == SqPackPage.Images ? Visibility.Visible : Visibility.Collapsed;
        TablePageTabs.Visibility = page == SqPackPage.Tables ? Visibility.Visible : Visibility.Collapsed;
        SqPackFileSystemTabs.Visibility = page == SqPackPage.Files ? Visibility.Visible : Visibility.Collapsed;
        CodePageTabs.Visibility = page == SqPackPage.Code ? Visibility.Visible : Visibility.Collapsed;
        SqPackView.SetTableTabHeader(LocalTableHeader, page == SqPackPage.Tables);
        UpdateMediaControls();
        UpdateMainStatusVisibility();
        RefreshWorkspaceLayout();
        if (sender == PatchCodeNav) _ = PreparePatchCodeAsync();

        static Visibility Visible(RadioButton item) => item.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void ModelPageChanged(object sender, RoutedEventArgs e)
    {
        if (!ready || sender is not RadioButton { Tag: string tag } || !Enum.TryParse<ModelCatalogueMode>(tag, out var mode)) return;
        SqPackView.ShowModelMode(mode);
        UpdateModelImportToolbar();
        RefreshWorkspaceLayout();
        if (mode != ModelCatalogueMode.Character)
            await SqPackView.LocalModelsPanel.SelectCatalogueMode(mode);
        QueueWorkspaceRefresh();
    }

    private void UpdateModelImportToolbar()
    {
        CharacterImportToolbar.Visibility = ModelPageTabs.Visibility == Visibility.Visible && SqPackView.IsCharacterModelMode
            ? Visibility.Visible : Visibility.Collapsed;
        CharacterImportToolbar.IsEnabled = SqPackView.ConnectedGame != null;
    }

    private async void ImportModelAppearance(object sender, RoutedEventArgs e) => await SqPackView.LocalCharacterPanel.ImportCharacterAppearance();

    private async void ImportModelGearset(object sender, RoutedEventArgs e) => await SqPackView.LocalCharacterPanel.ImportCharacterGearset();

    private async void ImportModelTemplate(object sender, RoutedEventArgs e) => await SqPackView.LocalCharacterPanel.ImportGlamourDesign();

    private void ImagePageChanged(object sender, RoutedEventArgs e)
    {
        if (!ready) return;
        SqPackView.ShowImagePage(sender == IconPageTab ? ImagePage.Icons :
            sender == UldPageTab ? ImagePage.Uld : ImagePage.Textures);
        RefreshWorkspaceLayout();
    }

    private void TablePageChanged(object sender, RoutedEventArgs e)
    {
        if (!ready) return;
        var research = sender == ResearchTablePageTab;
        if (research == SqPackView.IsResearchTableMode) return;
        if (activeNavigation == SqPackNav) RememberNavigation();
        SqPackView.ShowTableMode(research);
        RefreshWorkspaceLayout();
    }

    private void UpdateMediaControls()
    {
        var onBrowser = SqPackView.Visibility == Visibility.Visible;
        ScanMediaButton.Visibility = onBrowser && SqPackView.IsPatchMediaPage ? Visibility.Visible : Visibility.Collapsed;
        ScanMediaButton.IsEnabled = SqPackView.CanScanMedia;
        ScanMediaButton.Content = "完整扫描";
        ScanMediaButton.ToolTip = "校验本地目标容器，补查原始路径未识别的资源。";
    }

    private async void ScanCurrentMedia(object sender, RoutedEventArgs e) => await SqPackView.ScanCurrentMediaAsync();

    private void SetBusy(bool busy)
    {
        UpdateHistoryButtons();
        foreach (var button in new[] { OpenPatchButton, RetryMatchButton, RefreshButton, ChoosePatchDirectoryButton, ResetPatchDirectoryButton, LoadLatestPatchButton })
            button.IsEnabled = !busy;
        UpdateCatalogSelection();
        SheetsList.IsEnabled = !busy || diffTableTabs.Opening != null;
        SheetSearch.IsEnabled = !busy;
        CancelButton.Visibility = Progress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        UpdateMainStatusVisibility();
    }

    private void UpdateMainStatusVisibility() => MainStatusBar.Visibility =
        operation != null ? Visibility.Visible : Visibility.Collapsed;
    private async Task Work(string message, Func<CancellationToken, Task> action)
    {
        if (operation != null) return;
        using var current = new CancellationTokenSource();
        operation = current; SetBusy(true); SetStatus(message);
        try
        {
            await action(current.Token);
            current.Token.ThrowIfCancellationRequested();
            SetStatus("就绪 · 所有缓存与下载保存在项目 tmp");
        }
        catch (OperationCanceledException) { SetStatus("已取消；可以重新加载或下载。"); }
        catch (Exception ex) { SetStatus("操作失败：" + ex.Message, true); }
        finally { operation = null; SetBusy(false); }
    }
    private IProgress<string> Reporter() => new Progress<string>(message => SetStatus(message));
    private void SetStatus(string message, bool error = false)
    {
        Status.Text = message;
        Status.Foreground = Brush(error ? "#CF222E" : "#667085");
        if (error) ShowToast(message);
    }
    private void Cancel(object sender, RoutedEventArgs e) => operation?.Cancel();

    private async void OpenPatch(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "选择同一次更新的补丁 ZIP 分卷", Filter = "补丁包 (*.zip)|*.zip", Multiselect = true };
        if (Directory.Exists(PatchDirectory)) dialog.InitialDirectory = PatchDirectory;
        if (dialog.ShowDialog(this) == true)
            await Work("正在读取补丁目录…", token => LoadPatchFiles(dialog.FileNames, token));
    }
    private async Task LoadPatchFiles(string[] files, CancellationToken token)
    {
        var loaded = await Task.Run(() => PatchArchive.Load(files), token);
        token.ThrowIfCancellationRequested();
        patch = loaded;
        ClearWorkspaceRecent(patchSource: true);
        patchGameEditors.Reset();
        patchBefore = patchAfter = null;
        UpdateDiffVersion();
        SqPackView.SetPatch(loaded, files);
        ResourceHexView.SetPatch(files);
        patchAssetArchives = files.ToArray();
        UpdatePatchAssets();
        PathTreeView.Reset(ResourcesTree);
        PatchFileSearch.Clear();
        UpdatePatchFileTree();
        PatchNav.IsChecked = true;
        ApplyCatalogFilter();
        if (!IsBenchmarkMode)
        {
            ResetComparison();
            await MatchPatch(token);
        }
    }

    private void FilterPatchFiles(object sender, TextChangedEventArgs e)
    {
        if (ready) UpdatePatchFileTree();
    }

    private string[] patchAssetArchives = [];

    private void UpdatePatchAssets()
    {
        if (!IsBenchmarkMode)
            PatchAssets.SetSource(SqPackView.ConnectedGame, patch, patchAssetArchives, ResourceHexView.OriginDirectory);
    }

    private void PatchFileSystemTabChanged(object sender, RoutedEventArgs e)
    {
        if (!ready) return;
        UpdatePatchFileSystemTab();
        RefreshWorkspaceLayout();
    }

    private void LocalFileSystemTabChanged(object sender, RoutedEventArgs e)
    {
        if (!ready) return;
        var mode = sender == LocalGameFilesTab ? LocalFileSystemMode.Game : LocalFileSystemMode.Assets;
        if (activeNavigation == LocalFilesNav && mode != SqPackView.FileSystemMode) RememberNavigation();
        SqPackView.ShowFileSystemMode(mode);
        RefreshWorkspaceLayout();
    }

    private LocalCodeMode SelectedCodeMode => LocalTypesTab.IsChecked == true ? LocalCodeMode.Types :
        LocalSignaturesTab.IsChecked == true ? LocalCodeMode.Signatures : LocalCodeMode.Symbols;

    private RadioButton CodeTab(LocalCodeMode mode) => mode switch
    {
        LocalCodeMode.Types => LocalTypesTab,
        LocalCodeMode.Signatures => LocalSignaturesTab,
        _ => LocalFunctionsTab
    };

    private async void LocalCodeTabChanged(object sender, RoutedEventArgs e)
    {
        if (!ready) return;
        var mode = SelectedCodeMode;
        if (activeNavigation == LocalCodeNav && mode != SqPackView.CodeMode) RememberNavigation();
        SqPackView.ShowCodeMode(mode);
        RefreshWorkspaceLayout();
        if (activeNavigation == LocalCodeNav) await SqPackView.ShowCodeAsync();
    }

    private void UpdatePatchFileSystemTab()
    {
        var open = PatchNav.IsChecked == true && !IsBenchmarkMode;
        var assets = open && PatchAssetsTab.IsChecked == true;
        PatchFileSystemTabs.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        PatchAssets.Visibility = assets ? Visibility.Visible : Visibility.Collapsed;
        PatchFunctions.Visibility = PatchCodeNav.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PatchWorkspace.Visibility = open && !assets ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdatePatchFileTree()
    {
        var query = PatchFileSearch.Text;
        var resources = PathTree.Build(patch?.Resources ?? [], resource => resource.Path, query, resource => resource.Category);
        PathTreeView.SetItems(ResourcesTree, resources, query, path => path is "game" or "game/sqpack");
    }

    private async void ResourceSelected(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (ready && e.NewValue is PathTreeNode { Payload: PatchResource file } &&
            !PathTreeView.IsRestoringSelection(ResourcesTree)) await OpenPatchFileTab(file);
    }

    private async void RetryMatch(object sender, RoutedEventArgs e)
    {
        if (!IsBenchmarkMode)
        {
            await Work("正在匹配历史表格…", MatchPatch);
            return;
        }
        await Work("正在重新对照本地表格目录…", async token =>
        {
            try { await BindBenchmarkDiffAsync(token); }
            catch (OperationCanceledException) { SetMatchError("Benchmark 表格目录读取已取消。"); throw; }
            catch (Exception error) { SetMatchError("Benchmark 表格目录读取失败：" + error.Message); throw; }
        });
    }

    private async Task MatchPatch(CancellationToken token)
    {
        UpdateDiffVersion();
        DiffSummary.Text = "正在自动匹配 CHS 历史版本…";
        DiffMatchError.Visibility = RetryMatchButton.Visibility = Visibility.Collapsed;
        try
        {
            if (patch is not { From: not null, To: not null })
                throw new InvalidDataException("补丁 ZIP 文件名缺少数据版本，请打开带有原始文件名的 ZIP。");
            var result = await DataminingSource.ForPatch(patch.From, patch.To, Reporter(), token);
            token.ThrowIfCancellationRequested();
            patchBefore = result.Before; patchAfter = result.After;
            BindSources();
            UpdateDiffVersion();
        }
        catch (OperationCanceledException)
        {
            SetMatchError("自动匹配已取消。");
            throw;
        }
        catch (Exception ex)
        {
            SetMatchError("自动匹配失败：" + ex.Message);
            throw;
        }
    }
    private void SetMatchError(string message)
    {
        DiffSummary.Text = IsBenchmarkMode ? "等待重新读取本地表格目录" : "等待 CHS 历史版本";
        DiffEmptyMessage.Visibility = Visibility.Collapsed;
        DiffMatchError.Text = message;
        DiffMatchError.Visibility = Visibility.Visible;
        RetryMatchButton.Visibility = IsBenchmarkMode || patch is { From: not null, To: not null } ? Visibility.Visible : Visibility.Collapsed;
    }
    private void UpdateDiffVersion()
    {
        if (IsBenchmarkMode)
        {
            DiffVersion.Text = "7.59 → 8.0 Benchmark";
            DiffVersion.ToolTip = null;
            DiffGameVersions.Visibility = Visibility.Collapsed;
            return;
        }
        DiffVersion.Text = patch is { From: not null, To: not null } ? $"{patch.From} → {patch.To}" : patch?.Name ?? "未选择";
        DiffVersion.ToolTip = patch?.Name;
        DiffGameVersions.Visibility = Visibility.Collapsed;
        if (patch is not { From: not null, To: not null }) return;

        var oldGameVersion = GameVersion(before, patch.From);
        var newGameVersion = GameVersion(after, patch.To);
        if (oldGameVersion != null && newGameVersion != null)
        {
            DiffGameVersions.Text = $"{oldGameVersion} → {newGameVersion}";
            DiffGameVersions.Visibility = Visibility.Visible;
        }
    }
    private string? GameVersion(ITableSource? source, string dataVersion)
    {
        var matched = Regex.Match(source?.Label ?? "", @"^CHS (\d+\.\d+(?:#hf\d+)?)(?=\s|$)");
        if (matched.Success) return matched.Groups[1].Value;

        var versionView = catalog?.Packages.FirstOrDefault(p => p.To == dataVersion)?.VersionView;
        var published = Regex.Match(versionView ?? "", @"^(?:\d{4}\.\d{2}\.\d{2}\.\d{4}\.\d{4}_)?(\d+\.\d+)$");
        return published.Success ? published.Groups[1].Value : null;
    }
    private void ResetComparison()
    {
        diffTableSourceVersion++;
        diffTableTabs.Clear();
        RenderDiffTableTabs();
        ResetDiffRelations();
        CloseCellDetails();
        DiffEmptyMessage.Visibility = Visibility.Collapsed;
        sheets = []; PathTreeView.Reset(SheetsList);
        diff = null; filteredRows = [];
        DiffGrid.ItemsSource = null; DiffGrid.Columns.Clear();
        FitDiffColumnsButton.IsEnabled = false;
        DiffShowAllLines.IsEnabled = false;
        SetDiffLineMode(false);
        columnFilters.Clear(); ColumnFilterPopup.IsOpen = false; ClearFiltersButton.Visibility = Visibility.Collapsed;
    }
    private async Task BindBenchmarkDiffAsync(CancellationToken token)
    {
        ResetComparison();
        var version = diffTableSourceVersion;
        if (before is not { } left || after is not { } right) return;
        DiffMatchError.Visibility = RetryMatchButton.Visibility = Visibility.Collapsed;
        DiffEmptyMessage.Text = "正在对照国服 7.59 与 Benchmark 的表格目录…";
        DiffEmptyMessage.Visibility = Visibility.Visible;
        var changes = await Task.Run(() => LocalGameSource.CompareSheetFiles(left, right, token), token);
        token.ThrowIfCancellationRequested();
        if (!IsBenchmarkMode || version != diffTableSourceVersion) return;
        sheets = changes;
        DiffEmptyMessage.Text = "两个客户端的本地表格文件相同。";
        DiffEmptyMessage.Visibility = sheets.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        DiffSummary.Text = $"{sheets.Count:N0} 张表文件发生变化 · 旧 {left.Sheets.Count:N0} / 新 {right.Sheets.Count:N0}";
        ApplySheetFilter();
    }
    private void BindSources()
    {
        ResetComparison();
        if (before == null || after == null) return;
        sheets = SheetComparison.List(before, after);
        DiffSummary.Text = $"{sheets.Count:N0} 张表文件发生变化 · 旧 {before.Sheets.Count:N0} / 新 {after.Sheets.Count:N0}";
        ApplySheetFilter();
    }
    private void FilterSheets(object sender, TextChangedEventArgs e) { if (ready) ApplySheetFilter(); }
    private void ApplySheetFilter() =>
        PathTreeView.SetItems(SheetsList, PathTree.Build(sheets, sheet => sheet.Name, SheetSearch.Text), SheetSearch.Text);
    private async void SheetSelected(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (PathTreeView.IsRestoringSelection(SheetsList)) return;
        if (diffTableTabs.Opening == null && e.NewValue is PathTreeNode { Payload: SheetChange sheet }) await OpenDiffTableAsync(sheet.Name);
    }

    private void ApplyRowFilter()
    {
        var restoreCell = TableTabs.CaptureFilteredCell(DiffGrid, (DiffLine line) => line.Label);
        filteredRows = diff?.DisplayRows.Where(r => CellPresentation.Matches(r, columnFilters)).ToArray() ?? [];
        ClearFiltersButton.Content = $"清除筛选 ({columnFilters.Count})";
        ClearFiltersButton.Visibility = columnFilters.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        RenderDiff();
        restoreCell();
    }
    private void ClearFilters(object sender, RoutedEventArgs e)
    {
        columnFilters.Clear(); ColumnFilterPopup.IsOpen = false; ApplyRowFilter();
    }
    private FrameworkElement FilterHeader(int index, string title, string detail, bool schemaChanged = false)
    {
        var active = columnFilters.TryGetValue(index, out var keyword);
        var button = new Button
        {
            Content = title + (active ? "  ●" : "  ⌕"),
            Padding = new Thickness(0, 2, 4, 2), Margin = new Thickness(0),
            Background = Brushes.Transparent, BorderBrush = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Foreground = Brush(active ? "#2563EB" : schemaChanged ? "#9A6700" : "#667085"),
            ToolTip = detail + (active ? "\n筛选：" + keyword : "\n点击输入本列筛选关键词")
        };
        button.Click += (_, _) =>
        {
            ColumnFilterPopup.IsOpen = false;
            editingFilterColumn = index;
            ColumnFilterTitle.Text = title;
            ColumnFilterInput.Text = columnFilters.GetValueOrDefault(index, "");
            ColumnFilterPopup.PlacementTarget = DiffGrid;
            ColumnFilterPopup.PlacementRectangle = new Rect(button.TranslatePoint(new Point(), DiffGrid), button.RenderSize);
            ColumnFilterPopup.HorizontalOffset = Math.Min(0, DiffGrid.ActualWidth - button.TranslatePoint(new Point(), DiffGrid).X - 300);
            ColumnFilterPopup.IsOpen = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                ColumnFilterInput.Focus(); ColumnFilterInput.SelectAll();
            }));
        };
        return button;
    }
    private void ColumnFilterKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Escape) { ColumnFilterPopup.IsOpen = false; e.Handled = true; }
    }
    private void ColumnFilterChanged(object sender, TextChangedEventArgs e)
    {
        if (ColumnFilterPopup?.IsOpen != true || diff == null) return;
        var value = ColumnFilterInput.Text.Trim();
        if (value == columnFilters.GetValueOrDefault(editingFilterColumn, "")) return;
        if (value.Length == 0) columnFilters.Remove(editingFilterColumn);
        else columnFilters[editingFilterColumn] = value;
        ApplyRowFilter();
    }
    private void HideDiffColumn(object sender, RoutedEventArgs e)
    {
        ColumnFilterPopup.IsOpen = false;
        var column = editingFilterColumn < 0 ? DiffGrid.Columns.FirstOrDefault() : DiffGrid.Columns.FirstOrDefault(
            column => column.SortMemberPath == editingFilterColumn.ToString());
        if (column != null) column.Width = new DataGridLength(0);
    }
    private void ColumnsChanged(object sender, RoutedEventArgs e) { RenderDiff(updateRelations: false); }
    private void ResetDiffColumnSizing(object sender, RoutedEventArgs e)
    {
        if (DiffGrid.ItemsSource is not IReadOnlyList<DiffLine> lines) return;

        ApplyDiffColumnSizing(lines, viewportOnly: true);
    }

    private void ApplyDiffColumnSizing(IReadOnlyList<DiffLine> lines, bool viewportOnly = false)
        => TableColumnSizing.Apply(DiffGrid, lines, (line, index) =>
        {
            if (index == 0) return (line.Label, 0, false);
            var cell = line.Cells[index - 1];
            return (cell.Text, 0, cell.IsReference || cell.Spans.Any(span => span.Changed));
        }, viewportOnly, showAllLines: showAllDiffLines);

    private bool showAllDiffLines;

    private void SetDiffLineMode(bool showAllLines)
    {
        showAllDiffLines = showAllLines;
        DiffShowAllLines.Content = showAllLines ? "仅显示首行" : "显示完整内容";
    }

    private void DiffLineModeChanged(object sender, RoutedEventArgs e)
    {
        var current = DiffGrid.CurrentCell;
        var anchor = DiffGrid.ItemsSource is IReadOnlyList<DiffLine> lines
            ? TableColumnSizing.FirstVisibleRow(DiffGrid, lines) : null;
        SetDiffLineMode(!showAllDiffLines);
        RenderDiff(updateRelations: false, preserveVerticalScroll: false);
        if (anchor != null && DiffGrid.Items.OfType<DiffLine>().FirstOrDefault(line => line.Label == anchor.Label) is { } visible)
            DiffGrid.ScrollIntoView(visible);
        if (current.Item is not DiffLine selected || current.Column is not { } oldColumn ||
            DiffGrid.Columns.FirstOrDefault(column => column.SortMemberPath == oldColumn.SortMemberPath) is not { } newColumn ||
            DiffGrid.Items.OfType<DiffLine>().FirstOrDefault(line => line.Label == selected.Label) is not { } line)
            return;
        var cell = new DataGridCellInfo(line, newColumn);
        DiffGrid.CurrentCell = cell;
        DiffGrid.SelectedCells.Clear();
        DiffGrid.SelectedCells.Add(cell);
    }

    private void RenderDiff(bool updateRelations = true, bool resetWidths = false, bool preserveVerticalScroll = true)
    {
        diffPresentationPending = false;
        CloseCellDetails();
        if (diff == null) return;
        if (updateRelations) ClearDiffRelationPresentation();
        var visibleColumns = Enumerable.Range(0, diff.Columns.Count).Where(i => ChangedColumnsOnly.IsChecked != true
            || diff.Columns[i].SchemaChanged || diff.Rows.Any(r => r.Changed[i])).ToArray();
        var restore = TableColumnSizing.Capture(DiffGrid, !updateRelations || resetWidths,
            preserveWidths: !resetWidths, preserveVerticalScroll: preserveVerticalScroll);
        var showAllLines = showAllDiffLines;
        DiffGrid.RowHeight = showAllLines ? double.NaN : 32;
        DiffGrid.MinRowHeight = 32;
        VirtualizingPanel.SetScrollUnit(DiffGrid, showAllLines ? ScrollUnit.Pixel : ScrollUnit.Item);
        DiffGrid.ItemsSource = null; DiffGrid.Columns.Clear();
        DiffGrid.Columns.Add(new DataGridTemplateColumn { Header = FilterHeader(-1, "Row / Subrow", "按行号筛选"), Width = DataGridLength.SizeToHeader, CellTemplate = CellTemplate("Label", "Color", "Background", showAllLines), CellStyle = DiffCellStyle() });
        foreach (var (index, local) in visibleColumns.Select((n, i) => (n, i)))
        {
            var column = PresentedColumn(diff.Columns[index]);
            var schemaColumn = IsBenchmarkMode && (column.Before == null || column.After == null);
            var title = schemaColumn ? (column.Before ?? column.After)!.Name : column.Header;
            var header = FilterHeader(index, $"[{column.Id}] {title}", column.Detail, column.SchemaChanged);
            var tableColumn = new DataGridTemplateColumn
            {
                Header = header, Width = DataGridLength.SizeToHeader, SortMemberPath = index.ToString(),
                CellTemplate = CellTemplate($"Cells[{local}].Text", "Color", $"Cells[{local}].Background", showAllLines, $"Cells[{local}]"), CellStyle = DiffCellStyle()
            };
            if (schemaColumn)
            {
                var style = new Style(typeof(System.Windows.Controls.Primitives.DataGridColumnHeader), DiffGrid.ColumnHeaderStyle ?? (Style)DiffGrid.FindResource("WorkspaceTableHeader"));
                style.Setters.Add(new Setter(Control.BackgroundProperty, Brush(column.Before == null ? "#DAFBE1" : "#FFEBE9")));
                tableColumn.HeaderStyle = style;
            }
            DiffGrid.Columns.Add(tableColumn);
        }
        var lines = new List<DiffLine>(filteredRows.Length);
        var columnDefinitions = diff.Columns;
        foreach (var row in filteredRows)
        {
            if (row.Before != null && row.Kind != "unchanged") lines.Add(MakeLine(row, false, visibleColumns, columnDefinitions));
            if (row.After != null) lines.Add(MakeLine(row, true, visibleColumns, columnDefinitions));
        }
        DiffGrid.ItemsSource = lines;
        FitDiffColumnsButton.IsEnabled = true;
        DiffShowAllLines.IsEnabled = true;
        ApplyDiffColumnSizing(lines, viewportOnly: true);
        restore();
        DiffEmptyMessage.Visibility = lines.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (lines.Count == 0)
        {
            DiffEmptyMessage.Text = diff.Rows.Count == 0
                ? $"没有行值差异。{diff.Columns.Count(c => c.SchemaChanged)} 列结构变化。"
                : "没有符合筛选条件的行。";
        }
        if (updateRelations && (DiffLinked.IsChecked == true || relationColumns.Count == 0))
            diffRelationPresentationTask = LoadDiffRelationPresentation();
    }
    private DiffLine MakeLine(ChangedRow row, bool added, int[] columns, IReadOnlyList<ComparedColumn> definitions)
    {
        if (row.Kind == "unchanged")
            return new DiffLine(row, row.Key.ToString(), Brush("#344054"), Brushes.Transparent,
                new Lazy<DisplayCell[]>(() => columns.Select(i => PreviewDiffCell(PresentCell(row, definitions[i], i, definitions[i].After != null))).ToArray()));
        var background = added ? "#F0FFF4" : "#FFF5F5";
        return new DiffLine(row, (added ? "+  " : "−  ") + row.Key, Brush(added ? "#116329" : "#82071E"), Brush(background),
            new Lazy<DisplayCell[]>(() => columns.Select(i => PreviewDiffCell(PresentCell(row, definitions[i], i, added))).ToArray()));
    }

    private DisplayCell PreviewDiffCell(DisplayCell cell)
    {
        if (showAllDiffLines) return cell;
        var remaining = TableCellPresentation.ShowText(cell.Text, false).Length;
        if (remaining == cell.Text.Length) return cell;
        var spans = new List<TextSpan>();
        foreach (var span in cell.Spans)
        {
            if (remaining == 0) break;
            var length = Math.Min(remaining, span.Text.Length);
            if (length != 0) spans.Add(span with { Text = span.Text[..length] });
            remaining -= length;
        }
        return cell with { Spans = spans };
    }
    private DisplayCell PresentCell(ChangedRow row, ComparedColumn column, int index, bool added, bool detailed = false)
    {
        var oldCell = PresentedValue(row, column, index, false, detailed);
        var newCell = PresentedValue(row, column, index, true, detailed);
        var cell = added ? newCell : oldCell;
        if (IsBenchmarkMode && (column.Before == null || column.After == null))
        {
            var value = cell?.Display ?? string.Empty;
            var tint = column.Before == null ? "#DAFBE1" : "#FFEBE9";
            return new DisplayCell(value, Brush(tint), Brushes.Transparent, [new TextSpan(value, false)], false);
        }
        var text = cell?.Display ?? "∅";
        var difference = CellPresentation.Compare(column, oldCell, newCell);
        var spans = cell == null ? new[] { new TextSpan(text, false) } : added ? difference.After : difference.Before;
        var isString = CellPresentation.IsString(added ? column.After : column.Before);
        var background = !row.Changed[index] ? added ? "#F0FFF4" : "#FFF5F5"
            : isString ? added ? "#DAFBE1" : "#FFEBE9" : added ? "#ACEEBB" : "#FFCECB";
        var original = added ? row.After?[index] : row.Before?[index];
        var isReference = !isString && original != null
            && PresentedValue(row, column, index, added, detailed: true)?.Display != original.Display;
        return new DisplayCell(text, row.Kind == "unchanged" ? Brushes.Transparent : Brush(background), Brush(added ? "#7EE29A" : "#FF9B95"), spans, isReference);
    }
    private Style DiffCellStyle()
    {
        var style = new Style(typeof(DataGridCell), (Style)FindResource("WorkspaceTableCellBase"));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
        style.Setters.Add(new Setter(Control.VerticalContentAlignmentProperty, VerticalAlignment.Stretch));
        return style;
    }
    private static DataTemplate CellTemplate(string text, string color, string background, bool showAllLines, string? highlight = null)
    {
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetBinding(Border.BackgroundProperty, new Binding(background));
        const double padding = TableCellPresentation.HorizontalPadding;
        border.SetValue(Border.PaddingProperty, new Thickness(padding, 0, padding, 0));
        var block = new FrameworkElementFactory(typeof(TextBlock));
        if (highlight == null) block.SetBinding(TextBlock.TextProperty, new Binding(text));
        else block.SetBinding(InlineHighlight.ValueProperty, new Binding(highlight));
        block.SetBinding(TextBlock.ForegroundProperty, new Binding(color));
        block.SetBinding(FrameworkElement.ToolTipProperty, new Binding(text));
        block.SetValue(TextBlock.TextTrimmingProperty, showAllLines ? TextTrimming.None : TextTrimming.CharacterEllipsis);
        block.SetValue(TextBlock.TextWrappingProperty, showAllLines ? TextWrapping.Wrap : TextWrapping.NoWrap);
        block.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(block);
        return new DataTemplate { VisualTree = border };
    }
    private void InspectCellClick(object sender, MouseButtonEventArgs e)
    {
        if (SqPackBrowser.FindAncestor<DataGridCell>(e.OriginalSource as DependencyObject) is { } cell)
            ShowCellDetails(cell);
    }

    private void InspectCellKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && SqPackBrowser.FindAncestor<DataGridCell>(e.OriginalSource as DependencyObject) is { } cell)
            e.Handled = ShowCellDetails(cell, focusValue: true);
        else if (CellDetailsPopup.IsOpen)
            CloseCellDetails();
    }

    private bool ShowCellDetails(DataGridCell cell, bool focusValue = false)
    {
        if (diff == null || cell.DataContext is not DiffLine line || !int.TryParse(cell.Column.SortMemberPath, out var column))
        {
            CloseCellDetails();
            return false;
        }
        var onNewSide = line.Label.StartsWith('+') || line.Row.Kind == "unchanged" && diff.Columns[column].After != null;
        var value = onNewSide ? NewCell : OldCell;
        if (CellDetailsPopup.IsOpen && ReferenceEquals(CellDetailsPopup.PlacementTarget, cell))
        {
            if (focusValue) value.Focus();
            else CloseCellDetails();
            return true;
        }
        CloseCellDetails();
        var definition = diff.Columns[column];
        ShowDiffCellValues(line.Row, definition, column);
        CellImageLayout.Anchor(CellDetailsPopup, cell);
        CellDetailsPopup.IsOpen = true;
        if (focusValue) value.Focus();
        _ = LoadDiffCellRelations(line.Row, definition, column);
        return true;
    }

    private void DismissCellDetailsOnOutsideClick(object sender, MouseButtonEventArgs e)
    {
        if (!CellDetailsPopup.IsOpen || CellDetailsContent.IsMouseOver) return;
        if (e.ChangedButton == MouseButton.Left &&
            SqPackBrowser.FindAncestor<DataGridCell>(e.OriginalSource as DependencyObject)?.DataContext is DiffLine) return;
        CloseCellDetails();
    }

    private void DismissCellDetailsOnEscape(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || !CellDetailsPopup.IsOpen) return;
        var restoreFocus = CellDetailsContent.IsKeyboardFocusWithin;
        var cell = CellDetailsPopup.PlacementTarget;
        CloseCellDetails();
        if (restoreFocus) cell?.Focus();
        e.Handled = true;
    }

    private void DiffGridScrolled(object sender, ScrollChangedEventArgs e)
    {
        if (e.HorizontalChange != 0 || e.VerticalChange != 0) CloseCellDetails();
    }

    private void DiffGridLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (diffPresentationPending) Dispatcher.BeginInvoke(DispatcherPriority.Background, ApplyDiffRelationPresentation);
    }

    private void CloseCellDetails()
    {
        diffCellRelationRequest?.Cancel();
        CellDetailsPopup.IsOpen = false;
        CellDetailsPopup.PlacementTarget = null;
        CellDetailsContent.Width = 640;
        OldCell.Height = NewCell.Height = 224;
        if (diffPresentationPending) Dispatcher.BeginInvoke(DispatcherPriority.Background, ApplyDiffRelationPresentation);
    }

    private static readonly Dictionary<string, SolidColorBrush> tableBrushes = new(StringComparer.Ordinal);
    private static SolidColorBrush Brush(string color)
    {
        if (tableBrushes.TryGetValue(color, out var brush)) return brush;
        brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        brush.Freeze();
        return tableBrushes[color] = brush;
    }
    private sealed record DiffLine(ChangedRow Row, string Label, SolidColorBrush Color, SolidColorBrush Background, Lazy<DisplayCell[]> Details)
    {
        public DisplayCell[] Cells => Details.Value;
    }
}
