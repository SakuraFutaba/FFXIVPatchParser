using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace FFXIVPatchParser.Desktop;

public partial class MainWindow
{
    private TextBox? activeDirectoryFilter;

    private bool TryWorkspaceQuickInput(KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control || e.Key is not (Key.F or Key.P)) return false;
        if (e.Key == Key.F && (SqPackView.ClientTypeEditor.TryOpenDocumentFind() || SqPackView.GameFunctionsView.TryOpenCppFind()))
        {
            e.Handled = true;
            return true;
        }
        e.Handled = OpenWorkspaceInput(e.Key == Key.F);
        return e.Handled;
    }

    private void ShowWorkspaceFind(object sender, RoutedEventArgs e)
    {
        if (WorkspaceInput.IsFilterOpen) WorkspaceInput.Dismiss();
        else OpenWorkspaceInput(find: true);
    }

    private bool OpenWorkspaceInput(bool find)
    {
        if (GetQuickScope() is not { } scope ||
            (find ? scope.Filter is not { IsEnabled: true } : scope.Source == null)) return false;
        if (!find && scope.Source is { } source)
        {
            var recent = WorkspaceRecentFiles.Select(doc =>
                new QuickMatch(doc.Title, doc.Location == doc.Title ? "" : doc.Location.Replace('\\', '/'), doc.OpenAsync)
                    { Recent = true }).ToArray();
            var recentPaths = recent.ToLookup(item => item.Location, StringComparer.OrdinalIgnoreCase);
            scope = scope with
            {
                Source = () =>
                {
                    var directory = source();
                    return (query, token) => recent.Where(item => WorkspaceQuickSources.Matches(item.Label, query) ||
                            WorkspaceQuickSources.Matches(item.Location, query))
                        .Concat(directory(query, token).Where(item => !recentPaths[item.Location].Any(
                            previous => previous.Label.Equals(item.Label, StringComparison.OrdinalIgnoreCase))));
                }
            };
        }
        if (find)
        {
            if (directoryCollapsed)
            {
                SetWorkspaceDirectoryCollapsed(false);
                WorkspaceLayout.UpdateLayout();
            }
            var headerHeight = DirectoryBar.ActualHeight + DirectoryBar.Margin.Bottom +
                               (DirectoryModes.IsVisible ? DirectoryModes.ActualHeight : 0);
            var anchor = DirectoryBar.TranslatePoint(new Point(0, headerHeight), (UIElement)WorkspaceInput.Parent);
            WorkspaceInput.HorizontalAlignment = HorizontalAlignment.Left;
            WorkspaceInput.Width = Math.Clamp(DirectoryBar.ActualWidth, 210, 340);
            WorkspaceInput.Margin = new Thickness(anchor.X, anchor.Y, 8, 0);
        }
        else
        {
            WorkspaceInput.HorizontalAlignment = HorizontalAlignment.Center;
            WorkspaceInput.Width = 490;
            WorkspaceInput.Margin = new Thickness(8, 4, 8, 0);
        }
        WorkspaceInput.Show(scope, find, WorkspaceFindButton);
        return true;
    }

    private void RefreshWorkspaceQuickInput()
    {
        if (!ready || WorkspaceInput == null) return;
        var scope = GetQuickScope();
        WorkspaceFindButton.Visibility = activeNavigation == SettingsNav ? Visibility.Collapsed : Visibility.Visible;
        if (WorkspaceInput.Owner != scope?.Owner) WorkspaceInput.Dismiss();
        if (activeDirectoryFilter != scope?.Filter)
        {
            if (activeDirectoryFilter != null) activeDirectoryFilter.TextChanged -= DirectoryFilterChanged;
            activeDirectoryFilter = scope?.Filter;
            if (activeDirectoryFilter != null) activeDirectoryFilter.TextChanged += DirectoryFilterChanged;
        }
        if (scope?.Filter is { } filter)
        {
            filter.Visibility = Visibility.Collapsed;
            WorkspaceFindButton.SetBinding(IsEnabledProperty, new Binding(nameof(IsEnabled)) { Source = filter });
        }
        else
        {
            WorkspaceFindButton.ClearValue(IsEnabledProperty);
            WorkspaceFindButton.IsEnabled = false;
        }
        UpdateFilterButton();
    }

    private void DirectoryFilterChanged(object sender, TextChangedEventArgs e) => UpdateFilterButton();

    private void UpdateFilterButton()
    {
        var query = activeDirectoryFilter?.Text.Trim();
        var functions = SqPackView.GameFunctionsView;
        bool signatureFilter = activeDirectoryFilter == functions.SignatureFilter;
        bool hasOptions = activeDirectoryFilter == functions.DirectoryFilter && functions.HasDirectoryOptions ||
                          signatureFilter && functions.HasSignatureFilterOptions;
        if (string.IsNullOrEmpty(query) && !hasOptions)
        {
            WorkspaceFindButton.ToolTip = activeDirectoryFilter == null ? "当前视图没有目录筛选" : "筛选当前目录 (Ctrl+F)";
        }
        else
        {
            WorkspaceFindButton.ToolTip = string.IsNullOrEmpty(query)
                ? signatureFilter ? "已应用签名筛选 (Ctrl+F)" : "已应用符号筛选 (Ctrl+F)"
                : $"当前筛选 · {query} (Ctrl+F)";
        }
    }

    private QuickScope? GetQuickScope()
    {
        var view = SqPackView;
        if (activeNavigation == PatchNav && PatchFunctionsTab.IsChecked == true)
            return new(PatchFunctions.DirectoryPane, "函数", PatchFunctions.SearchBox, () => WorkspaceQuickSources.Rows(
                PatchFunctions.Pairs.ToArray(), pair => pair.Name, pair => pair.Source, PatchFunctions.SelectPair));
        if (activeNavigation == PatchNav)
            return PatchAssetsTab.IsChecked == true
                ? Tree(PatchAssets.AssetsTree, "变更资源", PatchAssets.AssetSearch)
                : Tree(ResourcesTree, "补丁文件", PatchFileSearch);
        if (activeNavigation == DiffNav)
            return Tables(SheetsList, "变化表", SheetSearch, sheets.Select(sheet => sheet.Name), OpenDiffTableAsync);
        if (activeNavigation == PatchModelsNav) return Tree(view.PatchModelsList, "变化模型", view.PatchModelSearch);
        if (activeNavigation == PatchImagesNav) return Tree(view.PatchImagesList, "变化图片", view.PatchImageSearch);
        if (activeNavigation == PatchAudioNav) return Tree(view.PatchAudioList, "变化音频", view.PatchAudioSearch);
        if (activeNavigation == LocalCodeNav)
        {
            if (LocalTypesTab.IsChecked == true)
                return new(view.ClientTypeDirectory, "类型", view.ClientTypeSearch, view.QuickClientTypes);
            if (LocalSignaturesTab.IsChecked == true)
                return new(view.GameSignaturesDirectoryHost, "签名", view.GameFunctionsView.SignatureFilter,
                    view.GameFunctionsView.QuickSignatures) { FilterOptions = view.GameFunctionsView.SignatureFilterOptions };
            if (view.ExecutableDiffDirectory is { } compare)
                return new(compare, "构建对照", view.ExecutableDiff.SearchBox, () => WorkspaceQuickSources.Rows(
                    view.ExecutableDiff.Pairs.ToArray(), pair => pair.Name, pair => pair.Source, view.ExecutableDiff.SelectPair));
            return new(view.GameFunctionsDirectoryHost, "符号", view.GameFunctionsView.DirectoryFilter,
                view.GameFunctionsView.QuickFunctions) { FilterOptions = view.GameFunctionsView.DirectoryOptions };
        }
        if (activeNavigation == LocalFilesNav)
        {
            if (view.ExecutableDiffDirectory is { } compare)
                return new(compare, "构建对照", view.ExecutableDiff.SearchBox, () => WorkspaceQuickSources.Rows(
                    view.ExecutableDiff.Pairs.ToArray(), pair => pair.Name, pair => pair.Source, view.ExecutableDiff.SelectPair));
            return LocalGameFilesTab.IsChecked == true
                ? new(view.GameDirectoryPane, "游戏文件", view.GameDirectorySearch, view.QuickGameFiles,
                    System.IO.Path.HasExtension, view.OpenGameFilePathAsync)
                : new(view.FileTree, "SqPack 文件", view.FileTree.FileSearch, view.FileTree.QuickFiles);
        }
        if (activeNavigation == SqPackNav)
            return ResearchTablePageTab.IsChecked == true
                ? new(view.ResearchTablesPanel, "研究表", view.ResearchTablesPanel.RowSearch, view.ResearchTablesPanel.QuickTables)
                : Tables(view.TablesList, "数据表", view.TableSearch, view.ConnectedGame?.SheetNames ?? [], view.OpenLocalTableAsync);
        if (activeNavigation == LocalImagesNav)
        {
            if (IconPageTab.IsChecked == true)
                return new(view.LocalIconBrowser, "图标", null, view.LocalIconBrowser.QuickIcons);
            if (UldPageTab.IsChecked == true)
            {
                var uld = view.LocalUldBrowser;
                return new(uld, "ULD", uld.UldSearch,
                    () => WorkspaceQuickSources.Rows(uld.UldDirectoryList.Items.OfType<string>().ToArray(),
                        System.IO.Path.GetFileName, path => path,
                        path => { uld.UldDirectoryList.SelectedItem = path; DirectoryScroll.Reveal(uld.UldDirectoryList, path); }),
                    path => path.Length > 0, uld.QuickOpenPathAsync);
            }
            return Tree(view.TextureTree, "纹理", view.IconSearch) with
            {
                AcceptPath = path => WorkspaceQuickSources.Accepts(path, ".tex", ".atex"), OpenPath = view.ShowTextureAsync
            };
        }
        if (activeNavigation == LocalModelsNav)
        {
            if (CharacterPageTab.IsChecked == true)
            {
                var character = view.LocalCharacterPanel;
                return new(character, "角色外观", null, character.QuickAppearances);
            }
            var models = view.LocalModelsPanel;
            return Tree(models.ModelTree, "模型", models.ModelSearch) with
            {
                AcceptPath = path => WorkspaceQuickSources.Accepts(path, ".mdl"), OpenPath = models.OpenPathEditorAsync
            };
        }
        if (activeNavigation == LocalAudioNav)
        {
            var audio = view.LocalAudioPanel;
            return Tree(audio.AudioTree, "音频", audio.AudioSearch) with
            {
                AcceptPath = path => WorkspaceQuickSources.Accepts(path, ".scd"), OpenPath = audio.OpenAsync
            };
        }
        if (activeNavigation == LocalMapsNav)
        {
            var maps = view.LocalMapsPanel;
            return new(maps, "地图", maps.MapSearch, () => WorkspaceQuickSources.Rows(
                maps.MapList.ItemsSource as IEnumerable<NamedMapEntry> ?? [], map => $"{map.TerritoryId} · {map.Name}",
                map => map.ScenePath, map => { maps.MapList.SelectedItem = map; DirectoryScroll.Reveal(maps.MapList, map); }));
        }
        if (activeNavigation == CatalogNav)
            return new(CatalogTree, "补丁版本", CatalogSearch, () => WorkspaceQuickSources.Rows(
                catalogRows, row => row.Package.Name, row => row.Package.VersionView, RevealCatalogRow));
        return null;

        static QuickScope Tree(TreeView tree, string name, TextBox? filter) =>
            new(tree, name, filter, () => WorkspaceQuickSources.Tree(tree));

        static QuickScope Tables(TreeView tree, string name, TextBox filter, IEnumerable<string> names, Func<string, Task> open) =>
            new(tree, name, filter, () => WorkspaceQuickSources.Rows(names, sheet => sheet, _ => "", sheet =>
            {
                PathTreeView.RevealFile(tree, sheet);
                return open(sheet);
            }));
    }
}
