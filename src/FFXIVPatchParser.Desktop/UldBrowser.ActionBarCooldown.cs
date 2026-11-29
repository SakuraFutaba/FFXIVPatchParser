using System.Windows;
using Nodes = Lumina.Data.Parsing.Uld.NodeData;

namespace FFXIVPatchParser.Desktop;

public partial class UldBrowser
{
    private (uint Frame, uint? PartId) ApplyActionBarCooldown(ActionBarSlotVisual slot, double elapsedPercent,
        uint completionFrames = 0)
    {
        if (!slot.Nodes.TryGetValue(16, out var frameNode) || !timelines.TryGetValue(frameNode.Node.TimelineId, out var timeline))
            return default;

        var percent = (int)Math.Clamp(double.IsFinite(elapsedPercent) ? elapsedPercent : 0, 0, 100);
        ushort label = percent switch { 0 => 19, 100 => 25, _ => 24 };
        if (timeline.Labels.FirstOrDefault(candidate => candidate.Id == label) is not { } start) return default;
        var frame = start.Frame;
        if (label == 24)
        {
            // 客户端先把整数百分比转成单精度，乘 81 后与标签起始帧相加，再截断。
            frame = (uint)(frame + 81f * (percent * 0.01f));
        }
        else if (label == 25)
        {
            // 父时间线以收尾标签结束；后续 22 帧属于子节点，不能用父节点 End 截断。
            frame += Math.Min(completionFrames, 22u);
        }

        uint? maskPart = null;
        foreach (var visual in slot.Nodes.Values.Where(visual => visual.Node.ParentId == frameNode.Node.NodeId))
        {
            if (!timelines.TryGetValue(visual.Node.TimelineId, out var childTimeline)) continue;
            var visible = childTimeline.TrySample(frame, out var pose);
            visual.Canvas.Visibility = visible ? Visibility.Visible : Visibility.Hidden;
            if (!visible) continue;
            visual.SetInitialPose(pose);
            if (pose.PartId is not { } part || visual.Image == null || visual.Node.Node is not Nodes.ImageNode image) continue;
            visual.Image.Source = Crop(image.PartListId, part);
            if (visual.Node.NodeId == 17) maskPart = part;
        }
        return (frame, maskPart);
    }
}
