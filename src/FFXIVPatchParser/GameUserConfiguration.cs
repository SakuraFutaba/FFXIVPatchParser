using System.Buffers.Binary;
using System.Text;

namespace FFXIVPatchParser;

public static class GameUserConfiguration
{
    private static readonly string[] BinaryNames = ["ADDON", "MACRO", "HOTBAR", "KEYBIND", "LOGFLTR",
        "GEARSET", "ACQ", "ITEMODR", "ITEMFDR", "UISAVE", "GS"];
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public static ResearchTable? Read(string path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string name = Path.GetFileName(path).ToUpperInvariant();
        if (name.EndsWith(".OLD", StringComparison.Ordinal)) name = name[..^4];
        const string appearancePrefix = "FFXIV_CHARA_";
        if (name.Length == appearancePrefix.Length + 6 && name.StartsWith(appearancePrefix, StringComparison.Ordinal) &&
            name.EndsWith(".DAT", StringComparison.Ordinal) && char.IsAsciiDigit(name[appearancePrefix.Length]) &&
            char.IsAsciiDigit(name[appearancePrefix.Length + 1]))
            return ReadAppearance(path);

        bool text = name is "FFXIV.CFG" or "FFXIV_BOOT.CFG" or "COMMON.DAT" or "CONTROL0.DAT" or "CONTROL1.DAT";
        int type = name.EndsWith(".DAT", StringComparison.Ordinal)
            ? Array.IndexOf(BinaryNames, Path.GetFileNameWithoutExtension(name)) : -1;
        if (name == "MACROSYS.DAT") type = 1;
        if (!text && type < 0) return null;

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length > 8 * 1024 * 1024) return null;
        byte[] bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        if (text) return ReadText(bytes, cancellationToken);
        if (bytes.Length < 32 || BinaryPrimitives.ReadUInt16LittleEndian(bytes) != type) return null;
        int capacity = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(4));
        int used = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(8));
        if (capacity != bytes.Length - 32 || used < 0 || used > capacity) return null;
        int version = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(2));
        string summary = $"{name} · 类型 {type} · 版本字段 {version} · 已用 {used:N0} / 容量 {capacity:N0} 字节";
        if (type == 5 && version == 110 && bytes.Length == 45689 && used == capacity)
            return ReadGearsets(path, cancellationToken, summary);
        if (type == 6) summary += " · 近期私聊联系人";
        if (type is 1 or 3 or 6 && bytes[16] == 0xff && used > 0)
        {
            var rows = new List<IReadOnlyList<string>>();
            int end = 16 + used;
            for (int i = 17; i < end; i++) bytes[i] ^= 0x73;
            for (int i = 17; i < end;)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (end - i < 3) return null;
                char tag = (char)bytes[i];
                int length = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(i + 1));
                if (tag < ' ' || tag > '~' || length < 1 || length > end - i - 3 || bytes[i + 2 + length] != 0) return null;
                string value;
                try { value = Utf8.GetString(bytes, i + 3, length - 1); }
                catch (DecoderFallbackException) { return null; }
                string field = type == 1 ? tag switch { 'T' => "标题", 'I' => "图标 ID", 'K' => "图标键", 'L' => "宏命令行", _ => "" } : "";
                rows.Add([$"0x{i:X}", tag.ToString(), field, value]);
                i += 3 + length;
            }
            return new([new("文件偏移"), new("标签"), new("字段"), new("内容", true)], rows, $"{summary} · {rows.Count:N0} 个字段");
        }
        return new([new("文件偏移"), new("字段"), new("值")],
            [["0x00", "类型", type.ToString()], ["0x02", "版本字段", version.ToString()],
             ["0x04", "容量（字节）", capacity.ToString()], ["0x08", "已用（字节）", used.ToString()]], summary);
    }

    private static ResearchTable ReadAppearance(string path)
    {
        var preset = CharacterAppearancePreset.Read(path);
        return new([new("字段"), new("值", true)],
            [["角色模型", preset.Code], ["部族 ID", $"{preset.Tribe}"], ["脸型", $"{preset.Face}"], ["发型", $"{preset.Hair}"],
             ["身高", $"{preset.Height}"], ["胸围", $"{preset.Bust}"], ["肤色", $"{preset.SkinColor}"],
             ["发色", $"{preset.HairColor}"], ["挑染", preset.Highlights?.ToString() ?? "关闭"],
             ["左瞳色", $"{preset.EyeColor}"], ["右瞳色", $"{preset.RightEyeColor}"], ["唇色", $"{preset.LipColor}"],
             ["面妆", $"{preset.FacePaint}"], ["面妆颜色", $"{preset.FacePaintColor}"],
             ["面妆反转", preset.FacePaintReversed ? "是" : "否"]],
            "角色外观存档 · 版本 5 · 校验通过");
    }

    private static ResearchTable ReadGearsets(string path, CancellationToken token, string summary)
    {
        var sets = SavedGearset.Read(path);
        var rows = new List<IReadOnlyList<string>>();
        foreach (var set in sets)
        {
            token.ThrowIfCancellationRequested();
            var plate = set.Plate > 0 ? $"{set.Plate}" : "";
            var headgear = set.HeadgearVisible ? "显示" : "隐藏";
            if (set.Pieces.Count == 0)
                rows.Add([$"{set.Number}", set.Name, plate, headgear, "", "", "", "", ""]);
            foreach (var piece in set.Pieces)
                rows.Add([$"{set.Number}", set.Name, plate, headgear, piece.Slot, $"{piece.Item}",
                    piece.Glamour == 0 ? "" : $"{piece.Glamour}", $"{piece.Stain1}", $"{piece.Stain2}"]);
        }
        return new([new("套装号"), new("套装", Wide: true), new("关联幻化模板"), new("头部装备"), new("部位"),
            new("道具 ID"), new("投影道具 ID"), new("染剂 1"), new("染剂 2")], rows, $"{summary} · {sets.Count:N0} 套");
    }

    private static ResearchTable? ReadText(byte[] bytes, CancellationToken token)
    {
        string content;
        try { content = Utf8.GetString(bytes).TrimStart('\uFEFF').TrimEnd('\0'); }
        catch (DecoderFallbackException) { return null; }
        if (content.Contains('\0')) return null;
        var rows = new List<IReadOnlyList<string>>();
        using var reader = new StringReader(content);
        string section = "";
        while (reader.ReadLine() is { } line)
        {
            token.ThrowIfCancellationRequested();
            line = line.TrimStart();
            if (line.Length == 0) continue;
            if (line.StartsWith('<') && line.TrimEnd().EndsWith('>'))
                section = line.TrimEnd()[1..^1];
            else
            {
                int split = line.IndexOfAny(['\t', ' ']);
                rows.Add([section, split < 0 ? line : line[..split], split < 0 ? "" : line[split..].TrimStart()]);
            }
        }
        return new([new("分组"), new("设置项", true), new("值", true)], rows, $"文本配置 · {rows.Count:N0} 项");
    }
}
