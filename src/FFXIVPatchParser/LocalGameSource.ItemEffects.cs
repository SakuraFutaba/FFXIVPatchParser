using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using Lumina.Data.Parsing;
using Lumina.Data.Structs;

namespace FFXIVPatchParser;

public sealed record AvfxUvSampling(Vector2[][] Coordinates, byte[] VertexBgra);

public sealed record GameEffectAttachment(string Bone, Matrix4x4 Offset, Matrix4x4 Reference);

public sealed record GameEquippedItemEffect(string CharacterCode, GameCharacterPartOption Option, bool Sheathed,
    GameEffectAttachment? WeaponAttachment, ModelAnimationClip? WeaponPose);

public sealed record GameItemEffect(string Path, AvfxPreview Preview)
{
    public IReadOnlyDictionary<int, GameEffectAttachment> Attachments { get; init; } = new Dictionary<int, GameEffectAttachment>();
}

public sealed partial class LocalGameSource
{
    private static readonly GameTexture SolidAvfxTexture = new("", 1, 1, [255, 255, 255, 255]);
    private sealed record AvfxEmbeddedModel(GameModelMesh Mesh, byte[] Rgba, Vector2[][] UvSets);

    private static bool IsItemEffectModel(string path) => path.StartsWith("chara/weapon/", StringComparison.Ordinal)
        || path.StartsWith("chara/accessory/", StringComparison.Ordinal) || path.StartsWith("chara/equipment/", StringComparison.Ordinal);

    public GameItemEffect? ReadItemEffect(GameCharacterPartOption option, CancellationToken token = default) =>
        ReadItemEffect(option, null, null, token);

    public GameItemEffect? ReadEquippedItemEffect(GameEquippedItemEffect equipped, string? decoder, CancellationToken token = default) =>
        ReadItemEffect(equipped.Option, equipped, decoder, token);

    private GameItemEffect? ReadItemEffect(GameCharacterPartOption option, GameEquippedItemEffect? equipped,
        string? decoder, CancellationToken token)
    {
        if (option.ImcSubset is not { } subset || !IsItemEffectModel(option.Path)) return null;
        var weapon = option.Path.StartsWith("chara/weapon/", StringComparison.Ordinal);
        var accessory = option.Path.StartsWith("chara/accessory/", StringComparison.Ordinal);
        var variant = ReadModelImcChange(option.Path, subset, !weapon, token);
        if (variant is not { VfxId: > 0 } change) return null;
        var id = change.VfxId;
        var root = option.Path[..option.Path.LastIndexOf("/model/", StringComparison.Ordinal)];
        var path = weapon
            ? id < 100 ? $"{root}/vfx/eff/vw{id:D4}.avfx" : $"vfx/weapon/eff/vw{id:D4}.avfx"
            : !accessory && id >= 100 ? $"vfx/equipment/eff/ve{id:D4}.avfx" : $"{root}/vfx/eff/v{(accessory ? 'a' : 'e')}{id:D4}.avfx";
        lock (gate)
        {
            token.ThrowIfCancellationRequested();
            if (!game.FileExists(path)) return null;
        }
        var anchors = new Dictionary<int, Matrix4x4>();
        var attachments = new Dictionary<int, GameEffectAttachment>();
        foreach (var (element, bone, offset) in ReadItemAnchors(option.Path, token))
        {
            if (equipped?.WeaponAttachment is { } attachment)
            {
                var ownBone = equipped.WeaponPose?.GetBoneTransform(bone, 0);
                if (ownBone == null && bone is not ("n_hara" or "n_root")) continue;
                anchors.TryAdd(element, offset * (ownBone ?? Matrix4x4.Identity));
                attachments.TryAdd(element, attachment);
            }
            else if (equipped != null && !string.IsNullOrWhiteSpace(decoder))
            {
                Matrix4x4 reference;
                try { reference = ReadWeaponGrip(equipped.CharacterCode, bone, decoder, token); }
                catch (NotSupportedException) { continue; }
                anchors.TryAdd(element, offset);
                attachments.TryAdd(element, new(bone, Matrix4x4.Identity, reference));
            }
            else if (bone is "n_hara" or "n_root") anchors.TryAdd(element, offset);
        }
        return new(path, ReadAvfxPreview(path, anchors, token)) { Attachments = attachments };
    }

    private List<(int Id, string Bone, Matrix4x4 Offset)> ReadItemAnchors(string path, CancellationToken token)
    {
        var model = ReadModelFile(path, token);
        using var reader = model.Reader;
        var header = MdlStructs.ModelFileHeader.Read(reader);
        for (var i = 0; i < header.VertexDeclarationCount; i++) MdlStructs.VertexDeclarationStruct.Read(reader);
        reader.ReadUInt32();
        var stringsLength = reader.ReadUInt32();
        if (stringsLength > 16 * 1024 * 1024) throw new InvalidDataException("模型字符串表过大。");
        var strings = reader.ReadBytes((int)stringsLength);
        var modelHeader = reader.ReadStructure<MdlStructs.ModelHeader>();
        var anchors = new List<(int, string, Matrix4x4)>();
        for (var i = 0; i < modelHeader.ElementIdCount; i++)
        {
            token.ThrowIfCancellationRequested();
            var id = reader.ReadInt32();
            var bone = reader.ReadUInt32();
            var position = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            var rotation = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()) * (MathF.PI / 180);
            if (bone >= strings.Length || !Finite(position) || !Finite(rotation)) continue;
            var name = strings.AsSpan((int)bone);
            var end = name.IndexOf((byte)0);
            if (end <= 0) continue;
            anchors.Add((id, Encoding.UTF8.GetString(name[..end]), RotationMatrix(rotation) * Matrix4x4.CreateTranslation(position)));
        }
        return anchors;
    }

    private static bool TryAvfxItemAnchor(AvfxChunk[][] binders, int index, IReadOnlyDictionary<int, Matrix4x4> anchors,
        out Matrix4x4 result, out int? anchorId)
    {
        result = Matrix4x4.Identity;
        anchorId = null;
        if ((uint)index >= binders.Length || AvfxInt(binders[index], "BnVr", -1) != 0) return false;
        var properties = ReadAvfxChunks(AvfxData(binders[index], "PrpS"));
        var type = AvfxInt(properties, "BPTP", -1);
        var id = AvfxInt(properties, "BPID", -1);
        if (type != 3 || AvfxInt(properties, "BPT", -1) != 0 || !anchors.TryGetValue(id, out result)) return false;
        anchorId = id;
        return true;
    }

    private static AvfxEmbeddedModel? ReadEmbeddedAvfxModel(ReadOnlyMemory<byte> data)
    {
        const int stride = 36;
        var chunks = ReadAvfxChunks(data);
        var vertices = AvfxData(chunks, "VDrw").Span;
        var indices = AvfxData(chunks, "VIdx").Span;
        if (vertices.Length % stride != 0 || indices.Length % 6 != 0 ||
            vertices.Length / stride is < 3 or > 32768 || indices.Length is < 6 or > 393216) return null;
        var positions = new Vector3[vertices.Length / stride];
        var texcoords = new Vector2[positions.Length];
        var uvSets = new[] { texcoords, new Vector2[positions.Length], new Vector2[positions.Length], new Vector2[positions.Length] };
        var rgba = new byte[positions.Length * 4];
        for (var i = 0; i < positions.Length; i++)
        {
            var vertex = vertices.Slice(i * stride, stride);
            var position = new Vector3(AvfxHalf(vertex), AvfxHalf(vertex[2..]), AvfxHalf(vertex[4..]));
            if (!Finite(position)) return null;
            for (var set = 0; set < uvSets.Length; set++)
            {
                var offset = 20 + set * 4;
                var uv = new Vector2(AvfxHalf(vertex[offset..]), AvfxHalf(vertex[(offset + 2)..]));
                if (!float.IsFinite(uv.X) || !float.IsFinite(uv.Y)) return null;
                uvSets[set][i] = uv + new Vector2(.5f);
            }
            positions[i] = position;
            vertex.Slice(16, 4).CopyTo(rgba.AsSpan(i * 4));
        }
        var triangles = new int[indices.Length / 2];
        for (var i = 0; i < triangles.Length; i++)
        {
            var index = BinaryPrimitives.ReadUInt16LittleEndian(indices[(i * 2)..]);
            if (index >= positions.Length) return null;
            triangles[i] = index;
        }
        return new(new GameModelMesh(positions, triangles) { TextureCoordinates = texcoords }, rgba, uvSets);
    }

    // WPF 网格不能直接传顶点 Alpha。为三角形分配独立贴图区域，保留插值后的透明度。
    private static (GameModelMesh Mesh, GameTexture Texture, AvfxUvSampling? Sampling) BakeAvfxVertexAlpha(
        AvfxEmbeddedModel model, GameTexture texture, bool animatedUv, CancellationToken token, bool titleModel = false)
    {
        var source = model.Mesh;
        var count = source.TriangleIndices.Length / 3;
        var tile = count <= 64 && animatedUv ? 56 : 10;
        // 小型光效模型铺满标题画面，为静态图保留细节，滚动 UV 还需控制逐帧采样量。
        if (titleModel && count <= 128) tile = animatedUv ? 32 : 96;
        var inner = tile - 5;
        var columns = (int)Math.Ceiling(Math.Sqrt(count));
        var width = columns * tile;
        var height = (count + columns - 1) / columns * tile;
        var pixels = new byte[width * height * 4];
        var sampling = animatedUv ? new AvfxUvSampling(model.UvSets.Select(set => set == model.UvSets[0] || !set.AsSpan().SequenceEqual(model.UvSets[0]) ? new Vector2[width * height] : Array.Empty<Vector2>()).ToArray(), new byte[pixels.Length]) : null;
        var positions = new Vector3[count * 3];
        var uv = new Vector2[positions.Length];
        var indices = new int[positions.Length];
        for (var triangle = 0; triangle < count; triangle++)
        {
            token.ThrowIfCancellationRequested();
            var first = triangle * 3;
            var a = source.TriangleIndices[first];
            var b = source.TriangleIndices[first + 1];
            var c = source.TriangleIndices[first + 2];
            var x0 = triangle % columns * tile;
            var y0 = triangle / columns * tile;
            positions[first] = source.Positions[a];
            positions[first + 1] = source.Positions[b];
            positions[first + 2] = source.Positions[c];
            uv[first] = new((x0 + 2.5f) / width, (y0 + 2.5f) / height);
            uv[first + 1] = uv[first] + new Vector2((float)inner / width, 0);
            uv[first + 2] = uv[first] + new Vector2(0, (float)inner / height);
            indices[first] = first;
            indices[first + 1] = first + 1;
            indices[first + 2] = first + 2;
            for (var y = 0; y < tile; y++)
            for (var x = 0; x < tile; x++)
            {
                var wb = Math.Clamp((x - 2f) / inner, 0, 1);
                var wc = Math.Clamp((y - 2f) / inner, 0, 1);
                var sum = Math.Max(1, wb + wc);
                wb /= sum;
                wc /= sum;
                var wa = Math.Max(0, 1 - wb - wc);
                var sample = wa * source.TextureCoordinates[a] + wb * source.TextureCoordinates[b] + wc * source.TextureCoordinates[c];
                var tx = (int)(Math.Clamp(sample.X, 0, 1) * (texture.Width - 1) + .5f);
                var ty = (int)(Math.Clamp(sample.Y, 0, 1) * (texture.Height - 1) + .5f);
                var offset = (ty * texture.Width + tx) * 4;
                var pixel = ((y0 + y) * width + x0 + x) * 4;
                if (sampling != null)
                {
                    sampling.Coordinates[0][pixel / 4] = sample;
                    for (var set = 1; set < sampling.Coordinates.Length; set++)
                    {
                        if (sampling.Coordinates[set].Length == 0) continue;
                        var coords = model.UvSets[set];
                        sampling.Coordinates[set][pixel / 4] = wa * coords[a] + wb * coords[b] + wc * coords[c];
                    }
                }
                for (var channel = 0; channel < 4; channel++)
                {
                    var sourceChannel = channel == 3 ? 3 : 2 - channel;
                    var value = wa * model.Rgba[a * 4 + sourceChannel] + wb * model.Rgba[b * 4 + sourceChannel]
                        + wc * model.Rgba[c * 4 + sourceChannel];
                    if (sampling != null) sampling.VertexBgra[pixel + channel] = (byte)Math.Clamp(MathF.Round(value), 0, 255);
                    pixels[pixel + channel] = (byte)Math.Clamp(MathF.Round(texture.Bgra32[offset + channel] * value / 255), 0, 255);
                }
            }
        }
        return (new(positions, indices) { TextureCoordinates = uv }, new(texture.Path, width, height, pixels), sampling);
    }

    private static float AvfxHalf(ReadOnlySpan<byte> data) =>
        (float)BitConverter.UInt16BitsToHalf(BinaryPrimitives.ReadUInt16LittleEndian(data));

    private static bool Finite(Vector3 value) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);

    private static Matrix4x4 RotationMatrix(Vector3 radians) =>
        Matrix4x4.CreateRotationX(radians.X) * Matrix4x4.CreateRotationY(radians.Y) * Matrix4x4.CreateRotationZ(radians.Z);
}
