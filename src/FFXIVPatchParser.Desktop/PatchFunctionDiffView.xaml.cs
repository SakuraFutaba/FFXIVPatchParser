using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace FFXIVPatchParser.Desktop;

public partial class PatchFunctionDiffView : UserControl
{
    private sealed record Input(string Path, string? SqPackDirectory = null);
    private Input? beforePath, afterPath;
    private ClientFunctionIndex? beforeIndex, afterIndex;
    private IReadOnlyList<ClientFunctionPair> pairs = [];
    private ClientFunctionPair? selectedPair;
    private bool replacingPairs;
    private readonly Dictionary<string, ClientFunctionPair> manualPairs = new(StringComparer.Ordinal);
    private CancellationTokenSource? request, selectionRequest;
    private ClientComparisonSources? comparisonSources;
    private Dictionary<uint, string> reviewedBefore = [];

    public PatchFunctionDiffView()
    {
        InitializeComponent();
        InitializeCppDiff();
        InitializeAssemblyActions();
        IsVisibleChanged += (_, e) => { if (e.NewValue is true) RefreshSharedNotes(); };
        UpdateInputs();
    }

    private bool benchmarkConfigured;
    private bool assemblyMode;

    private static Input? DirectoryInput(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || ClientComparisonSources.FindExecutable(directory) is not { } exe)
            return null;
        return new(exe, Path.Combine(Path.GetDirectoryName(exe)!, "sqpack"));
    }

    internal void SuggestBaseline(string? directory)
    {
        if (beforePath == null && DirectoryInput(directory) is { } baseline)
            SetInput(true, baseline);
    }

    internal async Task SetBenchmarkInputsAsync(string? baselineDirectory, string? benchmarkDirectory)
    {
        bool enabled = baselineDirectory != null || benchmarkDirectory != null;
        if (!enabled && !benchmarkConfigured) return;
        var baseline = DirectoryInput(baselineDirectory);
        var benchmark = DirectoryInput(benchmarkDirectory);
        bool changed = benchmarkConfigured != enabled || beforePath != baseline || afterPath != benchmark;
        benchmarkConfigured = enabled;
        if (changed)
        {
            CancelWork();
            request = null;
            preferredPath = preferredName = null;
            preferredRva = null;
            beforePath = baseline;
            SetInput(false, benchmark);
        }
        if (!enabled) return;
        if (baseline == null || benchmark == null)
            ShowStatus(baseline == null ? "请在设置中选择国服 7.59 游戏目录。" : "请在设置中选择 Benchmark 目录。");
        else if (beforeIndex == null && request == null) await CompareAsync();
    }

    private uint? preferredRva;
    private string? preferredName;
    private string? preferredPath;

    internal async Task OpenForExecutableAsync(string path, uint functionRva, string? functionName = null,
        string? connectedSqPack = null, string? connectedBuild = null)
    {
        path = Path.GetFullPath(path);
        if (benchmarkConfigured && !SamePath(beforePath, path) && !SamePath(afterPath, path)) return;
        preferredRva = functionRva;
        preferredName = functionName;
        preferredPath = path;
        string? connectedExe = connectedSqPack == null ? null : ClientComparisonSources.FindExecutable(connectedSqPack);
        if (connectedBuild == ClientComparisonSources.BaselineBuild && connectedExe != null && beforePath == null)
            SetInput(true, new(connectedExe, connectedSqPack));
        if (!SamePath(beforePath, path) && !SamePath(afterPath, path))
        {
            bool isConnected = string.Equals(path, connectedExe, StringComparison.OrdinalIgnoreCase);
            SetInput(false, new(path, isConnected ? connectedSqPack : null));
        }
        if (afterIndex != null) SelectRequestedPair();
        else if (beforePath != null && afterPath != null) await CompareAsync();
        else ShowStatus(beforePath == null ? "请在设置中连接国服 7.59。" : "可在设置中开启 Benchmark 模式，或获取新版全量 EXE。");
    }

    private static bool SamePath(Input? input, string? path) =>
        input != null && string.Equals(input.Path, path, StringComparison.OrdinalIgnoreCase);

    private void SelectRequestedPair()
    {
        if (preferredRva is not uint target) return;
        bool left = SamePath(beforePath, preferredPath);
        var available = EligiblePairs().ToArray();
        var match = available.FirstOrDefault(pair => (left ? pair.BeforeRva : pair.AfterRva) == target && pair.Name == preferredName)
            ?? available.FirstOrDefault(pair => (left ? pair.BeforeRva : pair.AfterRva) == target);
        if (match == null && afterIndex != null)
        {
            match = new(preferredName ?? $"sub_{target:X}", left ? target : null, left ? null : target, "另一侧函数尚未匹配");
            pairs = [.. pairs, match];
            ApplyFilter();
        }
        if (match != null) SelectPair(match);
    }

    private void OpenDiffAddress(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (AssemblyCell(e.OriginalSource) is not { DataContext: AssemblyDiffRow row } cell) return;
        bool left = cell.Column == DiffGrid.Columns[0];
        if ((left ? row.Before : row.After) is { } instruction)
        {
            var segments = left ? row.BeforeSegments : row.AfterSegments;
            int hit = AssemblySegmentIndex(e.OriginalSource);
            uint? target = (uint)hit < (uint)segments.Length ? segments[hit].AddressRva : null;
            OpenWorkspaceCode(left, target ?? instruction.Rva, PatchCodeAction.Assembly);
            e.Handled = true;
        }
    }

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
            token.ThrowIfCancellationRequested();
            SetInput(old: false, new(downloaded));
        });
    }

    private void ManualPairClicked(object sender, RoutedEventArgs e)
    {
        if (SelectedDirectoryPair is not { } pair || beforeIndex == null || afterIndex == null) return;
        var oldRva = new TextBox { Text = pair.BeforeRva?.ToString("X") ?? "", Margin = new Thickness(0, 2, 0, 8) };
        var newRva = new TextBox { Text = pair.AfterRva?.ToString("X") ?? "", Margin = new Thickness(0, 2, 0, 4) };
        var fields = new StackPanel();
        fields.Children.Add(new TextBlock { Text = "旧版 RVA（十六进制）", ToolTip = beforePath?.Path });
        fields.Children.Add(oldRva);
        fields.Children.Add(new TextBlock { Text = "新版 RVA（十六进制）", ToolTip = afterPath?.Path });
        fields.Children.Add(newRva);
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap };
        fields.Children.Add(error);
        bool Check()
        {
            try { ApplyManualPair(pair, oldRva.Text, newRva.Text); return true; }
            catch (ArgumentException ex) { error.Text = ex.Message; return false; }
        }
        BuildDialog("指定两侧函数 RVA", fields, "对照", Check).ShowDialog();
    }

    private void ApplyManualPair(ClientFunctionPair original, string before, string after)
    {
        if (beforeIndex == null || afterIndex == null) throw new InvalidOperationException("请先索引两个构建。");
        var oldRva = ParseEntry(beforeIndex, before, "旧版");
        var newRva = ParseEntry(afterIndex, after, "新版");
        var pair = new ClientFunctionPair(original.Name, oldRva, newRva, "手工指定 RVA");
        manualPairs[pair.Name] = pair;
        pairs = pairs.Select(row => row.Name == pair.Name ? pair : row).ToArray();
        selectedPair = pair;
        if (preferredRva != null) preferredRva = SamePath(beforePath, preferredPath) ? oldRva : newRva;
        ApplyFilter();
        SelectPair(pair);

        static uint ParseEntry(ClientFunctionIndex index, string input, string side)
        {
            var text = input.Trim();
            if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) text = text[2..];
            if (!uint.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint rva))
                throw new ArgumentException($"{side} RVA 必须是十六进制数。");
            if (!index.IsExecutableRva(rva)) throw new ArgumentException($"{side} RVA 0x{rva:X} 不在可执行节内。");
            if (index.FindFunction(rva) is { } fn && fn.Rva != rva)
                throw new ArgumentException($"{side} RVA 位于函数内部，入口是 0x{fn.Rva:X}。");
            return rva;
        }
    }

    private Window BuildDialog(string title, FrameworkElement content, string accept, Func<bool>? validate = null)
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
        ok.Click += (_, _) => { if (validate?.Invoke() != false) dialog.DialogResult = true; };
        actions.Children.Add(ok);
        actions.Children.Add(new Button { Content = "取消", IsCancel = true });
        DockPanel.SetDock(actions, Dock.Bottom);
        root.Children.Add(actions);
        content.MaxHeight = 420;
        root.Children.Add(content);
        dialog.Content = root;
        return dialog;
    }

    private void SetInput(bool old, Input? input)
    {
        if (old) beforePath = input;
        else afterPath = input;
        selectionRequest?.Cancel();
        comparisonSources?.Dispose();
        comparisonSources = null;
        beforeIndex = afterIndex = null;
        ResetSharedNotes();
        reviewedBefore.Clear();
        manualPairs.Clear();
        pairs = [];
        selectedPair = null;
        FunctionList.ItemsSource = null;
        DiffGrid.ItemsSource = null;
        ClearCppDiff();
        ShowStatus(null);
        UpdateInputs();
    }

    private void UpdateInputs()
    {
        foreach (var button in Actions.Children.OfType<Button>()) button.IsEnabled = request == null;
        OfficialExeButton.IsEnabled = request == null && !benchmarkConfigured;
        ReviewedOnly.IsEnabled = request == null && reviewedBefore.Count > 0;
        CompareButton.IsEnabled = request == null && beforePath != null && afterPath != null;
        UpdateManualPairButton();
        CancelButton.IsEnabled = request != null;
        CancelButton.Visibility = request == null ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void CompareClicked(object sender, RoutedEventArgs e) => await CompareAsync();

    private void UpdateManualPairButton()
    {
        var pair = SelectedDirectoryPair;
        ManualPairButton.IsEnabled = request == null && pair != null;
    }

    private async Task CompareAsync()
    {
        if (beforePath is not { } old || afterPath is not { } current) return;
        await RunAsync("正在索引两个客户端 EXE…", async token =>
        {
            var result = await Task.Run(() =>
            {
                var sources = ClientComparisonSources.Open(old.Path, current.Path, token, old.SqPackDirectory, current.SqPackDirectory);
                try
                {
                    var before = ClientFunctionIndex.Open(old.Path, token, connectedBuild: sources.BeforeGame?.GameVersion, game: sources.BeforeGame);
                    var after = ClientFunctionIndex.Open(current.Path, token, connectedBuild: sources.AfterGame?.GameVersion,
                        game: sources.AfterGame, compareToBaseline: before.CatalogMatched && before.Build == ClientComparisonSources.BaselineBuild);
                    return (before, after, sources, matches: ClientFunctionDiff.Match(before, after, token));
                }
                catch { sources.Dispose(); throw; }
            }, token);
            if (token.IsCancellationRequested || beforePath != old || afterPath != current)
            {
                result.sources.Dispose();
                token.ThrowIfCancellationRequested();
                return;
            }
            selectionRequest?.Cancel();
            comparisonSources?.Dispose();
            comparisonSources = result.sources;
            beforeIndex = result.before;
            afterIndex = result.after;
            LoadSharedNotes();
            reviewedBefore = beforeIndex.Functions.DistinctBy(entry => entry.Rva).ToDictionary(entry => entry.Rva, entry => entry.Name);
            pairs = result.matches.Where(pair => !manualPairs.ContainsKey(pair.Name)).Concat(manualPairs.Values)
                .OrderBy(pair => pair.Name, StringComparer.Ordinal).ToArray();
            ShowStatus(pairs.Count == 0 ? "两个 EXE 没有可用的有名函数配对。" : null);
            ApplyFilter(reloadPreview: true);
            SelectRequestedPair();
            if (FunctionList.SelectedIndex < 0) FunctionList.SelectedIndex = 0;
        });
    }

    private void FilterChanged(object sender, TextChangedEventArgs e) => ApplyFilter();
    private void ReviewFilterChanged(object sender, RoutedEventArgs e)
    {
        ApplyFilter();
        if (FunctionList.SelectedIndex < 0) FunctionList.SelectedIndex = 0;
    }

    private IEnumerable<ClientFunctionPair> EligiblePairs()
    {
        if (ReviewedOnly.IsChecked != true || reviewedBefore.Count == 0) return pairs;
        bool left = SamePath(beforePath, preferredPath);
        bool IsPreferred(ClientFunctionPair pair) => preferredRva is uint target && (left ? pair.BeforeRva : pair.AfterRva) == target;
        var reviewed = pairs.Where(pair => pair.BeforeRva is uint rva && reviewedBefore.ContainsKey(rva))
            .GroupBy(pair => pair.BeforeRva!.Value)
            .Select(group => group.FirstOrDefault(pair => manualPairs.ContainsKey(pair.Name)) ??
                group.FirstOrDefault(pair => IsPreferred(pair) && pair.Name == preferredName && pair.AfterRva != null) ??
                group.FirstOrDefault(pair => pair.Name == reviewedBefore[group.Key] && pair.AfterRva != null) ??
                group.FirstOrDefault(pair => pair.AfterRva != null) ??
                group.FirstOrDefault(pair => pair.Name == reviewedBefore[group.Key]) ?? group.First());
        var requested = pairs.Where(pair => (IsPreferred(pair) || manualPairs.ContainsKey(pair.Name)) &&
            (pair.BeforeRva is not uint rva || !reviewedBefore.ContainsKey(rva)));
        return reviewed.Concat(requested).OrderBy(pair => pair.Name, StringComparer.Ordinal);
    }

    private void ApplyFilter(bool reloadPreview = false)
    {
        var previous = SelectedDirectoryPair;
        string query = SearchBox.Text.Trim();
        var matches = EligiblePairs().Where(pair => query.Length == 0 ||
            pair.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            PairDisplayName(pair).Contains(query, StringComparison.OrdinalIgnoreCase) ||
            AliasName(pair, before: true)?.Contains(query, StringComparison.OrdinalIgnoreCase) == true ||
            pair.BeforeRva is uint before && $"0x{before:X}".Contains(query, StringComparison.OrdinalIgnoreCase) ||
            pair.AfterRva is uint after && $"0x{after:X}".Contains(query, StringComparison.OrdinalIgnoreCase))
            .Select(pair => new DirectoryEntry(pair, PairDisplayName(pair)))
            .OrderBy(entry => entry.Name, StringComparer.Ordinal).ToArray();
        replacingPairs = true;
        try
        {
            FunctionList.ItemsSource = matches;
            if (matches.FirstOrDefault(entry => entry.Pair == selectedPair) is { } selected)
            {
                FunctionList.SelectedItem = selected;
                DirectoryScroll.Reveal(FunctionList, selected);
            }
        }
        finally { replacingPairs = false; }
        if (reloadPreview || previous != SelectedDirectoryPair) _ = ShowSelectedPairAsync();
    }

    internal void SelectPair(ClientFunctionPair pair)
    {
        DirectoryEntry? entry = DirectoryEntryFor(pair);
        if (entry == null)
        {
            if (SearchBox.Text.Length == 0) ApplyFilter();
            else SearchBox.Clear();
            entry = DirectoryEntryFor(pair);
        }
        if (entry == null) return;
        FunctionList.SelectedItem = entry;
        DirectoryScroll.Reveal(FunctionList, entry);
    }

    internal IEnumerable<ClientFunctionPair> Pairs => EligiblePairs();

    private async void FunctionSelected(object sender, SelectionChangedEventArgs e)
    {
        if (!replacingPairs) await ShowSelectedPairAsync();
    }

    private async Task ShowSelectedPairAsync()
    {
        selectionRequest?.Cancel();
        UpdateManualPairButton();
        DiffGrid.ItemsSource = null;
        ClearCppDiff();
        if (SelectedDirectoryPair is not { } pair || beforeIndex == null || afterIndex == null)
        {
            if (Status.Text is "正在比较指令…" or "正在准备 C++ 对照…") ShowStatus(null);
            return;
        }
        selectedPair = pair;
        var previous = beforeIndex;
        var current = afterIndex;
        using var cancel = new CancellationTokenSource();
        selectionRequest = cancel;
        bool assembly = assemblyMode;
        ShowStatus(assembly ? "正在比较指令…" : "正在准备 C++ 对照…");
        try
        {
            if (!assembly)
            {
                await ShowCppDiffAsync(previous, current, pair, cancel.Token);
                return;
            }
            var sources = comparisonSources;
            var (rows, beforeReferences, afterReferences) = await Task.Run(() =>
            {
                var left = pair.BeforeRva is uint a ? previous.DisassembleManual(a, cancel.Token) : null;
                var right = pair.AfterRva is uint b ? current.DisassembleManual(b, cancel.Token) : null;
                return (ClientFunctionDiff.Compare(previous, current, pair, left, right, cancel.Token),
                    AssemblyReferences(previous, left, sources?.CardGame, sources?.BeforeGame, cancel.Token),
                    AssemblyReferences(current, right, sources?.CardGame, sources?.AfterGame, cancel.Token));
            }, cancel.Token);
            if (cancel.IsCancellationRequested) return;
            beforeAssemblyReferences = beforeReferences;
            afterAssemblyReferences = afterReferences;
            BindAssemblyRows(rows);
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
        catch (OperationCanceledException) { if (ReferenceEquals(request, current)) ShowStatus("已取消。"); }
        catch (Exception ex) { if (ReferenceEquals(request, current)) ShowStatus(ex.Message); }
        finally
        {
            if (ReferenceEquals(request, current))
            {
                request = null;
                UpdateInputs();
                if (Status.Text == message) ShowStatus(null);
            }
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
