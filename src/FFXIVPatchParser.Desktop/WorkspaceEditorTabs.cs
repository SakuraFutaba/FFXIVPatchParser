using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace FFXIVPatchParser.Desktop;

internal sealed record WorkspaceEditorDocument(string Key, string Title, string Location, Func<Task> OpenAsync);
internal sealed record ClosedWorkspaceEditor(string Key, Func<bool> CanReopen, Func<Task> ReopenAsync);

// 每一类目录有自己的编辑器组。资源加载器负责取消过期请求，标签组负责切换和恢复视图状态。
internal sealed class WorkspaceEditorTabs(string group, Action clear, bool single = false)
{
    private sealed record Entry(string Key, string Title, string Location, Func<Task> Load, Func<Action?>? Capture)
    {
        internal Action? Restore { get; set; }
    }

    private readonly TableTabCollection<Entry> items = new();
    private string? current;
    private int sourceVersion, revision;
    private bool ready;
    internal event Action? Changed;
    internal event Action? ExistingTabActivating;
    internal event Action<WorkspaceEditorDocument>? Opened;
    internal event Action<ClosedWorkspaceEditor>? Closed;

    internal Task OpenAsync(string key, string title, Func<Task> load, Func<Action?>? capture = null, bool refresh = false,
        string? location = null, bool preserveBackgroundPreview = false)
    {
        if (IsCurrent(key) && !refresh) return Task.CompletedTask;
        var entry = items.State(key);
        if (entry == null || refresh || entry.Title != title) entry = new Entry(key, title, location ?? key, load, capture);
        return ActivateAsync(entry, preserveBackgroundPreview && current != null && items.Preview != null && !IsCurrent(items.Preview));
    }

    private async Task ActivateAsync(Entry entry, bool preserveBackgroundPreview = false)
    {
        if (ready && current != null && items.State(current) is { } old && items.Preview != current)
            old.Restore = old.Capture?.Invoke();
        if (single) items.Clear();
        if (preserveBackgroundPreview && !single) items.RestorePinned(entry.Key, items.Count, entry);
        else items.Open(entry.Key);
        if (single) items.Pin(entry.Key);
        items[entry.Key] = entry;
        current = entry.Key;
        ready = false;
        var activeRevision = ++revision;
        var version = sourceVersion;
        // 快速打开只保存加载入口。显式关闭另存视图，用于恢复关闭的标签。
        var (key, title, location, load, capture) = entry;
        Opened?.Invoke(new(group + "/" + key, title, location, () => version == sourceVersion
            ? OpenAsync(key, title, load, capture, location: location) : Task.CompletedTask));
        Changed?.Invoke();
        await load();
        if (revision == activeRevision)
        {
            ready = true;
            entry.Restore?.Invoke();
        }
    }

    internal void SuspendView()
    {
        if (ready && current != null && items.State(current) is { } entry) entry.Restore = entry.Capture?.Invoke();
        ready = false;
        revision++;
    }

    internal async Task ResumeViewAsync()
    {
        if (current == null || items.State(current) is not { } entry) return;
        var activeRevision = ++revision;
        await entry.Load();
        if (activeRevision != revision) return;
        ready = true;
        entry.Restore?.Invoke();
    }

    internal void Deactivate()
    {
        if (current == null) return;
        if (ready && items.State(current) is { } entry) entry.Restore = entry.Capture?.Invoke();
        current = null;
        revision++;
        clear();
        Changed?.Invoke();
    }

    internal bool IsCurrent(string key) => string.Equals(current, key, StringComparison.OrdinalIgnoreCase);
    internal bool HasDocuments => items.Count > 0;

    internal void PinCurrent()
    {
        if (current != null && items.Pin(current)) Changed?.Invoke();
    }

    internal void BindPin(FrameworkElement directory, Func<DependencyObject?, bool> isDocument)
    {
        directory.AddHandler(UIElement.PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler((_, e) =>
        {
            if (e.ClickCount == 2 && isDocument(e.OriginalSource as DependencyObject)) PinCurrent();
        }), true);
    }

    internal Task CloseCurrentAsync() => current == null ? Task.CompletedTask : CloseAsync(current);

    private async Task CloseAsync(string key)
    {
        var entry = items.State(key);
        if (ready && IsCurrent(key) && entry != null) entry.Restore = entry.Capture?.Invoke();
        var index = items.Close(key);
        if (index < 0) return;
        if (entry != null)
        {
            var version = sourceVersion;
            bool CanReopen() => version == sourceVersion && !items.Contains(key);
            Closed?.Invoke(new(group + "/" + key, CanReopen, async () =>
            {
                if (!CanReopen()) return;
                if (!single) items.RestorePinned(key, index, entry);
                await ActivateAsync(entry);
            }));
        }
        if (IsCurrent(key))
        {
            current = null;
            ++revision;
            if (items.Count > 0)
            {
                var neighbor = items.Names.ElementAt(Math.Min(index, items.Count - 1));
                await ActivateAsync(items.State(neighbor)!);
                return;
            }
            clear();
        }
        Changed?.Invoke();
    }

    internal void Render(Panel host, bool startsAtEditorEdge = true, Action? showGroup = null) =>
        TableTabs.Render(host, items.Names, showGroup == null ? current : null, items.Preview,
        async key =>
        {
            showGroup?.Invoke();
            if (!IsCurrent(key) && items.State(key) is { } entry)
            {
                ExistingTabActivating?.Invoke();
                await ActivateAsync(entry);
            }
        },
        key => { if (items.Pin(key)) Changed?.Invoke(); }, async key => await CloseAsync(key),
        key => items.State(key)!.Title,
        (key, target, after) => { if (items.Move(key, target, after)) Changed?.Invoke(); }, startsAtEditorEdge);

    internal void Reset()
    {
        ++sourceVersion;
        ++revision;
        current = null;
        items.Clear();
        Changed?.Invoke();
    }
}
