using System.IO;
using System.Windows.Controls;

namespace FFXIVPatchParser.Desktop;

internal static class WorkspaceQuickSources
{
    internal static bool Matches(string text, string query) => text.Contains(query, StringComparison.OrdinalIgnoreCase);

    internal static QuickSearch Tree(TreeView tree, bool lazyFileSystem = false)
    {
        // 搜索已经生成的目录数据；只在确认结果时展开对应的 WPF 容器。
        var roots = tree.ItemsSource as IReadOnlyList<PathTreeNode> ?? [];
        var loadedChildren = lazyFileSystem ? new Dictionary<PathTreeNode, PathTreeNode[]>() : null;
        if (loadedChildren != null) SnapshotDirectories(roots);
        return (query, token) => Enumerate(roots, [], query, token);

        void SnapshotDirectories(IReadOnlyList<PathTreeNode> nodes)
        {
            foreach (var directory in nodes.Where(node => node.IsDirectory))
            {
                // 磁盘目录展开时会在界面线程替换占位节点，后台搜索只读取本次快照。
                var children = directory.Children.ToArray();
                loadedChildren!.Add(directory, children);
                SnapshotDirectories(children);
            }
        }

        IEnumerable<QuickMatch> Enumerate(IReadOnlyList<PathTreeNode> nodes, List<int> trail, string query, CancellationToken token)
        {
            for (var i = 0; i < nodes.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                var node = nodes[i];
                trail.Add(i);
                if (node.Payload is not (null or DirectoryInfo))
                {
                    var path = node.Payload switch
                    {
                        SqPackModelLocation model => model.Path,
                        NamedModelEntry named => named.Path,
                        GameCharacterPartOption item => item.Path,
                        FileInfo file => file.FullName.Replace('\\', '/'),
                        _ => node.FullPath
                    };
                    if (Matches(node.Label, query) || Matches(path, query) || Matches(node.FullPath, query))
                    {
                        var positions = trail.ToArray();
                        yield return new(node.Label, path == node.Label ? "" : path, () =>
                        {
                            if (tree.ItemsSource == roots) PathTreeView.SelectItem(tree, positions);
                        });
                    }
                }
                if (node.IsDirectory)
                {
                    var children = loadedChildren == null ? node.Children : loadedChildren[node];
                    foreach (var match in Enumerate(children, trail, query, token)) yield return match;
                }
                trail.RemoveAt(trail.Count - 1);
            }
        }
    }

    internal static QuickSearch Rows<T>(IEnumerable<T> rows, Func<T, string> label, Func<T, string> detail, Action<T> select) =>
        Rows(rows, label, detail, row => { select(row); return Task.CompletedTask; });

    internal static QuickSearch Rows<T>(IEnumerable<T> rows, Func<T, string> label, Func<T, string> detail,
        Func<T, Task> select)
    {
        return Search;
        IEnumerable<QuickMatch> Search(string query, CancellationToken token)
        {
            foreach (var row in rows)
            {
                token.ThrowIfCancellationRequested();
                var name = label(row);
                var path = detail(row);
                if (Matches(name, query) || Matches(path, query)) yield return new(name, path, () => select(row));
            }
        }
    }

    internal static bool Accepts(string path, params ReadOnlySpan<string> extensions) =>
        path.StartsWith("sqpack:", StringComparison.OrdinalIgnoreCase) ||
        extensions.Contains(System.IO.Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);
}

public partial class SqPackBrowser
{
    internal Task OpenGameFilePathAsync(string input)
    {
        var file = FindGameFile(input, out var positions) ?? throw new FileNotFoundException("游戏目录中找不到此文件。", input);
        if (GameFileTree.IsVisible && PathTreeView.SelectItem(GameFileTree, positions)) return Task.CompletedTask;
        return OpenGameFileEditor(file);
    }

    private FileInfo? FindGameFile(string input, out List<int> positions) => FindGameEntry(input, out positions) as FileInfo;

    private FileSystemInfo? FindGameEntry(string input, out List<int> positions)
    {
        positions = [];
        if (game == null) throw new InvalidOperationException("请先连接游戏目录。");
        var root = Path.GetDirectoryName(game.SqPackPath)!;
        var path = Path.GetFullPath(input, root);
        var relative = Path.GetRelativePath(root, path);
        if (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar))
            throw new IOException("请输入游戏目录内的文件路径。");
        var nodes = GameFileTree.ItemsSource as IReadOnlyList<PathTreeNode> ?? [];
        while (nodes.Count > 0)
        {
            IReadOnlyList<PathTreeNode>? next = null;
            for (var index = 0; index < nodes.Count; index++)
            {
                var node = nodes[index];
                if (node.Payload is FileSystemInfo file && (path.Equals(file.FullName, StringComparison.OrdinalIgnoreCase) ||
                    node.CompactParents.Contains(path, StringComparer.OrdinalIgnoreCase)))
                {
                    positions.Add(index);
                    return file;
                }
                if (node.Payload is not DirectoryInfo dir ||
                    !path.StartsWith(dir.FullName + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
                positions.Add(index);
                LoadGameDirectory(root, node);
                next = node.Children;
                break;
            }
            nodes = next ?? [];
        }
        return null;
    }
}

public partial class SqPackFileTree
{
    private SqPackFileTreeIndex.Folder? displayedFolder;

    internal QuickSearch QuickFiles()
    {
        var folder = displayedFolder;
        return Start;

        IEnumerable<QuickMatch> Start(string query, CancellationToken token)
        {
            if (folder == null) return [];
            var current = folder;
            var locator = query.StartsWith("sqpack:", StringComparison.OrdinalIgnoreCase);
            var containerEnd = query.IndexOf('@');
            var container = locator ? query[7..(containerEnd < 0 ? query.Length : containerEnd)] : null;
            if (!locator && query.IndexOf('/') > 0)
            {
                // 已输入完整的目录段时，直接从最深的已知目录开始查找。
                var segments = query.Split('/');
                for (var i = 0; i < segments.Length - 1; i++)
                {
                    var child = current.Folders.Find(dir => dir.Name.Equals(segments[i], StringComparison.OrdinalIgnoreCase));
                    if (child == null) break;
                    current = child;
                }
            }
            return Search(current, query, container, token);
        }

        IEnumerable<QuickMatch> Search(SqPackFileTreeIndex.Folder current, string query, string? container, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            foreach (var file in current.Files)
            {
                token.ThrowIfCancellationRequested();
                var entry = file.Entry;
                // 未命名条目可通过地址查找，普通路径查询无需为每个哈希构造字符串。
                if (entry.KnownPath == null && query.Length > 0 && container == null) continue;
                if (container != null && !entry.Container.StartsWith(container, StringComparison.OrdinalIgnoreCase)) continue;
                var path = container == null ? entry.Path : entry.Locator;
                if (!WorkspaceQuickSources.Matches(path, query)) continue;
                var label = path[(path.LastIndexOf('/') + 1)..];
                yield return new(label, label == path ? current.Path : path, () =>
                {
                    if (displayedFolder != folder || DirectoryTree.ItemsSource is not Node[] items) return;
                    selected = entry;
                    selectedDirectory = null;
                    selectedFolder = current.Path;
                    ExpandAncestors(current.Path);
                    RevealFile(folder!, items, entry);
                    FileSelected?.Invoke(entry);
                });
            }
            foreach (var child in current.Folders)
                foreach (var match in Search(child, query, container, token)) yield return match;
        }
    }
}

public partial class UldBrowser
{
    internal Task QuickOpenPathAsync(string path)
    {
        if (!path.Contains('/')) path = "ui/uld/" + path;
        if (!path.EndsWith(".uld", StringComparison.OrdinalIgnoreCase)) path += ".uld";
        return OpenUldAsync(path, retry: file == null);
    }
}

public partial class IconBrowser
{
    internal QuickSearch QuickIcons() => WorkspaceQuickSources.Rows((icons ?? []).Skip(firstMatch).Take(matchCount),
        item => item.Id.ToString("D6"), item => item.Path, item => TextureRequested?.Invoke(item.Path) ?? Task.CompletedTask);
}

public partial class ResearchTablePanel
{
    internal QuickSearch QuickTables() => WorkspaceQuickSources.Rows(TableChoices.Items.OfType<Choice>().ToArray(),
        item => item.Title, _ => "", item => { TableChoices.SelectedItem = item; DirectoryScroll.Reveal(TableChoices, item); });
}

public partial class ModelPreview
{
    internal QuickSearch QuickAppearances()
    {
        if (NpcPickerTab.IsChecked == true)
            return WorkspaceQuickSources.Rows(NpcAppearanceChoice.ItemsSource as IEnumerable<NpcChoice> ?? [],
                item => item.Label, item => item.Preset.Code, item => NpcAppearanceChoice.SelectedItem = item);
        return WorkspaceQuickSources.Rows(CharacterRace.Items.OfType<RaceChoice>().Where(item => item.Code != null).ToArray(),
            item => item.Label, item => item.Code!, item => CharacterRace.SelectedItem = item);
    }
}
