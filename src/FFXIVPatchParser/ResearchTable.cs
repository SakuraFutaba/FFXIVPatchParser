namespace FFXIVPatchParser;

public sealed record ResearchColumn(string Title, bool Wide = false, bool Numeric = false);
public sealed record ResearchTable(IReadOnlyList<ResearchColumn> Columns, IReadOnlyList<IReadOnlyList<string>> Rows,
    string Summary, IReadOnlyList<long?[]>? ExecutableOffsets = null);
