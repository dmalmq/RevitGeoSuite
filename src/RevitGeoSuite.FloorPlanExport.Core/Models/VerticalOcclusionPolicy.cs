using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace RevitGeoSuite.FloorPlanExport.Core.Models;

/// <summary>
/// Directional Z-aware slab occlusion rules, missing-slab-opening diagnostics, and reference
/// floor-top elevation resolution for vertical circulation exports.
/// </summary>
public static class VerticalOcclusionPolicy
{
    /// <summary>
    /// Surfaces at or above <c>slabTopZ - 0.15 m</c> sit on or above the floor slab, so a
    /// same-level floor slab must never occlude or delete them.
    /// </summary>
    public const double SameLevelSurfaceToleranceMeters = 0.15d;

    /// <summary>
    /// Tolerance below the exported level elevation within which an arriving vertical element's
    /// top is still considered to arrive at that level.
    /// </summary>
    public const double ArrivalTopToleranceMeters = 0.50d;

    /// <summary>
    /// Minimum fraction of an arriving stair's visible footprint covered by an un-cut floor slab
    /// before emitting <see cref="MissingSlabOpeningDiagnosticCode"/>.
    /// </summary>
    public const double MissingSlabOpeningMinimumOccludedRatio = 0.25d;

    /// <summary>
    /// Maximum opening-mask coverage fraction considered "no slab/shaft opening present" when
    /// diagnosing a missing slab opening over an arriving stair.
    /// </summary>
    public const double MissingSlabOpeningMaximumOpeningRatio = 0.05d;

    public const string MissingSlabOpeningDiagnosticCode = "STAIR_MISSING_SLAB_OPENING";

    /// <summary>
    /// True only when a floor slab at <paramref name="slabTopElevationMeters"/> sits strictly
    /// above <paramref name="surfaceElevationMeters"/> beyond <paramref name="toleranceMeters"/>.
    /// Returns false whenever <c>surfaceElevationMeters &gt;= slabTopElevationMeters - toleranceMeters</c>,
    /// ensuring same-level floor slabs never occlude departing lower-floor stairs or flat walkways.
    /// </summary>
    public static bool CanSlabOccludeSurface(
        double surfaceElevationMeters,
        double slabTopElevationMeters,
        double toleranceMeters = SameLevelSurfaceToleranceMeters)
    {
        if (double.IsNaN(surfaceElevationMeters) ||
            double.IsInfinity(surfaceElevationMeters) ||
            double.IsNaN(slabTopElevationMeters) ||
            double.IsInfinity(slabTopElevationMeters))
        {
            return false;
        }

        double effectiveTolerance = Math.Max(0d, toleranceMeters);
        return surfaceElevationMeters < slabTopElevationMeters - effectiveTolerance;
    }

    /// <summary>
    /// True when an element starts strictly below <paramref name="levelElevationMeters"/>
    /// (beyond <paramref name="belowToleranceMeters"/>) and reaches up to or above
    /// <c>levelElevationMeters - arrivalToleranceMeters</c>.
    /// </summary>
    public static bool IsArrivingAtLevel(
        double elementMinZMeters,
        double elementMaxZMeters,
        double levelElevationMeters,
        double belowToleranceMeters = SameLevelSurfaceToleranceMeters,
        double arrivalToleranceMeters = ArrivalTopToleranceMeters)
    {
        if (double.IsNaN(elementMinZMeters) ||
            double.IsInfinity(elementMinZMeters) ||
            double.IsNaN(elementMaxZMeters) ||
            double.IsInfinity(elementMaxZMeters) ||
            double.IsNaN(levelElevationMeters) ||
            double.IsInfinity(levelElevationMeters))
        {
            return false;
        }

        double minZ = Math.Min(elementMinZMeters, elementMaxZMeters);
        double maxZ = Math.Max(elementMinZMeters, elementMaxZMeters);
        return CanSlabOccludeSurface(minZ, levelElevationMeters, belowToleranceMeters) &&
               maxZ >= levelElevationMeters - Math.Max(0d, arrivalToleranceMeters);
    }

    /// <summary>
    /// True when an arriving stair/vertical element is substantially covered by an upper floor slab
    /// without a corresponding host or linked shaft/floor opening.
    /// </summary>
    public static bool ShouldWarnMissingSlabOpening(
        double elementMinZMeters,
        double elementMaxZMeters,
        double levelElevationMeters,
        double totalFootprintAreaSquareMeters,
        double occludedBySlabAreaSquareMeters,
        double coveredByOpeningAreaSquareMeters,
        double minimumOccludedRatio = MissingSlabOpeningMinimumOccludedRatio,
        double maximumOpeningRatio = MissingSlabOpeningMaximumOpeningRatio)
    {
        if (!IsArrivingAtLevel(elementMinZMeters, elementMaxZMeters, levelElevationMeters) ||
            totalFootprintAreaSquareMeters <= 1e-6d ||
            occludedBySlabAreaSquareMeters <= 0d)
        {
            return false;
        }

        double occludedRatio = occludedBySlabAreaSquareMeters / totalFootprintAreaSquareMeters;
        double openingRatio = Math.Max(0d, coveredByOpeningAreaSquareMeters) / totalFootprintAreaSquareMeters;
        return occludedRatio >= minimumOccludedRatio && openingRatio < maximumOpeningRatio;
    }

    /// <summary>Formats a structured <see cref="MissingSlabOpeningDiagnosticCode"/> warning.</summary>
    public static string FormatMissingSlabOpeningWarning(
        string elementLabel,
        long elementId,
        string? levelName,
        string levelId,
        double occludedRatio)
    {
        string safeLabel = string.IsNullOrWhiteSpace(elementLabel) ? "Stairs" : elementLabel.Trim();
        string safeLevel = string.IsNullOrWhiteSpace(levelName) ? levelId : $"{levelName!.Trim()} ({levelId})";
        double clampedRatio = Math.Max(0d, Math.Min(1d, occludedRatio));
        return string.Format(
            CultureInfo.InvariantCulture,
            "{0}: {1} {2} arrives at level '{3}', but {4:P0} of its footprint is covered by an upper floor slab without a shaft/floor opening.",
            MissingSlabOpeningDiagnosticCode,
            safeLabel,
            elementId,
            safeLevel,
            clampedRatio);
    }

    /// <summary>
    /// Resolves the representative reference floor-top elevation for a level using an area-weighted
    /// median (falling back to equal weights when areas are unavailable, and breaking exact 50/50
    /// ties by preferring the elevation closest to <paramref name="levelElevation"/>).
    /// Prevents small sunken pits or raised curbs from corrupting the level's reference floor top.
    /// </summary>
    public static double? ResolveReferenceFloorTopZ(
        IReadOnlyList<FloorTopElevationSample> samples,
        double levelElevation)
    {
        if (samples == null || samples.Count == 0)
        {
            return null;
        }

        List<FloorTopElevationSample> valid = samples
            .Where(sample => !double.IsNaN(sample.TopZ) && !double.IsInfinity(sample.TopZ))
            .OrderBy(sample => sample.TopZ)
            .ToList();
        if (valid.Count == 0)
        {
            return null;
        }

        if (valid.Count == 1)
        {
            return valid[0].TopZ;
        }

        bool hasPositiveWeights = valid.Any(sample => sample.AreaWeight > 0d && !double.IsNaN(sample.AreaWeight) && !double.IsInfinity(sample.AreaWeight));
        double[] weights = new double[valid.Count];
        double totalWeight = 0d;
        for (int i = 0; i < valid.Count; i++)
        {
            double weight = hasPositiveWeights
                ? (valid[i].AreaWeight > 0d && !double.IsNaN(valid[i].AreaWeight) && !double.IsInfinity(valid[i].AreaWeight)
                    ? valid[i].AreaWeight
                    : 0d)
                : 1d;
            weights[i] = weight;
            totalWeight += weight;
        }

        if (totalWeight <= 0d)
        {
            return valid[valid.Count / 2].TopZ;
        }

        double halfWeight = totalWeight * 0.5d;
        double cumulative = 0d;
        const double tieEpsilon = 1e-9d;
        for (int i = 0; i < valid.Count; i++)
        {
            cumulative += weights[i];
            if (cumulative > halfWeight + tieEpsilon)
            {
                return valid[i].TopZ;
            }

            if (Math.Abs(cumulative - halfWeight) <= tieEpsilon)
            {
                int nextIndex = i + 1;
                while (nextIndex < valid.Count && weights[nextIndex] <= 0d)
                {
                    nextIndex++;
                }

                if (nextIndex >= valid.Count)
                {
                    return valid[i].TopZ;
                }

                double leftDistance = Math.Abs(valid[i].TopZ - levelElevation);
                double rightDistance = Math.Abs(valid[nextIndex].TopZ - levelElevation);
                return rightDistance < leftDistance ? valid[nextIndex].TopZ : valid[i].TopZ;
            }
        }

        return valid[valid.Count - 1].TopZ;
    }
}

/// <summary>One floor slab's top elevation and horizontal area weight (in consistent units).</summary>
public readonly struct FloorTopElevationSample
{
    public FloorTopElevationSample(double topZ, double areaWeight)
    {
        TopZ = topZ;
        AreaWeight = areaWeight;
    }

    public double TopZ { get; }

    public double AreaWeight { get; }
}
