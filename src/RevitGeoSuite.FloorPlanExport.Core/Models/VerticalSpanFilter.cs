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
    /// Elevation tolerance around an escalator's lower or upper landing level within which the
    /// escalator is considered to serve that exported floor.
    /// </summary>
    public const double EscalatorLandingToleranceMeters = 0.50d;

    /// <summary>
    /// Upper balustrade height margin used when no explicit upper landing level is available,
    /// distinguishing an intermediate skipped floor from an upper landing.
    /// </summary>
    public const double EscalatorBalustradeHeadroomMeters = 1.50d;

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

    /// <summary>
    /// Resolves an escalator's physical lower-landing elevation in meters from its reference level,
    /// vertical placement offset, placement origin, and actual 3D geometry Z-span.
    /// When the reference level plus offset falls outside the actual geometry Z-span (e.g., a
    /// face-hosted instance whose reference level is stale), falls back to the placement origin
    /// when it lies in the lower portion of the geometry.
    /// </summary>
    public static double? ResolveEscalatorLowerLandingElevation(
        double? referenceLevelElevationMeters,
        double? placementOffsetMeters,
        double? placementOriginZMeters,
        double? geometryMinZMeters,
        double? geometryMaxZMeters,
        double spanToleranceMeters = DefaultBelowLevelToleranceMeters)
    {
        double tol = Math.Max(0d, spanToleranceMeters);
        bool hasSpan = IsFinite(geometryMinZMeters) && IsFinite(geometryMaxZMeters);
        double minZ = hasSpan ? Math.Min(geometryMinZMeters!.Value, geometryMaxZMeters!.Value) : 0d;
        double maxZ = hasSpan ? Math.Max(geometryMinZMeters!.Value, geometryMaxZMeters!.Value) : 0d;

        if (IsFinite(referenceLevelElevationMeters))
        {
            double offset = IsFinite(placementOffsetMeters) ? placementOffsetMeters!.Value : 0d;
            double placedZ = referenceLevelElevationMeters!.Value + offset;
            if (!hasSpan || (placedZ >= minZ - tol && placedZ <= maxZ + tol))
            {
                return placedZ;
            }
        }

        if (IsFinite(placementOriginZMeters))
        {
            double originZ = placementOriginZMeters!.Value;
            if (!hasSpan || (originZ >= minZ - tol && originZ <= maxZ - tol))
            {
                return originZ;
            }
        }

        return null;
    }

    private static bool IsFinite(double? value)
    {
        return value.HasValue && !double.IsNaN(value.Value) && !double.IsInfinity(value.Value);
    }

    /// <summary>
    /// True when an escalator serves the exported floor at <paramref name="viewLevelElevationMeters"/>
    /// (its lower landing or upper landing). Returns false on intermediate skipped floors of an
    /// express escalator (e.g., L2 of an L1 → L3 escalator), preventing phantom half-rectangles.
    /// </summary>
    public static bool IsEscalatorServedLevel(
        double viewLevelElevationMeters,
        double? bottomLevelElevationMeters,
        double? topLevelElevationMeters,
        double? geometryMaxZMeters = null,
        double landingToleranceMeters = EscalatorLandingToleranceMeters)
    {
        if (double.IsNaN(viewLevelElevationMeters) || double.IsInfinity(viewLevelElevationMeters))
        {
            return false;
        }

        if (!bottomLevelElevationMeters.HasValue ||
            double.IsNaN(bottomLevelElevationMeters.Value) ||
            double.IsInfinity(bottomLevelElevationMeters.Value))
        {
            return true;
        }

        double tol = Math.Max(0.05d, landingToleranceMeters);
        double bottom = bottomLevelElevationMeters.Value;
        if (Math.Abs(viewLevelElevationMeters - bottom) <= tol)
        {
            return true;
        }

        if (topLevelElevationMeters.HasValue &&
            !double.IsNaN(topLevelElevationMeters.Value) &&
            !double.IsInfinity(topLevelElevationMeters.Value))
        {
            double top = topLevelElevationMeters.Value;
            return Math.Abs(viewLevelElevationMeters - top) <= tol;
        }

        if (geometryMaxZMeters.HasValue &&
            !double.IsNaN(geometryMaxZMeters.Value) &&
            !double.IsInfinity(geometryMaxZMeters.Value))
        {
            double maxZ = geometryMaxZMeters.Value;
            if (viewLevelElevationMeters > bottom + tol &&
                viewLevelElevationMeters < maxZ - EscalatorBalustradeHeadroomMeters)
            {
                return false;
            }
        }

        return true;
    }
}
