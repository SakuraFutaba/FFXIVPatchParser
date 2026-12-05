using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace FFXIVPatchParser.Desktop;

public partial class PatchFunctionDiffView : UserControl
{
    private sealed record Input(string Path, string Label);
    private Input? beforePath, afterPath;
    private ClientFunctionIndex? beforeIndex, afterIndex;
    private IReadOnlyList<ClientFunctionPair> pairs = [];
    private ClientFunctionPair? selectedPair;
    private bool replacingPairs;
    private CancellationTokenSource? request, selectionRequest;

    public PatchFunctionDiffView()
    {
        InitializeComponent();
        UpdateInputs();
    }

    internal void SuggestInputs(string? oldGameDirectory, string? sqpackDirectory)
    {
        var old = FindExe(oldGameDirectory);
        var current = FindExe(sqpackDirectory == null ? null : Path.GetDirectoryName(sqpackDirectory));
        if (beforePath == null && old != null) beforePath = new(old, "旧版游戏目录");
        if (afterPath == null && current != null) afterPath = new(current, "已连接客户端");
        UpdateInputs();

        static string? FindExe(string? directory) => directory == null ? null :
            new[] { Path.Combine(directory, "ffxiv_dx11.exe"), Path.Combine(directory, "game", "ffxiv_dx11.exe") }
                .FirstOrDefault(File.Exists);
    }

    private void PickOld(object sender, RoutedEventArgs e) => PickFile(old: true);
    private void PickNew(object sender, RoutedEventArgs e) => PickFile(old: false);

    private void PickFile(bool old)
    {
        var dialog = new OpenFileDialog { Filter = "Windows EXE (*.exe)|*.exe", Title = old ? "选择旧版 EXE" : "选择新版 EXE" };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
            SetInput(old, new(dialog.FileName, Path.GetFileName(dialog.FileName)));
    }

    private async void PickArchive(object sender, RoutedEventArgs e) => await RunAsync("正在读取国服归档…", async token =>
    {
        var entries = await PatchExeSources.ReadArchiveAsync(token);
        if (entries.Count == 0) throw new InvalidDataException("国服归档没有列出可下载的 EXE。");
        var list = new ListBox { DisplayMemberPath = nameof(ArchivedClientExe.FileName), ItemsSource = entries, SelectedIndex = 0, MinHeight = 160 };
        var dialog = BuildDialog("从国服归档选旧版 EXE", list, "下载");
        if (dialog.ShowDialog() != true || list.SelectedItem is not ArchivedClientExe entry) return;
        var downloaded = await PatchExeSources.DownloadArchiveAsync(entry, Progress(), token);
        SetInput(old: true, new(downloaded, $"国服 {entry.Version} · 归档"));
    });

    private async void PickOfficial(object sender, RoutedEventArgs e)
    {
        var dataVersion = new TextBox { MinWidth = 180, Margin = new Thickness(0, 2, 0, 8) };
        var cdnBuild = new TextBox { MinWidth = 180, Margin = new Thickness(0, 2, 0, 4) };
        var fields = new StackPanel();
        fields.Children.Add(new TextBlock { Text = "数据版本（可留空，使用官方清单）" });
        fields.Children.Add(dataVersion);
        fields.Children.Add(new TextBlock { Text = "CDN 目录编号（有线索时输入，可留空）" });
        fields.Children.Add(cdnBuild);
        if (BuildDialog("获取新版全量 EXE", fields, "验证并下载").ShowDialog() != true) return;
        string version = dataVersion.Text.Trim(), build = cdnBuild.Text.Trim();
        if ((version.Length == 0) != (build.Length == 0) ||
            build.Length > 0 && (!int.TryParse(build, NumberStyles.None, CultureInfo.InvariantCulture, out int value) || value < 1))
        {
            ShowStatus("请输入数据版本和正整数 CDN 目录编号，或将两项都留空。");
            return;
        }
        await RunAsync("正在核对官方版本文件和 EXE 文件头…", async token =>
        {
            var entry = await PatchExeSources.FindOfficialAsync(version.Length == 0 ? null : version,
                build.Length == 0 ? null : int.Parse(build, CultureInfo.InvariantCulture), token);
            var downloaded = await PatchExeSources.DownloadOfficialAsync(entry, Progress(), token);
            SetInput(old: false, new(downloaded, $"{entry.Version} · {(entry.Md5 == null ? "CDN 版本文件" : "官方清单校验")}"));
        });
    }

    private Window BuildDialog(string title, FrameworkElement content, string accept)
    {
        var dialog = new Window
        {
            Owner = Window.GetWindow(this), Title = title, Width = 390, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false
        };
        var root = new DockPanel { Margin = new Thickness(16) };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0) };
        var ok = new Button { Content = accept, IsDefault = true };
        ok.Click += (_, _) => dialog.DialogResult = true;
        actions.Children.Add(ok);
        actions.Children.Add(new Button { Content = "取消", IsCancel = true });
        DockPanel.SetDock(actions, Dock.Bottom);
        root.Children.Add(actions);
        content.MaxHeight = 420;
        root.Children.Add(content);
        dialog.Content = root;
        return dialog;
    }

    private void SetInput(bool old, Input input)
    {
        if (old) beforePath = input;
        else afterPath = input;
        selectionRequest?.Cancel();
        beforeIndex = afterIndex = null;
        pairs = [];
        selectedPair = null;
        FunctionList.ItemsSource = null;
        DiffGrid.ItemsSource = null;
        PairTitle.Visibility = Visibility.Collapsed;
        PairSource.Visibility = Visibility.Collapsed;
        ShowStatus(null);
        UpdateInputs();
    }

    private void UpdateInputs()
    {
        BeforeTitle.Text = $"旧版 · {beforePath?.Label ?? "请选择 EXE"}";
        BeforeTitle.ToolTip = beforePath?.Path;
        AfterTitle.Text = $"新版 · {afterPath?.Label ?? "请选择 EXE"}";
        AfterTitle.ToolTip = afterPath?.Path;
        foreach (var button in Actions.Children.OfType<Button>()) button.IsEnabled = request == null;
        CompareButton.IsEnabled = request == null && beforePath != null && afterPath != null;
        CancelButton.IsEnabled = request != null;
        CancelButton.Visibility = request == null ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void CompareClicked(object sender, RoutedEventArgs e)
    {
        if (beforePath is not { } old || afterPath is not { } current) return;
        await RunAsync("正在索引两个客户端 EXE…", async token =>
        {
            var result = await Task.Run(() =>
            {
                var before = ClientFunctionIndex.Open(old.Path, token);
                var after = ClientFunctionIndex.Open(current.Path, token);
                return (before, after, matches: ClientFunctionDiff.Match(before, after, token));
            }, token);
            token.ThrowIfCancellationRequested();
            selectionRequest?.Cancel();
            beforeIndex = result.before;
            afterIndex = result.after;
            pairs = result.matches;
            ShowStatus(pairs.Count == 0 ? "两个 EXE 没有可用的有名函数配对。" : null);
            ApplyFilter(reloadPreview: true);
            if (FunctionList.SelectedIndex < 0) FunctionList.SelectedIndex = 0;
        });
    }

    private void FilterChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private void ApplyFilter(bool reloadPreview = false)
    {
        var previous = FunctionList.SelectedItem;
        string query = SearchBox.Text.Trim();
        var matches = query.Length == 0 ? pairs : pairs.Where(pair =>
            pair.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            pair.BeforeRva is uint before && $"0x{before:X}".Contains(query, StringComparison.OrdinalIgnoreCase) ||
            pair.AfterRva is uint after && $"0x{after:X}".Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        replacingPairs = true;
        try
        {
            FunctionList.ItemsSource = matches;
            if (selectedPair is { } pair && FunctionList.Items.Contains(pair))
            {
                FunctionList.SelectedItem = pair;
                if (FunctionList.IsVisible) FunctionList.ScrollIntoView(pair);
            }
        }
        finally { replacingPairs = false; }
        if (reloadPreview || !Equals(previous, FunctionList.SelectedItem)) _ = ShowSelectedPairAsync();
    }

    internal void SelectPair(ClientFunctionPair pair)
    {
        if (!FunctionList.Items.Contains(pair)) SearchBox.Clear();
        FunctionList.SelectedItem = pair;
        FunctionList.ScrollIntoView(pair);
    }

    internal IEnumerable<ClientFunctionPair> Pairs => pairs;

    private async void FunctionSelected(object sender, SelectionChangedEventArgs e)
    {
        if (!replacingPairs) await ShowSelectedPairAsync();
    }

    private async Task ShowSelectedPairAsync()
    {
        selectionRequest?.Cancel();
        DiffGrid.ItemsSource = null;
        PairTitle.Visibility = Visibility.Collapsed;
        PairSource.Visibility = Visibility.Collapsed;
        if (FunctionList.SelectedItem is not ClientFunctionPair pair || beforeIndex == null || afterIndex == null)
        {
            if (Status.Text == "正在比较指令…") ShowStatus(null);
            return;
        }
        selectedPair = pair;
        var previous = beforeIndex;
        var current = afterIndex;
        using var cancel = new CancellationTokenSource();
        selectionRequest = cancel;
        PairTitle.Text = pair.Name;
        PairTitle.Visibility = Visibility.Visible;
        PairSource.Text = $"来源 {pair.Source}";
        PairSource.Visibility = Visibility.Visible;
        ShowStatus("正在比较指令…");
        try
        {
            var rows = await Task.Run(() => ClientFunctionDiff.Compare(previous, current, pair, cancel.Token), cancel.Token);
            if (cancel.IsCancellationRequested) return;
            DiffGrid.ItemsSource = rows;
            ShowStatus(rows.Count == 0 ? "没有可用于对比的指令。" : null);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!cancel.IsCancellationRequested) ShowStatus(ex.Message); }
        finally { if (ReferenceEquals(selectionRequest, cancel)) selectionRequest = null; }
    }

    private async Task RunAsync(string message, Func<CancellationToken, Task> action)
    {
        if (request != null) return;
        using var current = new CancellationTokenSource();
        request = current;
        UpdateInputs();
        ShowStatus(message);
        try { await action(current.Token); }
        catch (OperationCanceledException) { ShowStatus("已取消。"); }
        catch (Exception ex) { ShowStatus(ex.Message); }
        finally
        {
            request = null;
            UpdateInputs();
            if (Status.Text == message) ShowStatus(null);
        }
    }

    private IProgress<string> Progress()
    {
        var active = request;
        return new Progress<string>(message => { if (ReferenceEquals(request, active)) ShowStatus(message); });
    }
    private void CancelClicked(object sender, RoutedEventArgs e) => request?.Cancel();
    internal void CancelWork()
    {
        request?.Cancel();
        selectionRequest?.Cancel();
    }

    private void ShowStatus(string? message)
    {
        Status.Text = message ?? "";
        Status.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
    }
}
