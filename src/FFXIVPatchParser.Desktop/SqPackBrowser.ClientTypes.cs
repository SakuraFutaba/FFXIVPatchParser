using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace FFXIVPatchParser.Desktop;

public partial class SqPackBrowser
{
    private ClientStructDefinition? displayedClientType;
    private bool updatingTypeList;
    private CancellationTokenSource? typeSourceCancellation;
    private Task typeSourceLoad = Task.CompletedTask;
    private IReadOnlyList<ClientStructDefinition>? combinedClientTypes;
    private IReadOnlyDictionary<string, ClientStructDefinition>? sheetTypesByName;

    private ClientStructDefinition? FindClientType(string name)
    {
        if (sheetTypesByName?.GetValueOrDefault(name) is { } exact) return exact;
        var native = ClientStructCatalog.Find(name);
        if (native != null) return native;
        if (name.Contains("::", StringComparison.Ordinal)) return null;
        const string sheetNamespace = "Component::Exd::Sheets::";
        return sheetTypesByName?.GetValueOrDefault(sheetNamespace + name) ??
            (name.EndsWith("Row", StringComparison.Ordinal)
                ? sheetTypesByName?.GetValueOrDefault(sheetNamespace + name[..^3]) : null);
    }

    private void SetClientTypeSource(LocalGameSource? source)
    {
        typeSourceCancellation?.Cancel();
        typeSourceCancellation = null;
        combinedClientTypes = null;
        sheetTypesByName = null;
        displayedClientType = null;
        if (ClientTypeList.ItemsSource != null) RefreshClientTypes();
        if (source == null) return;
        var request = new CancellationTokenSource();
        typeSourceCancellation = request;
        typeSourceLoad = LoadClientTypesAsync(source, request);
    }

    private async Task LoadClientTypesAsync(LocalGameSource source, CancellationTokenSource request)
    {
        using (request)
        {
            try
            {
                var (types, byName) = await Task.Run(() =>
                {
                    var sheets = source.ReadExcelStructs(request.Token);
                    var names = sheets.ToDictionary(type => type.QualifiedName, StringComparer.Ordinal);
                    var merged = sheets.Concat(ClientStructCatalog.Types.Where(type => !names.ContainsKey(type.QualifiedName)))
                        .OrderBy(type => type.QualifiedName, StringComparer.OrdinalIgnoreCase).ToArray();
                    return (merged, names);
                }, request.Token);
                if (request.IsCancellationRequested) return;
                combinedClientTypes = types;
                sheetTypesByName = byName;
                if (ClientTypeList.ItemsSource != null) RefreshClientTypes();
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested) { }
            catch (Exception error)
            {
                if (!request.IsCancellationRequested)
                    SetWorkStatus(SqPackPage.Code, "读取表格类型失败：" + error.Message, true);
            }
            finally
            {
                if (ReferenceEquals(typeSourceCancellation, request)) typeSourceCancellation = null;
            }
        }
    }

    private static string ClientTypeKey(ClientStructDefinition type) => "ffcs:type:" + type.QualifiedName;

    private void InitializeClientTypeNavigation()
    {
        GameFunctionsView.ResolveClientType = FindClientType;
        GameFunctionsView.ClientTypeRequested += target => _ = OpenClientTypeAsync(target);
        editors[EditorGroup.Code].BindPin(ClientTypeList, hit => FindAncestor<ListBoxItem>(hit) != null);
        var gotoType = new MenuItem { Header = "转到类型定义", InputGestureText = "F12" };
        ClientStructDefinition? target = null;
        gotoType.Click += (_, _) => { if (target != null) _ = OpenClientTypeAsync(target); };
        var menu = new ContextMenu();
        menu.Items.Add(gotoType);
        menu.Items.Add(new MenuItem { Header = "复制", Command = ApplicationCommands.Copy, CommandTarget = ClientTypeEditor.TextArea });
        menu.Items.Add(new MenuItem { Header = "全选", Command = ApplicationCommands.SelectAll, CommandTarget = ClientTypeEditor.TextArea });
        InitializeClientTypeHelp();
        ClientTypeEditor.ContextMenu = menu;
        ClientTypeEditor.ContextMenuOpening += (_, e) =>
        {
            target = e.CursorLeft < 0 ? GameFunctionsView.ClientTypeAtCaret(ClientTypeEditor) :
                GameFunctionsView.ClientTypeAtPoint(ClientTypeEditor, Mouse.GetPosition(ClientTypeEditor.TextArea.TextView));
            gotoType.Visibility = target == null ? Visibility.Collapsed : Visibility.Visible;
        };
    }

    private void InitializeClientTypeHelp()
    {
        var editor = ClientTypeEditor;
        var view = editor.TextArea.TextView;
        var tip = new ToolTip
        {
            PlacementTarget = view,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
            MaxWidth = 520,
            Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(250, 250, 253)),
            Foreground = CodeEditorPalette.Foreground,
            BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(228, 229, 230)),
            IsHitTestVisible = false
        };
        Rect bounds = Rect.Empty;
        void ClearPointer()
        {
            bounds = Rect.Empty;
            tip.IsOpen = false;
            editor.SetHoverRange(0, 0);
        }
        void UpdateCaret()
        {
            var hit = editor.IsVisible && editor.TextArea.Selection.IsEmpty
                ? GameFunctionsView.ClientTypeHelpAt(editor) : null;
            editor.SetCaretSymbolRange(hit?.Start ?? 0, hit?.Length ?? 0);
        }
        view.MouseHover += (_, e) =>
        {
            if (Mouse.LeftButton == MouseButtonState.Pressed || editor.ContextMenu?.IsOpen == true ||
                GameFunctionsView.ClientTypeHelpAt(editor, e.GetPosition(view)) is not { } hit) return;
            var pos = editor.Document.GetLocation(hit.Start);
            bounds = editor.GetCodeSpanBounds(pos.Line - 1, pos.Column - 1, hit.Length);
            if (bounds.IsEmpty) return;
            editor.SetHoverRange(hit.Start, hit.Length);
            var panel = new StackPanel();
            panel.Children.Add(CppCodeEditor.HighlightFragment(hit.Declaration));
            if (hit.Summary.Length > 0)
                panel.Children.Add(new TextBlock { Text = hit.Summary, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
            tip.Content = panel;
            tip.PlacementRectangle = bounds;
            tip.IsOpen = true;
            e.Handled = true;
        };
        view.MouseMove += (_, e) =>
        {
            if (!bounds.IsEmpty && (e.LeftButton == MouseButtonState.Pressed || !bounds.Contains(e.GetPosition(view)))) ClearPointer();
        };
        view.MouseLeave += (_, _) => ClearPointer();
        view.ScrollOffsetChanged += (_, _) => ClearPointer();
        editor.PreviewMouseDown += (_, _) => ClearPointer();
        editor.ContextMenuOpening += (_, _) => ClearPointer();
        editor.TextChanged += (_, _) => { ClearPointer(); UpdateCaret(); };
        editor.IsVisibleChanged += (_, _) => { ClearPointer(); UpdateCaret(); };
        editor.TextArea.Caret.PositionChanged += (_, _) => UpdateCaret();
        editor.TextArea.SelectionChanged += (_, _) => { ClearPointer(); UpdateCaret(); };
    }
    private void EnsureClientTypes()
    {
        if (ClientTypeList.ItemsSource == null) RefreshClientTypes();
    }

    private void ClientTypeFilterChanged(object sender, TextChangedEventArgs e) => RefreshClientTypes();

    private void RefreshClientTypes()
    {
        var selected = ClientTypeList.SelectedItem as ClientStructDefinition ?? displayedClientType;
        string query = ClientTypeSearch.Text.Trim().Replace(".", "::", StringComparison.Ordinal);
        updatingTypeList = true;
        try
        {
            var types = combinedClientTypes ?? ClientStructCatalog.Types;
            ClientTypeList.ItemsSource = query.Length == 0 ? types :
                types.Where(type => type.QualifiedName.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (selected != null && ClientTypeList.Items.Contains(selected))
            {
                ClientTypeList.SelectedItem = selected;
                DirectoryScroll.Reveal(ClientTypeList, selected);
            }
        }
        finally { updatingTypeList = false; }
    }

    internal QuickSearch QuickClientTypes()
    {
        var pending = typeSourceLoad;
        return (query, token) =>
        {
            pending.Wait(token);
            return WorkspaceQuickSources.Rows(combinedClientTypes ?? ClientStructCatalog.Types,
                type => type.Name, type => type.QualifiedName, OpenClientTypeAsync)(query, token);
        };
    }

    private void ClientTypeSelected(object sender, SelectionChangedEventArgs e)
    {
        if (!updatingTypeList && ClientTypeList.SelectedItem is ClientStructDefinition selected) _ = OpenClientTypeAsync(selected);
    }

    private void ClientTypeListMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject) is { IsSelected: true, DataContext: ClientStructDefinition type })
            _ = OpenClientTypeAsync(type);
    }

    private void ClientTypeListKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || ClientTypeList.SelectedItem is not ClientStructDefinition type) return;
        e.Handled = true;
        _ = OpenClientTypeAsync(type);
    }

    private void TypeEditorMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control ||
            GameFunctionsView.ClientTypeAtPoint(ClientTypeEditor, e.GetPosition(ClientTypeEditor.TextArea.TextView)) is not { } type) return;
        e.Handled = true;
        _ = OpenClientTypeAsync(type);
    }

    private void TypeEditorKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.F12 || GameFunctionsView.ClientTypeAtCaret(ClientTypeEditor) is not { } type) return;
        e.Handled = true;
        _ = OpenClientTypeAsync(type);
    }

    private Task OpenClientTypeAsync(ClientStructDefinition type)
    {
        ChooseCodeMode(LocalCodeMode.Types);
        var group = editors[EditorGroup.Code];
        if (physicalFile != null && group.IsCurrent(physicalFile)) group.PinCurrent();
        return group.OpenAsync(ClientTypeKey(type), type.Name + " · C++", () =>
        {
            displayedClientType = type;
            var comments = ClientTypeEditor.SetCodeLines(type.FormatCpp().ReplaceLineEndings("\n").Split('\n'));
            ClientTypeEditor.SetLineComments(comments);
            UpdateGameFilePreview();
            updatingTypeList = true;
            try
            {
                if (ClientTypeList.Items.Contains(type))
                {
                    ClientTypeList.SelectedItem = type;
                    ClientTypeList.ScrollIntoView(type);
                }
            }
            finally { updatingTypeList = false; }
            EditorTabsChanged?.Invoke();
            return Task.CompletedTask;
        }, CaptureTypeEditor, location: type.QualifiedName);
    }

    private Action CaptureTypeEditor()
    {
        int offset = ClientTypeEditor.CaretOffset;
        double top = ClientTypeEditor.VerticalOffset, left = ClientTypeEditor.HorizontalOffset;
        return () =>
        {
            ClientTypeEditor.CaretOffset = Math.Min(offset, ClientTypeEditor.Document.TextLength);
            ClientTypeEditor.ScrollToVerticalOffset(top);
            ClientTypeEditor.ScrollToHorizontalOffset(left);
        };
    }
}
