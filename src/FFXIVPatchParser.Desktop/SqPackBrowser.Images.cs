using System.Windows;

namespace FFXIVPatchParser.Desktop;

internal enum ImagePage { Textures, Icons, Uld }

public partial class SqPackBrowser
{
    private const double MinimumIconGalleryHeight = 100;
    private GridLength expandedIconGalleryHeight = new(219);
    private ImagePage imagePage;
    private CancellationTokenSource? imageCatalogCancellation;
    private int imageCatalogRevision = -1;
    private LocalGameSource? imageCatalogSource;
    private int imageCatalogLoadRevision = -1;
    private CancellationTokenSource? imageCatalogLoadCancellation;
    private Task<(string[] Paths, IReadOnlyList<PathTreeNode> Tree)>? imageCatalogLoad;
    private bool stoppingImageCatalog;
    private string? pendingTextureReveal;

    internal async Task PreloadImageCatalogueAsync()
    {
        if (game is not { } source || closing || stoppingImageCatalog || localCatalogueStop != null) return;
        await ObserveImageCatalogAsync(GetImageCatalogAsync(source, source.MediaCatalogRevision));
    }

    internal async Task StopImageCatalogueAsync()
    {
        stoppingImageCatalog = true;
        try
        {
            imageCatalogCancellation?.Cancel();
            imageCatalogLoadCancellation?.Cancel();
            if (imageCatalogLoad is { } load) await ObserveImageCatalogAsync(load);
            imageCatalogLoadCancellation?.Dispose();
            imageCatalogLoadCancellation = null;
            imageCatalogLoad = null;
            imageCatalogSource = null;
        }
        finally { stoppingImageCatalog = false; }
    }

    private Task<(string[] Paths, IReadOnlyList<PathTreeNode> Tree)> GetImageCatalogAsync(LocalGameSource source, int revision)
    {
        if (ReferenceEquals(imageCatalogSource, source) && imageCatalogLoadRevision == revision &&
            imageCatalogLoad is { IsCanceled: false, IsFaulted: false } cached)
            return cached;

        var previous = imageCatalogLoad;
        var previousCancellation = imageCatalogLoadCancellation;
        previousCancellation?.Cancel();
        var current = new CancellationTokenSource();
        var token = current.Token;
        imageCatalogSource = source;
        imageCatalogLoadRevision = revision;
        imageCatalogLoadCancellation = current;
        return imageCatalogLoad = Task.Run(async () =>
        {
            if (previous != null) await ObserveImageCatalogAsync(previous).ConfigureAwait(false);
            previousCancellation?.Dispose();
            token.ThrowIfCancellationRequested();
            var paths = source.ListKnownLocalMediaLocations("image", token).Select(entry => entry.Path).ToArray();
            return (paths, PathTree.Build(paths, path => path, "", token: token));
        });
    }

    private static async Task ObserveImageCatalogAsync(Task load)
    {
        try { await load.ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
    }

    internal void ShowImagePage(ImagePage page)
    {
        if (imagePage == page) return;
        imagePage = page;
        UpdateVisiblePanels();
        DisplayBrowserStatus();
        EditorTabsChanged?.Invoke();
    }

    private void LocalImagesVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!LocalImagesPanel.IsVisible) imageCatalogCancellation?.Cancel();
        else if (initialized)
        {
            StartImageCatalogIfVisible();
            TryRevealTexturePath();
        }
    }

    private void IconGalleryExpanded(object sender, RoutedEventArgs e)
    {
        IconGallerySplitter.Visibility = Visibility.Visible;
        IconGalleryRow.MinHeight = MinimumIconGalleryHeight;
        IconGalleryRow.Height = expandedIconGalleryHeight;
        LimitIconGalleryHeight();
        if (initialized) LoadGalleryDirectory(preservePage: true);
    }

    private void IconGalleryCollapsed(object sender, RoutedEventArgs e)
    {
        expandedIconGalleryHeight = IconGalleryRow.Height;
        IconGalleryRow.Height = GridLength.Auto;
        IconGalleryRow.MinHeight = 0;
        IconGallerySplitter.Visibility = Visibility.Collapsed;
    }

    private void ImageTreeFrameSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.HeightChanged && IconGallery.IsExpanded) LimitIconGalleryHeight();
    }

    private void LimitIconGalleryHeight()
    {
        IconGalleryRow.MaxHeight = Math.Max(MinimumIconGalleryHeight,
            ImageTreeFrame.ActualHeight - TextureTreeRow.MinHeight - IconGallerySplitter.Height);
    }

    private void RevealTexturePath(string path)
    {
        pendingTextureReveal = path;
        var query = IconSearch.Text.Trim().Replace('\\', '/');
        if (query.Length != 0 && !path.Contains(query, StringComparison.OrdinalIgnoreCase)) IconSearch.Clear();
        TryRevealTexturePath();
    }

    private void TryRevealTexturePath()
    {
        if (pendingTextureReveal is { } path && PathTreeView.RevealFile(TextureTree, path)) pendingTextureReveal = null;
    }

    private void StartImageCatalogIfVisible()
    {
        if (!closing && !stoppingImageCatalog && localCatalogueStop == null && currentPage == SqPackPage.Images && LocalImagesPanel.IsVisible && game != null && (texturePaths == null || imageCatalogRevision != game.MediaCatalogRevision) &&
            imageCatalogCancellation is not { IsCancellationRequested: false }) _ = LoadImageCatalog();
    }

    private async Task LoadImageCatalog()
    {
        if (game is not { } source || closing) return;
        imageCatalogCancellation?.Cancel();
        textureSearchCancellation?.Cancel();
        using var current = new CancellationTokenSource();
        imageCatalogCancellation = current;
        var token = current.Token;
        var revision = source.MediaCatalogRevision;
        texturePaths = null;
        ShowTextureTree([], IconSearch.Text);
        try
        {
            var (paths, unfilteredTree) = await GetImageCatalogAsync(source, revision).WaitAsync(token);
            var query = IconSearch.Text;
            var tree = query.Length == 0 ? unfilteredTree
                : await Task.Run(() => PathTree.Build(paths, path => path, query, token: token), token);
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(game, source) || closing || revision != source.MediaCatalogRevision) return;
            texturePaths = paths;
            imageCatalogRevision = revision;
            if (query == IconSearch.Text) ShowTextureTree(tree, query);
            else await ApplyIconFilterAsync(debounce: false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (imageCatalogCancellation == current && ReferenceEquals(game, source) && !closing)
                SetWorkStatus(SqPackPage.Images, "读取图片目录失败：" + ex.Message, true);
        }
        finally
        {
            if (imageCatalogCancellation == current)
            {
                imageCatalogCancellation = null;
                if (!token.IsCancellationRequested && ReferenceEquals(game, source) && revision != source.MediaCatalogRevision)
                    StartImageCatalogIfVisible();
            }
        }
    }
}
