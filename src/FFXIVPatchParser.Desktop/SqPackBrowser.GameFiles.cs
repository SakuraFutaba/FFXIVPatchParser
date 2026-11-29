using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media.Imaging;

namespace FFXIVPatchParser.Desktop;

public partial class SqPackBrowser
{
    private string? physicalFile;
    private long physicalOffset;
    private bool showGameDirectory;
    private bool showGameHex, gameImageLoaded;
    private CancellationTokenSource? gameFilePreviewRequest;
    private static readonly PathTreeNode UnloadedGameDirectory = new("", "正在读取…", null, [], false, false);

    internal event Action? GameDirectoryRequested;

    internal void ShowFileSystemMode(bool physical)
    {
        if (showGameDirectory == physical) return;
        showGameDirectory = physical;
        EditorTabsChanged?.Invoke();
        UpdateFileSystemTab();
        if (currentPage != SqPackPage.Files) return;
        if (physical) SuspendFilePreview();
        else if (filePreviewSuspended) ResumeFilePreview();
    }

    private void UpdateFileSystemTab()
    {
        var files = currentPage == SqPackPage.Files;
        var physical = files && showGameDirectory;
        GameDirectorySearch.IsEnabled = game != null;
        AssetWorkspace.Visibility = physical ? Visibility.Collapsed : Visibility.Visible;
        PhysicalWorkspace.Visibility = physical ? Visibility.Visible : Visibility.Collapsed;
        if (physical && game != null && GameFileTree.ItemsSource == null)
        {
            var root = new DirectoryInfo(Path.GetDirectoryName(game.SqPackPath)!);
            GameFileTree.ItemsSource = ReadGameDirectory(root.FullName, root);
        }
    }

    private void ResetGameTree()
    {
        filterStartFile = physicalFile;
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
        var firstLabel = directory.Name;
        var label = firstLabel;
        var children = new ObservableCollection<PathTreeNode>();
        try
        {
            // 只查看能否合并单目录链，展开时再生成实际子节点。
            var entries = VisibleGameEntries(root, directory).Take(2).ToArray();
            while (entries is [DirectoryInfo only])
            {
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
            var image = GameImagePreview.CaptureView();
            return () =>
            {
                ReadGameBytes(offset);
                showGameHex = hex;
                UpdateGameFilePreview();
                image?.Invoke();
            };
        });
    }

    internal async Task OpenGameExecutableAtAsync(long fileOffset)
    {
        ShowFileSystemMode(true);
        GameDirectoryRequested?.Invoke();
        PageRequested?.Invoke(SqPackPage.Files);
        var node = GameFileTree.Items.OfType<PathTreeNode>().FirstOrDefault(item =>
            item.Payload is FileInfo file && file.Name.Equals("ffxiv_dx11.exe", StringComparison.OrdinalIgnoreCase));
        if (node?.Payload is not FileInfo executable) throw new FileNotFoundException("游戏目录中没有 ffxiv_dx11.exe。");
        PathTreeView.RevealFile(GameFileTree, executable.FullName);
        await OpenGameFileEditor(executable);
        ReadGameBytes(fileOffset);
    }

    private void ClearGameFilePreview()
    {
        gameFilePreviewRequest?.Cancel();
        gameFilePreviewRequest = null;
        gameImageLoaded = false;
        showGameHex = true;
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

    private void UpdateGameFilePreview()
    {
        var configuration = GameConfigurationGrid.ItemsSource != null;
        SwitchGamePreviewButton.Visibility = gameImageLoaded || configuration ? Visibility.Visible : Visibility.Collapsed;
        SwitchGamePreviewButton.Content = showGameHex ? "查看预览" : "查看 Hex";
        var hasFile = physicalFile != null;
        GameFileEmpty.Visibility = hasFile ? Visibility.Collapsed : Visibility.Visible;
        GameFileBytes.Visibility = GameHexToolbar.Visibility = hasFile && showGameHex ? Visibility.Visible : Visibility.Collapsed;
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
