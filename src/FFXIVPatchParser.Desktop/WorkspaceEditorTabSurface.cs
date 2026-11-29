using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace FFXIVPatchParser.Desktop;

internal sealed class WorkspaceEditorTabSurface : Border
{
    internal bool IsFirst { get; init; }
    internal bool StartsWithDivider { get; init; }

    protected override void OnRender(DrawingContext drawingContext)
    {
        var width = ActualWidth;
        var height = ActualHeight;
        if (Tag is "active" && width >= 24 && height >= 14)
        {
            const double radius = 6, shoulderWidth = 2, shoulderHeight = 4;
            var arc = new Size(radius, radius);
            var shoulderArc = new Size(shoulderWidth, shoulderHeight);
            var outline = new StreamGeometry();
            using (var figure = outline.Open())
            {
                // 下沿保持敞开，与下方预览共用底色。
                if (IsFirst)
                {
                    // 第一项沿外框左边延伸，顶角与外框共用同一段弧线。
                    const double frameRadius = 10;
                    figure.BeginFigure(new(0.5, height), isFilled: true, isClosed: false);
                    figure.LineTo(new(0.5, frameRadius + 0.5), true, false);
                    figure.ArcTo(new(frameRadius + 0.5, 0.5), new(frameRadius, frameRadius), 0, false, SweepDirection.Clockwise, true, false);
                }
                else
                {
                    figure.BeginFigure(new(0, height), isFilled: true, isClosed: false);
                    figure.ArcTo(new(shoulderWidth, height - shoulderHeight), shoulderArc, 0, false, SweepDirection.Counterclockwise, true, false);
                    figure.LineTo(new(shoulderWidth, radius + 0.5), true, false);
                    figure.ArcTo(new(shoulderWidth + radius, 0.5), arc, 0, false, SweepDirection.Clockwise, true, false);
                }
                figure.LineTo(new(width - shoulderWidth - radius, 0.5), true, false);
                figure.ArcTo(new(width - shoulderWidth, radius + 0.5), arc, 0, false, SweepDirection.Clockwise, true, false);
                figure.LineTo(new(width - shoulderWidth, height - shoulderHeight), true, false);
                figure.ArcTo(new(width, height), shoulderArc, 0, false, SweepDirection.Counterclockwise, true, false);
            }
            outline.Freeze();
            drawingContext.DrawGeometry(Background, new Pen(BorderBrush, 1), outline);
            return;
        }

        drawingContext.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, width, height));
        var leftInset = IsFirst ? 2 : 1;
        if (width > leftInset + 1)
            drawingContext.DrawRoundedRectangle(Background, null, new Rect(leftInset, 0, width - leftInset - 1, height), 4, 4);
        if (StartsWithDivider && !IsMouseOver && height >= 16)
            drawingContext.DrawRectangle((Brush)FindResource("EditorTabDivider"), null, new Rect(0, (height - 16) / 2, 1, 16));
    }

    protected override void OnMouseEnter(System.Windows.Input.MouseEventArgs e)
    {
        base.OnMouseEnter(e);
        if (StartsWithDivider) InvalidateVisual();
    }

    protected override void OnMouseLeave(System.Windows.Input.MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (StartsWithDivider) InvalidateVisual();
    }
}
