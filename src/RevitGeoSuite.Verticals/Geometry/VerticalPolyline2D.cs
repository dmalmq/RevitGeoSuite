using System;
using System.Collections.Generic;

namespace RevitGeoSuite.Verticals.Geometry;

/// <summary>
/// Sampled point, tangent, and arc-length station along a 2D polyline.
/// </summary>
public readonly struct PathSample2D
{
    public PathSample2D(VerticalPoint2D point, VerticalPoint2D tangentUnit, double distanceMeters)
    {
        Point = point;
        TangentUnit = tangentUnit;
        DistanceMeters = distanceMeters;
    }

    public VerticalPoint2D Point { get; }

    public VerticalPoint2D TangentUnit { get; }

    public double DistanceMeters { get; }
}

/// <summary>
/// Arc-length parameterized 2D polyline representing a stair run walking line from bottom to top.
/// </summary>
public sealed class VerticalPolyline2D
{
    private readonly double[] _cumulativeLengths;

    public VerticalPolyline2D(IReadOnlyList<VerticalPoint2D> points)
    {
        if (points is null)
        {
            throw new ArgumentNullException(nameof(points));
        }

        List<VerticalPoint2D> cleaned = new List<VerticalPoint2D>(points.Count);
        for (int i = 0; i < points.Count; i++)
        {
            VerticalPoint2D p = points[i];
            if (!p.IsFinite)
            {
                continue;
            }

            if (cleaned.Count == 0 || cleaned[cleaned.Count - 1].DistanceTo(p) > 1e-9d)
            {
                cleaned.Add(p);
            }
        }

        Points = cleaned;
        _cumulativeLengths = new double[cleaned.Count];
        double acc = 0d;
        for (int i = 1; i < cleaned.Count; i++)
        {
            acc += cleaned[i - 1].DistanceTo(cleaned[i]);
            _cumulativeLengths[i] = acc;
        }

        LengthMeters = acc;
    }

    public IReadOnlyList<VerticalPoint2D> Points { get; }

    public double LengthMeters { get; }

    public bool IsValid => Points.Count >= 2 && LengthMeters > 1e-6d;

    public VerticalPoint2D StartPoint => Points.Count > 0 ? Points[0] : new VerticalPoint2D(0d, 0d);

    public VerticalPoint2D EndPoint => Points.Count > 0 ? Points[Points.Count - 1] : new VerticalPoint2D(0d, 0d);

    public PathSample2D SampleAtDistance(double distanceMeters)
    {
        if (!IsValid)
        {
            VerticalPoint2D fallback = Points.Count > 0 ? Points[0] : new VerticalPoint2D(0d, 0d);
            return new PathSample2D(fallback, new VerticalPoint2D(1d, 0d), 0d);
        }

        double clamped = Clamp(distanceMeters, 0d, LengthMeters);
        for (int i = 1; i < Points.Count; i++)
        {
            double segStart = _cumulativeLengths[i - 1];
            double segEnd = _cumulativeLengths[i];
            if (clamped <= segEnd + 1e-9d || i == Points.Count - 1)
            {
                double segLen = segEnd - segStart;
                double t = segLen > 1e-12d ? Clamp((clamped - segStart) / segLen, 0d, 1d) : 0d;
                VerticalPoint2D p = VerticalPoint2D.Lerp(Points[i - 1], Points[i], t);
                VerticalPoint2D tangent = (Points[i] - Points[i - 1]).Normalized();
                return new PathSample2D(p, tangent, clamped);
            }
        }

        VerticalPoint2D lastTangent = (Points[Points.Count - 1] - Points[Points.Count - 2]).Normalized();
        return new PathSample2D(EndPoint, lastTangent, LengthMeters);
    }

    /// <summary>
    /// Extracts a sub-polyline covering <c>[fromDistanceMeters, toDistanceMeters]</c>.
    /// </summary>
    public IReadOnlyList<VerticalPoint2D> ExtractSubPath(double fromDistanceMeters, double toDistanceMeters)
    {
        if (!IsValid)
        {
            return Array.Empty<VerticalPoint2D>();
        }

        double from = Clamp(fromDistanceMeters, 0d, LengthMeters);
        double to = Clamp(toDistanceMeters, 0d, LengthMeters);
        if (to <= from + 1e-9d)
        {
            return Array.Empty<VerticalPoint2D>();
        }

        List<VerticalPoint2D> result = new List<VerticalPoint2D>();
        result.Add(SampleAtDistance(from).Point);

        for (int i = 1; i < Points.Count - 1; i++)
        {
            double d = _cumulativeLengths[i];
            if (d > from + 1e-9d && d < to - 1e-9d)
            {
                result.Add(Points[i]);
            }
        }

        VerticalPoint2D endPt = SampleAtDistance(to).Point;
        if (result[result.Count - 1].DistanceTo(endPt) > 1e-9d)
        {
            result.Add(endPt);
        }

        return result;
    }

    /// <summary>
    /// Projects an arbitrary point onto the polyline and returns the closest arc-length station and distance.
    /// </summary>
    public (double StationMeters, double DistanceMeters) ProjectPoint(VerticalPoint2D point)
    {
        if (!IsValid)
        {
            return (0d, point.DistanceTo(StartPoint));
        }

        double bestDistSq = double.PositiveInfinity;
        double bestStation = 0d;

        for (int i = 1; i < Points.Count; i++)
        {
            VerticalPoint2D a = Points[i - 1];
            VerticalPoint2D b = Points[i];
            VerticalPoint2D ab = b - a;
            double abLenSq = ab.LengthSquared;
            double t = abLenSq > 1e-12d ? Clamp(VerticalPoint2D.Dot(point - a, ab) / abLenSq, 0d, 1d) : 0d;
            VerticalPoint2D proj = VerticalPoint2D.Lerp(a, b, t);
            double distSq = (point - proj).LengthSquared;
            if (distSq < bestDistSq)
            {
                bestDistSq = distSq;
                bestStation = _cumulativeLengths[i - 1] + (t * (_cumulativeLengths[i] - _cumulativeLengths[i - 1]));
            }
        }

        return (bestStation, Math.Sqrt(bestDistSq));
    }

    /// <summary>
    /// Computes cumulative signed turn (degrees) and cumulative absolute turn (degrees) across path vertices.
    /// </summary>
    public (double NetTurnDegrees, double CumulativeAbsTurnDegrees, bool HasSignReversal) ComputeTurnMetrics()
    {
        if (Points.Count < 3)
        {
            return (0d, 0d, false);
        }

        double netRadians = 0d;
        double absRadians = 0d;
        double maxPositiveBlock = 0d;
        double maxNegativeBlock = 0d;
        double currentPositive = 0d;
        double currentNegative = 0d;

        for (int i = 1; i < Points.Count - 1; i++)
        {
            VerticalPoint2D v1 = (Points[i] - Points[i - 1]).Normalized();
            VerticalPoint2D v2 = (Points[i + 1] - Points[i]).Normalized();
            if (v1.LengthSquared < 0.5d || v2.LengthSquared < 0.5d)
            {
                continue;
            }

            double dot = Clamp(VerticalPoint2D.Dot(v1, v2), -1d, 1d);
            double cross = VerticalPoint2D.Cross(v1, v2);
            double delta = Math.Atan2(cross, dot);

            netRadians += delta;
            absRadians += Math.Abs(delta);

            if (delta > 1e-4d)
            {
                currentPositive += delta;
                currentNegative = 0d;
                if (currentPositive > maxPositiveBlock)
                {
                    maxPositiveBlock = currentPositive;
                }
            }
            else if (delta < -1e-4d)
            {
                currentNegative += -delta;
                currentPositive = 0d;
                if (currentNegative > maxNegativeBlock)
                {
                    maxNegativeBlock = currentNegative;
                }
            }
        }

        const double radToDeg = 180d / Math.PI;
        bool hasSignReversal = (maxPositiveBlock * radToDeg) >= 25d && (maxNegativeBlock * radToDeg) >= 25d;
        return (netRadians * radToDeg, absRadians * radToDeg, hasSignReversal);
    }

    private static double Clamp(double value, double min, double max)
    {
        if (value < min)
        {
            return min;
        }

        return value > max ? max : value;
    }
}
