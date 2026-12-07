using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media.Imaging;

namespace FFXIVPatchParser.Desktop;

internal static class ComparisonActionCards
{
    private readonly record struct HoverTarget(int Line, string Kind, uint Id);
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
            (GameActionDetailKind.Action, "技能 (Action)"),
            (GameActionDetailKind.Status, "状态 (Status)"),
            (GameActionDetailKind.Trait, "特性 (Trait)"),
            (GameActionDetailKind.ClassJob, "职业 (ClassJob)")
        })
        {
            var choice = new MenuItem { Header = label };
            choice.Click += async (_, _) =>
            {
                var input = sources();
                var preview = await Task.Run(() => Read(input.Baseline, input.Side, kind, id));
                if (menuOrigin is not Point origin || !owner.IsVisible || input != sources() ||
                    PresentationSource.FromVisual(owner) == null) return;
                Point placement = owner.PointFromScreen(origin);
                var popup = new Popup
                {
                    PlacementTarget = owner, Placement = PlacementMode.RelativePoint,
                    PlacementRectangle = new Rect(placement, placement), StaysOpen = false,
                    AllowsTransparency = true, Child = CreateCard(preview, kind, id)
                };
                popup.IsOpen = true;
            };
            choices.Items.Add(choice);
        }
        return [.. items, choices];
    }

    private static Border CreateCard(Preview? preview, GameActionDetailKind kind, uint id) =>
        preview == null ? ActionDetailCard.CreateMissing(kind, id) :
        ActionDetailCard.Create(preview.Detail, preview.Icon == null ? null : new Image
        {
            Source = preview.Icon, Width = 40, Height = 40
        }, compact: true, keyLabel: $"#{id}", unlockJobIcon: preview.JobIcon);

    internal static void Attach(CppCodeEditor editor, Func<(LocalGameSource? Baseline, LocalGameSource? Side)> cardSources,
        Func<int, int, (string Kind, uint Id)?> referenceAt)
    {
        var view = editor.TextArea.TextView;
        var tip = new ToolTip { PlacementTarget = view, Placement = PlacementMode.Top, Padding = new Thickness(0),
            BorderThickness = new Thickness(0), Background = System.Windows.Media.Brushes.Transparent, IsHitTestVisible = false };
        HoverTarget? active = null;
        int revision = 0;

        HoverTarget? TargetAt(Point at) => editor.TryCodeLocation(at, out int line, out int column, out _) &&
            referenceAt(line, column) is { } reference ? new(line, reference.Kind, reference.Id) : null;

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
                if (hasDetail) preview = await Task.Run(() => Read(sources.Baseline, sources.Side, kind, target.Id));
                else label = await Task.Run(() => ReadLabel(sources.Baseline, sources.Side, target.Kind, target.Id));
                if (ticket != revision || sources != cardSources() || !view.IsMouseOver) return;
                var point = Mouse.GetPosition(view);
                var line = editor.Document.GetLineByNumber(target.Line + 1);
                Rect bounds = editor.GetCodeSpanBounds(target.Line, 0, line.Length);
                tip.PlacementRectangle = new Rect(point.X, bounds.IsEmpty ? point.Y : bounds.Top, 1, 1);
                tip.Content = !hasDetail ? new Border
                    {
                        Background = (System.Windows.Media.Brush)editor.FindResource("WorkspaceSurface"),
                        BorderBrush = (System.Windows.Media.Brush)editor.FindResource("ShellBorder"),
                        BorderThickness = new Thickness(1), Padding = new Thickness(8),
                        Child = ExeFunctionResearchView.ReferenceLabelCard(target.Kind, target.Id, label)
                    } :
                    CreateCard(preview, kind, target.Id);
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

    internal static string? ReadLabel(LocalGameSource? baseline, LocalGameSource? side, string kind, uint id)
    {
        if (kind == "ActionParam") return TryRead(() => side?.ReadFunctionReferenceLabel(kind, id));
        var label = TryRead(() => baseline?.ReadFunctionReferenceLabel(kind, id));
        return string.IsNullOrWhiteSpace(label) && !ReferenceEquals(baseline, side)
            ? TryRead(() => side?.ReadFunctionReferenceLabel(kind, id)) : label;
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
