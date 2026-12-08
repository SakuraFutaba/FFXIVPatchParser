using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media.Imaging;

namespace FFXIVPatchParser.Desktop;

internal static class ComparisonActionCards
{
    private readonly record struct HoverTarget(int Line, string Kind, uint Id, ExeFunctionResearchView.CppFieldLookup? Field = null);
    private sealed record Preview(GameActionDetail Detail, BitmapSource? Icon, BitmapSource? JobIcon);

    internal static MenuItem[] AddIdMenu(MenuItem[] items, CppNumber number, FrameworkElement owner,
        Func<(LocalGameSource? Baseline, LocalGameSource? Side)> sources) =>
        number.IsFloating || number.IsNegative ? items : AddIdMenu(items, number.Magnitude, owner, sources);

    internal static MenuItem[] AddIdMenu(MenuItem[] items, ulong value, FrameworkElement owner,
        Func<(LocalGameSource? Baseline, LocalGameSource? Side)> sources)
    {
        if (value > uint.MaxValue) return items;
        uint id = (uint)value;
        Point? menuOrigin = PresentationSource.FromVisual(owner) == null ? null : owner.PointToScreen(Mouse.GetPosition(owner));
        var choices = new MenuItem { Header = $"按 ID 查看 #{id}" };
        foreach (var (kind, label) in new[]
        {
            ("Action", "技能 (Action)"),
            ("Status", "状态 (Status)"),
            ("Trait", "特性 (Trait)"),
            ("ClassJob", "职业 (ClassJob)"),
            ("AgentId", "界面代理 (Agent)"),
            ("LogMessage", "日志消息 (LogMessage)"),
            ("ExecuteCommand", "游戏指令 (ExecuteCommand)"),
            ("Condition", "条件标志 (Condition)"),
            ("Permission", "状态许可 (Permission)"),
            ("Item", "道具 (Item)"),
            ("GeneralAction", "通用动作 (GeneralAction)"),
            ("ConfigOption", "配置项 (ConfigOption)")
        })
        {
            var choice = new MenuItem { Header = label };
            choice.Click += async (_, _) => await ShowIdCardAsync(owner, menuOrigin, sources, kind, id);
            choices.Items.Add(choice);
        }
        return [.. items, choices];
    }

    internal static async Task ShowIdCardAsync(FrameworkElement owner, Point? menuOrigin,
        Func<(LocalGameSource? Baseline, LocalGameSource? Side)> sources, string kind, uint id)
    {
        if (menuOrigin is not Point origin) return;
        var input = sources();
        bool hasDetail = Enum.TryParse<GameActionDetailKind>(kind, out var detailKind);
        var preview = hasDetail ? await Task.Run(() => Read(input.Baseline, input.Side, detailKind, id)) : null;
        var label = hasDetail ? null : await Task.Run(() => ReadLabel(input.Baseline, input.Side, kind, id));
        if (!owner.IsVisible || input != sources() || PresentationSource.FromVisual(owner) == null) return;
        Point placement = owner.PointFromScreen(origin);
        var popup = new Popup
        {
            PlacementTarget = owner, Placement = PlacementMode.RelativePoint,
            PlacementRectangle = new Rect(placement, placement), StaysOpen = false,
            AllowsTransparency = true, Child = hasDetail ? CreateCard(preview, detailKind, id) : CreateLabelCard(owner, kind, id, label)
        };
        popup.IsOpen = true;
    }

    private static Border CreateLabelCard(FrameworkElement owner, string kind, uint id, string? label) =>
        CreateLabelSurface(owner, ExeFunctionResearchView.ReferenceLabelCard(kind, id, label));

    private static Border CreateLabelSurface(FrameworkElement owner, UIElement content) => new()
    {
        Background = (System.Windows.Media.Brush)owner.FindResource("WorkspaceSurface"),
        BorderBrush = (System.Windows.Media.Brush)owner.FindResource("ShellBorder"),
        BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(8),
        Child = content
    };

    private static Border CreateCard(Preview? preview, GameActionDetailKind kind, uint id) =>
        preview == null ? ActionDetailCard.CreateMissing(kind, id) :
        ActionDetailCard.Create(preview.Detail, preview.Icon == null ? null : new Image
        {
            Source = preview.Icon, Width = 40, Height = 40
        }, compact: true, keyLabel: $"#{id}", unlockJobIcon: preview.JobIcon);

    internal static void Attach(CppCodeEditor editor, Func<(LocalGameSource? Baseline, LocalGameSource? Side)> cardSources,
        Func<int, int, (string Kind, uint Id)?> referenceAt,
        Func<int, int, ExeFunctionResearchView.CppFieldLookup?> fieldAt)
    {
        var view = editor.TextArea.TextView;
        var tip = new ToolTip { PlacementTarget = view, Placement = PlacementMode.Top, Padding = new Thickness(0),
            BorderThickness = new Thickness(0), Background = System.Windows.Media.Brushes.Transparent, IsHitTestVisible = false };
        HoverTarget? active = null;
        int revision = 0;

        HoverTarget? TargetAt(Point at)
        {
            if (!editor.TryCodeLocation(at, out int line, out int column, out _)) return null;
            if (fieldAt(line, column) is { } field) return new(line, "", 0, field);
            return referenceAt(line, column) is { } reference ? new(line, reference.Kind, reference.Id) : null;
        }

        void CloseTip()
        {
            revision++;
            active = null;
            tip.IsOpen = false;
        }

        view.MouseHover += async (_, e) =>
        {
            if (e.LeftButton == MouseButtonState.Pressed || editor.ContextMenu?.IsOpen == true ||
                TargetAt(e.GetPosition(view)) is not { } target) return;
            var sources = cardSources();
            CloseTip();
            active = target;
            int ticket = revision;
            try
            {
                bool hasDetail = Enum.TryParse<GameActionDetailKind>(target.Kind, out var kind);
                Preview? preview = null;
                string? label = null;
                ExeFunctionResearchView.CppFieldCard? fieldCard = null;
                if (target.Field is { } field)
                {
                    fieldCard = await Task.Run(() => ExeFunctionResearchView.ReadCppFieldCard(sources.Side, field));
                    if (fieldCard == null) return;
                }
                else if (hasDetail) preview = await Task.Run(() => Read(sources.Baseline, sources.Side, kind, target.Id));
                else label = await Task.Run(() => ReadLabel(sources.Baseline, sources.Side, target.Kind, target.Id));
                if (ticket != revision || sources != cardSources() || !view.IsMouseOver) return;
                var point = Mouse.GetPosition(view);
                var line = editor.Document.GetLineByNumber(target.Line + 1);
                Rect bounds = editor.GetCodeSpanBounds(target.Line, 0, line.Length);
                tip.PlacementRectangle = new Rect(point.X, bounds.IsEmpty ? point.Y : bounds.Top, 1, 1);
                tip.Content = fieldCard != null ? CreateLabelSurface(editor, CreateFieldContent(fieldCard)) :
                    hasDetail ? CreateCard(preview, kind, target.Id) : CreateLabelCard(editor, target.Kind, target.Id, label);
                tip.IsOpen = true;
            }
            catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException or
                NotSupportedException or InvalidOperationException or OverflowException or FormatException or InvalidCastException)
            {
                System.Diagnostics.Debug.WriteLine(error);
            }
        };
        view.MouseMove += (_, e) =>
        {
            if (active != null && (e.LeftButton == MouseButtonState.Pressed || TargetAt(e.GetPosition(view)) != active)) CloseTip();
        };
        view.MouseLeave += (_, _) => CloseTip();
        view.ScrollOffsetChanged += (_, _) => CloseTip();
        editor.TextChanged += (_, _) => CloseTip();
        editor.IsVisibleChanged += (_, _) => CloseTip();

        var menu = editor.ContextMenu ??= new ContextMenu();
        if (menu.Items.Count == 0)
        {
            menu.Items.Add(new MenuItem { Header = "复制", Command = ApplicationCommands.Copy, CommandTarget = editor.TextArea });
            menu.Items.Add(new MenuItem { Header = "全选", Command = ApplicationCommands.SelectAll, CommandTarget = editor.TextArea });
        }
        var detail = new MenuItem { Header = "在 ULD 查看资料" };
        menu.Items.Insert(0, detail);
        HoverTarget? requested = null;
        editor.ContextMenuOpening += (sender, e) =>
        {
            CloseTip();
            var caret = editor.TextArea.Caret;
            requested = e.CursorLeft >= 0 ? TargetAt(Mouse.GetPosition(view)) :
                referenceAt(caret.Line - 1, caret.Column - 1) is { } reference
                    ? new HoverTarget(caret.Line - 1, reference.Kind, reference.Id) : null;
            var sources = cardSources();
            detail.Visibility = requested is { } row && Enum.TryParse<GameActionDetailKind>(row.Kind, out _) &&
                (sources.Baseline != null || sources.Side != null) ? Visibility.Visible : Visibility.Collapsed;
        };
        detail.Click += async (_, _) =>
        {
            if (requested is not { } target || !Enum.TryParse<GameActionDetailKind>(target.Kind, out var kind)) return;
            var sources = cardSources();
            var baselineDetail = await Task.Run(() => TryRead(() => sources.Baseline?.ReadActionDetail(kind, target.Id)));
            var game = baselineDetail != null ? sources.Baseline : sources.Side ?? sources.Baseline;
            if (game != null && sources == cardSources() && editor.IsVisible) OpenDetails(editor, game, kind, target.Id);
        };
    }

    private static StackPanel CreateFieldContent(ExeFunctionResearchView.CppFieldCard field)
    {
        var content = new StackPanel { MaxWidth = 400 };
        content.Children.Add(new TextBlock { Text = field.Title, FontWeight = FontWeights.SemiBold });
        content.Children.Add(new TextBlock { Text = field.Detail, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
        return content;
    }

    internal static string? ReadLabel(LocalGameSource? baseline, LocalGameSource? side, string kind, uint id)
    {
        if (LocalGameSource.ReadFunctionReferenceSymbolLabel(kind, id) is { } symbol) return symbol;
        if (kind == "ActionParam") return TryRead(() => side?.ReadFunctionReferenceLabel(kind, id));
        if (kind == "Permission") return TryRead(() => (side ?? baseline)?.ReadFunctionReferenceLabel(kind, id));
        var label = TryRead(() => baseline?.ReadFunctionReferenceLabel(kind, id));
        return string.IsNullOrWhiteSpace(label) && !ReferenceEquals(baseline, side)
            ? TryRead(() => side?.ReadFunctionReferenceLabel(kind, id)) : label;
    }

    internal static bool IsTableKind(string kind) => kind is "Action" or "ActionParam" or "Status" or "Trait" or "ClassJob" or
        "ClassJobCategory" or "LogMessage" or "Permission" or "Item" or "EventItem" or "GeneralAction" or "BuddyAction" or
        "PetAction" or "BgcArmyAction" or "FieldMarker";

    internal static bool HasIdAnnotation(string kind) => IsTableKind(kind) ||
        kind is "AgentId" or "ExecuteCommand" or "Condition" or "ConfigOption";

    internal static string FormatIdAnnotation(string kind, uint id, string? label)
    {
        if (string.IsNullOrWhiteSpace(label)) return $"{kind} #{id}";
        if (kind == "Permission") label = label.Split('\n', 2)[0];
        return $"{kind} #{id} {label.ReplaceLineEndings("，")}";
    }

    private static T? TryRead<T>(Func<T?> read) where T : class
    {
        try { return read(); }
        catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException or NotSupportedException or
            InvalidOperationException or OverflowException or FormatException or InvalidCastException)
        {
            System.Diagnostics.Debug.WriteLine(error);
            return null;
        }
    }

    private static Preview? Read(LocalGameSource? baseline, LocalGameSource? side, GameActionDetailKind kind, uint id)
    {
        var game = baseline;
        var detail = TryRead(() => game?.ReadActionDetail(kind, id));
        if (detail == null)
        {
            game = side ?? baseline;
            detail = TryRead(() => game?.ReadActionDetail(kind, id, 0, 0, includeUnnamed: true));
        }
        if (detail == null || game == null) return null;
        var icon = ReadIcon(detail.Icon);
        if (icon == null && kind == GameActionDetailKind.Action)
        {
            icon = TryRead(() => SqPackBrowser.CreateBitmap(game.ReadTexture("ui/icon/000000/000405.tex"))) ??
                TryRead(() => baseline == null ? null : SqPackBrowser.CreateBitmap(baseline.ReadTexture("ui/icon/000000/000405.tex")));
        }
        return new(detail, icon, detail.Level > 0 ? ReadIcon(detail.UnlockJobIcon) : null);

        BitmapSource? ReadIcon(uint iconId)
        {
            return TryRead(() => ActionDetailCard.ReadIcon(game, iconId));
        }
    }

    private static void OpenDetails(CppCodeEditor editor, LocalGameSource game, GameActionDetailKind kind, uint id)
    {
        var browser = new UldBrowser();
        var dialog = new Window
        {
            Owner = Window.GetWindow(editor), Title = "技能与状态详情", Content = browser,
            Width = 1100, Height = 720, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        browser.SetSource(game);
        dialog.Loaded += async (_, _) =>
        {
            try { await browser.OpenResearchActionDetailAsync(kind, id); }
            catch (OperationCanceledException) { }
        };
        dialog.ShowDialog();
        _ = browser.StopAsync();
    }
}
