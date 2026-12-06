namespace FFXIVPatchParser;

public sealed record ClientRichHeaderEntry(uint CompId, uint Count, string? Tool, string? ToolVersion, string? VisualStudio)
{
    public ushort ProductId => (ushort)(CompId >> 16);
    public ushort Build => (ushort)(CompId & 0xFFFF);

    internal static ClientRichHeaderEntry Decode(uint compId, uint count)
    {
        // 工具类型和版本来自 richprint 的 CompID 与 Product ID 对照。
        // 只给完整 CompID 的已知记录填写精确版本，同一个 Product ID 可被多代工具链沿用。
        var (tool, studioFamily) = (compId >> 16) switch
        {
            0x0000 or 0x0001 => ("Unmarked", null),
            0x006E => ("C++ Compiler", "VS 2005"),
            0x0084 => ("C++ Compiler", "VS 2008"),
            0x0087 => ("CVTCIL C", "VS 2008"),
            0x0093 => ("Import", "VS 2008"),
            0x0097 => ("Resource", null),
            0x009C => ("Import", "VS 2010"),
            0x00AB => ("C++ Compiler", "VS 2010"),
            0x00CE => ("C Compiler", "VS 2012"),
            0x00E1 => ("C++ Compiler", "VS 2013"),
            0x00FD => ("Alias Object", "VS 2015+"),
            0x00FF => ("CVTRES", "VS 2015+"),
            0x0100 => ("Export", "VS 2015+"),
            0x0101 => ("Import", "VS 2015+"),
            0x0102 => ("Linker", "VS 2015+"),
            0x0103 => ("MASM", "VS 2015+"),
            0x0104 => ("C Compiler", "VS 2015+"),
            0x0105 => ("C++ Compiler", "VS 2015+"),
            0x0106 => ("CVTCIL C", "VS 2015+"),
            0x0107 => ("CVTCIL C++", "VS 2015+"),
            _ => ((string?)null, null)
        };
        (string? msvc, string? studio) = compId switch
        {
            0x006EC627 => ("8.00", "VS 2005"),
            0x00847809 or 0x00937809 => ("9.00", "VS 2008 SP1"),
            0x00AB9D1B => ("10.00", "VS 2010 SP1"),
            0x00E1797D => ("12.00", "VS 2013 Update 4"),
            0x01045D6E or 0x01055D6E => ("14.00", "VS 2015 Update 2"),
            0x01055E92 => ("14.00", "VS 2015 Update 3"),
            0x01055E97 => ("14.00", "VS 2015 Update 3.1"),
            0x00FF75C4 or 0x010075C4 or 0x010275C4 or 0x010475C4 or 0x010575C4 => ("14.29", "VS 2019 16.11.24–26"),
            0x010575CA => ("14.29", "VS 2019 16.11.34–40"),
            _ => (null, null)
        };
        return new(compId, count, tool, msvc == null ? null : $"{msvc}.{compId & 0xFFFF}", studio ?? studioFamily);
    }
}
