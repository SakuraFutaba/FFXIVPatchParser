namespace FFXIVPatchParser.Desktop;

public partial class ExeFunctionResearchView
{
    private readonly Dictionary<string, Dictionary<int, ClientImageFoldRegion>> imageFoldStates = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<int, ClientImageFoldRegion> collapsedImageRegions = [];

    private bool ToggleImageRegion(int sourceHeaderRow)
    {
        if (imageListing is not { } listing || imageRows is not { Count: > 0 } rows ||
            listing.TryGetFoldRegion(sourceHeaderRow) is not { } region ||
            region.EndRowExclusive <= region.HeaderRow + 1) return false;

        int sourceTop = rows.SourceIndexAt(Math.Clamp(imageTopRow, 0, rows.Count - 1));
        int? sourceSelection = (AssemblyRows.SelectedItem as AssemblyRow)?.SourceImageIndex;
        if (!collapsedImageRegions.Remove(sourceHeaderRow)) collapsedImageRegions.Add(sourceHeaderRow, region);

        var scroll = ImageScroller();
        bool wasChanging = changingImageLocation;
        changingImageLocation = true;
        try
        {
            RefreshImageProjection(rows);
            imageTopRow = rows.VisibleAnchorOf(sourceTop);
            AssemblyRows.SelectedIndex = sourceSelection is int original && original >= 0 ? rows.VisibleAnchorOf(original) : -1;
            if (scroll != null) scroll.ScrollToVerticalOffset(imageTopRow);
            else AssemblyRows.ScrollIntoView(rows.RowAt(imageTopRow));
        }
        finally { changingImageLocation = wasChanging; }

        QueueImageSelectionUpdate();
        QueueImageHeaderUpdate();
        return true;
    }

    private AssemblyRow RevealImageRow(int sourceRow)
    {
        var rows = imageRows!;
        int currentRow = rows.VisibleIndexOf(sourceRow);
        if (currentRow >= 0) return rows.RowAt(currentRow);

        // 原始地址和搜索结果独立于折叠状态。跳转只展开遮挡目标的祖先。
        foreach (var fold in collapsedImageRegions.Values.Where(item =>
                     sourceRow > item.HeaderRow && sourceRow < item.EndRowExclusive).ToArray())
            collapsedImageRegions.Remove(fold.HeaderRow);
        bool wasChanging = changingImageLocation;
        changingImageLocation = true;
        try { RefreshImageProjection(rows); }
        finally { changingImageLocation = wasChanging; }
        return rows.RowAt(rows.VisibleIndexOf(sourceRow));
    }

    private void RefreshImageProjection(ImageRows rows)
    {
        EndAssemblyDrag();
        ClearAssemblyTextSelection();
        // Reset 后旧选择已没有原来的索引。先按旧映射清除，避免 WPF 遍历整张表寻找旧行。
        AssemblyRows.UnselectAll();
        if (AssemblyRows.CurrentCell.IsValid) AssemblyRows.CurrentCell = default;
        rows.RefreshFolds();
        AssemblyBranches.SetImageSource(ReadImageBranches);
    }
}
