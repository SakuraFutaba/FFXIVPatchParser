using Iced.Intel;

namespace FFXIVPatchParser.Desktop;

public partial class ExeFunctionResearchView
{
    private const int NearbyJumpRows = 50;
    private const int CachedBranchFunctions = 24;
    private readonly Dictionary<uint, AssemblyBranchGutter.Edge[]> imageFunctionBranches = [];
    private readonly Queue<uint> imageBranchCacheOrder = new();

    private void ResetImageBranches()
    {
        imageFunctionBranches.Clear();
        imageBranchCacheOrder.Clear();
    }

    private IReadOnlyList<AssemblyBranchGutter.Edge> ReadImageBranches(int first, int last)
    {
        if (imageListing is not { } listing || imageRows is not { } rows) return [];
        var edges = new List<AssemblyBranchGutter.Edge>();
        var visibleFunctions = new HashSet<ClientFunctionDirectoryEntry>();
        int start = Math.Max(0, first - NearbyJumpRows);
        int end = Math.Min(rows.Count - 1, last + NearbyJumpRows);
        for (int visibleStart = start; visibleStart <= end;)
        {
            int sourceStart = rows.SourceIndexAt(visibleStart);
            int sourceEnd = sourceStart;
            int next = visibleStart + 1;
            while (next <= end && rows.SourceIndexAt(next) == sourceEnd + 1) { sourceEnd++; next++; }
            foreach (var (sourceRow, rva, _, instruction) in listing.EnumerateInstructions(sourceStart, false, default))
            {
                if (sourceRow > sourceEnd) break;
                int position = visibleStart + sourceRow - sourceStart;
                var function = FindDirectoryEntry(rva)?.Directory;
                bool visible = position >= first && position <= last;
                if (visible && function is { } entry) visibleFunctions.Add(entry);
                if (!TryBranchTarget(instruction, out uint target)) continue;
                bool local = function is { } source && FindDirectoryEntry(target)?.Rva == source.Rva;
                if (local) continue;
                int targetRow = rows.VisibleIndexOf(listing.FindInstructionRow(target));
                if (targetRow < 0) continue;
                bool remote = Math.Abs(position - targetRow) > NearbyJumpRows;
                if (remote ? visible : Math.Min(position, targetRow) <= last && Math.Max(position, targetRow) >= first)
                    edges.Add(new(position, targetRow, instruction.FlowControl == FlowControl.ConditionalBranch, remote));
            }
            visibleStart = next;
        }

        foreach (var function in visibleFunctions)
            foreach (var edge in ReadFunctionBranches(listing, function))
            {
                int source = rows.VisibleIndexOf(edge.Source), target = rows.VisibleIndexOf(edge.Target);
                if (source >= 0 && target >= 0 && Math.Min(source, target) <= last && Math.Max(source, target) >= first)
                    edges.Add(edge with { Source = source, Target = target });
            }
        return edges;
    }

    private AssemblyBranchGutter.Edge[] ReadFunctionBranches(ClientFunctionIndex.ImageListing listing, ClientFunctionDirectoryEntry function)
    {
        if (imageFunctionBranches.TryGetValue(function.Rva, out var cached)) return cached;
        var edges = new List<AssemblyBranchGutter.Edge>();
        int first = listing.FindRva(function.Rva);
        if (first < 0) return [];
        foreach (var (row, rva, _, instruction) in listing.EnumerateInstructions(first, false, default))
        {
            if (rva >= function.EndRva) break;
            if (rva < function.Rva || !TryBranchTarget(instruction, out uint target) || target < function.Rva ||
                target >= function.EndRva || FindDirectoryEntry(rva)?.Rva != function.Rva || FindDirectoryEntry(target)?.Rva != function.Rva) continue;
            int end = listing.FindInstructionRow(target);
            if (end < 0) continue;
            edges.Add(new(row, end, instruction.FlowControl == FlowControl.ConditionalBranch));
        }
        if (imageBranchCacheOrder.Count >= CachedBranchFunctions) imageFunctionBranches.Remove(imageBranchCacheOrder.Dequeue());
        imageBranchCacheOrder.Enqueue(function.Rva);
        return imageFunctionBranches[function.Rva] = edges.ToArray();
    }

    private static bool TryBranchTarget(Instruction instruction, out uint target)
    {
        target = 0;
        if (instruction.FlowControl is not (FlowControl.UnconditionalBranch or FlowControl.ConditionalBranch) ||
            instruction.Op0Kind is not (OpKind.NearBranch16 or OpKind.NearBranch32 or OpKind.NearBranch64) ||
            instruction.NearBranchTarget > uint.MaxValue) return false;
        target = (uint)instruction.NearBranchTarget;
        return true;
    }

}
