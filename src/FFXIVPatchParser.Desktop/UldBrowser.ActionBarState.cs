using System.Windows;
using Nodes = Lumina.Data.Parsing.Uld.NodeData;

namespace FFXIVPatchParser.Desktop;

public partial class UldBrowser
{
    private sealed record ActionBarSlotVisual(int Number, LayoutNode Container, LayoutNode IconOwner, LayoutNode IconImage,
        IReadOnlyDictionary<uint, LayoutNode> Nodes);

    private IReadOnlyList<ActionBarSlotVisual> InitializeActionBarState(ActionBarHud? hud, bool? locked,
        IReadOnlyList<LayoutNode>? visuals = null, bool? allowBarCycling = null)
    {
        visuals ??= layoutVisuals;
        var children = visuals.ToLookup(node => node.Canvas.Parent);
        var widget = visuals.Where(node => node.ComponentId == 0).ToDictionary(node => node.Node.NodeId);
        var custom = widget.TryGetValue(2, out var container) && container.Node.TimelineId == 24;
        var layout = (hud?.Columns, hud?.Rows) switch
        {
            (6, 2) => 1, (4, 3) => 2, (3, 4) => 3, (2, 6) => 4, (1, 12) => 5, _ => 0
        };
        var primary = hud == null || hud.BarNumber == 1;
        var slots = new List<ActionBarSlotVisual>(12);
        var owners = new Dictionary<LayoutNode, LayoutNode>();
        var iconNodes = new Dictionary<LayoutNode, Dictionary<uint, LayoutNode>>();

        void Visit(LayoutNode visual, uint parentFrame, LayoutNode? slot)
        {
            var node = visual.Node;
            if (visual.ComponentId == 0 && node.NodeType == 1005 && node.NodeId is >= 8 and <= 19)
            {
                slot = visual;
                iconNodes.Add(slot, []);
            }
            if (timelines.TryGetValue(node.TimelineId, out var timeline))
            {
                if (timeline.TrySample(parentFrame, out var pose))
                {
                    visual.SetInitialPose(pose);
                    if (pose.PartId is { } part && visual.Image != null && node.Node is Nodes.ImageNode image)
                        visual.Image.Source = Crop(image.PartListId, part);
                }
                else visual.Canvas.Visibility = Visibility.Hidden;
            }

            uint Label(ushort id, uint fallback) =>
                timeline?.Labels.FirstOrDefault(label => label.Id == id)?.Frame ?? fallback;

            // 节点自身使用父时钟，独立标签决定该节点的子节点取样时间。
            var childFrame = parentFrame;
            if (custom && visual.ComponentId == 0)
            {
                if (node.NodeId == 2) childFrame = Label((ushort)(101 + layout), 1);
                if (node.NodeId == 3) childFrame = Label((ushort)(primary ? layout <= 2 ? 101 : 102 : 17), 1);
                if (node.NodeId == 20) childFrame = Label((ushort)(primary ? 101 : 102), 1);
            }
            if (visual.ComponentId == 1002 && node.NodeId == 1) childFrame = 10;
            if (visual.ComponentId is 1003 or 1004 && node.NodeId == 1)
                childFrame = allowBarCycling == false ? Label(7, 27) : 10;
            if (visual.ComponentId == 1006 && node.NodeId == 1)
                childFrame = Label((ushort)(locked == true ? 8 : 1), 1);
            if (visual.ComponentId == 1001)
            {
                if (slot != null) iconNodes[slot][node.NodeId] = visual;
                childFrame = node.NodeId switch
                {
                    2 or 4 or 14 => Label(17, 1),
                    6 => 9, // 普通态标签 1 的 Stop 键。
                    12 => 1,
                    16 => Label(19, 1),
                    _ => childFrame
                };
                if (node.NodeId == 10) visual.Canvas.Visibility = Visibility.Hidden; // 静止预览没有冷却进度。
                if (node.NodeId == 20 && slot != null && owners.TryGetValue(slot, out var owner))
                    slots.Add(new ActionBarSlotVisual((int)slot.Node.NodeId - 7, slot, owner, visual, iconNodes[slot]));
            }
            if (slot != null && visual.ComponentId == 1002 && node.NodeId == 2)
            {
                owners[slot] = visual;
                visual.Canvas.Visibility = Visibility.Hidden;
            }
            foreach (var child in children[visual.Canvas])
                Visit(child, childFrame, slot);
        }

        if (widget.TryGetValue(1, out var root)) Visit(root, 1, null);
        return slots.OrderBy(slot => slot.Number).ToArray();
    }
}
