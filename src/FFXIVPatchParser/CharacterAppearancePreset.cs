using System.Buffers.Binary;

namespace FFXIVPatchParser;

public sealed record CharacterAppearancePreset(string Code, byte Tribe, byte Face, byte Hair,
    byte SkinColor, byte HairColor, byte EyeColor, byte? Highlights)
{
    public byte? RightEyeColor { get; init; }
    public byte? Height { get; init; }
    public byte Bust { get; init; } = 50;
    public byte AppendageSize { get; init; } = 50;
    public byte AppendageType { get; init; }
    public byte FeatureColor { get; init; }
    public byte LipColor { get; init; }
    public bool Lipstick { get; init; }
    public byte FacePaint { get; init; }
    public bool FacePaintReversed { get; init; }
    public byte FacePaintColor { get; init; }
    public GameFaceShape? Shape { get; init; }

    public static CharacterAppearancePreset Read(string path)
    {
        using var file = File.OpenRead(path);
        if (file.Length != 212) throw new InvalidDataException("外观存档长度不符。");
        Span<byte> data = stackalloc byte[212];
        file.ReadExactly(data);
        if (BinaryPrimitives.ReadUInt32LittleEndian(data) != 0x2013FF14 ||
            BinaryPrimitives.ReadUInt32LittleEndian(data[4..]) != 5)
            throw new InvalidDataException("请选择第 5 版 FFXIV_CHARA 外观存档。");
        var custom = data.Slice(16, 32);
        uint checksum = 0;
        for (var i = 0; i < custom.Length; i++)
            checksum ^= (uint)custom[i] << (i % 24);
        if (checksum != BinaryPrimitives.ReadUInt32LittleEndian(data[8..]))
            throw new InvalidDataException("外观存档校验失败。");
        var race = custom[0];
        var tribe = custom[4];
        if (race is < 1 or > 8 || tribe is < 1 or > 16 || (tribe + 1) / 2 != race || custom[1] > 1)
            throw new InvalidDataException("种族、部族或性别字段无效。");
        int pair = race switch { 1 => tribe, 2 => 3, 3 => 6, 4 => 4, 5 => 5, _ => race + 1 };
        var code = $"c{2 * pair - 1 + custom[1]:D2}01";
        return new(code, tribe, custom[5], custom[6], custom[8], custom[10], custom[15],
            (custom[7] & 0x80) != 0 ? custom[11] : null)
        {
            RightEyeColor = custom[9], Height = custom[3], Bust = custom[23],
            AppendageSize = custom[21], AppendageType = custom[22], FeatureColor = custom[13],
            LipColor = custom[20], Lipstick = (custom[19] & 0x80) != 0 && race != 7,
            FacePaint = (byte)(custom[24] & 0x7F), FacePaintReversed = (custom[24] & 0x80) != 0,
            FacePaintColor = custom[25],
            Shape = new(custom[18] + 1, (custom[16] & 0x7F) + 1, (custom[16] & 0x80) != 0, custom[14] + 1, custom[17] + 1,
                (custom[19] & 0x7F) + 1, race is 2 or 3 ? custom[22] : 1, custom[12] & 0x7F)
        };
    }
}
