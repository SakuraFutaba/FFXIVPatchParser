using System.Buffers.Binary;

namespace FFXIVPatchParser;

public sealed record ActionBarHud(int LayoutNumber, int BarNumber, int Columns, int Rows, float Scale,
    bool Visible, float X, float Y, int PageNumber, bool GamepadVisible, byte Opacity)
{
    public int Width { get; init; }
    public int Height { get; init; }
    public int MeasuredFrom { get; init; }

    public (double X, double Y) GetTopLeft(int screenWidth, int screenHeight, double globalScale)
    {
        float scale = Scale * (float)globalScale;
        float x = screenWidth * X / 100f - Width * scale * (MeasuredFrom % 3) / 2;
        float y = screenHeight * Y / 100f - Height * scale * (MeasuredFrom / 3) / 2;
        return (MathF.Floor(x + 0.5f), MathF.Floor(y + 0.5f));
    }
}

public sealed record ActionBarSlot(int ClassJobId, int BarNumber, int SlotNumber, byte Type, uint Id);

public sealed partial class ActionBarConfiguration
{
    private static readonly uint[] BarHashes =
    [
        0xC48D3605, 0xFB7B6E1E, 0xF93DD047, 0xF8FFBA70, 0xFDB0ACF5,
        0xFC72C6C2, 0xFE34789B, 0xFFF612AC, 0xF4AA5591, 0xF5683FA6
    ];
    private static readonly int[] ShapeColumns = [12, 6, 4, 3, 2, 1];

    public IReadOnlyList<ActionBarHud> Layouts { get; }
    public IReadOnlyList<ActionBarSlot> Slots { get; }
    public IReadOnlyList<string> SourceFiles { get; }
    public bool? Locked { get; private set; }
    public int? ActiveHudLayout { get; private set; }
    private readonly bool?[] sharedPages = new bool?[10];

    public bool? IsShared(int pageNumber) =>
        pageNumber is >= 1 and <= 10 ? sharedPages[pageNumber - 1] : null;

    private ActionBarConfiguration(List<ActionBarHud> layouts, List<ActionBarSlot> slots, List<string> sourceFiles)
    {
        Layouts = layouts.AsReadOnly();
        Slots = slots.AsReadOnly();
        SourceFiles = sourceFiles.AsReadOnly();
    }

    public static ActionBarConfiguration Read(string path)
    {
        string directory = Path.GetFullPath(path);
        if (!Directory.Exists(directory))
        {
            string file = Path.GetFileName(directory).ToUpperInvariant();
            if (file is not ("ADDON.DAT" or "HOTBAR.DAT" or "UISAVE.DAT" or "COMMON.DAT") || !File.Exists(directory))
                throw new InvalidDataException("请选择角色设置目录或其中的快捷栏设置文件。");
            directory = Path.GetDirectoryName(directory)!;
        }

        var layouts = new List<ActionBarHud>();
        var slots = new List<ActionBarSlot>();
        var files = new List<string>();
        int? activeLayout = null;
        string addon = Path.Combine(directory, "ADDON.DAT");
        string hotbar = Path.Combine(directory, "HOTBAR.DAT");
        if (File.Exists(addon))
        {
            activeLayout = ReadLayouts(ReadPayload(addon, 0, 105), layouts);
            files.Add("ADDON.DAT");
        }
        if (File.Exists(hotbar))
        {
            ReadSlots(ReadPayload(hotbar, 2, 4), slots);
            files.Add("HOTBAR.DAT");
        }
        if (layouts.Count == 0 && slots.Count == 0)
            throw new InvalidDataException("所选目录没有可用于普通快捷栏的 HUD 布局或槽位。");
        string common = Path.Combine(directory, "COMMON.DAT");
        var configuration = new ActionBarConfiguration(layouts, slots, files) { ActiveHudLayout = activeLayout };
        if (File.Exists(common))
        {
            configuration.ReadCommon(common);
            files.Add("COMMON.DAT");
        }
        configuration.ReadRelatedSettings(directory, files);
        return configuration;
    }

    private void ReadCommon(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (file.Length > 8 * 1024 * 1024) throw new InvalidDataException("COMMON.DAT 的文件过大。");
        using var reader = new StreamReader(file);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (reader.ReadLine() is { } line)
        {
            var setting = line.AsSpan().Trim().TrimEnd('\0');
            int split = setting.IndexOfAny(' ', '\t');
            if (split < 1) continue;
            var name = setting[..split];
            bool isLock = name.SequenceEqual("HotbarLock");
            int page = 0;
            if (!isLock && (name.Length != 14 || !name.StartsWith("HotbarCommon", StringComparison.Ordinal) ||
                !char.IsAsciiDigit(name[12]) || !char.IsAsciiDigit(name[13]) ||
                !int.TryParse(name[12..], out page) || page is < 1 or > 10)) continue;
            var value = setting[split..].Trim();
            bool? flag = value.SequenceEqual("1") ? true : value.SequenceEqual("0") ? false : null;
            if (!seen.Add(name.ToString())) flag = null;
            if (isLock) Locked = flag;
            else sharedPages[page - 1] = flag;
        }
    }

    private static byte[] ReadPayload(string path, ushort type, params ushort[] versions)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        string name = Path.GetFileName(path);
        if (file.Length is < 32 or > 8 * 1024 * 1024)
            throw new InvalidDataException($"{name} 的文件长度无效。");
        Span<byte> header = stackalloc byte[16];
        file.ReadExactly(header);
        ushort actualVersion = BinaryPrimitives.ReadUInt16LittleEndian(header[2..]);
        if (BinaryPrimitives.ReadUInt16LittleEndian(header) != type || !versions.Contains(actualVersion))
            throw new InvalidDataException($"{name} 的类型或版本不受支持（版本字段 {actualVersion}，支持 {string.Join("、", versions)}）。");
        int capacity = BinaryPrimitives.ReadInt32LittleEndian(header[4..]);
        int used = BinaryPrimitives.ReadInt32LittleEndian(header[8..]);
        if (capacity != file.Length - 32 || used < 0 || used > capacity)
            throw new InvalidDataException($"{name} 声明的容量或使用长度无效。");
        var bytes = new byte[used];
        file.ReadExactly(bytes);
        return bytes;
    }

    private static ReadOnlySpan<byte> Slice(ReadOnlySpan<byte> bytes, int offset, int length)
    {
        if (offset < 0 || length < 0 || offset > bytes.Length - length)
            throw new InvalidDataException("ADDON.DAT 的偏移或长度超出数据块边界。");
        return bytes.Slice(offset, length);
    }

    private static int Int32(ReadOnlySpan<byte> bytes, int offset) =>
        BinaryPrimitives.ReadInt32LittleEndian(Slice(bytes, offset, 4));

    private static int ReadLayouts(ReadOnlySpan<byte> bytes, List<ActionBarHud> layouts)
    {
        if (!Slice(bytes, 0, 4).SequenceEqual("ADDN"u8))
            throw new InvalidDataException("ADDON.DAT 缺少 ADDN 数据头。");
        int count = Int32(bytes, 4);
        int offset = Int32(bytes, 8);
        for (int i = 0; i < count; i++)
        {
            var header = Slice(bytes, offset, 48);
            int size = Int32(header, 16);
            if (size < header.Length) throw new InvalidDataException("ADDON.DAT 的数据集长度无效。");
            var set = Slice(bytes, offset, size);
            if (header.StartsWith("Default\0"u8))
            {
                return ReadHudSection(set, Int32(header, 28), layouts);
            }
            offset += size;
        }
        throw new InvalidDataException("ADDON.DAT 中找不到 Default 界面设置数据集。");
    }

    private static int ReadHudSection(ReadOnlySpan<byte> set, int offset, List<ActionBarHud> layouts)
    {
        var section = Slice(set, offset, set.Length - offset);
        int next = Int32(section, 0);
        int entries = Int32(section, 4);
        int activeIndex = BinaryPrimitives.ReadUInt16LittleEndian(Slice(section, 8, 2));
        int layoutCount = BinaryPrimitives.ReadUInt16LittleEndian(Slice(section, 10, 2));
        if (layoutCount != 4 || entries < 0 || entries > section.Length / 32)
            throw new InvalidDataException("ADDON.DAT 的 HUD 布局数量或记录数量无效。");
        for (int layout = 1; layout <= layoutCount; layout++)
        {
            var header = Slice(section, next, 64);
            int tableOffset = Int32(header, 52);
            if (tableOffset < header.Length || tableOffset > section.Length - next)
                throw new InvalidDataException("ADDON.DAT 的 HUD 记录起点无效。");
            next += tableOffset;
            var rows = Slice(section, next, entries * 32);
            next += rows.Length;
            var seen = new HashSet<int>();
            for (int i = 0; i < entries; i++)
            {
                var row = rows.Slice(i * 32, 32);
                int index = Array.IndexOf(BarHashes, BinaryPrimitives.ReadUInt32LittleEndian(row));
                if (index < 0) continue;
                int shape = row[17];
                float x = BinaryPrimitives.ReadSingleLittleEndian(row[4..]);
                float y = BinaryPrimitives.ReadSingleLittleEndian(row[8..]);
                float scale = BinaryPrimitives.ReadSingleLittleEndian(row[12..]);
                if (shape < 1 || shape > ShapeColumns.Length || row[16] >= 10 || !seen.Add(index) ||
                    !float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(scale) || scale is < 0.6f or > 2f)
                    throw new InvalidDataException($"HUD 布局 {layout} 中快捷栏 {index + 1} 的参数无效。");
                int columns = ShapeColumns[shape - 1];
                int width = BinaryPrimitives.ReadUInt16LittleEndian(row[20..]);
                int height = BinaryPrimitives.ReadUInt16LittleEndian(row[22..]);
                if (row[24] > 8 || width == 0 || height == 0)
                    throw new InvalidDataException($"HUD 布局 {layout} 中快捷栏 {index + 1} 的锚点或尺寸无效。");
                layouts.Add(new(layout, index + 1, columns, 12 / columns, scale, (row[25] & 1) != 0,
                    x, y, row[16] + 1, (row[25] & 2) != 0, row[27])
                    { Width = width, Height = height, MeasuredFrom = row[24] });
            }
        }
        return activeIndex < layoutCount ? activeIndex + 1 : 1;
    }

    private static void ReadSlots(byte[] bytes, List<ActionBarSlot> slots)
    {
        if (bytes.Length % 8 != 0) throw new InvalidDataException("HOTBAR.DAT 的槽位记录不完整。");
        for (int i = 0; i < bytes.Length; i++) bytes[i] ^= 0x31;
        var seen = new HashSet<(int, int, int)>();
        for (int offset = 0; offset < bytes.Length; offset += 8)
        {
            var row = bytes.AsSpan(offset, 8);
            int group = row[4], bar = row[5], slot = row[6];
            if (bar >= 18 || slot >= 16 || !seen.Add((group, bar, slot)))
                throw new InvalidDataException("HOTBAR.DAT 包含重复或越界的快捷栏槽位。");
            // 0x40 及以上是独立存储的 PvP 组。普通快捷栏只显示前十栏的十二个槽位。
            if (group >= 0x40 || bar >= 10 || slot >= 12) continue;
            slots.Add(new(group, bar + 1, slot + 1, row[7], BinaryPrimitives.ReadUInt32LittleEndian(row)));
        }
    }
}
