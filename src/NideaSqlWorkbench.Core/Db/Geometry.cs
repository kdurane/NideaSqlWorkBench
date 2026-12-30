using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace NideaSqlWorkbench.Core.Db;

public enum GeometryKind { Point = 1, LineString, Polygon, MultiPoint, MultiLineString, MultiPolygon, Collection }

/// <summary>A geometry value read from the server's bytes: 4 bytes of SRID, then well-known binary.</summary>
public sealed record Geometry(int Srid, GeometryKind Kind, IReadOnlyList<(double X, double Y)[]> Rings, IReadOnlyList<Geometry> Parts)
{
    /// <summary>Null if the bytes aren't a geometry.</summary>
    public static Geometry? Parse(byte[] value)
    {
        if (value.Length < 9) return null;
        try
        {
            var at = 4;
            var g = Read(value, ref at, BinaryPrimitives.ReadInt32LittleEndian(value), 0);
            return at == value.Length ? g : null;
        }
        catch (Exception e) when (e is ArgumentOutOfRangeException or IndexOutOfRangeException or InvalidDataException) { return null; }
    }

    private static Geometry Read(byte[] b, ref int at, int srid, int depth)
    {
        if (depth > 32) throw new InvalidDataException();
        var little = b[at++] switch { 1 => true, 0 => false, _ => throw new InvalidDataException() };
        var kind = Int(b, ref at, little);
        if (kind is < 1 or > 7) throw new InvalidDataException();
        switch ((GeometryKind)kind)
        {
            case GeometryKind.Point:
                return new(srid, GeometryKind.Point, [[Pair(b, ref at, little)]], []);
            case GeometryKind.LineString:
                return new(srid, GeometryKind.LineString, [Points(b, ref at, little)], []);
            case GeometryKind.Polygon:
                var rings = new (double, double)[Count(b, ref at, little, 4)][];
                for (var i = 0; i < rings.Length; i++) rings[i] = Points(b, ref at, little);
                return new(srid, GeometryKind.Polygon, rings, []);
            default:
                var parts = new Geometry[Count(b, ref at, little, 9)];
                for (var i = 0; i < parts.Length; i++) parts[i] = Read(b, ref at, srid, depth + 1);
                return new(srid, (GeometryKind)kind, [], parts);
        }
    }

    private static int Int(byte[] b, ref int at, bool little)
    {
        var v = little ? BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(at, 4)) : BinaryPrimitives.ReadInt32BigEndian(b.AsSpan(at, 4));
        at += 4;
        return v;
    }

    /// <summary>A count, checked against the bytes left so a damaged value can't ask for gigabytes.</summary>
    private static int Count(byte[] b, ref int at, bool little, int size)
    {
        var n = Int(b, ref at, little);
        return n >= 0 && n <= (b.Length - at) / size ? n : throw new InvalidDataException();
    }

    private static (double, double)[] Points(byte[] b, ref int at, bool little)
    {
        var points = new (double, double)[Count(b, ref at, little, 16)];
        for (var i = 0; i < points.Length; i++) points[i] = Pair(b, ref at, little);
        return points;
    }

    private static (double, double) Pair(byte[] b, ref int at, bool little)
    {
        var x = little ? BinaryPrimitives.ReadDoubleLittleEndian(b.AsSpan(at, 8)) : BinaryPrimitives.ReadDoubleBigEndian(b.AsSpan(at, 8));
        var y = little ? BinaryPrimitives.ReadDoubleLittleEndian(b.AsSpan(at + 8, 8)) : BinaryPrimitives.ReadDoubleBigEndian(b.AsSpan(at + 8, 8));
        at += 16;
        return (x, y);
    }

    /// <summary>This and everything in it that has points of its own.</summary>
    public IEnumerable<Geometry> Simple() => Parts.Count == 0 ? [this] : Parts.SelectMany(p => p.Simple());

    /// <summary>As text the server reads back: POINT(1 2), POLYGON((0 0,1 0,1 1,0 0)).</summary>
    public string ToWkt()
    {
        static string N(double d) => d.ToString("R", CultureInfo.InvariantCulture);
        static string Ring((double X, double Y)[] r) => "(" + string.Join(",", r.Select(p => $"{N(p.X)} {N(p.Y)}")) + ")";
        string Body(Geometry g) => g.Kind switch
        {
            GeometryKind.Point or GeometryKind.LineString => Ring(g.Rings[0]),
            GeometryKind.Polygon => "(" + string.Join(",", g.Rings.Select(Ring)) + ")",
            GeometryKind.Collection => "(" + string.Join(",", g.Parts.Select(p => p.ToWkt())) + ")",
            _ => "(" + string.Join(",", g.Parts.Select(Body)) + ")",
        };
        var name = Kind == GeometryKind.Collection ? "GEOMETRYCOLLECTION" : Kind.ToString().ToUpperInvariant();
        if (Kind >= GeometryKind.MultiPoint && Parts.Count == 0) return name + " EMPTY";
        return new StringBuilder(name).Append(Body(this)).ToString();
    }
}
