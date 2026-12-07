using System.Windows;
using System.Windows.Controls;

namespace FFXIVPatchParser.Desktop;

public partial class BenchmarkResourceDiffView : UserControl
{
    private LocalGameSource? baseline, benchmark;
    private SqPackPage page = SqPackPage.Files;
    private IReadOnlyList<BenchmarkResourceGroup> groups = [];
    private IReadOnlyList<BenchmarkAssetDiff> rows = [];
    private readonly Dictionary<string, IReadOnlyList<BenchmarkAssetDiff>> cache = [];
    private readonly Dictionary<SqPackPage, (string Group, string Filter)> saved = [];
    private CancellationTokenSource? listRequest, treeRequest;
    private readonly HashSet<Task> work = [];
    private bool changing;

    private sealed class PreviewPane
    {
        public Grid Host { get; } = new();
        public TextBlock Details { get; } = new() { Style = (Style)Application.Current.FindResource("WorkspaceEmptyNotice") };
        public TexturePreview? Texture;
        public ModelPreview? Model;
        public AudioPreview? Audio;
        public BenchmarkAssetDiff? Row;
        public string? Group;
        public CancellationTokenSource? Request;

        internal PreviewPane() => Host.Children.Add(Details);

        internal T Show<T>(ref T? field, Func<T> create) where T : FrameworkElement
        {
            if (field == null)
            {
                field = create();
                Host.Children.Insert(0, field);
            }
            field.Visibility = Visibility.Visible;
            return field;
        }

        internal void Clear()
        {
            Request?.Cancel();
            Texture?.SetImage(null);
            Model?.SetSource(null);
            Audio?.SetSource(null);
            foreach (FrameworkElement child in Host.Children)
                if (child != Details) child.Visibility = Visibility.Collapsed;
            Details.Text = "";
            Row = null;
        }
    }

    private readonly Dictionary<SqPackPage, PreviewPane> panes = [];
    private PreviewPane CurrentPane()
    {
        if (panes.TryGetValue(page, out var pane)) return pane;
        panes[page] = pane = new();
        Previews.Children.Add(pane.Host);
        return pane;
    }

    public BenchmarkResourceDiffView() => InitializeComponent();
    public FrameworkElement DirectoryPane => DirectoryGrid;
    public TreeView ResourceTree => AssetTree;
    public TextBox SearchBox => Filter;

    private async void Track(Task task)
    {
        work.Add(task);
        try { await task; }
        catch (OperationCanceledException) { }
        finally { work.Remove(task); }
    }

    public void SetSources(LocalGameSource? before, LocalGameSource? after)
    {
        if (ReferenceEquals(before, baseline) && ReferenceEquals(after, benchmark)) return;
        listRequest?.Cancel();
        listRequest = null;
        treeRequest?.Cancel();
        foreach (var pane in panes.Values) pane.Clear();
        Previews.Children.Clear();
        panes.Clear();
        baseline = before;
        benchmark = after;
        cache.Clear();
        saved.Clear();
        rows = [];
        groups = [];
        GroupBox.ItemsSource = null;
        PathTreeView.Reset(AssetTree);
        Filter.Clear();
        if (before == null || after == null) Notice.Text = "请在设置中连接国服与 Benchmark 目录。";
        else if (IsVisible) EnsureGroups();
    }

    public async Task StopAsync()
    {
        SetSources(null, null);
        try { await Task.WhenAll(work.ToArray()); }
        catch (OperationCanceledException) { }
    }

    private void EnsureGroups()
    {
        if (groups.Count != 0 || listRequest != null || baseline == null || benchmark == null) return;
        var owner = new CancellationTokenSource();
        listRequest = owner;
        Track(LoadGroups(baseline, benchmark, owner));
    }

    private async Task LoadGroups(LocalGameSource before, LocalGameSource after, CancellationTokenSource owner)
    {
        using (owner)
        try
        {
            Notice.Text = "正在读取两个构建的目录…";
            var available = await Task.Run(() => BenchmarkResourceDiff.Groups(before, after, owner.Token), owner.Token);
            owner.Token.ThrowIfCancellationRequested();
            groups = available;
            ConfigureGroups();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        { if (!owner.IsCancellationRequested) Notice.Text = ex.Message; }
        finally { if (listRequest == owner) listRequest = null; }
    }

    public void ShowPage(SqPackPage next)
    {
        if (page == next) { EnsureGroups(); return; }
        if (GroupBox.SelectedItem is BenchmarkResourceGroup group) saved[page] = (group.Name, Filter.Text);
        PathTreeView.SwitchCatalogue(AssetTree, (int)page, (int)next);
        if (panes.TryGetValue(page, out var previous)) previous.Host.Visibility = Visibility.Collapsed;
        page = next;
        CurrentPane().Host.Visibility = Visibility.Visible;
        if (groups.Count != 0) ConfigureGroups();
        else EnsureGroups();
    }

    private void ConfigureGroups()
    {
        changing = true;
        try
        {
            var state = saved.GetValueOrDefault(page);
            var available = groups.Where(g => !g.IsGame || page == SqPackPage.Files).ToArray();
            var preferred = page switch
            {
                SqPackPage.PatchImages => "SqPack/ffxiv/ui",
                SqPackPage.PatchModels => "SqPack/ffxiv/chara",
                SqPackPage.PatchAudio => "SqPack/ffxiv/sound",
                _ => "game"
            };
            GroupBox.ItemsSource = available;
            GroupBox.SelectedItem = available.FirstOrDefault(g => g.Name == (state.Group ?? preferred)) ?? available.FirstOrDefault();
            Filter.Text = state.Filter ?? "";
        }
        finally { changing = false; }
        StartGroup();
    }

    private void GroupChanged(object sender, SelectionChangedEventArgs e) { if (!changing) StartGroup(); }

    private void StartGroup()
    {
        listRequest?.Cancel();
        treeRequest?.Cancel();
        rows = [];
        AssetTree.ItemsSource = null;
        if (GroupBox.SelectedItem is not BenchmarkResourceGroup group || baseline == null || benchmark == null) return;
        var pane = CurrentPane();
        if (pane.Group != group.Name)
        {
            pane.Clear();
            pane.Group = group.Name;
        }
        if (cache.TryGetValue(group.Name, out var found))
        {
            rows = found;
            BuildTree();
            return;
        }
        Notice.Text = "正在比较 " + group.Name + "…";
        var owner = new CancellationTokenSource();
        listRequest = owner;
        Track(LoadGroup(baseline, benchmark, group, owner));
    }

    private async Task LoadGroup(LocalGameSource before, LocalGameSource after, BenchmarkResourceGroup group, CancellationTokenSource owner)
    {
        using (owner)
        try
        {
            var changes = await Task.Run(() => BenchmarkResourceDiff.Read(before, after, group, owner.Token), owner.Token);
            owner.Token.ThrowIfCancellationRequested();
            rows = cache[group.Name] = changes;
            BuildTree();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        { if (!owner.IsCancellationRequested) Notice.Text = ex.Message; }
        finally { if (listRequest == owner) listRequest = null; }
    }

    private void FilterChanged(object sender, TextChangedEventArgs e)
    { if (!changing && rows.Count > 0) BuildTree(); }

    private void BuildTree()
    {
        treeRequest?.Cancel();
        var owner = new CancellationTokenSource();
        treeRequest = owner;
        Track(UpdateTree(rows, page, Filter.Text, owner));
    }

    private async Task UpdateTree(IReadOnlyList<BenchmarkAssetDiff> changes, SqPackPage current, string filter, CancellationTokenSource owner)
    {
        using (owner)
        try
        {
            var kind = current switch
            {
                SqPackPage.PatchModels => BenchmarkAssetKind.Model, SqPackPage.PatchAudio => BenchmarkAssetKind.Audio,
                SqPackPage.PatchImages => BenchmarkAssetKind.Image, _ => BenchmarkAssetKind.File
            };
            var tree = await Task.Run(() => PathTree.Build(changes.Where(r => kind == BenchmarkAssetKind.File || r.Kind == kind),
                r => r.TreePath, filter, token: owner.Token), owner.Token);
            owner.Token.ThrowIfCancellationRequested();
            PathTreeView.SetItems(AssetTree, tree, filter);
            Notice.Text = tree.Count == 0 ? "此目录没有匹配的差异。" : "";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        { if (!owner.IsCancellationRequested) Notice.Text = ex.Message; }
        finally { if (treeRequest == owner) treeRequest = null; }
    }


    private void SelectionChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (e.NewValue is not PathTreeNode node || benchmark == null) return;
        var pane = CurrentPane();
        if (node.Payload is not BenchmarkAssetDiff row) { pane.Clear(); return; }
        if (pane.Row == row) return;
        pane.Clear();
        pane.Row = row;
        if (row.Change != BenchmarkAssetChange.Added || row.Kind == BenchmarkAssetKind.File || row.Target == null)
        {
            pane.Details.Text = row.ChangeLabel + " · " + row.Path;
            return;
        }
        var owner = new CancellationTokenSource();
        pane.Request = owner;
        Track(Preview(pane, benchmark, row, owner));
    }

    private async Task Preview(PreviewPane pane, LocalGameSource source, BenchmarkAssetDiff row, CancellationTokenSource owner)
    {
        using (owner)
        try
        {
            pane.Details.Text = "正在读取 " + row.Path + "…";
            var info = await Task.Run(() => source.ReadFileSystemFile(row.Target!.Value, 8, owner.Token), owner.Token);
            owner.Token.ThrowIfCancellationRequested();
            switch (row.Kind)
            {
                case BenchmarkAssetKind.Image:
                    var bitmap = await Task.Run(() => SqPackBrowser.CreateBitmap(source.ReadTexture(info.Path)), owner.Token);
                    owner.Token.ThrowIfCancellationRequested();
                    pane.Show(ref pane.Texture, () => new TexturePreview { ShowChannelChoices = true }).SetImage(bitmap, row.Path);
                    break;
                case BenchmarkAssetKind.Model:
                    var model = pane.Show(ref pane.Model, () => new ModelPreview { ShowBrowser = false });
                    model.SetSource(source);
                    await model.OpenIndexedFileAsync(info.Path);
                    break;
                case BenchmarkAssetKind.Audio:
                    var audio = pane.Show(ref pane.Audio, () => new AudioPreview { ShowBrowser = false });
                    audio.SetSource(source);
                    await audio.OpenAsync(info.Path);
                    break;
            }
            owner.Token.ThrowIfCancellationRequested();
            pane.Details.Text = "";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        { if (!owner.IsCancellationRequested) pane.Details.Text = ex.Message; }
        finally { if (pane.Request == owner) pane.Request = null; }
    }
}
