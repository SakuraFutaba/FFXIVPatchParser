using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media.Imaging;

namespace FFXIVPatchParser.Desktop;

internal enum LocalFileSystemMode { Assets, Game, Functions }

public partial class SqPackBrowser
{
    private string? physicalFile;
    private long physicalOffset;
    private LocalFileSystemMode fileSystemMode;
    private bool showGameDirectory => fileSystemMode != LocalFileSystemMode.Assets;
    private bool showGameHex, gameImageLoaded;
    private bool showGameFunctions;
    private CancellationTokenSource? gameFilePreviewRequest;
    private static readonly PathTreeNode UnloadedGameDirectory = new("", "正在读取…", null, [], false, false);

    internal event Action? GameDirectoryRequested;
    internal event Action? FunctionDirectoryRequested;
    internal event Action? UldDetailsRequested;
    internal LocalFileSystemMode FileSystemMode => fileSystemMode;

    internal void ShowFileSystemMode(LocalFileSystemMode mode)
    {
        if (fileSystemMode == mode) return;
        var wasPhysical = showGameDirectory;
        fileSystemMode = mode;
        showGameFunctions = mode == LocalFileSystemMode.Functions;
        EditorTabsChanged?.Invoke();
        UpdateFileSystemTab();
        if (currentPage != SqPackPage.Files) return;
        if (showGameDirectory && !wasPhysical) SuspendFilePreview();
        else if (!showGameDirectory && filePreviewSuspended) ResumeFilePreview();
    }

    private void UpdateFileSystemTab()
    {
        var files = currentPage == SqPackPage.Files;
        var physical = files && showGameDirectory;
        var functions = fileSystemMode == LocalFileSystemMode.Functions;
        GameDirectorySearch.IsEnabled = game != null;
        GameDirectoryPane.Visibility = functions ? Visibility.Collapsed : Visibility.Visible;
        GameFunctionsDirectoryHost.Visibility = functions ? Visibility.Visible : Visibility.Collapsed;
        AssetWorkspace.Visibility = physical ? Visibility.Collapsed : Visibility.Visible;
        PhysicalWorkspace.Visibility = physical ? Visibility.Visible : Visibility.Collapsed;
        if (physical && !functions && game != null && GameFileTree.ItemsSource == null)
        {
            var root = new DirectoryInfo(Path.GetDirectoryName(game.SqPackPath)!);
            GameFileTree.ItemsSource = ReadGameDirectory(root.FullName, root);
        }
        UpdateGameFilePreview();
    }

    private void ResetGameTree()
    {
        PathTreeView.ClearSelection(GameFileResults);
        GameDirectorySearch.Clear();
        PathTreeView.Reset(GameFileTree);
        physicalFile = null;
        ClearGameFilePreview();
        GameFilePath.Text = game == null ? "请在设置中连接游戏目录。" : "选择文件查看字节。";
        GameFileBytes.Clear();
        GameFileOffset.Clear();
        GameFilePrevious.IsEnabled = GameFileNext.IsEnabled = false;
        UpdateFileSystemTab();
    }

    private static IEnumerable<FileSystemInfo> VisibleGameEntries(string root, DirectoryInfo directory) =>
        directory.EnumerateFileSystemInfos().Where(entry => GameDirectoryLayout.IsVisible(root, entry));

    private static PathTreeNode[] ReadGameDirectory(string root, DirectoryInfo directory)
    {
        try
        {
            return VisibleGameEntries(root, directory)
                .OrderBy(entry => entry is not DirectoryInfo)
                .ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
                .Select(entry => entry is DirectoryInfo child
                    ? CreateGameDirectoryNode(root, child)
                    : new PathTreeNode(entry.FullName, entry.Name, entry, [], false, false))
                .ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [new PathTreeNode(directory.FullName, ex.Message, null, [], false, false)];
        }
    }

    private static PathTreeNode CreateGameDirectoryNode(string root, DirectoryInfo directory)
    {
        var parents = new List<string>();
        var firstLabel = directory.Name;
        var label = firstLabel;
        var children = new ObservableCollection<PathTreeNode>();
        try
        {
            // 只查看能否合并单目录链，展开时再生成实际子节点。
            var entries = VisibleGameEntries(root, directory).Take(2).ToArray();
            while (entries is [DirectoryInfo only])
            {
                parents.Add(directory.FullName);
                directory = only;
                label += "/" + only.Name;
                entries = VisibleGameEntries(root, directory).Take(2).ToArray();
            }
            if (entries.Length > 0) children.Add(UnloadedGameDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            children.Add(new PathTreeNode(directory.FullName, ex.Message, null, [], false, false));
        }
        return new PathTreeNode(directory.FullName, label, directory, children, true, false)
        {
            CompactParents = parents.ToArray(),
            CollapsedLabel = label != firstLabel ? firstLabel : null
        };
    }

    private void GameDirectoryExpanded(object sender, RoutedEventArgs e)
    {
        if (game == null ||
            e.OriginalSource is not TreeViewItem { DataContext: PathTreeNode node }) return;
        LoadGameDirectory(Path.GetDirectoryName(game.SqPackPath)!, node);
    }

    private static void LoadGameDirectory(string root, PathTreeNode node)
    {
        if (node.Payload is not DirectoryInfo directory || node.Children is not ObservableCollection<PathTreeNode> children ||
            children is not [var placeholder] || placeholder != UnloadedGameDirectory) return;
        var entries = ReadGameDirectory(root, directory);
        children.Clear();
        foreach (var entry in entries) children.Add(entry);
    }

    private void GameFileSelected(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (PathTreeView.IsRestoringSelection((TreeView)sender) || e.NewValue is not PathTreeNode { Payload: FileInfo file }) return;
        _ = OpenGameFileEditor(file);
    }

    private Task OpenGameFileEditor(FileInfo file)
    {
        return editors[EditorGroup.GameFiles].OpenAsync(file.FullName, file.Name, async () =>
        {
            if (fileSystemMode == LocalFileSystemMode.Functions &&
                !string.Equals(file.FullName, GameExecutablePath(), StringComparison.OrdinalIgnoreCase))
                GameDirectoryRequested?.Invoke();
            if (GameFileResults.IsVisible && game != null)
                PathTreeView.RevealFile(GameFileResults, Path.GetRelativePath(Path.GetDirectoryName(game.SqPackPath)!, file.FullName).Replace('\\', '/'));
            else PathTreeView.RevealFile(GameFileTree, file.FullName);
            physicalFile = file.FullName;
            ClearGameFilePreview();
            ReadGameBytes(0);
            if (IsGameImage(file) || file.Extension.ToUpperInvariant() is ".DAT" or ".CFG" or ".OLD")
                await LoadGameFilePreviewAsync(file);
        }, () =>
        {
            var offset = physicalOffset;
            var hex = showGameHex;
            var functions = showGameFunctions;
            var image = GameImagePreview.CaptureView();
            return () =>
            {
                ReadGameBytes(offset);
                showGameHex = hex;
                showGameFunctions = functions;
                UpdateGameFilePreview();
                image?.Invoke();
            };
        });
    }

    internal async Task OpenGameExecutableAtAsync(long fileOffset)
    {
        ShowFileSystemMode(LocalFileSystemMode.Game);
        GameDirectoryRequested?.Invoke();
        PageRequested?.Invoke(SqPackPage.Files);
        var path = GameExecutablePath();
        if (!File.Exists(path)) throw new FileNotFoundException("游戏目录中没有 ffxiv_dx11.exe。");
        await OpenGameFileEditor(new FileInfo(path));
        ShowGameExecutableBytes(fileOffset);
    }

    private string? GameExecutablePath() => game == null ? null :
        Path.Combine(Path.GetDirectoryName(game.SqPackPath)!, "ffxiv_dx11.exe");

    private bool IsCurrentGameExecutable() => physicalFile != null &&
        string.Equals(physicalFile, GameExecutablePath(), StringComparison.OrdinalIgnoreCase);

    internal async Task ShowGameFunctionsAsync()
    {
        if (fileSystemMode != LocalFileSystemMode.Functions || currentPage != SqPackPage.Files) return;
        if (game == null && !await EnsureGameForNavigation()) return;
        await OpenFunctionExecutableAsync();
    }

    private async Task OpenFunctionExecutableAsync()
    {
        if (closing || fileSystemMode != LocalFileSystemMode.Functions || currentPage != SqPackPage.Files) return;
        if (showGameFunctions && IsCurrentGameExecutable()) return;
        var path = GameExecutablePath();
        if (!File.Exists(path))
        {
            if (game != null) GameFilePath.Text = "游戏目录中没有 ffxiv_dx11.exe。";
            return;
        }
        await OpenGameFileEditor(new FileInfo(path));
        if (fileSystemMode == LocalFileSystemMode.Functions && IsCurrentGameExecutable())
        {
            showGameFunctions = true;
            UpdateGameFilePreview();
        }
    }

    private void ShowGameExecutableBytes(long fileOffset)
    {
        if (!IsCurrentGameExecutable()) return;
        showGameFunctions = false;
        showGameHex = true;
        UpdateGameFilePreview();
        ReadGameBytes(fileOffset);
    }

    private async Task OpenFunctionGameDataAsync(string sheet, uint rowId)
    {
        if (!IsCurrentGameExecutable() || !Enum.TryParse<GameActionDetailKind>(sheet, out var kind) ||
            !Enum.IsDefined(kind)) return;
        if (kind == GameActionDetailKind.ClassJob)
        {
            PageRequested?.Invoke(SqPackPage.Tables);
            await RestoreTableLocationAsync("ClassJob", new RowKey(rowId, null), 0);
            return;
        }
        UldDetailsRequested?.Invoke();
        await LocalUldBrowser.OpenResearchActionDetailAsync(kind, rowId);
    }

    private async Task OpenFunctionTableAsync(ExeTableReference reference)
    {
        if (!IsCurrentGameExecutable() || game is not { } current) return;
        var sheet = reference.Sheet;
        if (!current.SheetNames.Contains(sheet)) return;
        if (sheet == "Action" && reference.RowId is { } actionId && actionId >= 100000 &&
            current.SheetNames.Contains("CraftAction") &&
            current.ReadActionDetail(GameActionDetailKind.Action, actionId)?.Category == "制作技能")
            sheet = "CraftAction";
        PageRequested?.Invoke(SqPackPage.Tables);
        if (reference.RowId is { } id)
            await RestoreTableLocationAsync(sheet, new RowKey(id, null), reference.Column ?? 0);
        else
        {
            await OpenLocalTableAsync(sheet);
            if (CurrentTableName == sheet && reference.Column is { } column &&
                column >= 0 && column + 1 < TableGrid.Columns.Count && tablePage?.Rows.FirstOrDefault() is { } first)
                TableGrid.ScrollIntoView(TableGrid.CurrentCell.Item is TableRow selected ? selected : first, TableGrid.Columns[column + 1]);
        }
    }

    private void ClearGameFilePreview()
    {
        gameFilePreviewRequest?.Cancel();
        gameFilePreviewRequest = null;
        gameImageLoaded = false;
        showGameHex = true;
        showGameFunctions = false;
        GameImagePreview.SetImage(null);
        GameConfigurationGrid.ItemsSource = null;
        GameConfigurationGrid.Columns.Clear();
        GameFileStatus.Text = "";
        UpdateGameFilePreview();
    }

    private async Task LoadGameFilePreviewAsync(FileInfo file)
    {
        using var request = new CancellationTokenSource();
        gameFilePreviewRequest = request;
        var token = request.Token;
        try
        {
            if (IsGameImage(file))
            {
                var bitmap = await Task.Run(() =>
                {
                    token.ThrowIfCancellationRequested();
                    using var input = file.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    var decoder = BitmapDecoder.Create(input, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                    var frame = decoder.Frames[0];
                    frame.Freeze();
                    return frame;
                }, token);
                token.ThrowIfCancellationRequested();
                GameImagePreview.SetImage(bitmap, file.FullName, exportName: file.Name);
                gameImageLoaded = true;
            }
            else
            {
                var configuration = await Task.Run(() => GameUserConfiguration.Read(file.FullName, token), token);
                token.ThrowIfCancellationRequested();
                if (configuration == null) return;
                GameFileStatus.Text = configuration.Summary;
                ShowGameConfiguration(configuration);
            }
            showGameHex = false;
            UpdateGameFilePreview();
            if (gameImageLoaded) GameImagePreview.FitToWindow();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException or FormatException or ArgumentException)
        {
            if (gameFilePreviewRequest == request) MainWindow.Notify(this, "无法读取预览 · " + ex.Message);
        }
        finally
        {
            if (gameFilePreviewRequest == request) gameFilePreviewRequest = null;
        }
    }

    private static bool IsGameImage(FileInfo file) => file.Extension.ToUpperInvariant() is ".PNG" or ".JPG" or ".JPEG" or ".BMP";

    private void ShowGameConfiguration(ResearchTable configuration)
    {
        for (var index = 0; index < configuration.Columns.Count; index++)
        {
            var column = configuration.Columns[index];
            GameConfigurationGrid.Columns.Add(new DataGridTextColumn
            {
                Header = column.Title,
                Binding = new Binding($"[{index}]") { Mode = BindingMode.OneWay },
                Width = column.Wide ? new DataGridLength(1, DataGridLengthUnitType.Star) : DataGridLength.Auto
            });
        }
        GameConfigurationGrid.ItemsSource = configuration.Rows;
    }

    private void SwitchGamePreview(object sender, RoutedEventArgs e)
    {
        showGameHex = !showGameHex;
        UpdateGameFilePreview();
    }

    private void SwitchGameFunctions(object sender, RoutedEventArgs e)
    {
        if (!IsCurrentGameExecutable()) return;
        if (fileSystemMode != LocalFileSystemMode.Functions)
        {
            FunctionDirectoryRequested?.Invoke();
            return;
        }
        showGameFunctions = !showGameFunctions;
        UpdateGameFilePreview();
    }

    private void UpdateGameFilePreview()
    {
        var configuration = GameConfigurationGrid.ItemsSource != null;
        SwitchGamePreviewButton.Visibility = gameImageLoaded || configuration ? Visibility.Visible : Visibility.Collapsed;
        SwitchGamePreviewButton.Content = showGameHex ? "查看预览" : "查看 Hex";
        var hasFile = physicalFile != null;
        var executable = IsCurrentGameExecutable();
        var functions = executable && fileSystemMode == LocalFileSystemMode.Functions && showGameFunctions;
        SwitchGameFunctionsButton.Visibility = executable ? Visibility.Visible : Visibility.Collapsed;
        SwitchGameFunctionsButton.Content = functions ? "查看 Hex" :
            fileSystemMode == LocalFileSystemMode.Functions ? "查看函数" : "函数列表";
        GameFunctionsView.Visibility = functions ? Visibility.Visible : Visibility.Collapsed;
        GameFileEmpty.Visibility = hasFile ? Visibility.Collapsed : Visibility.Visible;
        GameFileBytes.Visibility = GameHexToolbar.Visibility = hasFile && showGameHex && !functions ? Visibility.Visible : Visibility.Collapsed;
        GameImagePreview.Visibility = !showGameHex && gameImageLoaded ? Visibility.Visible : Visibility.Collapsed;
        GameConfigurationPanel.Visibility = !showGameHex && configuration ? Visibility.Visible : Visibility.Collapsed;
    }

    private void PreviousGameBytes(object sender, RoutedEventArgs e) => ReadGameBytes(Math.Max(0, physicalOffset - FileHexPageSize));
    private void NextGameBytes(object sender, RoutedEventArgs e) => ReadGameBytes(physicalOffset + FileHexPageSize);

    private void GameOffsetEntered(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        ReadGameOffset();
    }

    private void JumpToGameOffset(object sender, RoutedEventArgs e) => ReadGameOffset();

    private void ReadGameOffset()
    {
        var text = GameFileOffset.Text.Trim();
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) text = text[2..];
        if (long.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var offset) && offset >= 0)
            ReadGameBytes(offset);
        else GameFileOffset.SelectAll();
    }

    private void ReadGameBytes(long offset)
    {
        if (physicalFile == null) return;
        try
        {
            using var stream = new FileStream(physicalFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            physicalOffset = Math.Min(offset, Math.Max(0, stream.Length - 1));
            stream.Position = physicalOffset;
            var bytes = new byte[Math.Min(FileHexPageSize, stream.Length - physicalOffset)];
            stream.ReadExactly(bytes);
            GameFilePath.Text = physicalFile;
            GameFileOffset.Text = physicalOffset.ToString("X", CultureInfo.InvariantCulture);
            GameFileBytes.Text = FormatFileBytes(bytes, physicalOffset);
            GameFileBytes.ScrollToHome();
            GameFilePrevious.IsEnabled = physicalOffset > 0;
            GameFileNext.IsEnabled = stream.Position < stream.Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            GameFilePath.Text = physicalFile;
            GameFileBytes.Text = ex.Message;
            GameFilePrevious.IsEnabled = GameFileNext.IsEnabled = false;
        }
    }
}
