using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace FFXIVPatchParser.Desktop;

public partial class MainWindow
{
    private sealed record ToolbarPlacement(FrameworkElement Element, Panel Parent, int Index, Thickness Margin);
    private readonly List<ToolbarPlacement> toolbarPlacements = [];
    private readonly Dictionary<RadioButton, List<WorkspaceEditorDocument>> recentWorkspaceFiles = [];
    private WorkspaceEditorTabs patchGameEditors = null!;
    private FrameworkElement? directoryPane;
    private Grid? directoryLayout;
    private ColumnDefinition? directoryColumn;
    private ColumnDefinition? directoryGutter;
    private GridSplitter? directorySplitter;
    private bool directorySplitterFocusable;
    private GridLength? directoryDragStartWidth;
    private double directoryWidth = 288;
    private bool directoryCollapsed;
    private bool workspaceRefreshPending;
    private const double DirectoryMinWidth = 240, DirectoryMaxWidth = 408, SplitterWidth = 4, PreviewInset = 8;

    private RadioButton WorkspaceCategory => activeNavigation switch
    {
        var page when page == LocalFilesNav => LocalGameFilesTab.IsChecked == true ? LocalGameFilesTab : LocalAssetFilesTab,
        var page when page == LocalCodeNav => CodeTab(SelectedCodeMode),
        var page when page == PatchNav => PatchAssetsTab.IsChecked == true ? PatchAssetsTab : PatchGameFilesTab,
        var page when page == SqPackNav => ResearchTablePageTab.IsChecked == true ? ResearchTablePageTab : NativeTablePageTab,
        var page when page == LocalImagesNav => UldPageTab.IsChecked == true ? UldPageTab : IconPageTab.IsChecked == true ? IconPageTab : TexturePageTab,
        var page when page == LocalModelsNav && CharacterPageTab.IsChecked == true => CharacterPageTab,
        _ => activeNavigation ?? PatchNav
    };

    private IEnumerable<WorkspaceEditorDocument> WorkspaceRecentFiles => recentWorkspaceFiles.GetValueOrDefault(WorkspaceCategory) ?? [];

    private void InitializeWorkspace()
    {
        patchGameEditors = new("PatchGame", () =>
        {
            PathTreeView.ClearSelection(ResourcesTree);
            ResourceHexView.SelectResource(null);
        });
        patchGameEditors.Changed += QueueWorkspaceRefresh;
        patchGameEditors.Opened += RememberWorkspaceDocument;
        patchGameEditors.Closed += closed => RememberClosedEditor(PatchNav, PatchGameFilesTab, closed);
        patchGameEditors.BindPin(ResourcesTree, hit => SqPackBrowser.FindAncestor<TreeViewItem>(hit)?.DataContext is PathTreeNode { Payload: PatchResource });
        SqPackView.EditorDocumentOpened += RememberWorkspaceDocument;
        SqPackView.EditorClosed += RememberClosedSqPackEditor;
        SqPackView.EditorTabsChanged += QueueWorkspaceRefresh;
        PatchAssets.EditorDocumentOpened += RememberWorkspaceDocument;
        PatchAssets.EditorClosed += closed => RememberClosedEditor(PatchNav, PatchAssetsTab, closed);
        PatchAssets.EditorTabsChanged += QueueWorkspaceRefresh;
        foreach (var preview in new FrameworkElement[] { SqPackView.FileTexturePreview, SqPackView.FileModelPreview,
                     SqPackView.FileAudioPreview, SqPackView.FileMapPreview, SqPackView.TablesPanel, SqPackView.GameImagePreview,
                     SqPackView.GameHexToolbar, SqPackView.FileHexNavigation, SqPackView.GameFunctionsView })
            preview.IsVisibleChanged += (_, _) => QueueWorkspaceRefresh();
        foreach (var preview in new[] { SqPackView.LocalModelsPanel, SqPackView.FileModelPreview, SqPackView.PatchModelPreview })
        {
            if (preview.FindName("ModelPath") is FrameworkElement path) path.Visibility = Visibility.Collapsed;
            if (preview.FindName("LoadButton") is FrameworkElement load) load.Visibility = Visibility.Collapsed;
            preview.ModelPathToolbar.Margin = default;
        }
        SqPackView.LocalAudioPanel.PathInput.Visibility = Visibility.Collapsed;
        EditorBar.SizeChanged += (_, _) => FitWorkspaceActions();
        Loaded += (_, _) => RefreshWorkspaceLayout();
    }

    private void RememberWorkspaceDocument(WorkspaceEditorDocument document)
    {
        if (!recentWorkspaceFiles.TryGetValue(WorkspaceCategory, out var documents))
            recentWorkspaceFiles[WorkspaceCategory] = documents = [];
        documents.RemoveAll(item => item.Key.Equals(document.Key, StringComparison.OrdinalIgnoreCase));
        documents.Insert(0, document);
        if (documents.Count > 30) documents.RemoveAt(30);
    }

    private void ClearWorkspaceRecent(bool patchSource)
    {
        ForgetClosedEditors(patchSource);
        var patchCategories = new[] { PatchGameFilesTab, PatchAssetsTab, PatchCodeNav, DiffNav, PatchImagesNav, PatchModelsNav, PatchAudioNav };
        foreach (var category in recentWorkspaceFiles.Keys.Where(category => patchCategories.Contains(category) == patchSource).ToArray())
            recentWorkspaceFiles.Remove(category);
        WorkspaceInput.Dismiss();
    }

    private void QueueWorkspaceRefresh()
    {
        if (workspaceRefreshPending) return;
        workspaceRefreshPending = true;
        _ = Dispatcher.InvokeAsync(() =>
        {
            workspaceRefreshPending = false;
            RefreshWorkspaceLayout();
        }, DispatcherPriority.Loaded);
    }

    private void RefreshWorkspaceLayout()
    {
        if (!ready || patchGameEditors == null) return;
        var (pane, actions) = GetWorkspacePane();
        if (!ReferenceEquals(pane, directoryPane))
        {
            SetWorkspaceDirectoryCollapsed(false);
            if (directoryPane != null) directoryPane.SizeChanged -= DirectoryPaneChanged;
            directoryPane = pane;
            if (pane != null) pane.SizeChanged += DirectoryPaneChanged;
            UseWorkspaceDirectory(pane);
        }
        var diff = activeNavigation == DiffNav;
        var catalogPage = activeNavigation == CatalogNav;
        EditorBar.Visibility = catalogPage ? Visibility.Collapsed : Visibility.Visible;
        ApplyWorkspaceInsets();
        UpdateWorkspaceEdge();
        ShowWorkspaceActions(actions);
        PlaceMediaScanButton();
        var onlyNativeTabs = WorkspaceCategory == NativeTablePageTab && !SqPackView.HasResearchEditorTabs;
        NativeHeaderColumn.Width = activeNavigation == SqPackNav ? GridLength.Auto : new GridLength(0);
        // 只显示原生表时，让标签占满预览栏。
        Grid.SetColumnSpan(LocalTableHeader, onlyNativeTabs ? 2 : 1);
        FitWorkspaceActions();
        LocalTableHeader.Visibility = activeNavigation == SqPackNav ? Visibility.Visible : Visibility.Collapsed;
        DiffTableHeader.Visibility = diff ? Visibility.Visible : Visibility.Collapsed;
        MediaEditorHeader.Visibility = !diff && !onlyNativeTabs && activeNavigation != CatalogNav && activeNavigation != SettingsNav &&
            activeNavigation != PatchCodeNav && !IsBenchmarkResourcePage(activeNavigation)
            ? Visibility.Visible : Visibility.Collapsed;
        if (MediaEditorHeader.Visibility == Visibility.Visible)
        {
            if (activeNavigation == PatchNav)
            {
                if (PatchAssetsTab.IsChecked == true) PatchAssets.RenderEditorTabs(MediaEditorTabStrip);
                else patchGameEditors.Render(MediaEditorTabStrip);
            }
            else SqPackView.RenderEditorTabs(MediaEditorTabStrip,
                startsAtEditorEdge: activeNavigation != SqPackNav || SqPackView.LocalTableTabStrip.Children.Count == 0,
                showResearch: () => ResearchTablePageTab.IsChecked = true);
        }
        UpdateDirectoryHeader();
        WorkspaceFrame.Visibility = EditorTabWell.Visibility = pane != null && !catalogPage ? Visibility.Visible : Visibility.Collapsed;
        RefreshWorkspaceQuickInput();
    }

    private (FrameworkElement? Pane, FrameworkElement?[] Actions) GetWorkspacePane()
    {
        var view = SqPackView;
        if (activeNavigation == CatalogNav)
            return (CatalogTree, []);
        if (activeNavigation == PatchCodeNav)
            return (PatchFunctions.DirectoryPane, [PatchFunctions.Actions, PatchFunctions.CancelButton]);
        if (IsBenchmarkResourcePage(activeNavigation)) return (BenchmarkResources.DirectoryPane, []);
        if (activeNavigation == PatchNav)
            return PatchAssetsTab.IsChecked == true ? (PatchAssets.AssetsTree, [Part(PatchAssets)])
                : (ResourcesTree, [Part(ResourceHexView), Part(ResourceHexView, "WorkspaceOffsets")]);
        if (activeNavigation == DiffNav) return (SheetsList, [DiffActions]);
        if (activeNavigation == LocalCodeNav)
            return (SelectedCodeMode switch
            {
                LocalCodeMode.Types => view.ClientTypeDirectory,
                LocalCodeMode.Signatures => view.GameSignaturesDirectoryHost,
                _ => view.GameFunctionsDirectoryHost
            }, [view.ExecutableWorkspaceActions]);
        if (activeNavigation == LocalFilesNav)
        {
            if (LocalGameFilesTab.IsChecked == true)
                return (view.GameDirectoryPane,
                    [view.ExecutableWorkspaceActions, view.SwitchGamePreviewButton, VisiblePart(view.GameImagePreview, "Actions"),
                    view.GameHexToolbar.Visibility == Visibility.Visible ? view.GameHexToolbar : null]);
            return (view.FileTree, [view.FileWorkspaceActions,
                VisiblePart(view.FileTexturePreview, "Actions"), VisiblePart(view.FileModelPreview, "ResetButton"),
                VisiblePart(view.FileMapPreview),
                view.TablesPanel.Visibility == Visibility.Visible ? view.TableWorkspaceActions : null,
                view.FileHexNavigation.Visibility == Visibility.Visible ? view.FileHexNavigation : null]);
        }
        if (activeNavigation == SqPackNav)
            return ResearchTablePageTab.IsChecked == true
                ? (view.ResearchTablesPanel.TableChoices, [view.ResearchTablesPanel.ClearColumnFiltersButton,
                    view.ResearchTablesPanel.ResearchLinesButton, view.ResearchTablesPanel.FitResearchColumnsButton])
                : (view.TablesList, [view.TableWorkspaceActions]);
        if (activeNavigation == LocalImagesNav)
        {
            if (IconPageTab.IsChecked == true) return (view.LocalIconBrowser.Filters, []);
            if (UldPageTab.IsChecked == true) return (view.LocalUldBrowser.UldDirectory, [Part(view.LocalUldBrowser)]);
            return (view.LocalImageTreePanel, []);
        }
        if (activeNavigation == LocalModelsNav)
            return CharacterPageTab.IsChecked == true ? (view.LocalCharacterPanel.CharacterSidebar, [Part(view.LocalCharacterPanel, "ResetButton")])
                : (view.LocalModelsPanel.Browser, [Part(view.LocalModelsPanel, "CatalogueOptions"), Part(view.LocalModelsPanel, "ResetButton")]);
        if (activeNavigation == LocalMapsNav) return (view.LocalMapsPanel.MapBrowserPanel, [Part(view.LocalMapsPanel)]);
        if (activeNavigation == LocalAudioNav) return (view.LocalAudioPanel.Browser, []);
        if (activeNavigation == PatchImagesNav) return (view.PatchImagesList, []);
        if (activeNavigation == PatchModelsNav) return (view.PatchModelsList, [Part(view.PatchModelPreview, "ResetButton")]);
        if (activeNavigation == PatchAudioNav) return (view.PatchAudioList, []);
        return (null, []);

        static FrameworkElement? Part(FrameworkElement owner, string name = "WorkspaceActions") => owner.FindName(name) as FrameworkElement;
        static FrameworkElement? VisiblePart(FrameworkElement owner, string name = "WorkspaceActions") =>
            owner.Visibility == Visibility.Visible ? Part(owner, name) : null;
    }

    private void DirectoryPaneChanged(object sender, SizeChangedEventArgs e) => UpdateWorkspaceEdge();

    private void ApplyWorkspaceInsets()
    {
        var flushPreview = activeNavigation == PatchCodeNav || IsBenchmarkResourcePage(activeNavigation) || activeNavigation == CatalogNav || activeNavigation == DiffNav || activeNavigation == SqPackNav || activeNavigation == LocalCodeNav || activeNavigation == PatchImagesNav ||
                           activeNavigation == LocalImagesNav || activeNavigation == LocalModelsNav || activeNavigation == LocalMapsNav ||
                           activeNavigation == PatchModelsNav || activeNavigation == LocalAudioNav || activeNavigation == PatchAudioNav ||
                           activeNavigation == LocalFilesNav && (SqPackView.FileModelPreview.IsVisible || SqPackView.FileMapPreview.IsVisible ||
                                                                 SqPackView.GameFunctionsView.IsVisible);
        var inset = activeNavigation == CatalogNav ? 0 : flushPreview ? WorkspaceFrame.BorderThickness.Left : PreviewInset;
        var headerGap = flushPreview ? 0 : 4;
        if (directoryGutter != null) directoryGutter.Width = new GridLength((directoryCollapsed ? 0 : SplitterWidth) + inset);
        WorkspaceLayout.Margin = new Thickness(4, 0, PreviewInset + inset, 8);
        WorkspaceFrame.Margin = EditorTabWell.Margin = new Thickness(0, 0, -inset, 0);
        EditorBar.Margin = new Thickness(0, 0, PreviewInset - inset, headerGap);
        DirectoryBar.Margin = new Thickness(0, 0, 4, headerGap);
        // 标题下的标签和地图表头使用同一基线，不随右侧预览是否贴边而移动。
        DirectoryModes.Margin = new Thickness(4, 4 - headerGap, 4, 0);
        WorkspacePreviewBottomInset.Height = new GridLength(inset);
    }

    private void UseWorkspaceDirectory(FrameworkElement? pane)
    {
        WorkspaceSplitterHandle.CancelDrag();
        directoryLayout = null;
        directoryColumn = null;
        directoryGutter = null;
        if (directorySplitter != null) directorySplitter.Focusable = directorySplitterFocusable;
        directorySplitter = null;
        for (var parent = pane?.Parent as FrameworkElement; parent != null; parent = parent.Parent as FrameworkElement)
        {
            if (parent is not Grid grid || grid.ColumnDefinitions.Count < 3 ||
                grid.Children.OfType<GridSplitter>().FirstOrDefault(splitter => Grid.GetColumn(splitter) == 1) is not { } splitter)
                continue;
            directoryLayout = grid;
            directoryColumn = grid.ColumnDefinitions[0];
            directoryColumn.MinWidth = DirectoryMinWidth;
            directoryColumn.MaxWidth = DirectoryMaxWidth;
            directoryColumn.Width = new GridLength(directoryWidth);
            directoryGutter = grid.ColumnDefinitions[1];
            directorySplitter = splitter;
            directorySplitterFocusable = splitter.Focusable;
            splitter.Focusable = false;
            splitter.Width = SplitterWidth;
            splitter.HorizontalAlignment = HorizontalAlignment.Left;
            break;
        }
    }

    private void UpdateWorkspaceEdge()
    {
        if (directoryColumn?.Width is { IsAbsolute: true, Value: > 0 } width)
            directoryWidth = Math.Clamp(width.Value, DirectoryMinWidth, DirectoryMaxWidth);
        DirectoryHeaderColumn.Width = new GridLength(directoryCollapsed ? 0 : directoryPane == null ? 240 : directoryWidth + SplitterWidth);
    }

    // 可见的拖动区属于整个工作区，各页内的 GridSplitter 负责计算实际列宽。
    private void WorkspaceSplitterDragStarted(object sender, DragStartedEventArgs e)
    {
        directoryDragStartWidth = directoryColumn?.Width;
        directorySplitter?.RaiseEvent(new DragStartedEventArgs(e.HorizontalOffset, e.VerticalOffset)
        { RoutedEvent = Thumb.DragStartedEvent });
    }

    private void WorkspaceSplitterDragDelta(object sender, DragDeltaEventArgs e)
    {
        directorySplitter?.RaiseEvent(new DragDeltaEventArgs(e.HorizontalChange, e.VerticalChange)
        { RoutedEvent = Thumb.DragDeltaEvent });
        UpdateWorkspaceEdge();
    }

    private void WorkspaceSplitterDragCompleted(object sender, DragCompletedEventArgs e)
    {
        directorySplitter?.RaiseEvent(new DragCompletedEventArgs(e.HorizontalChange, e.VerticalChange, e.Canceled)
        { RoutedEvent = Thumb.DragCompletedEvent });
        if (e.Canceled && directoryDragStartWidth is { } initial && directoryColumn != null)
            directoryColumn.Width = initial;
        directoryDragStartWidth = null;
        UpdateWorkspaceEdge();
    }

    private void WorkspaceSplitterKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && WorkspaceSplitterHandle.IsDragging)
        {
            WorkspaceSplitterHandle.CancelDrag();
            e.Handled = true;
        }
        else if (e.Key is Key.Left or Key.Right && directorySplitter is { } target)
        {
            target.RaiseEvent(new KeyEventArgs(e.KeyboardDevice, e.InputSource, e.Timestamp, e.Key)
            { RoutedEvent = Keyboard.KeyDownEvent });
            UpdateWorkspaceEdge();
            e.Handled = true;
        }
    }

    internal void ToggleWorkspaceDirectory(RadioButton page)
    {
        if (page == activeNavigation && directoryLayout != null)
            SetWorkspaceDirectoryCollapsed(!directoryCollapsed);
    }

    private void SetWorkspaceDirectoryCollapsed(bool collapsed)
    {
        if (directoryCollapsed == collapsed || directoryLayout == null || directoryColumn == null) return;
        directoryCollapsed = collapsed;
        // 暂时覆盖显示属性。页面仍可更新原始列宽和控件可见性，展开时直接恢复最新值。
        var zero = collapsed ? new DoubleAnimation(0, 0, TimeSpan.Zero) : null;
        directoryColumn.BeginAnimation(ColumnDefinition.MinWidthProperty, zero);
        directoryColumn.BeginAnimation(ColumnDefinition.MaxWidthProperty, zero);
        var hidden = collapsed ? new ObjectAnimationUsingKeyFrames
        {
            KeyFrames = { new DiscreteObjectKeyFrame(Visibility.Collapsed, KeyTime.FromTimeSpan(TimeSpan.Zero)) }
        } : null;
        foreach (UIElement child in directoryLayout.Children)
        {
            if (Grid.GetColumn(child) < 2 && Grid.GetColumnSpan(child) == 1)
                child.BeginAnimation(VisibilityProperty, hidden);
        }
        ApplyWorkspaceInsets();
        UpdateWorkspaceEdge();
        UpdateDirectoryHeader();
    }

    private void UpdateDirectoryHeader()
    {
        var hasModes = activeNavigation == PatchNav && !IsBenchmarkMode || activeNavigation == LocalFilesNav || activeNavigation == LocalCodeNav || activeNavigation == SqPackNav ||
                       activeNavigation == LocalModelsNav || activeNavigation == LocalImagesNav;
        DirectoryBar.Visibility = directoryCollapsed ? Visibility.Collapsed : Visibility.Visible;
        DirectoryModes.Visibility = !directoryCollapsed && hasModes ? Visibility.Visible : Visibility.Collapsed;
        NavigationDivider.Visibility = !directoryCollapsed && directoryPane != null ? Visibility.Visible : Visibility.Collapsed;
        WorkspaceSplitterHandle.Visibility = !directoryCollapsed && directorySplitter != null ? Visibility.Visible : Visibility.Collapsed;
        ApplyDirectoryModeSpacing(directoryPane, directoryLayout, hasModes, DirectoryModes.Margin.Top);
    }

    private void FitWorkspaceActions()
    {
        EditorActionsScroll.MaxWidth = Math.Max(80, EditorBar.ActualWidth - 160);
        LocalTableHeader.MaxWidth = activeNavigation == SqPackNav &&
            (WorkspaceCategory == ResearchTablePageTab || SqPackView.HasResearchEditorTabs)
            ? Math.Max(120, EditorBar.ActualWidth / 2) : double.PositiveInfinity;
    }

    private void PlaceMediaScanButton()
    {
        var inline = SqPackView.PatchTexturePreview.InlineExtraActions;
        var secondRow = activeNavigation == PatchImagesNav;
        var host = secondRow ? inline : ScanMediaHeader;
        if (ReferenceEquals(host.Content, ScanMediaButton)) return;
        (secondRow ? ScanMediaHeader : inline).Content = null;
        ScanMediaButton.Margin = default;
        host.Content = ScanMediaButton;
    }

    private void ShowWorkspaceActions(FrameworkElement?[] candidates)
    {
        var actions = candidates.OfType<FrameworkElement>().ToArray();
        if (toolbarPlacements.Select(placement => placement.Element).SequenceEqual(actions)) return;
        foreach (var placement in toolbarPlacements.AsEnumerable().Reverse())
        {
            EditorActionsHost.Children.Remove(placement.Element);
            placement.Element.Margin = placement.Margin;
            placement.Parent.Children.Insert(Math.Min(placement.Index, placement.Parent.Children.Count), placement.Element);
        }
        toolbarPlacements.Clear();
        foreach (var action in actions)
        {
            if (action.Parent is not Panel original) continue;
            toolbarPlacements.Add(new(action, original, original.Children.IndexOf(action), action.Margin));
            original.Children.Remove(action);
            action.Margin = new Thickness(EditorActionsHost.Children.Count == 0 ? 0 : 6, 0, 0, 0);
            EditorActionsHost.Children.Add(action);
        }
        EditorActionsScroll.ScrollToRightEnd();
    }

    private void ScrollDirectoryModes(object sender, MouseWheelEventArgs e)
    {
        if (sender is not ScrollViewer { ScrollableWidth: > 0 } modes) return;
        modes.ScrollToHorizontalOffset(modes.HorizontalOffset - e.Delta / 4d);
        e.Handled = true;
    }

    private Task CloseWorkspaceEditorAsync()
    {
        if (activeNavigation == PatchCodeNav || IsBenchmarkResourcePage(activeNavigation)) return Task.CompletedTask;
        if (activeNavigation == PatchNav)
            return PatchAssetsTab.IsChecked == true ? PatchAssets.CloseCurrentEditorAsync() : patchGameEditors.CloseCurrentAsync();
        if (activeNavigation == DiffNav) return CurrentDiffTableName is { } name ? CloseDiffTableTab(name) : Task.CompletedTask;
        return SqPackView.IsVisible ? SqPackView.CloseCurrentEditorAsync() : Task.CompletedTask;
    }

    private Task OpenPatchFileTab(PatchResource file) => patchGameEditors.OpenAsync(file.Path, System.IO.Path.GetFileName(file.Path), () =>
    {
        PathTreeView.RevealFile(ResourcesTree, file.Path);
        ResourceHexView.SelectResource(file);
        return Task.CompletedTask;
    });
}
