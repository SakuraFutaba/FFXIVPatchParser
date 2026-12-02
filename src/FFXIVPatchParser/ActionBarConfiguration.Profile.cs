using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace FFXIVPatchParser;

public sealed record ActionBarMacroIcon(string Category, string Name, int? CompletionGroup = null, uint? CompletionKey = null);
public readonly record struct ActionBarKeyBinding(byte GameKey, byte Modifiers);

public sealed partial class ActionBarConfiguration
{
    public int? ScreenWidth { get; private set; }
    public int? ScreenHeight { get; private set; }
    public double? GlobalScale { get; private set; }
    public bool? ShowBarNumbers { get; private set; }
    public bool? AllowBarCycling { get; private set; }
    public int? SavedGearsetClassJobId { get; private set; }
    private bool? emptySlotsVisible;
    private readonly Dictionary<(int Bar, int Slot), ActionBarKeyBinding[]> keyBindings = [];
    private readonly Dictionary<(byte Type, uint Id), uint> profileIcons = [];
    private readonly Dictionary<uint, ActionBarMacroIcon> macroIconCommands = [];
    private readonly List<string> importNotes = [];
    public IReadOnlyList<string> ImportNotes => importNotes;
    public bool? ShowEmptySlots(int barNumber) => barNumber is >= 1 and <= 10 ? emptySlotsVisible : null;
    public string? KeyLabel(int bar, int slot, bool useInternationalStyle = true) => keyBindings.TryGetValue((bar, slot), out var keys)
        ? FormatKey(keys[0].GameKey, keys[0].Modifiers, useInternationalStyle ? KeyLabelStyle.International : KeyLabelStyle.Chinese)
        : null;

    public string? KeyLabelForDetails(int bar, int slot) => keyBindings.TryGetValue((bar, slot), out var keys)
        ? FormatKey(keys[0].GameKey, keys[0].Modifiers, KeyLabelStyle.Details)
        : null;
    public IReadOnlyList<ActionBarKeyBinding> KeyBindings(int bar, int slot) => keyBindings.GetValueOrDefault((bar, slot)) ?? [];
    public uint? ProfileIconId(byte type, uint id) => profileIcons.TryGetValue((type, id), out uint icon) ? icon : null;
    public ActionBarMacroIcon? MacroIconCommand(uint id) => macroIconCommands.GetValueOrDefault(id);

    private void ReadRelatedSettings(string directory, List<string> files)
    {
        ReadOptional("CONTROL0.DAT", ReadKeyboardControls);
        ReadOptional("KEYBIND.DAT", ReadKeyLabels);
        ReadOptional("MACRO.DAT", ReadMacroIcons);
        ReadOptional("GEARSET.DAT", ReadGearsetIcons);
        string? parent = Path.GetDirectoryName(directory);
        if (parent != null) ReadOptional("FFXIV.CFG", ReadDisplaySettings, parent);

        void ReadOptional(string name, Action<string> read, string? folder = null)
        {
            string path = Path.Combine(folder ?? directory, name);
            if (!File.Exists(path)) return;
            try
            {
                read(path);
                files.Add(name);
            }
            catch (InvalidDataException ex)
            {
                importNotes.Add($"{name}：{ex.Message}");
            }
        }
    }

    private static Dictionary<string, int?> ReadNumbers(string path, params string[] keys)
    {
        var values = new Dictionary<string, int?>(StringComparer.Ordinal);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length > 8 * 1024 * 1024) throw new InvalidDataException("文件过大。");
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            var text = line.AsSpan().Trim().TrimEnd('\0');
            int end = text.IndexOfAny(' ', '\t');
            if (end <= 0) continue;
            string key = text[..end].ToString();
            if (!keys.Contains(key, StringComparer.Ordinal)) continue;
            bool valid = int.TryParse(text[end..].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value);
            if (!values.TryAdd(key, valid ? value : null)) values[key] = null;
        }
        return values;
    }

    private void ReadKeyboardControls(string path)
    {
        var values = ReadNumbers(path, "HotbarDispSetNum", "HotbarEmptyVisible", "HotbarDispSetChangeType");
        ShowBarNumbers = Flag("HotbarDispSetNum");
        AllowBarCycling = Flag("HotbarDispSetChangeType");
        emptySlotsVisible = Flag("HotbarEmptyVisible");
        bool? Flag(string key) => values.GetValueOrDefault(key) switch { 1 => true, 0 => false, _ => null };
    }

    private void ReadDisplaySettings(string path)
    {
        var values = ReadNumbers(path, "ScreenMode", "ScreenWidth", "ScreenHeight", "FullScreenWidth", "FullScreenHeight", "UiHighScale");
        bool full = values.GetValueOrDefault("ScreenMode") == 1;
        int? width = values.GetValueOrDefault(full ? "FullScreenWidth" : "ScreenWidth");
        int? height = values.GetValueOrDefault(full ? "FullScreenHeight" : "ScreenHeight");
        if (width is > 0 and <= 32768 && height is > 0 and <= 32768)
        {
            ScreenWidth = width;
            ScreenHeight = height;
            int limit = width >= 3456 && height >= 1944 ? 3 : width >= 2304 && height >= 1296 ? 2 :
                width >= 1728 && height >= 972 ? 1 : 0;
            if (values.GetValueOrDefault("UiHighScale") is int high && high is >= 0 and <= 3)
                GlobalScale = Math.Min(limit, high) switch { 1 => 1.5, 2 => 2, 3 => 3, _ => 1 };
        }
    }

    private delegate void ReadTag(byte tag, ReadOnlySpan<byte> value);

    private static void ReadTags(string path, ushort type, ushort version, ReadTag consume)
    {
        var data = ReadPayload(path, type, version);
        if (data.Length == 0 || data[0] != 0xff) throw new InvalidDataException("缺少字段区起始标记。");
        for (int i = 1; i < data.Length; i++) data[i] ^= 0x73;
        for (int i = 1; i < data.Length;)
        {
            if (data.Length - i < 3) throw new InvalidDataException("字段头不完整。");
            int length = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(i + 1));
            if (length < 1 || length > data.Length - i - 3 || data[i + 2 + length] != 0)
                throw new InvalidDataException("字段长度或结尾无效。");
            consume(data[i], data.AsSpan(i + 3, length - 1));
            i += length + 3;
        }
    }

    private void ReadKeyLabels(string path)
    {
        var bindings = new Dictionary<(int, int), ActionBarKeyBinding[]>();
        (int, int)? target = null;
        ReadTags(path, 3, 101, (tag, value) =>
        {
            if (tag == 'T')
            {
                target = null;
                if (!value.StartsWith("HOTBAR_"u8)) return;
                var suffix = value[7..];
                int split = suffix.IndexOf((byte)'_');
                if (split < 1 || split != suffix.Length - 2 ||
                    !int.TryParse(suffix[..split], NumberStyles.None, CultureInfo.InvariantCulture, out int bar) || bar is < 1 or > 10) return;
                int slot = suffix[^1] switch { >= (byte)'1' and <= (byte)'9' => suffix[^1] - '0', (byte)'0' => 10,
                    (byte)'A' => 11, (byte)'B' => 12, _ => 0 };
                if (slot != 0) target = (bar, slot);
            }
            else if (target is { } cell && tag == 'C')
            {
                target = null;
                if (value.Length != 12 || value[2] != '.' || value[5] != ',' || value[8] != '.' || value[11] != ',') return;
                var keys = new List<ActionBarKeyBinding>(2);
                for (int index = 0; index <= 6; index += 6)
                {
                    if (!byte.TryParse(value.Slice(index, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte key) ||
                        !byte.TryParse(value.Slice(index + 3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte modifiers)) return;
                    if (key != 0 && modifiers <= 7) keys.Add(new(key, modifiers));
                }
                if (keys.Count == 0) return;
                bindings[cell] = keys.ToArray();
            }
        });
        foreach (var pair in bindings) keyBindings.Add(pair.Key, pair.Value);
    }

    private enum KeyLabelStyle { International, Chinese, Details }

    private static string? FormatKey(byte key, byte modifiers, KeyLabelStyle style)
    {
        string? label = key switch
        {
            >= 0x30 and <= 0x39 or >= 0x41 and <= 0x5a => ((char)key).ToString(),
            >= 0x60 and <= 0x69 => $"º{key - 0x60}", >= 0x70 and <= 0x7b => $"F{key - 0x6f}",
            0xa0 => "M1", 0xa1 => "M3", 0xa2 => "M2", 0xa3 => "M4", 0xa4 => "M5", 0xa5 => "<M", 0xa6 => "M>",
            0x08 => "BS", 0x09 => "TB", 0x0d => "ETR", 0x14 => "CL", 0x1b => "ESC",
            0x20 => "SPC", 0x21 => "PU", 0x22 => "PD", 0x23 => "END", 0x24 => "HM",
            0x25 => "(L)", 0x26 => "(U)", 0x27 => "(R)", 0x28 => "(D)", 0x2e => "DEL",
            0x6a => "º*", 0x6b => "º+", 0x6d => "º-", 0x6e => "ºDL", 0x6f => "º/",
            >= 0x80 and <= 0x8e when OperatingSystem.IsWindows() => KeyboardLayoutKey(key), _ => null
        };
        if (label == null || modifiers > 7) return null;
        if (style == KeyLabelStyle.International)
        {
            // MiedingerMid 用这些码位绘制日语热栏的小 C、小 A 和上箭头。
            return ((modifiers & 2) != 0 ? "¢" : "") + ((modifiers & 4) != 0 ? "ª" : "") +
                ((modifiers & 1) != 0 ? "§" : "") + label;
        }
        if (style == KeyLabelStyle.Chinese)
            return ((modifiers & 2) != 0 ? "c" : "") + ((modifiers & 4) != 0 ? "a" : "") +
                ((modifiers & 1) != 0 ? "s" : "") + label;
        if (label.StartsWith('º')) label = $"小键盘 {label[1..]}";
        return ((modifiers & 2) != 0 ? "Ctrl+" : "") + ((modifiers & 4) != 0 ? "Alt+" : "") +
            ((modifiers & 1) != 0 ? "Shift+" : "") + label;
    }

    [DllImport("user32.dll", EntryPoint = "MapVirtualKeyW", ExactSpelling = true)]
    private static extern uint MapVirtualKey(uint code, uint mapType);
    [DllImport("user32.dll", EntryPoint = "GetKeyNameTextW", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int GetKeyNameText(int scanCode, StringBuilder text, int capacity);

    private static string? KeyboardLayoutKey(byte key)
    {
        // TextService 将游戏的键码映射到 Win32 虚拟键，再按当前键盘布局取名。
        int scanCode = (int)MapVirtualKey(GamePunctuationKeys[key - 0x80], 0);
        if (scanCode == 0) return null;
        var text = new StringBuilder(32);
        return GetKeyNameText(scanCode << 16, text, text.Capacity) > 0 ? text.ToString() : null;
    }

    private static ReadOnlySpan<byte> GamePunctuationKeys => [0x90, 0x91, 0xbb, 0xbc, 0xbd, 0xbe, 0xbf, 0xba, 0xc0, 0xdb, 0xdc, 0xdd, 0xde, 0xdf, 0xe2];

    public static byte ToActionBarGameKey(byte virtualKey)
    {
        int punctuation = GamePunctuationKeys.IndexOf(virtualKey);
        return punctuation < 0 ? virtualKey : (byte)(0x80 + punctuation);
    }

    private void ReadMacroIcons(string path)
    {
        var icons = new Dictionary<uint, uint>();
        var commands = new Dictionary<uint, ActionBarMacroIcon>();
        int slot = -1;
        ReadTags(path, 1, 2, (tag, value) =>
        {
            if (tag == 'T') { slot++; return; }
            if (slot is < 0 or >= 100) throw new InvalidDataException("宏槽位数量无效。");
            if (tag == 'I' && uint.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint icon) && icon > 0)
                icons[(uint)slot] = icon;
            if (tag != 'L' || value.IsEmpty || value[0] != '/') return;
            int split = value.IndexOfAny((byte)' ', (byte)'\t');
            if (split < 1) return;
            var keyword = value[..split];
            if (!keyword.SequenceEqual("/micon"u8) && !keyword.SequenceEqual("/macroicon"u8) && !keyword.SequenceEqual("/宏图标"u8)) return;
            var argument = value[(split + 1)..];
            while (!argument.IsEmpty && argument[0] is (byte)' ' or (byte)'\t') argument = argument[1..];
            bool quoted = !argument.IsEmpty && argument[0] == '"';
            var fixedName = quoted ? argument[1..] : argument;
            if (fixedName.StartsWith([ (byte)2, (byte)0x2e ]))
            {
                int cursor = 2;
                if (!ReadPackedUInt(fixedName, ref cursor, out uint length) || length > fixedName.Length - cursor - 1) return;
                int end = cursor + (int)length;
                if (fixedName[end] != 3 || !ReadPackedUInt(fixedName[..end], ref cursor, out uint group) ||
                    group >= 255 || !ReadPackedUInt(fixedName[..end], ref cursor, out uint key) || cursor != end) return;
                var rest = fixedName[(end + 1)..];
                if (quoted)
                {
                    if (rest.IsEmpty || rest[0] != '"') return;
                    rest = rest[1..];
                }
                string fixedCategory = Encoding.UTF8.GetString(rest).Trim().ToLowerInvariant();
                if (fixedCategory.IndexOfAny([' ', '\t']) < 0)
                    commands.TryAdd((uint)slot, new(fixedCategory.Length == 0 ? "action" : fixedCategory, "", (int)group + 1, key));
                return;
            }
            var args = Encoding.UTF8.GetString(argument).Trim();
            string name, category;
            if (args.StartsWith('"'))
            {
                int end = args.IndexOf('"', 1);
                if (end < 2) return;
                name = args[1..end];
                category = args[(end + 1)..].Trim();
            }
            else
            {
                int end = args.IndexOfAny([' ', '\t']);
                name = end < 0 ? args : args[..end];
                category = end < 0 ? "" : args[end..].Trim();
            }
            if (name.Length > 0 && category.IndexOfAny([' ', '\t']) < 0)
                commands.TryAdd((uint)slot, new(category == "" ? "action" : category.ToLowerInvariant(), name));
        });
        if (slot != 99) throw new InvalidDataException("宏文件缺少槽位。");
        foreach (var pair in icons) profileIcons[(7, pair.Key)] = pair.Value;
        foreach (var pair in commands) macroIconCommands.Add(pair.Key, pair.Value);
    }

    // SeString 的整数表达式以低四位掩码指示后续哪些大端字节存在。
    private static bool ReadPackedUInt(ReadOnlySpan<byte> bytes, ref int index, out uint value)
    {
        value = 0;
        if (index >= bytes.Length) return false;
        int first = bytes[index++];
        if (first is > 0 and < 0xd0) { value = (uint)(first - 1); return true; }
        if (first is < 0xf0 or > 0xfe) return false;
        int mask = (first + 1) & 15;
        for (int bit = 3; bit >= 0; bit--)
        {
            if ((mask & (1 << bit)) == 0) continue;
            if (index >= bytes.Length) return false;
            value |= (uint)bytes[index++] << (bit * 8);
        }
        return true;
    }

    private void ReadGearsetIcons(string path)
    {
        // 109 与 110 版的文件头后均为 5 字节前缀、100 个编号套装和一个附加记录。
        var data = ReadPayload(path, 5, 109, 110);
        if (data.Length != 45657) throw new InvalidDataException("套装记录长度无效。");
        var icons = new Dictionary<uint, uint>();
        for (int i = 0; i < 100; i++)
        {
            var record = data.AsSpan(5 + i * 452, 452);
            if ((record[0] ^ 0x73) != i) throw new InvalidDataException("套装编号与记录位置不符。");
            int job = record[49] ^ 0x73;
            if (((record[55] ^ 0x73) & 1) != 0 && job != 0) icons[(uint)i] = 62800u + (uint)job;
        }
        foreach (var pair in icons) profileIcons[(15, pair.Key)] = pair.Value;
        int current = data[2] ^ 0x73;
        if (icons.TryGetValue((uint)current, out uint currentIcon))
            SavedGearsetClassJobId = (int)(currentIcon - 62800);
    }
}
