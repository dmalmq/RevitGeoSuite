using System;
using System.Collections.Generic;
using RevitGeoSuite.Verticals.Diagnostics;
using RevitGeoSuite.Verticals.Geometry;
using RevitGeoSuite.Verticals.Mesh;
using RevitGeoSuite.Verticals.Projection;
using RevitGeoSuite.Verticals.Topology;

namespace RevitGeoSuite.Verticals.Escalators;

/// <summary>
/// Distinguishes inclined escalators from flat or gently sloped moving walkways.
/// </summary>
public enum MovingCirculationKind
{
    Escalator = 0,
    MovingWalkway = 1,
}

/// <summary>
/// Records which tier of the escalator solver produced the envelope.
/// </summary>
public enum EscalatorSolverSourceKind
{
    /// <summary>Solved from upward walkable 3D mesh faces.</summary>
    MeshEnvelope = 0,

    /// <summary>Fast-path solved from Starter Kit <c>K_Footprint</c> geometry and parameters.</summary>
    StarterKitFootprint = 1,

    /// <summary>Fast-path solved from a matched <c>escalator-profiles.json</c> family profile.</summary>
    FamilyProfile = 2,
}

/// <summary>
/// Outcome of snapping a raw escalator landing elevation against canonical building levels.
/// </summary>
public enum EscalatorLevelSnapStatus
{
    /// <summary>Snapped cleanly within <see cref="EscalatorAnalysisOptions.LevelSnapToleranceMeters"/> (default 0.35 m).</summary>
    Snapped = 0,

    /// <summary>Snapped with a warning within <see cref="EscalatorAnalysisOptions.LevelWarnToleranceMeters"/> (default 0.80 m).</summary>
    SnappedWithWarning = 1,

    /// <summary>No canonical level lay within the warn tolerance; raw elevation retained.</summary>
    Unresolved = 2,
}

/// <summary>
/// Tunable options for <see cref="EscalatorEnvelopeSolver"/>.
/// </summary>
public sealed class EscalatorAnalysisOptions
{
    public const double DefaultMinWalkableNormalZ = 0.50d;
    public const double DefaultCombPlateauMinNormalZ = 0.98d;
    public const double DefaultPitBelowBaseLevelToleranceMeters = 0.15d;
    public const double DefaultInteriorWidthStartFraction = 0.16d;
    public const double DefaultInteriorWidthEndFraction = 0.84d;
    public const int DefaultInteriorWidthBinCount = 17;
    public const double DefaultLevelSnapToleranceMeters = 0.35d;
    public const double DefaultLevelWarnToleranceMeters = 0.80d;
    public const double DefaultMovingWalkwayMaxRiseMeters = 0.25d;
    public const double DefaultCutHeightMeters = 1.20d;
    public const double DefaultOpenSoffitClearanceMeters = 2.00d;
    public const double DefaultTrussDepthMeters = 0.90d;
    public const double DefaultMinTriangleAreaSquareMeters = 1e-4d;
    public const double DefaultMinimumSliverAreaSquareMeters = 0.05d;
    public const int DefaultMaxTriangleCount = 25_000;

    /// <summary>Minimum upward <c>normal.Z</c> for walkable tread/comb triangles (filters truss/pit faces).</summary>
    public double MinWalkableNormalZ { get; set; } = DefaultMinWalkableNormalZ;

    /// <summary>Minimum <c>normal.Z</c> for flat horizontal comb-plate landing plateaus.</summary>
    public double CombPlateauMinNormalZ { get; set; } = DefaultCombPlateauMinNormalZ;

    /// <summary>Maximum depth below <c>baseLevelZ</c> retained before triangles are rejected as pit/under-truss.</summary>
    public double PitBelowBaseLevelToleranceMeters { get; set; } = DefaultPitBelowBaseLevelToleranceMeters;

    /// <summary>Start longitudinal fraction for interior width measurement (default 16%).</summary>
    public double InteriorWidthStartFraction { get; set; } = DefaultInteriorWidthStartFraction;

    /// <summary>End longitudinal fraction for interior width measurement (default 84%).</summary>
    public double InteriorWidthEndFraction { get; set; } = DefaultInteriorWidthEndFraction;

    /// <summary>Number of cross-section bins sampled across the interior longitudinal interval.</summary>
    public int InteriorWidthBinCount { get; set; } = DefaultInteriorWidthBinCount;

    /// <summary>Clean level snap tolerance in meters (default ±0.35 m).</summary>
    public double LevelSnapToleranceMeters { get; set; } = DefaultLevelSnapToleranceMeters;

    /// <summary>Maximum warn-and-snap level tolerance in meters (default ±0.80 m, replacing legacy ±2.5 m).</summary>
    public double LevelWarnToleranceMeters { get; set; } = DefaultLevelWarnToleranceMeters;

    /// <summary>Rise threshold below which a moving circulation element is treated as a flat moving walkway (default 0.25 m).</summary>
    public double MovingWalkwayMaxRiseMeters { get; set; } = DefaultMovingWalkwayMaxRiseMeters;

    /// <summary>Plan-view projection profile (<see cref="StairProjectionProfile.ReferenceGdb"/> default parity or opt-in <see cref="StairProjectionProfile.CutPlane"/>).</summary>
    public StairProjectionProfile ProjectionProfile { get; set; } = StairProjectionProfile.ReferenceGdb;

    /// <summary>Cut-plane elevation above lower floor used in <see cref="StairProjectionProfile.CutPlane"/> mode (default 1.20 m).</summary>
    public double CutHeightMeters { get; set; } = DefaultCutHeightMeters;

    /// <summary>
    /// When true in <see cref="StairProjectionProfile.CutPlane"/> mode, computes the under-escalator low-headroom
    /// soffit subtraction polygon where clearance above the lower floor is less than <see cref="OpenSoffitClearanceMeters"/>.
    /// Ignored in <see cref="StairProjectionProfile.ReferenceGdb"/> mode to preserve default delivery parity.
    /// </summary>
    public bool SubtractOpenSoffitInCutPlane { get; set; } = false;

    /// <summary>Headroom threshold below which an open soffit blocks lower-floor circulation (default 2.00 m).</summary>
    public double OpenSoffitClearanceMeters { get; set; } = DefaultOpenSoffitClearanceMeters;

    /// <summary>Default vertical truss/soffit thickness below walkable treads when not derived from profile or mesh.</summary>
    public double DefaultTrussDepth { get; set; } = DefaultTrussDepthMeters;

    /// <summary>Minimum triangle area in square meters retained during mesh filtering.</summary>
    public double MinTriangleAreaSquareMeters { get; set; } = DefaultMinTriangleAreaSquareMeters;

    /// <summary>Minimum valid polygon area after upper-slab cutoff or boolean clipping.</summary>
    public double MinimumSliverAreaSquareMeters { get; set; } = DefaultMinimumSliverAreaSquareMeters;

    /// <summary>Maximum mesh triangle count accepted before emitting a budget diagnostic.</summary>
    public int MaxTriangleCount { get; set; } = DefaultMaxTriangleCount;

    public static EscalatorAnalysisOptions Default => new EscalatorAnalysisOptions();

    public EscalatorAnalysisOptions GetEffective()
    {
        double startFrac = Math.Max(0.05d, Math.Min(0.45d, InteriorWidthStartFraction));
        double endFrac = Math.Max(startFrac + 0.10d, Math.Min(0.95d, InteriorWidthEndFraction));
        double snapTol = Math.Max(0.05d, LevelSnapToleranceMeters);
        double warnTol = Math.Max(snapTol, LevelWarnToleranceMeters);
        return new EscalatorAnalysisOptions
        {
            MinWalkableNormalZ = Math.Max(0.10d, Math.Min(0.95d, MinWalkableNormalZ)),
            CombPlateauMinNormalZ = Math.Max(0.85d, Math.Min(0.9999d, CombPlateauMinNormalZ)),
            PitBelowBaseLevelToleranceMeters = Math.Max(0.0d, PitBelowBaseLevelToleranceMeters),
            InteriorWidthStartFraction = startFrac,
            InteriorWidthEndFraction = endFrac,
            InteriorWidthBinCount = Math.Max(3, Math.Min(65, InteriorWidthBinCount)),
            LevelSnapToleranceMeters = snapTol,
            LevelWarnToleranceMeters = warnTol,
            MovingWalkwayMaxRiseMeters = Math.Max(0.05d, MovingWalkwayMaxRiseMeters),
            ProjectionProfile = ProjectionProfile,
            CutHeightMeters = Math.Max(0.30d, Math.Min(2.40d, CutHeightMeters)),
            SubtractOpenSoffitInCutPlane = SubtractOpenSoffitInCutPlane,
            OpenSoffitClearanceMeters = Math.Max(1.00d, Math.Min(3.50d, OpenSoffitClearanceMeters)),
            DefaultTrussDepth = Math.Max(0.10d, Math.Min(2.50d, DefaultTrussDepth)),
            MinTriangleAreaSquareMeters = Math.Max(1e-7d, MinTriangleAreaSquareMeters),
            MinimumSliverAreaSquareMeters = Math.Max(1e-4d, MinimumSliverAreaSquareMeters),
            MaxTriangleCount = MaxTriangleCount >= 100 ? MaxTriangleCount : DefaultMaxTriangleCount,
        };
    }
}

/// <summary>
/// Clean 2D oriented bounding box of an escalator or moving walkway in right-handed metric plan coordinates.
/// </summary>
public sealed class EscalatorObb2D
{
    public EscalatorObb2D(
        VerticalPoint2D center,
        VerticalPoint2D longitudinalAxis,
        double lengthMeters,
        double widthMeters,
        VerticalPolygon2D fullPolygon)
    {
        Center = center;
        LongitudinalAxis = longitudinalAxis.Normalized();
        TransverseAxis = LongitudinalAxis.PerpendicularLeft().Normalized();
        LengthMeters = lengthMeters;
        WidthMeters = widthMeters;
        FullPolygon = fullPolygon ?? throw new ArgumentNullException(nameof(fullPolygon));
    }

    public VerticalPoint2D Center { get; }

    /// <summary>Unit vector pointing from lower comb landing to upper comb landing (or start to end for flat walkways).</summary>
    public VerticalPoint2D LongitudinalAxis { get; }

    /// <summary>Unit vector perpendicular left to <see cref="LongitudinalAxis"/>.</summary>
    public VerticalPoint2D TransverseAxis { get; }

    public double LengthMeters { get; }

    public double WidthMeters { get; }

    public VerticalPolygon2D FullPolygon { get; }

    public VerticalPoint2D BottomCenter => Center - (LongitudinalAxis * (LengthMeters * 0.5d));

    public VerticalPoint2D TopCenter => Center + (LongitudinalAxis * (LengthMeters * 0.5d));
}

/// <summary>
/// Parametric / fast-path envelope specification produced from Starter Kit <c>K_Footprint</c>
/// geometry/parameters or a matched <c>escalator-profiles.json</c> profile.
/// </summary>
public sealed class EscalatorEnvelopeSpec
{
    public EscalatorEnvelopeSpec(
        string elementKey,
        VerticalPoint2D center,
        VerticalPoint2D longitudinalAxis,
        double lengthMeters,
        double widthMeters,
        double baseElevationMeters,
        double topElevationMeters,
        MovingCirculationKind kind = MovingCirculationKind.Escalator,
        string? direction = null,
        double bottomCombLengthMeters = 1.0d,
        double topCombLengthMeters = 1.0d,
        double trussDepthMeters = EscalatorAnalysisOptions.DefaultTrussDepthMeters,
        EscalatorSolverSourceKind sourceKind = EscalatorSolverSourceKind.StarterKitFootprint)
    {
        ElementKey = string.IsNullOrWhiteSpace(elementKey)
            ? throw new ArgumentException("ElementKey is required.", nameof(elementKey))
            : elementKey.Trim();
        Center = center;
        LongitudinalAxis = longitudinalAxis.Normalized();
        if (LongitudinalAxis.LengthSquared < 0.5d)
        {
            throw new ArgumentException("LongitudinalAxis must be non-zero.", nameof(longitudinalAxis));
        }

        if (lengthMeters <= 0.05d || double.IsNaN(lengthMeters) || double.IsInfinity(lengthMeters))
        {
            throw new ArgumentOutOfRangeException(nameof(lengthMeters), "LengthMeters must be > 0.05 m.");
        }

        if (widthMeters <= 0.05d || double.IsNaN(widthMeters) || double.IsInfinity(widthMeters))
        {
            throw new ArgumentOutOfRangeException(nameof(widthMeters), "WidthMeters must be > 0.05 m.");
        }

        LengthMeters = lengthMeters;
        WidthMeters = widthMeters;
        BaseElevationMeters = baseElevationMeters;
        TopElevationMeters = topElevationMeters;
        Kind = kind;
        Direction = direction;
        BottomCombLengthMeters = Math.Max(0d, bottomCombLengthMeters);
        TopCombLengthMeters = Math.Max(0d, topCombLengthMeters);
        TrussDepthMeters = Math.Max(0.10d, trussDepthMeters);
        SourceKind = sourceKind;
    }

    public string ElementKey { get; }

    public VerticalPoint2D Center { get; }

    public VerticalPoint2D LongitudinalAxis { get; }

    public double LengthMeters { get; }

    public double WidthMeters { get; }

    public double BaseElevationMeters { get; }

    public double TopElevationMeters { get; }

    public MovingCirculationKind Kind { get; }

    public string? Direction { get; }

    public double BottomCombLengthMeters { get; }

    public double TopCombLengthMeters { get; }

    public double TrussDepthMeters { get; }

    public EscalatorSolverSourceKind SourceKind { get; }
}

/// <summary>
/// Per-floor projected footprint, entry/exit comb-plateau mouths, optional cut break line,
/// and optional low-headroom open-soffit subtraction polygon for one served floor.
/// </summary>
public sealed class EscalatorFloorProjection
{
    public EscalatorFloorProjection(
        string levelId,
        double levelElevationMeters,
        bool isLowerFloor,
        bool isUpperFloor,
        bool isSingleFloorMovingWalkway,
        StairProjectionProfile profile,
        VerticalPolygon2D footprint,
        IReadOnlyList<MouthSegment> mouths,
        VerticalSegment2D? breakLine,
        VerticalPolygon2D? lowHeadroomSoffitFootprint,
        string? direction,
        string? toLevelId,
        IReadOnlyList<VerticalDiagnostic> diagnostics)
    {
        LevelId = levelId ?? throw new ArgumentNullException(nameof(levelId));
        LevelElevationMeters = levelElevationMeters;
        IsLowerFloor = isLowerFloor;
        IsUpperFloor = isUpperFloor;
        IsSingleFloorMovingWalkway = isSingleFloorMovingWalkway;
        Profile = profile;
        Footprint = footprint ?? throw new ArgumentNullException(nameof(footprint));
        Mouths = mouths ?? Array.Empty<MouthSegment>();
        BreakLine = breakLine;
        LowHeadroomSoffitFootprint = lowHeadroomSoffitFootprint;
        Direction = direction;
        ToLevelId = toLevelId;
        Diagnostics = diagnostics ?? Array.Empty<VerticalDiagnostic>();
    }

    public string LevelId { get; }

    public double LevelElevationMeters { get; }

    public bool IsLowerFloor { get; }

    public bool IsUpperFloor { get; }

    public bool IsSingleFloorMovingWalkway { get; }

    public StairProjectionProfile Profile { get; }

    public VerticalPolygon2D Footprint { get; }

    public IReadOnlyList<MouthSegment> Mouths { get; }

    /// <summary>Cut-plane break chord emitted in <see cref="StairProjectionProfile.CutPlane"/> mode; null in <see cref="StairProjectionProfile.ReferenceGdb"/>.</summary>
    public VerticalSegment2D? BreakLine { get; }

    /// <summary>
    /// Under-escalator footprint beyond the cut plane where soffit clearance above the lower floor is
    /// strictly below <see cref="EscalatorAnalysisOptions.OpenSoffitClearanceMeters"/> (2.0 m).
    /// Non-null only in <see cref="StairProjectionProfile.CutPlane"/> mode when
    /// <see cref="EscalatorAnalysisOptions.SubtractOpenSoffitInCutPlane"/> is true.
    /// </summary>
    public VerticalPolygon2D? LowHeadroomSoffitFootprint { get; }

    public string? Direction { get; }

    public string? ToLevelId { get; }

    public IReadOnlyList<VerticalDiagnostic> Diagnostics { get; }
}

/// <summary>
/// Full result produced by <see cref="EscalatorEnvelopeSolver"/>.
/// </summary>
public sealed class EscalatorEnvelopeResult
{
    public EscalatorEnvelopeResult(
        string elementKey,
        MovingCirculationKind kind,
        bool isFlatMovingWalkway,
        EscalatorSolverSourceKind sourceKind,
        string? direction,
        EscalatorObb2D? obb,
        double baseElevationMeters,
        double topElevationMeters,
        string? baseLevelId,
        string? topLevelId,
        EscalatorLevelSnapStatus baseSnapStatus,
        EscalatorLevelSnapStatus topSnapStatus,
        bool hasDetectedBottomComb,
        bool hasDetectedTopComb,
        IReadOnlyList<string> suppressedIntermediateLevelIds,
        IReadOnlyList<EscalatorFloorProjection> floorProjections,
        int totalTriangleCount,
        int walkableTriangleCount,
        int filteredPitTriangleCount,
        IReadOnlyList<VerticalDiagnostic> diagnostics)
    {
        ElementKey = elementKey ?? throw new ArgumentNullException(nameof(elementKey));
        Kind = kind;
        IsFlatMovingWalkway = isFlatMovingWalkway;
        SourceKind = sourceKind;
        Direction = direction;
        Obb = obb;
        BaseElevationMeters = baseElevationMeters;
        TopElevationMeters = topElevationMeters;
        BaseLevelId = baseLevelId;
        TopLevelId = topLevelId;
        BaseSnapStatus = baseSnapStatus;
        TopSnapStatus = topSnapStatus;
        HasDetectedBottomComb = hasDetectedBottomComb;
        HasDetectedTopComb = hasDetectedTopComb;
        SuppressedIntermediateLevelIds = suppressedIntermediateLevelIds ?? Array.Empty<string>();
        FloorProjections = floorProjections ?? Array.Empty<EscalatorFloorProjection>();
        TotalTriangleCount = totalTriangleCount;
        WalkableTriangleCount = walkableTriangleCount;
        FilteredPitTriangleCount = filteredPitTriangleCount;
        Diagnostics = diagnostics ?? Array.Empty<VerticalDiagnostic>();
    }

    public bool Success => Obb != null && FloorProjections.Count > 0;

    public string ElementKey { get; }

    public MovingCirculationKind Kind { get; }

    public bool IsFlatMovingWalkway { get; }

    public EscalatorSolverSourceKind SourceKind { get; }

    public string? Direction { get; }

    public EscalatorObb2D? Obb { get; }

    public double BaseElevationMeters { get; }

    public double TopElevationMeters { get; }

    public string? BaseLevelId { get; }

    public string? TopLevelId { get; }

    public EscalatorLevelSnapStatus BaseSnapStatus { get; }

    public EscalatorLevelSnapStatus TopSnapStatus { get; }

    public bool HasDetectedBottomComb { get; }

    public bool HasDetectedTopComb { get; }

    /// <summary>Intermediate known levels spanned by an express-atrium escalator where phantom units were suppressed.</summary>
    public IReadOnlyList<string> SuppressedIntermediateLevelIds { get; }

    public IReadOnlyList<EscalatorFloorProjection> FloorProjections { get; }

    public int TotalTriangleCount { get; }

    public int WalkableTriangleCount { get; }

    public int FilteredPitTriangleCount { get; }

    public IReadOnlyList<VerticalDiagnostic> Diagnostics { get; }

    /// <summary>
    /// Returns the floor projection serving <paramref name="levelId"/> (or matching
    /// <paramref name="levelElevationMeters"/> within <paramref name="toleranceMeters"/>), or null on
    /// skipped intermediate express-atrium floors.
    /// </summary>
    public EscalatorFloorProjection? FindProjectionForLevel(
        string? levelId,
        double levelElevationMeters,
        double toleranceMeters = 0.45d)
    {
        if (!string.IsNullOrWhiteSpace(levelId))
        {
            for (int i = 0; i < FloorProjections.Count; i++)
            {
                if (string.Equals(FloorProjections[i].LevelId, levelId!.Trim(), StringComparison.Ordinal))
                {
                    return FloorProjections[i];
                }
            }
        }

        EscalatorFloorProjection? best = null;
        double bestDiff = double.PositiveInfinity;
        for (int i = 0; i < FloorProjections.Count; i++)
        {
            double diff = Math.Abs(FloorProjections[i].LevelElevationMeters - levelElevationMeters);
            if (diff < bestDiff)
            {
                bestDiff = diff;
                best = FloorProjections[i];
            }
        }

        return best != null && bestDiff <= Math.Max(0.05d, toleranceMeters) ? best : null;
    }
}
