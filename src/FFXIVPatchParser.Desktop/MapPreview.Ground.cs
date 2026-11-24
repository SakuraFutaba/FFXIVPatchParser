using System.Runtime.CompilerServices;
using System.Windows.Media.Media3D;

namespace FFXIVPatchParser.Desktop;

public partial class MapPreview
{
    private static readonly ConditionalWeakTable<Model3DGroup, GroundIndex> groundIndices = new();

    private sealed class GroundIndex
    {
        private const int CellSize = 16;
        private readonly Dictionary<(int X, int Z), List<int>> cells = [];
        private readonly List<int> largeBlocks = [];
        private readonly List<Block> blocks = [];
        private readonly record struct Block(MeshGeometry3D Geometry, int Start, int End, bool TwoSided,
            double MinX, double MaxX, double MinZ, double MaxZ);

        public void Add(SceneMesh mesh, MeshGeometry3D geometry, bool twoSided)
        {
            // 连续三角面共用包围盒，索引只保存块编号，顶点和面仍由冻结的 WPF 网格持有。
            for (var start = 0; start < mesh.Indices.Count; start += 48)
            {
                var end = Math.Min(start + 48, mesh.Indices.Count);
                var minX = double.PositiveInfinity;
                var maxX = double.NegativeInfinity;
                var minZ = double.PositiveInfinity;
                var maxZ = double.NegativeInfinity;
                for (var i = start; i < end; i++)
                {
                    var p = mesh.Points[mesh.Indices[i]];
                    minX = Math.Min(minX, p.X); maxX = Math.Max(maxX, p.X);
                    minZ = Math.Min(minZ, p.Z); maxZ = Math.Max(maxZ, p.Z);
                }
                var id = blocks.Count;
                blocks.Add(new(geometry, start, end, twoSided, minX, maxX, minZ, maxZ));
                var left = Math.Floor(minX / CellSize); var right = Math.Floor(maxX / CellSize);
                var top = Math.Floor(minZ / CellSize); var bottom = Math.Floor(maxZ / CellSize);
                if (!(left > int.MinValue && right < int.MaxValue && top > int.MinValue && bottom < int.MaxValue &&
                    (right - left + 1) * (bottom - top + 1) <= 64))
                {
                    largeBlocks.Add(id);
                    continue;
                }
                for (var x = (int)left; x <= right; x++)
                for (var z = (int)top; z <= bottom; z++)
                {
                    if (!cells.TryGetValue((x, z), out var candidates)) cells.Add((x, z), candidates = []);
                    candidates.Add(id);
                }
            }
        }

        public void Sample(Point3D position, ref double height)
        {
            var cell = ((int)Math.Floor(position.X / CellSize), (int)Math.Floor(position.Z / CellSize));
            if (cells.TryGetValue(cell, out var candidates)) Test(candidates, position, ref height);
            Test(largeBlocks, position, ref height);
        }

        private void Test(List<int> candidates, Point3D p, ref double height)
        {
            foreach (var id in candidates)
            {
                var b = blocks[id];
                if (p.X < b.MinX || p.X > b.MaxX || p.Z < b.MinZ || p.Z > b.MaxZ) continue;
                var points = b.Geometry.Positions;
                var indices = b.Geometry.TriangleIndices;
                for (var i = b.Start; i < b.End; i += 3)
                {
                    var a = points[indices[i]];
                    var ab = points[indices[i + 1]] - a;
                    var ac = points[indices[i + 2]] - a;
                    var det = ab.X * ac.Z - ab.Z * ac.X;
                    if (det == 0 || !b.TwoSided && det > 0) continue;
                    var dx = p.X - a.X; var dz = p.Z - a.Z;
                    var u = (dx * ac.Z - dz * ac.X) / det;
                    var v = (ab.X * dz - ab.Z * dx) / det;
                    if (u < 0 || v < 0 || u + v > 1) continue;
                    var y = a.Y + u * ab.Y + v * ac.Y;
                    if (y <= p.Y + 1.5 && y > height) height = y;
                }
            }
        }
    }
}
