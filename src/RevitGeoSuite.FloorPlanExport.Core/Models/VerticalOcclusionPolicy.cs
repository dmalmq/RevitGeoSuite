using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NetTopologySuite.Geometries;
using NetTopologySuite.Operation.Union;
using NetTopologySuite.Precision;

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
    /// Tolerance above the exported level elevation within which an arriving vertical element's
    /// top still counts as arriving at that level (rather than passing through or departing upward).
    /// </summary>
    public const double ArrivalAboveToleranceMeters = 0.50d;

    /// <summary>
    /// Minimum vertical rise below the exported level required for an element to count as arriving
    /// from a lower floor (prevents departing flights anchored on a structural slab below finish
    /// floor from being misclassified as arriving).
    /// </summary>
    public const double MinimumArrivalRiseMeters = 0.50d;

    /// <summary>
    /// Minimum fraction of an arriving stair's visible footprint covered by a solid upper floor
    /// slab (after accounting for both explicit opening masks and unoccluded floor-sketch voids)
    /// before emitting <see cref="MissingSlabOpeningDiagnosticCode"/>.
    /// </summary>
    public const double MissingSlabOpeningMinimumOccludedRatio = 0.85d;

    /// <summary>
    /// Maximum explicit opening-mask coverage fraction considered "no slab/shaft opening present"
    /// when diagnosing a missing slab opening over an arriving stair.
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
    /// True when an element rises from meaningfully below <paramref name="levelElevationMeters"/>
    /// (at least <paramref name="minimumRiseMeters"/> below the level) and terminates at
    /// <paramref name="levelElevationMeters"/> within [<c>-arrivalToleranceMeters</c>,
    /// <c>+aboveArrivalToleranceMeters</c>]. Excludes both pass-through express flights continuing
    /// to higher levels and departing flights anchored slightly below finish floor on a structural slab.
    /// </summary>
    public static bool IsArrivingAtLevel(
        double elementMinZMeters,
        double elementMaxZMeters,
        double levelElevationMeters,
        double belowToleranceMeters = SameLevelSurfaceToleranceMeters,
        double arrivalToleranceMeters = ArrivalTopToleranceMeters,
        double aboveArrivalToleranceMeters = ArrivalAboveToleranceMeters,
        double minimumRiseMeters = MinimumArrivalRiseMeters)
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
        double effectiveMinRise = Math.Max(Math.Max(0d, belowToleranceMeters), Math.Max(0d, minimumRiseMeters));
        return CanSlabOccludeSurface(minZ, levelElevationMeters, belowToleranceMeters) &&
               (levelElevationMeters - minZ) >= effectiveMinRise &&
               maxZ >= levelElevationMeters - Math.Max(0d, arrivalToleranceMeters) &&
               maxZ <= levelElevationMeters + Math.Max(0d, aboveArrivalToleranceMeters);
    }

    /// <summary>
    /// True when an arriving stair/vertical element is genuinely mostly occluded by a solid upper
    /// floor slab without either an explicit host/linked opening or an unoccluded floor-sketch void.
    /// </summary>
    public static bool ShouldWarnMissingSlabOpening(
        double elementMinZMeters,
        double elementMaxZMeters,
        double levelElevationMeters,
        double totalFootprintAreaSquareMeters,
        double occludedBySlabAreaSquareMeters,
        double coveredByOpeningAreaSquareMeters,
        double minimumOccludedRatio = MissingSlabOpeningMinimumOccludedRatio,
        double maximumOpeningRatio = MissingSlabOpeningMaximumOpeningRatio,
        double aboveArrivalToleranceMeters = ArrivalAboveToleranceMeters)
    {
        if (!IsArrivingAtLevel(
                elementMinZMeters,
                elementMaxZMeters,
                levelElevationMeters,
                aboveArrivalToleranceMeters: aboveArrivalToleranceMeters) ||
            totalFootprintAreaSquareMeters <= 1e-6d ||
            occludedBySlabAreaSquareMeters <= 0d)
        {
            return false;
        }

        double clampedOccluded = Math.Max(0d, Math.Min(totalFootprintAreaSquareMeters, occludedBySlabAreaSquareMeters));
        double openVoidArea = Math.Max(0d, totalFootprintAreaSquareMeters - clampedOccluded);
        double occludedRatio = clampedOccluded / totalFootprintAreaSquareMeters;
        double openingRatio = Math.Max(0d, coveredByOpeningAreaSquareMeters) / totalFootprintAreaSquareMeters;
        double openVoidRatio = openVoidArea / totalFootprintAreaSquareMeters;

        // If the floor sketch already leaves a real open stairwell void (or an explicit opening
        // covers part of the stair), do not emit a false missing-opening warning.
        double maxAllowedOpenVoidRatio = Math.Max(0d, 1d - minimumOccludedRatio);
        return occludedRatio >= minimumOccludedRatio &&
               openVoidRatio <= maxAllowedOpenVoidRatio + 1e-9d &&
               openingRatio < maximumOpeningRatio;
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

    /// <summary>
    /// Composes directional upper-slab occlusion masks for a vertical element at
    /// <paramref name="elementMinZMeters"/>. Floor-hosted openings are already subtracted from
    /// their own host slabs before combining, so an opening in one slab never punches a hole in
    /// an overlapping unbroken slab from another document. Shaft openings are applied to slabs
    /// whose elevation falls within each shaft's vertical span.
    /// </summary>
    public static DirectionalOcclusionMasks ComposeDirectionalOcclusion(
        double elementMinZMeters,
        IReadOnlyList<SlabOcclusionInput> slabs,
        IReadOnlyList<ShaftOpeningInput>? shaftOpenings)
    {
        if (slabs == null || slabs.Count == 0)
        {
            return DirectionalOcclusionMasks.Empty;
        }

        List<NetTopologySuite.Geometries.Geometry> rawOccludingSlabs = new();
        List<NetTopologySuite.Geometries.Geometry> effectiveOccludingSlabs = new();
        List<NetTopologySuite.Geometries.Geometry> relevantOpenings = new();

        for (int i = 0; i < slabs.Count; i++)
        {
            SlabOcclusionInput slab = slabs[i];
            if (!CanSlabOccludeSurface(elementMinZMeters, slab.TopZMeters) ||
                slab.RawGeometry == null ||
                slab.RawGeometry.IsEmpty)
            {
                continue;
            }

            rawOccludingSlabs.Add(slab.RawGeometry);

            NetTopologySuite.Geometries.Geometry slabEffective = slab.RawGeometry;
            if (slab.HostedOpeningMask != null && !slab.HostedOpeningMask.IsEmpty)
            {
                relevantOpenings.Add(slab.HostedOpeningMask);
                slabEffective = SafeDifference(slabEffective, slab.HostedOpeningMask);
            }

            if (shaftOpenings != null && shaftOpenings.Count > 0)
            {
                List<NetTopologySuite.Geometries.Geometry> matchingShafts = new();
                for (int j = 0; j < shaftOpenings.Count; j++)
                {
                    ShaftOpeningInput shaft = shaftOpenings[j];
                    if (shaft.Geometry != null &&
                        !shaft.Geometry.IsEmpty &&
                        shaft.OverlapsSlab(slab.TopZMeters))
                    {
                        matchingShafts.Add(shaft.Geometry);
                        relevantOpenings.Add(shaft.Geometry);
                    }
                }

                if (matchingShafts.Count > 0 && !slabEffective.IsEmpty)
                {
                    NetTopologySuite.Geometries.Geometry? shaftUnion = SafeUnion(matchingShafts);
                    if (shaftUnion != null && !shaftUnion.IsEmpty)
                    {
                        slabEffective = SafeDifference(slabEffective, shaftUnion);
                    }
                }
            }

            if (!slabEffective.IsEmpty)
            {
                effectiveOccludingSlabs.Add(slabEffective);
            }
        }

        if (rawOccludingSlabs.Count == 0)
        {
            return DirectionalOcclusionMasks.Empty;
        }

        NetTopologySuite.Geometries.Geometry? occludingFloorMask = SafeUnion(rawOccludingSlabs);
        if (occludingFloorMask == null || occludingFloorMask.IsEmpty)
        {
            return DirectionalOcclusionMasks.Empty;
        }

        NetTopologySuite.Geometries.Geometry? occlusionMask = effectiveOccludingSlabs.Count > 0
            ? SafeUnion(effectiveOccludingSlabs)
            : null;
        if (occlusionMask != null && occlusionMask.IsEmpty)
        {
            occlusionMask = null;
        }

        NetTopologySuite.Geometries.Geometry? effectiveOpeningMask = null;
        if (relevantOpenings.Count > 0)
        {
            NetTopologySuite.Geometries.Geometry? allOpenings = SafeUnion(relevantOpenings);
            if (allOpenings != null && !allOpenings.IsEmpty)
            {
                NetTopologySuite.Geometries.Geometry clearOpening = occlusionMask != null
                    ? SafeDifference(allOpenings, occlusionMask)
                    : allOpenings;
                if (!clearOpening.IsEmpty)
                {
                    effectiveOpeningMask = clearOpening;
                }
            }
        }

        return new DirectionalOcclusionMasks(occludingFloorMask, occlusionMask, effectiveOpeningMask);
    }

    private static NetTopologySuite.Geometries.Geometry? SafeUnion(IReadOnlyList<NetTopologySuite.Geometries.Geometry> geometries)
    {
        if (geometries.Count == 0)
        {
            return null;
        }

        if (geometries.Count == 1)
        {
            return geometries[0];
        }

        try
        {
            return UnaryUnionOp.Union(geometries).Buffer(0d);
        }
        catch (Exception ex) when (ex is TopologyException || ex is ArgumentException)
        {
            try
            {
                GeometryPrecisionReducer reducer = new(new PrecisionModel(100_000d));
                List<NetTopologySuite.Geometries.Geometry> reduced = geometries.Select(reducer.Reduce).ToList();
                return UnaryUnionOp.Union(reduced).Buffer(0d);
            }
            catch (Exception reducedEx) when (reducedEx is TopologyException || reducedEx is ArgumentException)
            {
                return geometries[0];
            }
        }
    }

    private static NetTopologySuite.Geometries.Geometry SafeDifference(
        NetTopologySuite.Geometries.Geometry source,
        NetTopologySuite.Geometries.Geometry mask)
    {
        try
        {
            return source.Difference(mask).Buffer(0d);
        }
        catch (Exception ex) when (ex is TopologyException || ex is ArgumentException)
        {
            try
            {
                GeometryPrecisionReducer reducer = new(new PrecisionModel(100_000d));
                return reducer.Reduce(source).Difference(reducer.Reduce(mask)).Buffer(0d);
            }
            catch (Exception reducedEx) when (reducedEx is TopologyException || reducedEx is ArgumentException)
            {
                return source;
            }
        }
    }
}

/// <summary>One floor slab's raw footprint, its own floor-hosted opening mask, and top elevation (meters).</summary>
public readonly struct SlabOcclusionInput
{
    public SlabOcclusionInput(
        NetTopologySuite.Geometries.Geometry rawGeometry,
        double topZMeters,
        NetTopologySuite.Geometries.Geometry? hostedOpeningMask = null)
    {
        RawGeometry = rawGeometry;
        TopZMeters = topZMeters;
        HostedOpeningMask = hostedOpeningMask;
    }

    public NetTopologySuite.Geometries.Geometry RawGeometry { get; }

    public double TopZMeters { get; }

    public NetTopologySuite.Geometries.Geometry? HostedOpeningMask { get; }
}

/// <summary>One unhosted shaft opening's 2D footprint and vertical Z-span in host meters.</summary>
public readonly struct ShaftOpeningInput
{
    public ShaftOpeningInput(
        NetTopologySuite.Geometries.Geometry geometry,
        double? minZMeters,
        double? maxZMeters)
    {
        Geometry = geometry;
        MinZMeters = minZMeters;
        MaxZMeters = maxZMeters;
    }

    public NetTopologySuite.Geometries.Geometry Geometry { get; }

    public double? MinZMeters { get; }

    public double? MaxZMeters { get; }

    public bool OverlapsSlab(double slabTopZMeters)
    {
        if (!MinZMeters.HasValue || !MaxZMeters.HasValue)
        {
            return true;
        }

        return VerticalSpanFilter.OverlapsLevel(MinZMeters.Value, MaxZMeters.Value, slabTopZMeters);
    }
}

/// <summary>Result of directional upper-slab occlusion composition.</summary>
public readonly struct DirectionalOcclusionMasks
{
    public static DirectionalOcclusionMasks Empty { get; } = new(null, null, null);

    public DirectionalOcclusionMasks(
        NetTopologySuite.Geometries.Geometry? occludingFloorMask,
        NetTopologySuite.Geometries.Geometry? occlusionMask,
        NetTopologySuite.Geometries.Geometry? effectiveOpeningMask)
    {
        OccludingFloorMask = occludingFloorMask;
        OcclusionMask = occlusionMask;
        EffectiveOpeningMask = effectiveOpeningMask;
    }

    public NetTopologySuite.Geometries.Geometry? OccludingFloorMask { get; }

    public NetTopologySuite.Geometries.Geometry? OcclusionMask { get; }

    public NetTopologySuite.Geometries.Geometry? EffectiveOpeningMask { get; }

    public bool HasOccludingSlabs => OccludingFloorMask != null && !OccludingFloorMask.IsEmpty;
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
