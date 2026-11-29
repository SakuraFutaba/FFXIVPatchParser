using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace FFXIVPatchParser.Desktop;

public partial class SqPackBrowser
{
    private string? filterStartFile;
    private CancellationTokenSource? gameSearchRequest, gameListingRequest;
    private Task<FileInfo[]>? gameSearchListing;

    internal QuickSearch QuickGameFiles() => GameFileResults.Visibility != Visibility.Visible
        ? WorkspaceQuickSources.Tree(GameFileTree, lazyFileSystem: true)
        : GameFileResults.IsEnabled ? WorkspaceQuickSources.Tree(GameFileResults) : (_, _) => [];

    private async void GameDirectorySearchChanged(object sender, TextChangedEventArgs e)
    {
        gameSearchRequest?.Cancel();
        var query = GameDirectorySearch.Text.Trim().Replace('\\', '/');
        var searching = query.Length > 0 && game != null;
        var wasSearching = GameFileResults.Visibility == Visibility.Visible;
        if (searching && !wasSearching) filterStartFile = physicalFile;
        // 原树留在当前布局中，保留实际选中项、展开状态和滚动位置。
        GameFileTree.Visibility = searching ? Visibility.Hidden : Visibility.Visible;
        GameFileResults.Visibility = searching ? Visibility.Visible : Visibility.Collapsed;
        if (!searching)
        {
            gameListingRequest?.Cancel();
            gameListingRequest = null;
            gameSearchListing = null;
            PathTreeView.Reset(GameFileResults);
            GameFilterMessage.Visibility = Visibility.Collapsed;
            if (wasSearching && physicalFile != null && physicalFile != filterStartFile && game != null &&
                FindGameFile(physicalFile, out var positions) != null)
                PathTreeView.SelectItem(GameFileTree, positions, notify: false);
            filterStartFile = null;
            return;
        }

        using var request = new CancellationTokenSource();
        gameSearchRequest = request;
        var token = request.Token;
        var root = Path.GetDirectoryName(game!.SqPackPath)!;
        GameFileResults.IsEnabled = false;
        GameFilterMessage.Text = "正在筛选…";
        GameFilterMessage.Visibility = Visibility.Visible;
        try
        {
            await Task.Delay(120, token);
            if (gameSearchListing == null)
            {
                gameListingRequest = new CancellationTokenSource();
                gameSearchListing = ReadGameSearchListing(root, gameListingRequest);
            }
            var files = await gameSearchListing.WaitAsync(token);
            var matches = await Task.Run(() => PathTree.Build(files,
                file => Path.GetRelativePath(root, file.FullName).Replace('\\', '/'), query, token: token), token);
            token.ThrowIfCancellationRequested();
            PathTreeView.SetItems(GameFileResults, matches, query);
            GameFileResults.IsEnabled = true;
            GameFilterMessage.Text = "没有匹配的游戏文件";
            if (matches.Count > 0) GameFilterMessage.Visibility = Visibility.Collapsed;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
            {
                gameSearchListing = null;
                PathTreeView.Reset(GameFileResults);
                GameFilterMessage.Text = "无法筛选游戏目录 · " + ex.Message;
            }
        }
        finally { if (gameSearchRequest == request) gameSearchRequest = null; }
    }

    private async Task<FileInfo[]> ReadGameSearchListing(string root, CancellationTokenSource request)
    {
        using (request)
        {
            try { return await Task.Run(() => ListGameSearchFiles(root, request.Token), request.Token); }
            finally { if (gameListingRequest == request) gameListingRequest = null; }
        }
    }

    private static FileInfo[] ListGameSearchFiles(string root, CancellationToken token)
    {
        var files = new List<FileInfo>();
        var remaining = new Stack<DirectoryInfo>();
        remaining.Push(new DirectoryInfo(root));
        while (remaining.TryPop(out var directory))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                foreach (var entry in directory.EnumerateFileSystemInfos())
                {
                    token.ThrowIfCancellationRequested();
                    if (!GameDirectoryLayout.IsVisible(root, entry)) continue;
                    if (entry is DirectoryInfo child) remaining.Push(child);
                    else if (entry is FileInfo file) files.Add(file);
                }
            }
            catch (Exception ex) when (directory.FullName != root && ex is IOException or UnauthorizedAccessException)
            {
                // 无法枚举的子目录沿用目录树的可见边界，其余目录仍可查找。
            }
        }
        return files.ToArray();
    }
}
