using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media.Imaging;

namespace FFXIVPatchParser.Desktop;

internal static class ComparisonActionCards
{
    private readonly record struct HoverTarget(int Line, GameActionDetailKind Kind, uint Id);
    private sealed record Preview(GameActionDetail Detail, BitmapSource? Icon, BitmapSource? JobIcon);

    internal static void Attach(CppCodeEditor editor, Func<LocalGameSource?> cardSource,
        Func<int, int, (GameActionDetailKind Kind, uint Id)?> referenceAt)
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
                cardSource() is not { } game || TargetAt(e.GetPosition(view)) is not { } target) return;
            CloseTip();
            active = target;
            int ticket = revision;
            try
            {
                var preview = await Task.Run(() => Read(game, target.Kind, target.Id));
                if (ticket != revision || !ReferenceEquals(game, cardSource()) || !view.IsMouseOver) return;
                var point = Mouse.GetPosition(view);
                var line = editor.Document.GetLineByNumber(target.Line + 1);
                Rect bounds = editor.GetCodeSpanBounds(target.Line, 0, line.Length);
                tip.PlacementRectangle = new Rect(point.X, bounds.IsEmpty ? point.Y : bounds.Top, 1, 1);
                tip.Content = preview == null ? ActionDetailCard.CreateMissing(target.Kind, target.Id) :
                    ActionDetailCard.Create(preview.Detail, preview.Icon == null ? null : new Image
                    {
                        Source = preview.Icon, Width = 40, Height = 40
                    }, compact: true, keyLabel: $"#{target.Id}", unlockJobIcon: preview.JobIcon);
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
        var detail = new MenuItem { Header = "在 ULD 查看 7.59 资料" };
        menu.Items.Insert(0, detail);
        HoverTarget? requested = null;
        editor.ContextMenuOpening += (_, e) =>
        {
            CloseTip();
            var caret = editor.TextArea.Caret;
            requested = e.CursorLeft >= 0 ? TargetAt(Mouse.GetPosition(view)) :
                referenceAt(caret.Line - 1, caret.Column - 1) is { } reference
                    ? new HoverTarget(caret.Line - 1, reference.Kind, reference.Id) : null;
            detail.Visibility = requested != null && cardSource() != null ? Visibility.Visible : Visibility.Collapsed;
        };
        detail.Click += (_, _) =>
        {
            if (requested is { } target && cardSource() is { } game)
                OpenDetails(editor, game, target);
        };
    }

    private static Preview? Read(LocalGameSource game, GameActionDetailKind kind, uint id)
    {
        if (game.ReadActionDetail(kind, id) is not { } detail) return null;
        var icon = ReadIcon(detail.Icon);
        if (icon == null && kind == GameActionDetailKind.Action)
        {
            try { icon = SqPackBrowser.CreateBitmap(game.ReadTexture("ui/icon/000000/000405.tex")); }
            catch (FileNotFoundException) { }
        }
        return new(detail, icon, detail.Level > 0 ? ReadIcon(detail.UnlockJobIcon) : null);

        BitmapSource? ReadIcon(uint iconId)
        {
            try { return ActionDetailCard.ReadIcon(game, iconId); }
            catch (FileNotFoundException) { return null; }
        }
    }

    private static void OpenDetails(CppCodeEditor editor, LocalGameSource game, HoverTarget target)
    {
        var browser = new UldBrowser();
        var dialog = new Window
        {
            Owner = Window.GetWindow(editor), Title = "国服 7.59 · 技能与状态详情", Content = browser,
            Width = 1100, Height = 720, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        browser.SetSource(game);
        dialog.Loaded += async (_, _) =>
        {
            try { await browser.OpenResearchActionDetailAsync(target.Kind, target.Id); }
            catch (OperationCanceledException) { }
        };
        dialog.ShowDialog();
        _ = browser.StopAsync();
    }
}
