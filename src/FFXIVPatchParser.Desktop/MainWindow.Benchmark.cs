using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace FFXIVPatchParser.Desktop;

public partial class MainWindow
{
    private static string BenchmarkPathSetting => Path.Combine(Workspace.Temp, "ui", "benchmark-path.txt");
    private string? configuredBenchmarkDirectory;
    private string? benchmarkBaselinePath;
    private ClientComparisonSources? benchmarkComparison;
    private ITableSource? benchmarkBefore, benchmarkAfter;
    private Task benchmarkTableBinding = Task.CompletedTask;
    private CancellationTokenSource? benchmarkTableRequest;
    private bool benchmarkSwitching, benchmarkClosing;
    private bool IsBenchmarkMode => benchmarkComparison != null;

    private void ReadBenchmarkDirectorySetting()
    {
        try
        {
            if (File.Exists(BenchmarkPathSetting))
            {
                string saved = File.ReadAllText(BenchmarkPathSetting).Trim();
                if (Path.IsPathFullyQualified(saved)) configuredBenchmarkDirectory = saved;
            }
            BenchmarkDirectorySetting.Text = configuredBenchmarkDirectory ?? "";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            ShowBenchmarkStatus(error.Message, error: true);
        }
        UpdateBenchmarkSettingsControls();
    }

    private void ChooseBenchmarkDirectory(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "选择 8.0 Benchmark 安装目录" };
        if (Directory.Exists(BenchmarkDirectorySetting.Text)) dialog.InitialDirectory = BenchmarkDirectorySetting.Text;
        if (dialog.ShowDialog(this) == true)
        {
            BenchmarkDirectorySetting.Text = dialog.FolderName;
            SaveBenchmarkDirectory(sender, e);
        }
    }

    private void SaveBenchmarkDirectory(object sender, RoutedEventArgs e)
    {
        try
        {
            SaveBenchmarkPath(BenchmarkDirectorySetting.Text);
            ShowBenchmarkStatus(configuredBenchmarkDirectory == null ? "已清除 Benchmark 目录。" : "已保存 Benchmark 目录。");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            ShowBenchmarkStatus(error.Message, error: true);
        }
    }

    private void SaveBenchmarkPath(string input)
    {
        string value = input.Trim().Trim('"');
        string? selected = value.Length > 0 ? Path.GetFullPath(value) : null;
        if (selected != null) FindBenchmarkExecutable(selected);
        var setting = BenchmarkPathSetting;
        Directory.CreateDirectory(Path.GetDirectoryName(setting)!);
        string pending = setting + "." + Guid.NewGuid().ToString("N") + ".partial";
        try
        {
            File.WriteAllText(pending, selected ?? "");
            File.Move(pending, setting, overwrite: true);
        }
        finally { File.Delete(pending); }
        configuredBenchmarkDirectory = selected;
        BenchmarkDirectorySetting.Text = selected ?? "";
    }

    private static string FindBenchmarkExecutable(string directory)
    {
        if (ClientComparisonSources.FindExecutable(directory) is not { } executable ||
            !Directory.Exists(Path.Combine(Path.GetDirectoryName(executable)!, "sqpack", "ffxiv")))
            throw new DirectoryNotFoundException("Benchmark 目录中找不到配套的 ffxiv_dx11.exe 和 SqPack。");
        return executable;
    }

    private string? FindBaselineDirectory()
    {
        string? path = benchmarkBaselinePath ?? SqPackView.ConnectedGamePath ?? SqPackBrowser.RememberedGamePath();
        if (path == null || ClientComparisonSources.FindExecutable(path) is not { } exe) return null;
        string versionFile = Path.Combine(Path.GetDirectoryName(exe)!, "ffxivgame.ver");
        return File.Exists(versionFile) && File.ReadAllText(versionFile).Trim() == ClientComparisonSources.BaselineBuild
            ? path : null;
    }

    private async void ToggleBenchmarkMode(object sender, RoutedEventArgs e)
    {
        if (operation != null || benchmarkSwitching || benchmarkClosing) return;
        benchmarkSwitching = true;
        UpdateBenchmarkSettingsControls();
        try
        {
            if (IsBenchmarkMode) await DisableBenchmarkModeAsync();
            else await EnableBenchmarkModeAsync();
        }
        finally
        {
            benchmarkSwitching = false;
            if (!benchmarkClosing) UpdateBenchmarkSettingsControls();
        }
    }

    private Task EnableBenchmarkModeAsync() => Work("正在连接国服 7.59 和 Benchmark…", async token =>
    {
        ClientComparisonSources? sources = null;
        try
        {
            if (string.IsNullOrWhiteSpace(BenchmarkDirectorySetting.Text))
                throw new DirectoryNotFoundException("请先填写 Benchmark 目录。");
            SaveBenchmarkPath(BenchmarkDirectorySetting.Text);
            string baseline = FindBaselineDirectory() ?? throw new InvalidDataException("请先在游戏目录中连接国服 7.59。");
            string baselineExe = ClientComparisonSources.FindExecutable(baseline)!;
            string benchmarkExe = FindBenchmarkExecutable(configuredBenchmarkDirectory!);
            if (string.Equals(baselineExe, benchmarkExe, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("两侧地址指向同一个客户端，请选择 Benchmark 目录。");
            sources = await Task.Run(() => ClientComparisonSources.Open(baselineExe, benchmarkExe, token), token);
            if (sources.BeforeGame is not { } old || sources.AfterGame is not { } current)
                throw new InvalidDataException("两个客户端都需要配套的 SqPack。");
            token.ThrowIfCancellationRequested();
            benchmarkBaselinePath = old.SqPackPath;
            await SqPackView.ConnectGame(current.SqPackPath, remember: false, benchmark: true, benchmarkLabels: old);
            if (benchmarkClosing) return;
            if (!string.Equals(SqPackView.ConnectedGamePath, current.SqPackPath, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(SqPackView.ConnectionStatus);

            benchmarkComparison = sources;
            sources = null;
            SqPackView.GameFunctionsView.SetReferenceCardSource(old);
            benchmarkBefore = old.AsTableSource();
            benchmarkAfter = current.AsTableSource();
            BenchmarkResources.SetSources(old, current);
            ClearWorkspaceRecent(patchSource: true);
            BeginBenchmarkTableBinding();
            UpdateDiffVersion();
            ShowBenchmarkStatus("Benchmark 模式已开启。Patch 对比国服 7.59 与 Benchmark，SqPack 浏览 Benchmark。");
            Navigate(activeNavigation ?? SettingsNav, new RoutedEventArgs());
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException)
        {
            ShowBenchmarkStatus(error.Message, error: true);
            throw;
        }
        finally
        {
            if (!IsBenchmarkMode) benchmarkBaselinePath = null;
            sources?.Dispose();
        }
    });

    private Task DisableBenchmarkModeAsync() => Work("正在恢复国服 7.59 工作区…", async _ =>
    {
        await SqPackView.ConnectGame(benchmarkBaselinePath!, remember: false);
        if (benchmarkClosing) return;
        if (!string.Equals(SqPackView.ConnectedGamePath, benchmarkBaselinePath, StringComparison.OrdinalIgnoreCase))
        {
            ShowBenchmarkStatus(SqPackView.ConnectionStatus, error: true);
            throw new InvalidDataException(SqPackView.ConnectionStatus);
        }
        await ReleaseBenchmarkSourcesAsync();
        await PatchFunctions.SetBenchmarkInputsAsync(null, null);
        ClearWorkspaceRecent(patchSource: true);
        BindSources();
        UpdatePatchAssets();
        UpdateDiffVersion();
        if (patchBefore == null || patchAfter == null)
            SetMatchError(patch == null ? "请先打开补丁 ZIP。" : "请重新匹配该补丁的历史表格。");
        else DiffMatchError.Visibility = RetryMatchButton.Visibility = Visibility.Collapsed;
        ShowBenchmarkStatus("已恢复普通 Patch 与国服 SqPack 工作区。");
        Navigate(activeNavigation ?? SettingsNav, new RoutedEventArgs());
    });

    private void BeginBenchmarkTableBinding()
    {
        benchmarkTableRequest = new CancellationTokenSource();
        benchmarkTableBinding = BindTablesAsync(benchmarkTableRequest.Token);
    }

    private async Task BindTablesAsync(CancellationToken token)
    {
        try { await BindBenchmarkDiffAsync(token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!token.IsCancellationRequested) SetMatchError("Benchmark 表格目录读取失败：" + error.Message);
        }
    }

    private async Task ReleaseBenchmarkSourcesAsync()
    {
        var sources = benchmarkComparison;
        if (sources == null) return;
        benchmarkComparison = null;
        benchmarkBefore = benchmarkAfter = null;
        benchmarkBaselinePath = null;
        SqPackView.GameFunctionsView.SetReferenceCardSource(null);
        benchmarkTableRequest?.Cancel();
        await Task.WhenAll(benchmarkTableBinding, BenchmarkResources.StopAsync());
        benchmarkTableRequest?.Dispose();
        benchmarkTableRequest = null;
        sources.Dispose();
    }

    private bool IsBenchmarkResourcePage(object? page) => IsBenchmarkMode &&
        (page == PatchNav || page == PatchImagesNav || page == PatchModelsNav || page == PatchAudioNav);

    private Task PreparePatchCodeAsync()
    {
        if (IsBenchmarkMode) return PatchFunctions.SetBenchmarkInputsAsync(benchmarkBaselinePath, configuredBenchmarkDirectory);
        try { PatchFunctions.SuggestBaseline(FindBaselineDirectory()); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            SetStatus(error.Message, true);
        }
        return Task.CompletedTask;
    }

    private async Task OpenPatchCodeComparisonAsync(string executable, uint rva, string name)
    {
        PatchCodeNav.IsChecked = true;
        try
        {
            if (IsBenchmarkMode) await PreparePatchCodeAsync();
            string? baseline = FindBaselineDirectory();
            await PatchFunctions.OpenForExecutableAsync(executable, rva, name, baseline,
                baseline == null ? null : ClientComparisonSources.BaselineBuild);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            SetStatus(error.Message, true);
        }
    }

    private void UpdateBenchmarkSettingsControls()
    {
        BenchmarkModeButton.Content = IsBenchmarkMode ? "退出 Benchmark 模式" : "开启 Benchmark 模式";
        BenchmarkModeButton.IsEnabled = !benchmarkSwitching;
        BenchmarkDirectorySetting.IsReadOnly = IsBenchmarkMode || benchmarkSwitching;
        ChooseBenchmarkButton.IsEnabled = SaveBenchmarkButton.IsEnabled = ChooseGameDirectoryButton.IsEnabled =
            !IsBenchmarkMode && !benchmarkSwitching;
    }

    private void ShowBenchmarkStatus(string text, bool error = false)
    {
        BenchmarkSettingStatus.Text = text;
        BenchmarkSettingStatus.Foreground = Brush(error ? "#CF222E" : "#667085");
    }
}
