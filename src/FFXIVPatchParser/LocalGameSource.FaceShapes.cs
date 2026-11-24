using System.Numerics;
using Lumina.Data.Parsing;

namespace FFXIVPatchParser;

public sealed record GameFaceShape(int Jaw = 1, int EyeShape = 1, bool SmallIris = false,
    int Eyebrows = 1, int Nose = 1, int Mouth = 1, int EarShape = 1, int FeatureMask = 0)
{
    internal bool Uses(string name)
    {
        if (name.Length != 9 || !name.StartsWith("shp_", StringComparison.Ordinal)) return false;
        var value = name.Substring(4, 3) switch
        {
            "brw" => Eyebrows, "chk" => Jaw, "eye" => EyeShape, "irs" => SmallIris ? 2 : 1,
            "mth" => Mouth, "nse" => Nose, "etc" => EarShape, _ => 0
        };
        return value == name[8] - 'a' + 2;
    }
}

public sealed partial class LocalGameSource
{
    private static Dictionary<uint, List<(ushort Source, ushort Target)[]>> ReadFaceShapeOffsets(
        BinaryReader reader, byte[] strings, MdlStructs.ModelHeader header, int lod, GameFaceShape face, uint version)
    {
        if ((version & 255) >= 6) reader.BaseStream.Position = (reader.BaseStream.Position + 3) & ~3L;
        var selected = new List<(ushort Start, ushort Count)>();
        for (int i = 0; i < header.ShapeCount; i++)
        {
            var name = ModelString(strings, reader.ReadUInt32());
            var starts = new ushort[3];
            for (int j = 0; j < 3; j++) starts[j] = reader.ReadUInt16();
            for (int j = 0; j < 3; j++)
            {
                var count = reader.ReadUInt16();
                if (j == lod && face.Uses(name)) selected.Add((starts[lod], count));
            }
        }
        var meshes = new (uint Mesh, uint Count, uint Offset)[header.ShapeMeshCount];
        for (int i = 0; i < meshes.Length; i++)
            meshes[i] = (reader.ReadUInt32(), reader.ReadUInt32(), reader.ReadUInt32());
        var values = new (ushort Source, ushort Target)[header.ShapeValueCount];
        for (int i = 0; i < values.Length; i++) values[i] = (reader.ReadUInt16(), reader.ReadUInt16());
        var result = new Dictionary<uint, List<(ushort, ushort)[]>>();
        foreach (var (start, count) in selected)
        foreach (var mesh in meshes.AsSpan(start, count))
        {
            if (!result.TryGetValue(mesh.Mesh, out var parts)) result[mesh.Mesh] = parts = [];
            parts.Add(values.AsSpan(checked((int)mesh.Offset), checked((int)mesh.Count)).ToArray());
        }
        return result;
    }

    private static void ApplyFaceShapes(Vector3[] positions, Vector3[] normals, Vector2[] uv, Vector2[] decalUv, int[] indices, List<(ushort Source, ushort Target)[]> shapes)
    {
        var offsets = new Dictionary<int, (Vector3 Position, Vector3 Normal, Vector2 UV, Vector2 DecalUV)>();
        foreach (var shape in shapes)
        {
            var seen = new HashSet<int>();
            foreach (var (source, target) in shape)
            {
                if (source >= indices.Length || target >= positions.Length)
                    throw new InvalidDataException("面部形态引用的顶点越界。");
                var vertex = indices[source];
                if (!seen.Add(vertex)) continue;
                var delta = offsets.GetValueOrDefault(vertex);
                delta.Position += positions[target] - positions[vertex];
                if (normals.Length == positions.Length) delta.Normal += normals[target] - normals[vertex];
                if (uv.Length == positions.Length) delta.UV += uv[target] - uv[vertex];
                if (decalUv.Length == positions.Length) delta.DecalUV += decalUv[target] - decalUv[vertex];
                offsets[vertex] = delta;
            }
        }
        foreach (var (vertex, delta) in offsets)
        {
            positions[vertex] += delta.Position;
            if (decalUv.Length == positions.Length) decalUv[vertex] += delta.DecalUV;
            if (uv.Length == positions.Length) uv[vertex] += delta.UV;
            if (normals.Length == positions.Length && delta.Normal != Vector3.Zero)
            {
                var normal = normals[vertex] + delta.Normal;
                if (normal.LengthSquared() > 0) normals[vertex] = Vector3.Normalize(normal);
            }
        }
    }
}
