using System.Globalization;

namespace FFXIVPatchParser;

public static class ClientFloatingConstants
{
    private readonly record struct Meaning(double Value, string Expression, int? Degrees = null);

    private static readonly Meaning[] Known =
    [
        new(Math.PI / 6, "π/6", 30),
        new(Math.PI / 4, "π/4", 45),
        new(Math.PI / 3, "π/3", 60),
        new(Math.PI / 2, "π/2", 90),
        new(Math.PI * 2 / 3, "2π/3", 120),
        new(Math.PI * 3 / 4, "3π/4", 135),
        new(Math.PI * 5 / 6, "5π/6", 150),
        new(Math.PI, "π", 180),
        new(Math.PI * 3 / 2, "3π/2", 270),
        new(Math.Tau, "2π", 360),
        new(Math.PI / 180, "π/180（度转弧度）"),
        new(180 / Math.PI, "180/π（弧度转度）"),
        new(Math.Sqrt(2), "√2"),
        new(Math.Sqrt(2) / 2, "√2/2"),
        new(Math.E, "e")
    ];

    private static readonly Dictionary<uint, Meaning> Singles = Known.ToDictionary(entry => BitConverter.SingleToUInt32Bits((float)entry.Value));
    private static readonly Dictionary<ulong, Meaning> Doubles = Known.ToDictionary(entry => BitConverter.DoubleToUInt64Bits(entry.Value));

    public static string? Describe(ulong bits, int byteCount)
    {
        ulong signBit = byteCount == 4 ? 1UL << 31 : 1UL << 63;
        bool negative = (bits & signBit) != 0;
        ulong magnitude = bits & ~signBit;
        Meaning definition = default;
        bool matches = byteCount switch
        {
            4 => Singles.TryGetValue((uint)magnitude, out definition),
            8 => Doubles.TryGetValue(magnitude, out definition),
            _ => false
        };
        if (!matches) return null;
        string sign = negative ? "-" : "";
        return definition.Degrees is int degrees
            ? $"{sign}{definition.Expression}（{(negative ? -degrees : degrees).ToString(CultureInfo.InvariantCulture)}°）"
            : sign + definition.Expression;
    }
}
