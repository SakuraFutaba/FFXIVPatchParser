namespace FFXIVPatchParser.Desktop;

// Core 行号包含所有节、函数声明和内容。这里只记录折叠所跳过的连续范围。
internal sealed class ImageRowProjection
{
    private readonly record struct HiddenRange(int First, int End, int HiddenBefore)
    {
        public int VisibleStart => First - HiddenBefore;
        public int HiddenThrough => HiddenBefore + End - First;
    }

    private readonly HiddenRange[] hidden;
    public int Count { get; }

    public ImageRowProjection(int sourceCount, IEnumerable<ClientImageFoldRegion> collapsed)
    {
        var ranges = new List<HiddenRange>();
        foreach (var region in collapsed.OrderBy(region => region.HeaderRow).ThenByDescending(region => region.EndRowExclusive))
        {
            int first = region.HeaderRow + 1;
            int end = Math.Min(sourceCount, region.EndRowExclusive);
            if (end <= first) continue;
            if (ranges.Count > 0 && first <= ranges[^1].End)
            {
                if (end > ranges[^1].End) ranges[^1] = ranges[^1] with { End = end };
            }
            else ranges.Add(new(first, end, ranges.Count == 0 ? 0 : ranges[^1].HiddenThrough));
        }
        hidden = ranges.ToArray();
        Count = sourceCount - (hidden.Length > 0 ? hidden[^1].HiddenThrough : 0);
    }

    public int SourceIndexAt(int visibleRow)
    {
        int range = FindRange(visibleRow, visible: true);
        return range < 0 ? visibleRow : visibleRow + hidden[range].HiddenThrough;
    }

    public int VisibleIndexOf(int sourceRow)
    {
        if (sourceRow < 0) return -1;
        int range = FindRange(sourceRow, visible: false);
        if (range < 0) return sourceRow;
        return sourceRow < hidden[range].End ? -1 : sourceRow - hidden[range].HiddenThrough;
    }

    public int VisibleAnchorOf(int sourceRow)
    {
        int range = FindRange(sourceRow, visible: false);
        if (range < 0) return sourceRow;
        var skipped = hidden[range];
        return sourceRow < skipped.End ? skipped.VisibleStart - 1 : sourceRow - skipped.HiddenThrough;
    }

    private int FindRange(int row, bool visible)
    {
        int low = 0, high = hidden.Length;
        while (low < high)
        {
            int middle = low + (high - low) / 2;
            int start = visible ? hidden[middle].VisibleStart : hidden[middle].First;
            if (start <= row) low = middle + 1;
            else high = middle;
        }
        return low - 1;
    }
}
