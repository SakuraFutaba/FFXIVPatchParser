using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ShapePath = System.Windows.Shapes.Path;

namespace FFXIVPatchParser.Desktop;

public partial class ExeFunctionResearchView
{
    private const double FlowInset = 12;
    private const double FlowCardWidth = 380;
    private const double FlowCardHeight = 63;
    private const double FlowRowHeight = 83;
    private const double FlowLaneWidth = 14;

    private sealed record FlowBlock(ClientFunctionInstruction First, ClientFunctionInstruction Last, int InstructionCount);
    private sealed record FlowEdge(int From, int To, bool Jump);
    private bool flowShown;

    private void ClearFlow()
    {
        flowShown = false;
        FlowCanvas.Children.Clear();
        FlowCanvas.Width = FlowCanvas.Height = 0;
        FlowScroll.ScrollToHome();
    }

    private void ShowFlow(ClientFunctionAnalysis result)
    {
        if (flowShown) return;
        flowShown = true;
        if (result.Instructions.Count == 0)
        {
            FlowSummary.Text = "该范围没有可绘制的指令。";
            return;
        }

        var blocks = GetFlowBlocks(result.Instructions);
        var byAddress = blocks.Select((block, row) => (block.First.Rva, row)).ToDictionary(pair => pair.Rva, pair => pair.row);
        var edges = new List<FlowEdge>();
        var unresolved = 0;
        for (int row = 0; row < blocks.Count; row++)
        {
            var last = blocks[row].Last;
            if (IsJump(last))
            {
                if (last.TargetRva is { } target && byAddress.TryGetValue(target, out int jumpRow))
                    edges.Add(new(row, jumpRow, Jump: true));
                else if (last.TargetRva == null)
                    unresolved++;
            }
            if (last.FallThroughRva is { } next && byAddress.TryGetValue(next, out int nextRow))
                edges.Add(new(row, nextRow, Jump: false));
        }

        var lanes = DrawFlowEdges(edges);
        FlowCanvas.Width = FlowInset * 2 + FlowCardWidth + (lanes == 0 ? 0 : 18 + lanes * FlowLaneWidth);
        FlowCanvas.Height = FlowInset * 2 + (blocks.Count - 1) * FlowRowHeight + FlowCardHeight;
        for (int row = 0; row < blocks.Count; row++)
            AddFlowCard(blocks[row], row, byAddress);
        FlowSummary.Text = $"{blocks.Count:N0} 个基本块 · 蓝线为直接跳转，灰线为顺序后继。点击节点查看块入口。" +
            (unresolved == 0 ? "" : $" {unresolved:N0} 条跳转目标未解析。");
    }

    private static List<FlowBlock> GetFlowBlocks(IReadOnlyList<ClientFunctionInstruction> instructions)
    {
        var ordered = instructions.OrderBy(instruction => instruction.Rva).ToArray();
        var targets = ordered.Where(instruction => IsJump(instruction) && instruction.TargetRva.HasValue)
            .Select(instruction => instruction.TargetRva!.Value).ToHashSet();
        var blocks = new List<FlowBlock>();
        int first = 0;
        for (int i = 1; i < ordered.Length; i++)
        {
            var previous = ordered[i - 1];
            var current = ordered[i];
            if (previous.FallThroughRva == current.Rva && !IsJump(previous) && !targets.Contains(current.Rva)) continue;
            blocks.Add(new(ordered[first], previous, i - first));
            first = i;
        }
        blocks.Add(new(ordered[first], ordered[^1], ordered.Length - first));
        return blocks;
    }

    private static bool IsJump(ClientFunctionInstruction instruction) => instruction.Flow is
        "ConditionalBranch" or "UnconditionalBranch" or "IndirectBranch" or "XbeginXabortXend";

    private int DrawFlowEdges(IReadOnlyList<FlowEdge> edges)
    {
        var jumps = new StreamGeometry();
        var sequence = new StreamGeometry();
        var active = new PriorityQueue<int, int>();
        var free = new PriorityQueue<int, int>();
        int laneCount = 0;
        var cardRight = FlowInset + FlowCardWidth;
        var cardMiddle = FlowInset + FlowCardWidth / 2;
        using (var jumpPath = jumps.Open())
        using (var sequencePath = sequence.Open())
        {
            foreach (var edge in edges.OrderBy(edge => Math.Min(edge.From, edge.To)).ThenBy(edge => Math.Max(edge.From, edge.To)))
            {
                if (!edge.Jump && edge.To == edge.From + 1)
                {
                    var top = FlowY(edge.To);
                    Line(sequencePath, new(cardMiddle, FlowY(edge.From) + FlowCardHeight), new Point(cardMiddle, top));
                    Line(sequencePath, new(cardMiddle - 4, top - 6), new(cardMiddle, top), new(cardMiddle + 4, top - 6));
                    continue;
                }

                int start = Math.Min(edge.From, edge.To);
                int end = Math.Max(edge.From, edge.To);
                while (active.TryPeek(out var previousLane, out var lastRow) && lastRow < start)
                {
                    active.Dequeue();
                    free.Enqueue(previousLane, previousLane);
                }
                int lane = free.TryDequeue(out var nextLane, out _) ? nextLane : laneCount++;
                active.Enqueue(lane, end);
                var gutter = cardRight + 18 + lane * FlowLaneWidth;
                var leaving = FlowY(edge.From) + 43;
                var arriving = FlowY(edge.To) + 17;
                var path = edge.Jump ? jumpPath : sequencePath;
                Line(path, new(cardRight, leaving), new(gutter, leaving), new(gutter, arriving), new(cardRight, arriving));
                Line(path, new(cardRight + 6, arriving - 4), new(cardRight, arriving), new(cardRight + 6, arriving + 4));
            }
        }
        AddEdgeShape(sequence, "Muted");
        AddEdgeShape(jumps, "Accent");
        return laneCount;
    }

    private static void Line(StreamGeometryContext path, Point first, params Point[] points)
    {
        path.BeginFigure(first, isFilled: false, isClosed: false);
        path.PolyLineTo(points, isStroked: true, isSmoothJoin: false);
    }

    private void AddEdgeShape(StreamGeometry geometry, string brush)
    {
        geometry.Freeze();
        FlowCanvas.Children.Add(new ShapePath
        {
            Data = geometry, Stroke = (Brush)FindResource(brush), StrokeThickness = 1.35, IsHitTestVisible = false
        });
    }

    private void AddFlowCard(FlowBlock block, int row, IReadOnlyDictionary<uint, int> addresses)
    {
        var outgoing = new List<string>();
        var last = block.Last;
        if (IsJump(last))
            outgoing.Add(last.TargetRva is not { } target ? "跳转未解析" :
                addresses.ContainsKey(target) ? $"跳转 {Hex(target)}" : $"图外跳转 {Hex(target)}");
        if (last.FallThroughRva is { } next) outgoing.Add($"顺序 {Hex(next)}");
        var destination = outgoing.Count > 0 ? string.Join(" · ", outgoing) : new AssemblyRow(last).FlowText;
        if (destination.Length == 0) destination = "没有可解析的后继";

        string heading = $"{Hex(block.First.Rva)} · {block.InstructionCount:N0} 条指令";
        var content = new StackPanel();
        var segments = index?.FormatInstruction(last, resolveName: LocalSymbolName);
        var code = new AssemblySyntaxText { Segments = segments, TextTrimming = TextTrimming.CharacterEllipsis };
        code.SetResourceReference(TextBlock.FontFamilyProperty, "DisassemblyFont");
        FontPreferences.SetUseDisassemblyTypography(code, true);
        string instruction = segments == null ? last.Text : string.Concat(segments.Select(segment => segment.Text));
        content.Children.Add(new TextBlock { Text = heading, FontWeight = FontWeights.SemiBold });
        content.Children.Add(code);
        content.Children.Add(new TextBlock { Text = destination, Foreground = (Brush)FindResource("Muted"), TextTrimming = TextTrimming.CharacterEllipsis });
        var button = new Button
        {
            Content = content, ToolTip = $"{heading}\n末尾指令 {Hex(last.Rva)}  {instruction}\n{destination}",
            Width = FlowCardWidth, Height = FlowCardHeight, Padding = new Thickness(10, 4, 10, 4),
            HorizontalContentAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0)
        };
        if (row == 0) button.BorderBrush = (Brush)FindResource("Accent");
        System.Windows.Automation.AutomationProperties.SetName(button, $"{heading}，查看汇编");
        button.Click += (_, _) => FollowAddress(block.First.Rva);
        Canvas.SetLeft(button, FlowInset);
        Canvas.SetTop(button, FlowY(row));
        FlowCanvas.Children.Add(button);
    }

    private static double FlowY(int row) => FlowInset + row * FlowRowHeight;
}
