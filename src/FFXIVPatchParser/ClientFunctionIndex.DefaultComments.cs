namespace FFXIVPatchParser;

public sealed partial class ClientFunctionIndex
{
    private IReadOnlyDictionary<uint, string>? defaultAssemblyComments;

    public string? GetDefaultAssemblyComment(uint rva)
    {
        // 注释按目标构建的实际指令绑定。用户保存的注释由视图优先读取。
        defaultAssemblyComments ??= Functions.SelectMany(function => function.Pseudocode)
            .Where(note => note.Rva != 0 && !string.IsNullOrWhiteSpace(note.Comment))
            .GroupBy(note => note.Rva)
            .ToDictionary(notes => notes.Key,
                notes => string.Join(" · ", notes.Select(note => note.Comment).Distinct(StringComparer.Ordinal)));
        return defaultAssemblyComments.GetValueOrDefault(rva);
    }
}
