using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;

namespace FFXIVPatchParser.Desktop;

public partial class ExeFunctionResearchView
{
    private (AssemblyRow Row, IReadOnlyList<ClientInstructionToken> Content, IReadOnlyList<ClientInstructionToken> Bytes,
        ClientInstructionHighlightMap Map)? assemblyHighlightCache;

    private void UpdateAssemblyPointerRanges(object? target)
    {
        if (target is Run { Parent: AssemblySyntaxText syntax } run)
        {
            SetAssemblyPointerRange(syntax, run);
            return;
        }
        CppEditor.SetHoverRange(0, 0);
        var block = target as TextBlock ?? (target as Run)?.Parent as TextBlock ??
            SqPackBrowser.FindAncestor<TextBlock>(target as DependencyObject);
        if (block != null && AssemblyAddressRange(block) is { } range)
            SetAssemblyHoverRange(block, range.Start, range.Length);
        else SetAssemblyHoverRange(null);
    }

    private (int Start, int Length)? AssemblyAddressRange(TextBlock block)
    {
        if (block.DataContext is not AssemblyRow ||
            SqPackBrowser.FindAncestor<DataGridCell>(block)?.Column != AssemblyRvaColumn) return null;
        return TrimAssemblyHighlight(block.Text.AsSpan(), 0);
    }

    private void SetAssemblyLinkedRanges(AssemblySyntaxText source, Run run)
    {
        CppEditor.SetHoverRange(0, 0);
        if (!AssemblyHasSemanticHelp(source, run) || source.DataContext is not AssemblyRow row ||
            AssemblyRunRange(source, run) is not { } primary)
        {
            CloseDefaultAssemblyTip();
            SetAssemblyHoverRange(null);
            return;
        }
        var ranges = new List<AssemblyHighlightRange>();
        var container = SqPackBrowser.FindAncestor<DataGridRow>(source);
        var content = container == null ? null : CellText(AssemblyInstructionColumn.GetCellContent(container)) as AssemblySyntaxText;
        var bytes = container == null ? null : CellText(AssemblyMachineCodeColumn.GetCellContent(container)) as AssemblySyntaxText;
        var contentTokens = content?.Segments ?? (AssemblyNumberFormatIndex == 1 ? row.DecimalInstruction : row.HexInstruction);
        var byteTokens = bytes?.Segments ?? row.MachineTokens;
        var instruction = row.IsInstruction ? row.Instruction : row.ImageRow?.DosInstruction;
        if (instruction != null && contentTokens != null && byteTokens != null)
        {
            ClientInstructionHighlightMap map;
            if (assemblyHighlightCache is { } cached && ReferenceEquals(cached.Row, row) &&
                ReferenceEquals(cached.Content, contentTokens) && ReferenceEquals(cached.Bytes, byteTokens))
                map = cached.Map;
            else
            {
                map = ClientInstructionHighlightMap.Create(instruction, contentTokens, byteTokens);
                assemblyHighlightCache = (row, contentTokens, byteTokens, map);
            }
            int index = 0;
            foreach (var inline in source.Inlines.OfType<Run>())
            {
                if (ReferenceEquals(inline, run)) break;
                index++;
            }
            var linked = IsMachineText(source) ? map.FromByte(index) : map.FromContent(index);
            if (content != null) AppendAssemblyTokenRanges(ranges, content, linked.ContentTokens);
            if (bytes != null) AppendAssemblyTokenRanges(ranges, bytes, linked.ByteTokens);
        }
        if (!ranges.Any(range => ReferenceEquals(range.Block, source) && range.Start <= primary.Start &&
            range.Start + range.Length >= primary.Start + primary.Length))
            ranges.Add(new(source, primary.Start, primary.Length));
        SetAssemblyHoverRanges([.. ranges]);
    }

    private static void AppendAssemblyTokenRanges(List<AssemblyHighlightRange> ranges, AssemblySyntaxText block, int[] indices)
    {
        if (indices.Length == 0) return;
        var runs = block.Inlines.OfType<Run>().ToArray();
        var offsets = new int[runs.Length + 1];
        for (int i = 0; i < runs.Length; i++) offsets[i + 1] = offsets[i] + runs[i].Text.Length;
        var selected = indices.Where(i => i >= 0 && i < runs.Length && !IsAssemblyAnnotationRun(runs[i])).Distinct().Order().ToArray();
        for (int i = 0; i < selected.Length;)
        {
            int first = selected[i], last = first;
            while (++i < selected.Length && selected[i] == last + 1) last = selected[i];
            (int Start, int Length)? left = null, right = null;
            for (int index = first; index <= last; index++)
                if (AssemblyRunContentRange(runs[index], offsets[index]) is { } span)
                {
                    left ??= span;
                    right = span;
                }
            if (left is { } start && right is { } end)
                ranges.Add(new(block, start.Start, end.Start + end.Length - start.Start));
        }
    }

    private static bool IsAssemblyAnnotationRun(Run target)
    {
        if (target.Parent is not TextBlock block) return true;
        bool annotation = false;
        foreach (var run in block.Inlines.OfType<Run>())
        {
            annotation |= run.Tag is ClientInstructionTokenKind.MemoryValueLabel ||
                StartsAssemblyAnnotation(run.Text);
            if (ReferenceEquals(run, target)) return annotation || run.Tag == null;
        }
        return true;
    }

    private static bool StartsAssemblyAnnotation(string text)
    {
        var content = text.AsSpan().TrimStart();
        return !content.IsEmpty && content[0] is ';' or '·';
    }
}
