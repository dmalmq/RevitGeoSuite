using System;

namespace RevitGeoSuite.Verticals.Projection;

/// <summary>
/// Configuration parameters controlling <see cref="StairPlanProjector"/> slicing, linework, and sliver cleanup.
/// </summary>
public sealed class StairProjectionOptions
{
    public const double DefaultReferenceOverlapMeters = 1.80d;
    public const double DefaultReferenceStepSpacingMeters = 0.60d;
    public const double DefaultReferenceLineGapBeforeMiddleMeters = 1.10d;
    public const double DefaultCutHeightMeters = 1.20d;
    public const double DefaultBreakLineAngleDegrees = 15.0d;
    public const double DefaultMinimumSliverAreaSquareMeters = 0.02d;
    public const double DefaultElevationMatchToleranceMeters = 0.15d;

    public StairProjectionProfile Profile { get; set; } = StairProjectionProfile.ReferenceGdb;

    /// <summary>Total path overlap (meters) between lower and upper floor projections in <see cref="StairProjectionProfile.ReferenceGdb"/>.</summary>
    public double ReferenceOverlapMeters { get; set; } = DefaultReferenceOverlapMeters;

    /// <summary>Grid spacing (meters) for step and break lines in <see cref="StairProjectionProfile.ReferenceGdb"/>.</summary>
    public double ReferenceStepSpacingMeters { get; set; } = DefaultReferenceStepSpacingMeters;

    /// <summary>Clearance gap (meters) before the stair middle where step lines stop in <see cref="StairProjectionProfile.ReferenceGdb"/>.</summary>
    public double ReferenceLineGapBeforeMiddleMeters { get; set; } = DefaultReferenceLineGapBeforeMiddleMeters;

    /// <summary>Cut-plane elevation above floor level (meters) in <see cref="StairProjectionProfile.CutPlane"/>.</summary>
    public double CutHeightMeters { get; set; } = DefaultCutHeightMeters;

    /// <summary>When true in <see cref="StairProjectionProfile.CutPlane"/>, snaps the cut station to the nearest riser/tread boundary.</summary>
    public bool SnapCutToRiser { get; set; } = true;

    /// <summary>Skew angle (degrees) applied to architectural break-line segments in <see cref="StairProjectionProfile.CutPlane"/>.</summary>
    public double BreakLineAngleDegrees { get; set; } = DefaultBreakLineAngleDegrees;

    /// <summary>Minimum polygon area (m²) retained after slicing/boolean operations; smaller artifacts are discarded.</summary>
    public double MinimumSliverAreaSquareMeters { get; set; } = DefaultMinimumSliverAreaSquareMeters;

    /// <summary>Vertical tolerance (meters) used when matching run/landing elevations to cut or mid elevations.</summary>
    public double ElevationMatchToleranceMeters { get; set; } = DefaultElevationMatchToleranceMeters;

    /// <summary>When true, merges per-flight run and landing polygons on each floor into a single combined unit polygon.</summary>
    public bool EmitCombinedUnitPolygon { get; set; } = false;

    public static StairProjectionOptions DefaultReferenceGdb => new StairProjectionOptions
    {
        Profile = StairProjectionProfile.ReferenceGdb,
    };

    public static StairProjectionOptions DefaultCutPlane => new StairProjectionOptions
    {
        Profile = StairProjectionProfile.CutPlane,
    };

    public StairProjectionOptions GetEffective()
    {
        return new StairProjectionOptions
        {
            Profile = Profile,
            ReferenceOverlapMeters = Math.Max(0d, ReferenceOverlapMeters),
            ReferenceStepSpacingMeters = ReferenceStepSpacingMeters > 0.05d ? ReferenceStepSpacingMeters : DefaultReferenceStepSpacingMeters,
            ReferenceLineGapBeforeMiddleMeters = Math.Max(0d, ReferenceLineGapBeforeMiddleMeters),
            CutHeightMeters = CutHeightMeters > 0.05d ? CutHeightMeters : DefaultCutHeightMeters,
            SnapCutToRiser = SnapCutToRiser,
            BreakLineAngleDegrees = Math.Max(-45d, Math.Min(45d, BreakLineAngleDegrees)),
            MinimumSliverAreaSquareMeters = MinimumSliverAreaSquareMeters > 1e-6d ? MinimumSliverAreaSquareMeters : DefaultMinimumSliverAreaSquareMeters,
            ElevationMatchToleranceMeters = ElevationMatchToleranceMeters > 1e-4d ? ElevationMatchToleranceMeters : DefaultElevationMatchToleranceMeters,
            EmitCombinedUnitPolygon = EmitCombinedUnitPolygon,
        };
    }
}
