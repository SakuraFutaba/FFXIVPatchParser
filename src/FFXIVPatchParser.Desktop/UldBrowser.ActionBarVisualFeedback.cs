using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace FFXIVPatchParser.Desktop;

public partial class UldBrowser
{
    private void AttachActionBarVisualFeedback(ActionBarRenderedSlot slot)
    {
        var hitArea = slot.Visual.Container.Canvas;
        hitArea.Background = Brushes.Transparent;
        if (!slot.Visual.Nodes.TryGetValue(6, out var frame) || !slot.Visual.Nodes.TryGetValue(11, out var glow) ||
            glow.Image?.Source == null ||
            !timelines.TryGetValue(frame.Node.TimelineId, out var frameTimeline) ||
            frameTimeline.Labels.FirstOrDefault(label => label.Id == 2) is not { } hover ||
            !timelines.TryGetValue(glow.Node.TimelineId, out var glowTimeline)) return;

        // 悬停标签的第二帧之后显示完整外发光。离开槽位时沿用原时间线的两帧淡出。
        const int rampFrames = 2;
        var pose = glowTimeline.Sample(hover.Frame + rampFrames);
        if (pose.Alpha is not { } opacity) return;
        var duration = TimeSpan.FromSeconds(rampFrames / 30d);
        var canvas = glow.Canvas;
        glow.SetInitialPose(pose with { Alpha = 0 });
        canvas.IsHitTestVisible = false;
        canvas.Visibility = Visibility.Visible;
        hitArea.MouseEnter += (_, _) => FadeTo(opacity);
        hitArea.MouseLeave += (_, _) => FadeTo(0);

        void FadeTo(double target)
        {
            var from = canvas.Opacity;
            canvas.Opacity = target;
            canvas.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(from, target, duration)
            {
                FillBehavior = FillBehavior.Stop
            });
        }
    }
}
