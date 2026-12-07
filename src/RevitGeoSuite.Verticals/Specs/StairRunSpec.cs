using System;
using System.Collections.Generic;
using RevitGeoSuite.Verticals.Geometry;

namespace RevitGeoSuite.Verticals.Specs;

/// <summary>
/// Revit-API-independent parametric specification of a single stair run (metric, right-handed XY + Z).
/// </summary>
public sealed class StairRunSpec
{
    public StairRunSpec(
        string runId,
        IReadOnlyList<VerticalPoint2D> runPath,
        VerticalPolygon2D footprint,
        double actualRunWidthMeters,
        double baseElevationMeters,
        double topElevationMeters,
        int riserCount,
        double treadDepthMeters,
        bool isMonolithic = false,
        bool isWinder = false,
        bool isCurved = false,
        bool beginsWithRiser = true,
        bool endsWithRiser = false)
    {
        RunId = string.IsNullOrWhiteSpace(runId)
            ? throw new ArgumentException("RunId is required.", nameof(runId))
            : runId;
        RunPath = runPath ?? throw new ArgumentNullException(nameof(runPath));
        Footprint = footprint ?? throw new ArgumentNullException(nameof(footprint));
        ActualRunWidthMeters = actualRunWidthMeters;
        BaseElevationMeters = baseElevationMeters;
        TopElevationMeters = topElevationMeters;
        RiserCount = riserCount;
        TreadDepthMeters = treadDepthMeters;
        IsMonolithic = isMonolithic;
        IsWinder = isWinder;
        IsCurved = isCurved;
        BeginsWithRiser = beginsWithRiser;
        EndsWithRiser = endsWithRiser;
    }

    public string RunId { get; }

    /// <summary>2D polyline/curve samples along climb direction from bottom to top.</summary>
    public IReadOnlyList<VerticalPoint2D> RunPath { get; }

    /// <summary>2D plan footprint polygon (exterior ring + optional holes) in meters.</summary>
    public VerticalPolygon2D Footprint { get; }

    public double ActualRunWidthMeters { get; }

    public double BaseElevationMeters { get; }

    public double TopElevationMeters { get; }

    public int RiserCount { get; }

    public double TreadDepthMeters { get; }

    public bool IsMonolithic { get; }

    public bool IsWinder { get; }

    public bool IsCurved { get; }

    public bool BeginsWithRiser { get; }

    public bool EndsWithRiser { get; }

    /// <summary>
    /// Computes the number of horizontal tread intervals along the run for all four
    /// <c>(BeginsWithRiser, EndsWithRiser)</c> combinations:
    /// <c>max(1, riserCount + 1 - (beginsWithRiser ? 1 : 0) - (endsWithRiser ? 1 : 0))</c>.
    /// </summary>
    public static int ComputeTreadIntervalCount(int riserCount, bool beginsWithRiser, bool endsWithRiser)
    {
        if (riserCount <= 0)
        {
            return 1;
        }

        return Math.Max(1, riserCount + 1 - (beginsWithRiser ? 1 : 0) - (endsWithRiser ? 1 : 0));
    }

    /// <summary>
    /// Computes the exact normalized path fractions in <c>[0, 1]</c> of every riser <c>r in [0, riserCount - 1]</c>
    /// using <c>((beginsWithRiser ? r : r + 1) / (double)treadIntervals)</c>.
    /// </summary>
    public static IReadOnlyList<(int RiserIndex, double Fraction)> ComputeRiserFractions(
        int riserCount,
        bool beginsWithRiser,
        bool endsWithRiser)
    {
        if (riserCount <= 0)
        {
            return Array.Empty<(int, double)>();
        }

        int treadIntervals = ComputeTreadIntervalCount(riserCount, beginsWithRiser, endsWithRiser);
        List<(int RiserIndex, double Fraction)> result = new List<(int, double)>(riserCount);
        for (int r = 0; r < riserCount; r++)
        {
            double fraction = (beginsWithRiser ? r : r + 1) / (double)treadIntervals;
            result.Add((r, fraction));
        }

        return result;
    }

    /// <summary>
    /// Computes the strictly interior riser stations (<c>0 &lt; fraction &lt; 1</c>) along a run of
    /// <paramref name="pathLengthMeters"/>, shared identically by cut-plane snapping and riser-line emission.
    /// </summary>
    public IReadOnlyList<(int RiserIndex, double Fraction, double StationMeters)> ComputeInteriorRiserStations(double pathLengthMeters)
    {
        if (RiserCount <= 0 || pathLengthMeters <= 1e-6d)
        {
            return Array.Empty<(int, double, double)>();
        }

        IReadOnlyList<(int RiserIndex, double Fraction)> all = ComputeRiserFractions(RiserCount, BeginsWithRiser, EndsWithRiser);
        List<(int RiserIndex, double Fraction, double StationMeters)> interior = new List<(int, double, double)>(all.Count);
        for (int i = 0; i < all.Count; i++)
        {
            (int r, double f) = all[i];
            if (f > 1e-6d && f < 1d - 1e-6d)
            {
                interior.Add((r, f, f * pathLengthMeters));
            }
        }

        return interior;
    }
}
