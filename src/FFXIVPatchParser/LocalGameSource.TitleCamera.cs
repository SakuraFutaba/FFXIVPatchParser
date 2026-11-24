using System.Numerics;
using System.Text;

namespace FFXIVPatchParser;

public sealed record GameTitleCameraKey(uint Mode, float Time, float InverseDuration, float Value,
    float TangentIn, float TangentOut);

public sealed record GameTitleCameraPose(Vector3 Position, Vector3 Direction, Vector3 Up, float? VerticalFovDegrees);

public sealed record GameTitleCamera(string Name, int StartFrame, int DurationFrames,
    IReadOnlyDictionary<uint, GameTitleCameraKey[]> Channels)
{
    public bool LinkedToTimeline { get; init; }

    public GameTitleCameraPose Sample(float localFrame)
    {
        float Channel(uint id)
        {
            var keys = Channels[id];
            var next = Array.FindIndex(keys, key => key.Time > localFrame);
            if (next == 0) return keys[0].Value;
            if (next == -1) return keys[^1].Value;
            var a = keys[next - 1];
            var b = keys[next];
            var duration = b.Time - a.Time;
            var t = (localFrame - a.Time) * a.InverseDuration;
            if (a.Mode != 0) return a.Value + (b.Value - a.Value) * t;
            var t2 = t * t;
            var t3 = t2 * t;
            return (2 * t3 - 3 * t2 + 1) * a.Value + (t3 - 2 * t2 + t) * duration * a.TangentOut
                + (3 * t2 - 2 * t3) * b.Value + (t3 - t2) * duration * b.TangentIn;
        }
        const uint translation = 0xff010840;
        const float radians = MathF.PI / 180;
        var position = new Vector3(Channel(translation), Channel(translation + 1), Channel(translation + 2));
        var rotation = Quaternion.CreateFromYawPitchRoll(Channel(translation + 4) * radians,
            Channel(translation + 3) * radians, Channel(translation + 5) * radians);
        float? verticalFov = null;
        const uint lens = 0xffff0974;
        if (Channels.TryGetValue(lens, out var lensKeys) && lensKeys.Length > 0)
        {
            var focalLength = Channel(lens);
            if (focalLength > 0)
                verticalFov = 2 * MathF.Atan(7.00151014328f / focalLength) / radians;
        }
        return new(position, Vector3.Transform(Vector3.UnitZ, rotation), Vector3.Transform(Vector3.UnitY, rotation), verticalFov);
    }
}

public sealed partial class LocalGameSource
{
    public IReadOnlyList<GameTitleCamera> ReadTitleCameras(string cutscenePath, CancellationToken token = default)
    {
        byte[] data;
        lock (gate)
        {
            token.ThrowIfCancellationRequested();
            data = game.GetFile(cutscenePath)?.Data ?? throw new FileNotFoundException("未找到标题过场。", cutscenePath);
        }
        var result = new List<GameTitleCamera>();
        if (data.Length < 12 || !data.AsSpan(0, 4).SequenceEqual("CUTB"u8) || BitConverter.ToInt32(data, 4) != data.Length)
            throw new InvalidDataException("标题过场文件头无效。");
        var count = BitConverter.ToInt32(data, 8);
        if (count < 0 || count > (data.Length - 12) / 16) throw new InvalidDataException("标题过场区块表无效。");
        for (var i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            var chunk = 12 + 16 * i;
            if (!data.AsSpan(chunk, 4).SequenceEqual("CTTL"u8)) continue;
            var start = (long)chunk + 8 + BitConverter.ToInt32(data, chunk + 8);
            var length = BitConverter.ToInt32(data, chunk + 12);
            if (start < 0 || length < 12 || start + length > data.Length)
                throw new InvalidDataException("标题时间轴范围无效。");
            ReadCameraTimeline(data.AsMemory((int)start, length), result, token);
        }
        return result;
    }

    private static void ReadCameraTimeline(ReadOnlyMemory<byte> memory, List<GameTitleCamera> cameras, CancellationToken token)
    {
        void Check(long offset, long size)
        {
            if (offset < 0 || size < 0 || offset + size > memory.Length)
                throw new InvalidDataException("镜头时间轴的数据范围无效。");
        }
        int Int(int at) => BitConverter.ToInt32(memory.Span[at..]);
        var bytes = memory.Span;
        if (!bytes[..4].SequenceEqual("TMLB"u8) || Int(4) != memory.Length)
            throw new InvalidDataException("标题时间轴文件头无效。");
        var entries = Int(8);
        if (entries < 0 || entries > (bytes.Length - 12) / 8) throw new InvalidDataException("标题时间轴条目数无效。");
        int[] Links(int entry, int field)
        {
            var start = (long)entry + 8 + Int(entry + field);
            var count = Int(entry + field + 4);
            Check(start, 2L * count);
            var ids = new int[count];
            for (var i = 0; i < count; i++)
                ids[i] = BitConverter.ToUInt16(memory.Span[((int)start + i * 2)..]);
            return ids;
        }
        var actors = new List<int>();
        var actorTracks = new Dictionary<int, int[]>();
        var trackCommands = new Dictionary<int, int[]>();
        var commands = new List<int>();
        var curves = new Dictionary<int, int>();
        var offset = 12;
        for (var i = 0; i < entries; i++)
        {
            token.ThrowIfCancellationRequested();
            Check(offset, 8);
            var length = Int(offset + 4);
            if (length < 8) throw new InvalidDataException("标题时间轴条目长度无效。");
            Check(offset, length);
            var tag = bytes.Slice(offset, 4);
            if (tag.SequenceEqual("TMAL"u8) && length >= 16) actors.AddRange(Links(offset, 8));
            if (tag.SequenceEqual("TMAC"u8) && length >= 28)
                actorTracks[BitConverter.ToUInt16(bytes[(offset + 8)..])] = Links(offset, 20);
            if (tag.SequenceEqual("TMTR"u8) && length >= 20)
                trackCommands[BitConverter.ToUInt16(bytes[(offset + 8)..])] = Links(offset, 12);
            if (tag.SequenceEqual("C004"u8) && length >= 36) commands.Add(offset);
            if (tag.SequenceEqual("TMFC"u8) && length >= 32)
                curves[BitConverter.ToUInt16(bytes[(offset + 8)..])] = offset;
            offset += length;
        }
        var activeCommands = actors.SelectMany(actor => actorTracks.GetValueOrDefault(actor) ?? [])
            .SelectMany(track => trackCommands.GetValueOrDefault(track) ?? []).ToHashSet();
        foreach (var command in commands)
        {
            if (!curves.TryGetValue(Int(command + 20), out var curve)) continue;
            var nameAt = (long)command + 8 + Int(command + 24);
            Check(nameAt, 1);
            var nameData = bytes[(int)nameAt..];
            var endName = nameData.IndexOf((byte)0);
            if (endName < 0) throw new InvalidDataException("镜头名称没有结束符。");
            var name = Encoding.UTF8.GetString(nameData[..endName]);
            var table = (long)curve + 12 + Int(curve + 12);
            var channels = Int(curve + 16);
            Check(table, 16L * channels);
            var collection = new Dictionary<uint, GameTitleCameraKey[]>();
            for (var i = 0; i < channels; i++)
            {
                var header = (int)table + i * 16;
                var keyAt = (long)header + Int(header + 8);
                var count = Int(header + 12);
                Check(keyAt, 24L * count);
                var keys = new GameTitleCameraKey[count];
                for (var j = 0; j < count; j++)
                {
                    var row = bytes.Slice((int)keyAt + j * 24, 24);
                    keys[j] = new(BitConverter.ToUInt32(row), BitConverter.ToSingle(row[4..]), BitConverter.ToSingle(row[8..]),
                        BitConverter.ToSingle(row[12..]), BitConverter.ToSingle(row[16..]), BitConverter.ToSingle(row[20..]));
                }
                collection[BitConverter.ToUInt32(bytes[(header + 4)..])] = keys;
            }
            if (Enumerable.Range(0, 6).All(i => collection.TryGetValue(0xff010840u + (uint)i, out var keys) && keys.Length > 0))
                cameras.Add(new(name, BitConverter.ToInt16(bytes[(command + 10)..]), Int(command + 12), collection) { LinkedToTimeline = activeCommands.Contains(BitConverter.ToUInt16(bytes[(command + 8)..])) });
        }
    }
}
