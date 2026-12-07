using System;
using System.Globalization;

namespace RevitGeoSuite.Verticals.Geometry;

/// <summary>
/// Immutable 2D line segment in metric plan coordinates (meters).
/// </summary>
public readonly struct VerticalSegment2D : IEquatable<VerticalSegment2D>
{
    public VerticalSegment2D(VerticalPoint2D start, VerticalPoint2D end)
    {
        Start = start;
        End = end;
    }

    public VerticalPoint2D Start { get; }

    public VerticalPoint2D End { get; }

    public double Length => Start.DistanceTo(End);

    public VerticalPoint2D Midpoint => new VerticalPoint2D(
        (Start.X + End.X) * 0.5d,
        (Start.Y + End.Y) * 0.5d);

    public VerticalPoint2D DirectionUnit => (End - Start).Normalized();

    public bool Equals(VerticalSegment2D other) => Start.Equals(other.Start) && End.Equals(other.End);

    public override bool Equals(object? obj) => obj is VerticalSegment2D other && Equals(other);

    public override int GetHashCode()
    {
        unchecked
        {
            int hash = 17;
            hash = (hash * 31) + Start.GetHashCode();
            hash = (hash * 31) + End.GetHashCode();
            return hash;
        }
    }

    public static bool operator ==(VerticalSegment2D left, VerticalSegment2D right) => left.Equals(right);

    public static bool operator !=(VerticalSegment2D left, VerticalSegment2D right) => !left.Equals(right);

    public override string ToString()
    {
        return string.Format(CultureInfo.InvariantCulture, "[{0} -> {1}]", Start, End);
    }
}
