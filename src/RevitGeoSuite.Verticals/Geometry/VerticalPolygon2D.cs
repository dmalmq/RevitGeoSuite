using System;
using System.Collections.Generic;

namespace RevitGeoSuite.Verticals.Geometry;

/// <summary>
/// Immutable 2D polygon with a closed exterior ring and zero or more closed interior rings (holes), in meters.
/// </summary>
public sealed class VerticalPolygon2D
{
    public VerticalPolygon2D(
        IReadOnlyList<VerticalPoint2D> exteriorRing,
        IReadOnlyList<IReadOnlyList<VerticalPoint2D>>? interiorRings = null)
    {
        if (exteriorRing is null)
        {
            throw new ArgumentNullException(nameof(exteriorRing));
        }

        ExteriorRing = NormalizeRing(exteriorRing, nameof(exteriorRing));
        if (interiorRings is null || interiorRings.Count == 0)
        {
            InteriorRings = Array.Empty<IReadOnlyList<VerticalPoint2D>>();
        }
        else
        {
            List<IReadOnlyList<VerticalPoint2D>> holes = new List<IReadOnlyList<VerticalPoint2D>>(interiorRings.Count);
            for (int i = 0; i < interiorRings.Count; i++)
            {
                holes.Add(NormalizeRing(interiorRings[i], nameof(interiorRings)));
            }

            InteriorRings = holes;
        }

        AreaSquareMeters = ComputeAreaSquareMeters();
    }

    public IReadOnlyList<VerticalPoint2D> ExteriorRing { get; }

    public IReadOnlyList<IReadOnlyList<VerticalPoint2D>> InteriorRings { get; }

    public double AreaSquareMeters { get; }

    public static VerticalPolygon2D FromRectangle(double minX, double minY, double maxX, double maxY)
    {
        double x0 = Math.Min(minX, maxX);
        double x1 = Math.Max(minX, maxX);
        double y0 = Math.Min(minY, maxY);
        double y1 = Math.Max(minY, maxY);
        return new VerticalPolygon2D(new[]
        {
            new VerticalPoint2D(x0, y0),
            new VerticalPoint2D(x1, y0),
            new VerticalPoint2D(x1, y1),
            new VerticalPoint2D(x0, y1),
            new VerticalPoint2D(x0, y0),
        });
    }

    public (double MinX, double MinY, double MaxX, double MaxY) GetBounds()
    {
        double minX = double.PositiveInfinity;
        double minY = double.PositiveInfinity;
        double maxX = double.NegativeInfinity;
        double maxY = double.NegativeInfinity;

        for (int i = 0; i < ExteriorRing.Count; i++)
        {
            VerticalPoint2D p = ExteriorRing[i];
            if (p.X < minX) minX = p.X;
            if (p.Y < minY) minY = p.Y;
            if (p.X > maxX) maxX = p.X;
            if (p.Y > maxY) maxY = p.Y;
        }

        return (minX, minY, maxX, maxY);
    }

    private double ComputeAreaSquareMeters()
    {
        double area = Math.Abs(SignedRingArea(ExteriorRing));
        for (int i = 0; i < InteriorRings.Count; i++)
        {
            area -= Math.Abs(SignedRingArea(InteriorRings[i]));
        }

        return Math.Max(0d, area);
    }

    private static double SignedRingArea(IReadOnlyList<VerticalPoint2D> ring)
    {
        double sum = 0d;
        for (int i = 0; i < ring.Count - 1; i++)
        {
            sum += (ring[i].X * ring[i + 1].Y) - (ring[i + 1].X * ring[i].Y);
        }

        return sum * 0.5d;
    }

    private static IReadOnlyList<VerticalPoint2D> NormalizeRing(IReadOnlyList<VerticalPoint2D> ring, string paramName)
    {
        if (ring is null)
        {
            throw new ArgumentNullException(paramName);
        }

        if (ring.Count < 3)
        {
            throw new ArgumentException("A polygon ring requires at least 3 vertices.", paramName);
        }

        List<VerticalPoint2D> normalized = new List<VerticalPoint2D>(ring.Count + 1);
        for (int i = 0; i < ring.Count; i++)
        {
            VerticalPoint2D p = ring[i];
            if (!p.IsFinite)
            {
                throw new ArgumentException("Polygon ring vertices must be finite coordinates.", paramName);
            }

            if (normalized.Count == 0 || normalized[normalized.Count - 1].DistanceTo(p) > 1e-10d)
            {
                normalized.Add(p);
            }
        }

        if (normalized.Count < 3)
        {
            throw new ArgumentException("A polygon ring requires at least 3 distinct vertices.", paramName);
        }

        if (normalized[0].DistanceTo(normalized[normalized.Count - 1]) > 1e-10d)
        {
            normalized.Add(normalized[0]);
        }
        else
        {
            normalized[normalized.Count - 1] = normalized[0];
        }

        if (normalized.Count < 4)
        {
            throw new ArgumentException("A closed polygon ring requires at least 4 coordinates.", paramName);
        }

        return normalized;
    }
}
