using System.Numerics;

namespace FFXIVPatchParser;

public readonly partial record struct GameCharacterColors
{
    public GameRgb? LeftEye { get; init; }
    public GameRgb? Lip { get; init; }
    public GameRgb? FacePaintColor { get; init; }
    public GameTexture? FacePaintMask { get; init; }
    public byte FacePaintOpacity { get; init; } = 255;
    public GameRgb? Tattoo { get; init; }
}

public sealed partial class LocalGameSource
{
    private readonly Dictionary<int, GameTexture?> facePaintMasks = new();

    public GameTexture? ReadCombinedFacePaintMask(IReadOnlyList<int> ids, bool reversed, CancellationToken token = default)
    {
        var masks = new List<GameTexture>();
        foreach (var id in ids.Distinct())
        {
            token.ThrowIfCancellationRequested();
            if (ReadFacePaintMask(id) is { } mask) masks.Add(mask);
        }
        if (masks.Count == 0) return null;
        if (masks.Count == 1 && !reversed) return masks[0];
        var w = masks.Max(mask => mask.Width);
        var h = masks.Max(mask => mask.Height);
        var pixels = new byte[checked(w * h * 4)];
        foreach (var mask in masks)
        for (var y = 0; y < h; y++)
        {
            token.ThrowIfCancellationRequested();
            for (var x = 0; x < w; x++)
            {
                var at = (y * w + x) * 4;
                var value = SurfacePixel(mask, reversed ? w - x - 1 : x, y, w, h)[2];
                pixels.AsSpan(at, 4).Fill((byte)(255 - Mul((byte)(255 - pixels[at]), (byte)(255 - value))));
            }
        }
        return new(string.Join("+", masks.Select(mask => mask.Path)), w, h, pixels);
    }

    private static GameModelPreview PrepareFaceProjection(GameModelPreview part, GameCharacterColors colors, CancellationToken token)
    {
        var meshes = new List<GameModelMesh>();
        var materials = part.Materials.ToList();
        foreach (var mesh in part.Meshes)
        {
            var material = part.Materials[mesh.MaterialIndex];
            if (material.CharacterTint is not { Face: true, Shader: "skin.shpk" } tint ||
                mesh.DecalCoordinates.Length != mesh.Positions.Length ||
                !mesh.DecalCoordinates.Any(uv => uv.X > 0 && uv.X < 1 && uv.Y > 0 && uv.Y < 1))
            {
                meshes.Add(mesh);
                continue;
            }
            var halves = new List<int>[] { new(), new() };
            for (var i = 0; i < mesh.TriangleIndices.Length; i += 3)
            {
                var a = mesh.TriangleIndices[i];
                var b = mesh.TriangleIndices[i + 1];
                var c = mesh.TriangleIndices[i + 2];
                var half = halves[mesh.Positions[a].X + mesh.Positions[b].X + mesh.Positions[c].X < 0 ? 0 : 1];
                half.Add(a);
                half.Add(b);
                half.Add(c);
            }
            foreach (var half in halves.Where(h => h.Count != 0))
            {
                var side = mesh with { TriangleIndices = half.ToArray(), MaterialIndex = materials.Count };
                var sideMaterial = material with { CharacterTint = tint with { Projection = side } };
                materials.Add(colors.FacePaintMask == null ? sideMaterial :
                    RenderCharacterTint(sideMaterial, sideMaterial.CharacterTint, colors, token));
                meshes.Add(side);
            }
        }
        return part with { Meshes = meshes, Materials = materials };
    }

    private static byte[] ProjectFaceMask(GameModelMesh mesh, GameTexture decal, int w, int h, CancellationToken token)
    {
        var result = new byte[checked(w * h)];
        var scale = new Vector2(w, h);
        for (var i = 0; i < mesh.TriangleIndices.Length; i += 3)
        {
            token.ThrowIfCancellationRequested();
            var a = mesh.TriangleIndices[i];
            var b = mesh.TriangleIndices[i + 1];
            var c = mesh.TriangleIndices[i + 2];
            var origin = mesh.TextureCoordinates[a] * scale;
            var p = mesh.TextureCoordinates[b] * scale;
            var q = mesh.TextureCoordinates[c] * scale;
            var min = Vector2.Min(origin, Vector2.Min(p, q));
            var max = Vector2.Max(origin, Vector2.Max(p, q));
            var e = p - origin;
            var f = q - origin;
            var area = e.X * f.Y - e.Y * f.X;
            if (Math.Abs(area) < 0.0001f) continue;
            var uv = mesh.DecalCoordinates[a];
            var du = mesh.DecalCoordinates[b] - uv;
            var dv = mesh.DecalCoordinates[c] - uv;
            for (var y = Math.Max(0, (int)Math.Ceiling(min.Y - 0.5)); y <= Math.Min(h - 1, (int)(max.Y - 0.5)); y++)
            for (var x = Math.Max(0, (int)Math.Ceiling(min.X - 0.5)); x <= Math.Min(w - 1, (int)(max.X - 0.5)); x++)
            {
                var dx = x + 0.5f - origin.X;
                var dy = y + 0.5f - origin.Y;
                var s = (dx * f.Y - dy * f.X) / area;
                var t = (e.X * dy - e.Y * dx) / area;
                if (s < 0 || t < 0 || s + t > 1) continue;
                var coord = uv + du * s + dv * t;
                if (!(coord.X >= 0 && coord.X < 1 && coord.Y >= 0 && coord.Y < 1)) continue;
                result[y * w + x] = SampleFaceMask(decal, coord);
            }
        }
        return result;
    }

    private static byte SampleFaceMask(GameTexture decal, Vector2 uv)
    {
        var x = Math.Clamp(uv.X * decal.Width - 0.5f, 0, decal.Width - 1);
        var y = Math.Clamp(uv.Y * decal.Height - 0.5f, 0, decal.Height - 1);
        int x0 = (int)x, y0 = (int)y, x1 = Math.Min(x0 + 1, decal.Width - 1), y1 = Math.Min(y0 + 1, decal.Height - 1);
        byte At(int px, int py) => decal.Bgra32[(py * decal.Width + px) * 4 + 2];
        var top = float.Lerp(At(x0, y0), At(x1, y0), x - x0);
        var bottom = float.Lerp(At(x0, y1), At(x1, y1), x - x0);
        return (byte)MathF.Round(float.Lerp(top, bottom, y - y0));
    }

    public GameTexture? ReadFacePaintMask(int id)
    {
        if (id is < 1 or > 127) return null;
        var path = $"chara/common/texture/decal_face/_decal_{id}.tex";
        lock (gate)
        {
            if (facePaintMasks.TryGetValue(id, out var cached)) return cached;
            var data = game.GetFile<Lumina.Data.FileResource>(path)?.Data;
            if (data == null || data.Length < 80) return facePaintMasks[id] = null;
            if (BitConverter.ToUInt32(data, 4) != 0x6120) return facePaintMasks[id] = ReadTexture(path);
            int w = BitConverter.ToUInt16(data, 8), h = BitConverter.ToUInt16(data, 10);
            var offset = BitConverter.ToInt32(data, 28);
            if (w == 0 || h == 0 || (long)w * h > 32 * 1024 * 1024 ||
                offset < 80 || offset + (long)((w + 3) / 4) * ((h + 3) / 4) * 8 > data.Length) return null;
            var pixels = new byte[checked(w * h * 4)];
            Span<byte> values = stackalloc byte[8];
            for (var y = 0; y < h; y += 4)
            for (var x = 0; x < w; x += 4, offset += 8)
            {
                var bits = BitConverter.ToUInt64(data, offset) >> 16;
                values[0] = data[offset];
                values[1] = data[offset + 1];
                var divisor = values[0] > values[1] ? 7 : 5;
                values[6] = 0;
                values[7] = 255;
                for (var i = 1; i < divisor; i++)
                    values[i + 1] = (byte)(((divisor - i) * values[0] + i * values[1]) / divisor);
                for (var i = 0; i < 16; i++, bits >>= 3)
                {
                    int px = x + i % 4, py = y + i / 4;
                    if (px < w && py < h)
                        pixels.AsSpan((py * w + px) * 4, 4).Fill(values[(int)(bits & 7)]);
                }
            }
            return facePaintMasks[id] = new(path, w, h, pixels);
        }
    }
}
