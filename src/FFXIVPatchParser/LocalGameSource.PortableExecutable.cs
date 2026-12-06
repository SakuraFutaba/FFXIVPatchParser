using System.Globalization;
using System.Reflection.PortableExecutable;

namespace FFXIVPatchParser;

public sealed partial class LocalGameSource
{
    internal string? FindGameExecutable()
    {
        var path = Path.Combine(Path.GetDirectoryName(SqPackPath)!, "ffxiv_dx11.exe");
        return File.Exists(path) ? path : null;
    }

    public ResearchTable ReadPortableExecutableResearch(CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var file = FindGameExecutable() ?? throw new FileNotFoundException("已连接的游戏目录中没有 ffxiv_dx11.exe。");
        using var stream = File.OpenRead(file);
        using var pe = new PEReader(stream);
        return ReadPortableExecutableResearch(pe, GameVersion, out _);
    }

    internal static ResearchTable ReadPortableExecutableResearch(PEReader pe, string? build, out string? coffTimestamp,
        bool compactAddresses = false)
    {
        var headers = pe.PEHeaders;
        var header = headers.PEHeader ?? throw new InvalidDataException("客户端文件缺少 PE 可选头。");
        var coff = headers.CoffHeader;
        var rows = new List<IReadOnlyList<string>>();

        void Add(string name, string raw, string field, string value) => rows.Add([name, raw, field, value]);
        void Count(string name, uint count, string field, string? value = null) => Add(name, $"{count}", field, value ?? $"{count:N0}");
        void Size(string name, ulong bytes, string field) => Add(name, Hex(bytes), field,
            bytes <= long.MaxValue ? Workspace.Size((long)bytes) : $"{bytes:N0} B");
        void Version(string name, int number, string field) => Add(name, $"{number}", field, $"版本分量 {number}");
        void Address(string name, uint rva, string field) => Add(name, Hex(rva), field,
            DescribeAddress(headers, header.ImageBase, rva, compactAddresses));

        Add("e_magic", "0x5A4D", "DOS 头签名", "MZ");
        Add("e_lfanew", Hex((uint)(headers.CoffHeaderStartOffset - 4)), "DOS 头中指向 PE 签名的文件偏移",
            $"从文件起点向后 {headers.CoffHeaderStartOffset - 4:N0} 字节");
        Add("Signature", "0x00004550", "PE 签名", "PE 后接两个零字节");
        Add("Machine", $"0x{(ushort)coff.Machine:X4}", "目标处理器体系结构", coff.Machine switch
        {
            Machine.Amd64 => "x86-64（AMD64 / Intel 64）",
            Machine.I386 => "x86（32 位）",
            Machine.Arm64 => "ARM64",
            _ => coff.Machine.ToString()
        });
        Count("NumberOfSections", (ushort)coff.NumberOfSections, "节表所含条目数",
            $"{coff.NumberOfSections:N0} 个节 · {string.Join("、", headers.SectionHeaders.Select(section => section.Name))}");
        var stamp = unchecked((uint)coff.TimeDateStamp);
        var reproducible = pe.ReadDebugDirectory().Any(entry => entry.Type == DebugDirectoryEntryType.Reproducible);
        bool unset = stamp is 0 or uint.MaxValue;
        coffTimestamp = unset || reproducible ? null : FormatPeTimestamp(stamp);
        Add("TimeDateStamp", $"0x{stamp:X8}", "COFF 时间戳，通常为自 Unix 纪元起的秒数",
            unset ? "未设置有效时间戳" : coffTimestamp is { } date ? $"{date} 北京时间" : "可重现构建标识，不能解释为日期");
        var symbols = unchecked((uint)coff.PointerToSymbolTable);
        Add("PointerToSymbolTable", Hex(symbols), "COFF 符号表在文件中的偏移",
            symbols == 0 ? "无 COFF 符号表" : $"文件偏移 {symbols:N0} 字节");
        Count("NumberOfSymbols", unchecked((uint)coff.NumberOfSymbols), "COFF 符号记录数");
        Size("SizeOfOptionalHeader", (ushort)coff.SizeOfOptionalHeader, "COFF 头声明的可选头长度");
        Add("Characteristics", $"0x{(ushort)coff.Characteristics:X4}", "COFF 文件特征标志",
            DescribeFlags((ushort)coff.Characteristics, CoffFlags));

        Add("Magic", $"0x{(ushort)header.Magic:X4}", "可选头格式标识", header.Magic == PEMagic.PE32Plus ? "PE32+（64 位）" : "PE32（32 位）");
        Version("MajorLinkerVersion", header.MajorLinkerVersion, "链接器主版本");
        Version("MinorLinkerVersion", header.MinorLinkerVersion, "链接器次版本");
        Size("SizeOfCode", unchecked((uint)header.SizeOfCode), "所有代码节在文件中的总长度");
        Size("SizeOfInitializedData", unchecked((uint)header.SizeOfInitializedData), "已初始化数据节的总长度");
        Size("SizeOfUninitializedData", unchecked((uint)header.SizeOfUninitializedData), "未初始化数据节的总长度");
        Address("AddressOfEntryPoint", unchecked((uint)header.AddressOfEntryPoint),
            compactAddresses ? "程序入口" : "入口点相对于镜像基址的偏移（RVA）");
        Address("BaseOfCode", unchecked((uint)header.BaseOfCode), compactAddresses ? "代码起始" : "代码起始位置的 RVA");
        if (header.Magic == PEMagic.PE32) Address("BaseOfData", unchecked((uint)header.BaseOfData), "数据起始位置的 RVA");
        Add("ImageBase", Hex(header.ImageBase), "镜像的首选加载基址", $"首选虚拟地址 {Hex(header.ImageBase)}，实际加载位置可变");
        Size("SectionAlignment", unchecked((uint)header.SectionAlignment), "节在内存中的对齐单位");
        Size("FileAlignment", unchecked((uint)header.FileAlignment), "节原始数据在文件中的对齐单位");
        Version("MajorOperatingSystemVersion", header.MajorOperatingSystemVersion, "所需操作系统的主版本");
        Version("MinorOperatingSystemVersion", header.MinorOperatingSystemVersion, "所需操作系统的次版本");
        Version("MajorImageVersion", header.MajorImageVersion, "镜像版本的主版本号");
        Version("MinorImageVersion", header.MinorImageVersion, "镜像版本的次版本号");
        Version("MajorSubsystemVersion", header.MajorSubsystemVersion, "所需子系统的主版本");
        Version("MinorSubsystemVersion", header.MinorSubsystemVersion, "所需子系统的次版本");
        Size("SizeOfImage", unchecked((uint)header.SizeOfImage), "加载后的镜像总长度，含文件头");
        Size("SizeOfHeaders", unchecked((uint)header.SizeOfHeaders), "DOS 头、PE 头及节表对齐后的总长度");
        Add("CheckSum", Hex(header.CheckSum), "镜像头记录的校验和", header.CheckSum == 0 ? "未填写校验和" : $"无符号值 {header.CheckSum:N0}");
        Add("Subsystem", $"0x{(ushort)header.Subsystem:X4}", "启动时所需的 Windows 子系统", header.Subsystem switch
        {
            Subsystem.WindowsGui => "Windows 图形界面程序",
            Subsystem.WindowsCui => "Windows 控制台程序",
            Subsystem.Native => "原生系统进程或驱动程序",
            _ => header.Subsystem.ToString()
        });
        Add("DllCharacteristics", $"0x{(ushort)header.DllCharacteristics:X4}", "镜像加载和进程安全标志",
            DescribeFlags((ushort)header.DllCharacteristics, ImageFlags));
        Size("SizeOfStackReserve", header.SizeOfStackReserve, "预留的线程栈空间");
        Size("SizeOfStackCommit", header.SizeOfStackCommit, "初始提交的线程栈空间");
        Size("SizeOfHeapReserve", header.SizeOfHeapReserve, "预留的进程堆空间");
        Size("SizeOfHeapCommit", header.SizeOfHeapCommit, "初始提交的进程堆空间");
        Count("NumberOfRvaAndSizes", unchecked((uint)header.NumberOfRvaAndSizes), "可选头中声明的数据目录数");
        return new([new("字段"), new("原始值"), new("字段含义", true), new("值的含义", true)], rows,
            $"ffxiv_dx11.exe · 本地构建 {build ?? "未知"} · 时间以北京时间（UTC+8）显示");
    }

    private static string FormatPeTimestamp(uint stamp) => DateTimeOffset.FromUnixTimeSeconds(stamp).ToOffset(TimeSpan.FromHours(8))
        .ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    private static string Hex(ulong value) => $"0x{value:X}";

    private static string DescribeAddress(PEHeaders headers, ulong imageBase, uint rva, bool compact)
    {
        if (rva == 0) return "未指定";
        var parts = new List<string>();
        if (!compact)
        {
            parts.Add($"RVA {Hex(rva)}");
            if (imageBase <= ulong.MaxValue - rva) parts.Add($"首选 VA {Hex(imageBase + rva)}");
        }
        var index = headers.GetContainingSectionIndex(unchecked((int)rva));
        if (index >= 0)
        {
            var section = headers.SectionHeaders[index];
            parts.Add(section.Name);
            var delta = rva - (uint)section.VirtualAddress;
            if (delta < (uint)section.SizeOfRawData)
                parts.Add($"{(compact ? "文件" : "文件偏移")} {Hex((uint)section.PointerToRawData + (ulong)delta)}");
        }
        return parts.Count == 0 ? "位于节之外" : string.Join(" · ", parts);
    }

    private static string DescribeFlags(ushort value, (ushort Bit, string Text)[] flags)
    {
        if (value == 0) return "未设置标志";
        var labels = new List<string>();
        foreach (var (bit, text) in flags)
        {
            if ((value & bit) == 0) continue;
            labels.Add(text);
            value &= (ushort)~bit;
        }
        if (value != 0) labels.Add($"其他位 {Hex(value)}");
        return string.Join("、", labels);
    }

    private static readonly (ushort, string)[] CoffFlags =
    [
        (0x0001, "无重定位"), (0x0002, "可执行镜像"), (0x0004, "无 COFF 行号"), (0x0008, "无本地符号"),
        (0x0020, "支持大地址空间"), (0x0100, "32 位目标"), (0x0200, "移除调试数据"),
        (0x1000, "系统文件"), (0x2000, "动态链接库"), (0x4000, "仅支持单处理器")
    ];

    private static readonly (ushort, string)[] ImageFlags =
    [
        (0x0020, "高熵地址随机化"), (0x0040, "可重定位基址（ASLR）"), (0x0080, "强制代码完整性"),
        (0x0100, "支持数据执行保护（DEP）"), (0x0200, "不使用隔离清单"), (0x0400, "禁用结构化异常处理"),
        (0x0800, "不允许绑定"), (0x1000, "AppContainer"), (0x2000, "WDM 驱动程序"),
        (0x4000, "控制流保护（CFG）"), (0x8000, "终端服务器感知")
    ];
}
