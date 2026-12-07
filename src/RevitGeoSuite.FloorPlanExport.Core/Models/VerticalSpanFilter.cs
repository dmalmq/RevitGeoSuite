using System;

namespace RevitGeoSuite.FloorPlanExport.Core.Models;

/// <summary>
/// Vertical Z-span overlap predicates for document-wide collection of stairs, escalators, and
/// floor/shaft openings independent of <c>ViewPlan</c> <c>ViewDepth</c> configuration.
/// </summary>
public static class VerticalSpanFilter
{
    /// <summary>
    /// Distance below an exported level elevation that an element's top Z may stop short while
    /// still counting as arriving at that level (e.g., last riser or escalator truss under slab).
    /// </summary>
    public const double DefaultBelowLevelToleranceMeters = 0.50d;

    /// <summary>
    /// Distance above an exported level elevation that an element's bottom Z may start while still
    /// counting as departing from that level (e.g., small base offset or finish buildup).
    /// </summary>
    public const double DefaultAboveLevelToleranceMeters = 0.50d;

    /// <summary>
    /// Maximum pit depth below an escalator's host base level retained when computing its
    /// effective Z-span, preventing a deep mechanical pit from leaking onto the floor below.
    /// </summary>
    public const double EscalatorPitClampToleranceMeters = 0.15d;

    /// <summary>
    /// True when the vertical interval [<paramref name="elementMinZMeters"/>,
    /// <paramref name="elementMaxZMeters"/>] overlaps the exported level elevation band
    /// [<c>levelElevationMeters - belowToleranceMeters</c>,
    /// <c>levelElevationMeters + aboveToleranceMeters</c>].
    /// </summary>
    public static bool OverlapsLevel(
        double elementMinZMeters,
        double elementMaxZMeters,
        double levelElevationMeters,
        double belowToleranceMeters = DefaultBelowLevelToleranceMeters,
        double aboveToleranceMeters = DefaultAboveLevelToleranceMeters)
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
        return maxZ >= levelElevationMeters - Math.Max(0d, belowToleranceMeters) &&
               minZ <= levelElevationMeters + Math.Max(0d, aboveToleranceMeters);
    }

    /// <summary>
    /// Computes an escalator's effective lower Z bound in meters, clamping mechanical pit geometry
    /// that extends far below its placed base level so it does not falsely match a lower floor.
    /// </summary>
    public static double ResolveEscalatorEffectiveMinZ(
        double bboxMinZMeters,
        double? baseLevelElevationMeters,
        double pitClampToleranceMeters = EscalatorPitClampToleranceMeters)
    {
        if (!baseLevelElevationMeters.HasValue ||
            double.IsNaN(baseLevelElevationMeters.Value) ||
            double.IsInfinity(baseLevelElevationMeters.Value))
        {
            return bboxMinZMeters;
        }

        double floorClamp = baseLevelElevationMeters.Value - Math.Max(0d, pitClampToleranceMeters);
        return Math.Max(bboxMinZMeters, floorClamp);
    }
}
