using System;
using System.Globalization;

namespace RevitGeoSuite.Verticals.Geometry;

/// <summary>
/// Immutable 2D point/vector in right-handed metric plan coordinates (meters).
/// </summary>
public readonly struct VerticalPoint2D : IEquatable<VerticalPoint2D>
{
    public VerticalPoint2D(double x, double y)
    {
        X = x;
        Y = y;
    }

    public double X { get; }

    public double Y { get; }

    public double Length => Math.Sqrt((X * X) + (Y * Y));

    public double LengthSquared => (X * X) + (Y * Y);

    public bool IsFinite => !double.IsNaN(X) && !double.IsInfinity(X) && !double.IsNaN(Y) && !double.IsInfinity(Y);

    public double DistanceTo(VerticalPoint2D other)
    {
        double dx = X - other.X;
        double dy = Y - other.Y;
        return Math.Sqrt((dx * dx) + (dy * dy));
    }

    public VerticalPoint2D Normalized()
    {
        double length = Length;
        if (length <= 1e-12d)
        {
            return new VerticalPoint2D(0d, 0d);
        }

        return new VerticalPoint2D(X / length, Y / length);
    }

    /// <summary>90-degree counter-clockwise (left-hand) perpendicular vector.</summary>
    public VerticalPoint2D PerpendicularLeft() => new VerticalPoint2D(-Y, X);

    /// <summary>Rotates counter-clockwise by <paramref name="radians"/>.</summary>
    public VerticalPoint2D Rotate(double radians)
    {
        double c = Math.Cos(radians);
        double s = Math.Sin(radians);
        return new VerticalPoint2D((X * c) - (Y * s), (X * s) + (Y * c));
    }

    public static double Dot(VerticalPoint2D a, VerticalPoint2D b) => (a.X * b.X) + (a.Y * b.Y);

    public static double Cross(VerticalPoint2D a, VerticalPoint2D b) => (a.X * b.Y) - (a.Y * b.X);

    public static VerticalPoint2D Lerp(VerticalPoint2D a, VerticalPoint2D b, double t)
    {
        return new VerticalPoint2D(
            a.X + ((b.X - a.X) * t),
            a.Y + ((b.Y - a.Y) * t));
    }

    public static VerticalPoint2D operator +(VerticalPoint2D a, VerticalPoint2D b) => new VerticalPoint2D(a.X + b.X, a.Y + b.Y);

    public static VerticalPoint2D operator -(VerticalPoint2D a, VerticalPoint2D b) => new VerticalPoint2D(a.X - b.X, a.Y - b.Y);

    public static VerticalPoint2D operator -(VerticalPoint2D a) => new VerticalPoint2D(-a.X, -a.Y);

    public static VerticalPoint2D operator *(VerticalPoint2D a, double scalar) => new VerticalPoint2D(a.X * scalar, a.Y * scalar);

    public static VerticalPoint2D operator *(double scalar, VerticalPoint2D a) => new VerticalPoint2D(a.X * scalar, a.Y * scalar);

    public static bool operator ==(VerticalPoint2D left, VerticalPoint2D right) => left.Equals(right);

    public static bool operator !=(VerticalPoint2D left, VerticalPoint2D right) => !left.Equals(right);

    public bool Equals(VerticalPoint2D other) => X.Equals(other.X) && Y.Equals(other.Y);

    public override bool Equals(object? obj) => obj is VerticalPoint2D other && Equals(other);

    public override int GetHashCode()
    {
        unchecked
        {
            int hash = 17;
            hash = (hash * 31) + X.GetHashCode();
            hash = (hash * 31) + Y.GetHashCode();
            return hash;
        }
    }

    public override string ToString()
    {
        return string.Format(CultureInfo.InvariantCulture, "({0:F4}, {1:F4})", X, Y);
    }
}
