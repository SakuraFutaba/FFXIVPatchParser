namespace FFXIVPatchParser;

public readonly record struct ClientImageFoldRegion(int HeaderRow, int EndRowExclusive, uint Rva, bool IsSection)
{
    public int? NextHeaderRow { get; init; }
}

public sealed partial class ClientFunctionIndex
{
    public sealed partial class ImageListing
    {
        private readonly int[] sectionHeaderRows;

        public ClientImageFoldRegion? TryGetFoldRegion(int row)
        {
            int marker = Array.BinarySearch(declarationRows, row);
            if (marker < 0) return null;
            int index = declarationFunctions[marker];
            return index < 0 ? SectionRegion(~index) : FunctionRegion(marker);
        }

        public ClientImageFoldRegion? FindSectionRegion(int row)
        {
            var region = FindSectionHeaderAtOrBefore(row);
            return region is { } current && row < current.EndRowExclusive ? region : null;
        }

        public ClientImageFoldRegion? FindFunctionRegion(int row)
        {
            var region = FindFunctionHeaderAtOrBefore(row);
            return region is { } current && row < current.EndRowExclusive ? region : null;
        }

        public ClientImageFoldRegion? FindSectionHeaderAtOrBefore(int row)
        {
            if ((uint)row >= Count) return null;
            int index = Array.BinarySearch(sectionHeaderRows, row);
            if (index < 0) index = ~index - 1;
            return index < 0 ? null : SectionRegion(index);
        }

        public ClientImageFoldRegion? FindFunctionHeaderAtOrBefore(int row)
        {
            if ((uint)row >= Count) return null;
            int marker = Array.BinarySearch(declarationRows, row);
            if (marker < 0) marker = ~marker - 1;
            if (marker < 0 || declarationFunctions[marker] < 0) return null;
            return FunctionRegion(marker);
        }

        private ClientImageFoldRegion SectionRegion(int index)
        {
            var section = sectionDeclarations[index];
            return new(sectionHeaderRows[index], ToDisplayRow(section.EndRawRow, beforeDeclarations: true),
                section.Rva, true)
            {
                NextHeaderRow = index + 1 < sectionHeaderRows.Length ? sectionHeaderRows[index + 1] : null
            };
        }

        private ClientImageFoldRegion FunctionRegion(int marker)
        {
            var function = owner.DirectoryFunctions[declarationFunctions[marker]];
            int header = declarationRows[marker];
            int end = header + 1;
            if (function.EndRva > function.Rva &&
                FindSpan(rvaSpans, function.EndRva - 1, file: false) is { Rva: uint start } span)
            {
                int byteOffset = checked((int)(function.EndRva - start));
                int after = byteOffset >= span.Size ? span.FirstRow + span.Rows : FindWithin(span, byteOffset, out _);
                end = Math.Max(end, ToDisplayRow(after, beforeDeclarations: true));
            }
            // 两条声明可以共享入口地址；映像视图中的折叠区间在下一条声明前结束。
            int next = marker + 1;
            if (next < declarationRows.Length) end = Math.Min(end, declarationRows[next]);
            while (next < declarationRows.Length && declarationFunctions[next] < 0) next++;
            return new(header, end, function.Rva, false)
            {
                NextHeaderRow = next < declarationRows.Length ? declarationRows[next] : null
            };
        }
    }
}
