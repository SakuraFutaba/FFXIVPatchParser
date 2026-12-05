using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;

namespace FFXIVPatchParser.Desktop;

public partial class MainWindow
{
    private const string AllCatalogPatches = "*";
    private const string CatalogPatchSeries = "7.X";
    private static readonly Version FirstVersion = new(0, 0, 0, 0);
    private CatalogDocument? catalog;
    private CatalogRow[] catalogRows = [];
    private string? selectedCatalogPackage;

    private void UpdateCatalog()
    {
        RefreshButton.ToolTip = catalog == null ? null : $"上次刷新 {catalog.CheckedAt:yyyy-MM-dd HH:mm}";
        ApplyCatalogFilter();
        UpdateDiffVersion();
    }

    private void FilterCatalog(object sender, TextChangedEventArgs e)
    {
        if (ready) ApplyCatalogFilter();
    }

    private void ApplyCatalogFilter()
    {
        var search = CatalogSearch.Text.Trim();
        catalogRows = catalog?.Packages
            .Where(package => $"{package.From} {package.To} {package.VersionView}".Contains(search, StringComparison.OrdinalIgnoreCase))
            .Select(package => new CatalogRow(package, FindLocalPatch(package, PatchDirectory), IsCurrentPatch(package)))
            .OrderByDescending(row => row.TargetVersion)
            .ThenByDescending(row => row.SourceVersion)
            .ToArray() ?? [];

        var patches = catalogRows.Select(row =>
            new PathTreeNode(row.TreePath, $"{row.Package.From} → {row.Package.To}", row.Package.Name, [], false, false))
            .ToArray();
        PathTreeNode[] nodes = catalogRows.Length == 0 ? [] :
            [new(AllCatalogPatches, "全部补丁", null, [], false, false),
             new(CatalogPatchSeries, CatalogPatchSeries, null, patches, true, true)];
        PathTreeView.SetItems(CatalogTree, nodes, search, compactDirectories: false);
        ShowCatalogRows();
    }

    private void CatalogTreeSelected(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (!ready || PathTreeView.IsRestoringSelection(CatalogTree) || e.NewValue is not PathTreeNode node) return;
        if (node.Payload is string package && catalogRows.FirstOrDefault(row => row.Package.Name == package) is { } row)
        {
            RevealCatalogRow(row);
            return;
        }
        ShowCatalogRows();
    }

    private void RevealCatalogRow(CatalogRow row)
    {
        selectedCatalogPackage = row.Package.Name;
        if (CatalogTree.SelectedItem is not PathTreeNode selected || selected.FullPath != row.TreePath)
            PathTreeView.RevealFile(CatalogTree, row.TreePath);
        ShowCatalogRows();
        CatalogGrid.ScrollIntoView(row);
    }

    private void ShowCatalogRows()
    {
        var sort = CatalogGrid.Items.SortDescriptions.ToArray();
        if (sort.Length == 0) sort = [new(nameof(CatalogRow.TargetVersion), ListSortDirection.Descending)];
        CatalogGrid.ItemsSource = catalogRows;
        using (CatalogGrid.Items.DeferRefresh())
        {
            CatalogGrid.Items.SortDescriptions.Clear();
            foreach (var order in sort) CatalogGrid.Items.SortDescriptions.Add(order);
        }
        foreach (var column in CatalogGrid.Columns)
            column.SortDirection = sort.Where(order => order.PropertyName == column.SortMemberPath)
                .Select(order => (ListSortDirection?)order.Direction).FirstOrDefault();
        var selected = catalogRows.FirstOrDefault(row => row.Package.Name == selectedCatalogPackage);
        CatalogGrid.SelectedItem = selected;
        if (selected != null && CatalogGrid.IsVisible) CatalogGrid.ScrollIntoView(selected);
        UpdateCatalogSelection();
    }

    private void CatalogSelected(object sender, SelectionChangedEventArgs e)
    {
        if (!ready || e.Source != CatalogGrid) return;
        if (CatalogGrid.SelectedItem is CatalogRow row) selectedCatalogPackage = row.Package.Name;
        UpdateCatalogSelection();
    }

    private void UpdateCatalogSelection()
    {
        var row = CatalogGrid.SelectedItem as CatalogRow;
        CatalogEmpty.Text = catalog == null ? "刷新官方目录或打开本地 ZIP。" : "没有匹配的补丁。";
        CatalogEmpty.Visibility = CatalogGrid.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (row == null && CatalogPartsPane.Visibility == Visibility.Visible)
        {
            catalogPartsHeight = CatalogPartsRow.Height.Value;
            CatalogPartsRow.MinHeight = 0;
            CatalogPartsRow.Height = new GridLength(0);
            CatalogPartsGap.Height = new GridLength(0);
        }
        else if (row != null && CatalogPartsPane.Visibility != Visibility.Visible)
        {
            CatalogPartsGap.Height = new GridLength(4);
            CatalogPartsRow.MinHeight = 114;
            CatalogPartsRow.Height = new GridLength(catalogPartsHeight);
        }
        CatalogPartsPane.Visibility = CatalogPartsSplitter.Visibility = row == null ? Visibility.Collapsed : Visibility.Visible;
        CatalogPartsEmpty.Text = row?.Package.Error ?? "该补丁没有 ZIP 分卷。";
        CatalogPartsEmpty.Visibility = row is { Files.Length: 0 } ? Visibility.Visible : Visibility.Collapsed;
        ViewCatalogPatchButton.IsEnabled = operation == null && row != null && (row.Paths != null || IsCurrentPatch(row.Package));
        DownloadButton.IsEnabled = operation == null && row?.Package is { Error: null, Files.Count: > 0 };
    }

    private double catalogPartsHeight = 238;

    private void ResizeCatalogPreview(object sender, SizeChangedEventArgs e) =>
        CatalogPartsRow.MaxHeight = Math.Max(114, e.NewSize.Height - CatalogPackagesRow.MinHeight - 4);

    private static string[]? FindLocalPatch(CatalogPackage package, string preferredRoot)
    {
        if (package.Error != null || package.Files.Count == 0 || !Regex.IsMatch(package.Name, @"^patch-[0-9.]+-[0-9.]+$"))
            return null;
        foreach (var root in new[] { preferredRoot, Path.Combine(preferredRoot, "v3"), DefaultPatchDirectory }.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var folder = Workspace.Within(root, package.Name);
            var paths = new List<string>(package.Files.Count);
            foreach (var file in package.Files)
            {
                if (string.IsNullOrEmpty(file.Name) || Path.GetFileName(file.Name) != file.Name
                    || !file.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) return null;
                var info = new FileInfo(Workspace.Within(folder, file.Name));
                if (!info.Exists || info.Length != file.Size) break;
                paths.Add(info.FullName);
            }
            if (paths.Count == package.Files.Count) return paths.ToArray();
        }
        return null;
    }
    private bool IsCurrentPatch(CatalogPackage package) => patch != null && patch.From == package.From && patch.To == package.To;

    private async void RefreshCatalog(object sender, RoutedEventArgs e) => await Work("正在查询官方补丁目录…", async token =>
    {
        catalog = await PatchCatalog.Refresh(Reporter(), token);
        UpdateCatalog();
    });
    private async void DownloadPatch(object sender, RoutedEventArgs e)
    {
        if (CatalogGrid.SelectedItem is not CatalogRow { Package: var package }) return;
        await Work("正在检查已下载的文件…", async token =>
        {
            var paths = await PatchCatalog.Download(package, Reporter(), token);
            await LoadPatchFiles(paths, token);
        });
    }
    private async void OpenCatalogPatch(object sender, RoutedEventArgs e)
    {
        if (CatalogGrid.SelectedItem is not CatalogRow row) return;
        if (row.Paths == null)
        {
            if (IsCurrentPatch(row.Package)) PatchNav.IsChecked = true;
            return;
        }

        var paths = row.Paths;
        await Work("正在校验已下载的 ZIP 分卷…", async token =>
        {
            foreach (var (path, file) in paths.Zip(row.Package.Files))
                if (!await Workspace.Matches(path, file.Size, file.Md5, token))
                    throw new InvalidDataException($"本地分卷 {file.Name} 校验失败，请重新下载。");
            await LoadPatchFiles(paths, token);
        });
    }

    private sealed record CatalogRow(CatalogPackage Package, string[]? Paths, bool IsCurrent)
    {
        public Version SourceVersion { get; } = ParseVersion(Package.From);
        public Version TargetVersion { get; } = ParseVersion(Package.To);
        // 构建号有五段。Version 只支持四段，最后一段单独参与数值比较。
        public (Version Version, int Revision) GameBuild => ParseBuild(GameBuildLabel);
        public decimal GameVersion => decimal.TryParse(GameVersionLabel, NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out var release) ? release : 0m;
        public string GameVersionLabel { get; } = ReadGameVersion(Package.VersionView);
        public string GameBuildLabel { get; } = ReadGameBuild(Package.VersionView);
        public string TreePath => $"{CatalogPatchSeries}/{Package.Name}";
        public long TotalSize => Package.Files.Sum(file => file.Size);
        public string LocalStatus => IsCurrent ? "已打开" : Paths != null ? "已下载" : "—";
        public CatalogFileRow[] Files { get; } = Package.Files.Select(file => new CatalogFileRow(file.Name, file.Size, file.Md5)).ToArray();

        private static Version ParseVersion(string version) => Version.TryParse(version, out var parsed) ? parsed : FirstVersion;

        private static string ReadGameVersion(string versionView)
        {
            var label = versionView[(versionView.LastIndexOf('_') + 1)..].Trim();
            return Version.TryParse(label, out var version) && version.Revision < 0 ? label : "—";
        }

        private static string ReadGameBuild(string versionView)
        {
            var label = versionView.Split('_', 2)[0].Trim();
            return ParseBuild(label).Version != FirstVersion ? label : "—";
        }

        private static (Version Version, int Revision) ParseBuild(string build)
        {
            var end = build.LastIndexOf('.');
            return end > 0 && int.TryParse(build.AsSpan(end + 1), out var revision) && revision >= 0 &&
                   Version.TryParse(build.AsSpan(0, end), out var version) && version.Revision >= 0
                ? (version, revision)
                : (FirstVersion, 0);
        }
    }

    private sealed record CatalogFileRow(string Name, long Size, string Md5)
    {
        public string SizeLabel => Workspace.Size(Size);
    }
}
