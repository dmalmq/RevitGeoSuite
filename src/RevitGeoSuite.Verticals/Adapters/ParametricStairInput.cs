using System;
using System.Collections.Generic;
using RevitGeoSuite.Verticals.Geometry;

namespace RevitGeoSuite.Verticals.Adapters;

/// <summary>
/// Revit-API-free parametric input extracted from a single stair run (already projected into right-handed metric plan XY + host Z meters).
/// </summary>
public sealed class RawStairRunInput
{
    public RawStairRunInput(
        string runId,
        IReadOnlyList<VerticalPoint2D> pathPoints,
        IReadOnlyList<VerticalPoint2D> footprintExteriorRing,
        double actualRunWidthMeters,
        double baseElevationMeters,
        double topElevationMeters,
        int actualRisersNumber,
        double treadDepthMeters = 0d,
        bool beginsWithRiser = true,
        bool endsWithRiser = false,
        bool isMonolithic = false,
        bool isWinder = false,
        bool isCurved = false,
        IReadOnlyList<IReadOnlyList<VerticalPoint2D>>? footprintInteriorRings = null)
    {
        RunId = string.IsNullOrWhiteSpace(runId)
            ? throw new ArgumentException("RunId is required.", nameof(runId))
            : runId.Trim();
        PathPoints = pathPoints ?? throw new ArgumentNullException(nameof(pathPoints));
        FootprintExteriorRing = footprintExteriorRing ?? throw new ArgumentNullException(nameof(footprintExteriorRing));
        FootprintInteriorRings = footprintInteriorRings ?? Array.Empty<IReadOnlyList<VerticalPoint2D>>();
        ActualRunWidthMeters = actualRunWidthMeters;
        BaseElevationMeters = baseElevationMeters;
        TopElevationMeters = topElevationMeters;
        ActualRisersNumber = actualRisersNumber;
        TreadDepthMeters = treadDepthMeters;
        BeginsWithRiser = beginsWithRiser;
        EndsWithRiser = endsWithRiser;
        IsMonolithic = isMonolithic;
        IsWinder = isWinder;
        IsCurved = isCurved;
    }

    public string RunId { get; }

    public IReadOnlyList<VerticalPoint2D> PathPoints { get; }

    public IReadOnlyList<VerticalPoint2D> FootprintExteriorRing { get; }

    public IReadOnlyList<IReadOnlyList<VerticalPoint2D>> FootprintInteriorRings { get; }

    public double ActualRunWidthMeters { get; }

    public double BaseElevationMeters { get; }

    public double TopElevationMeters { get; }

    public int ActualRisersNumber { get; }

    public double TreadDepthMeters { get; }

    public bool BeginsWithRiser { get; }

    public bool EndsWithRiser { get; }

    public bool IsMonolithic { get; }

    public bool IsWinder { get; }

    public bool IsCurved { get; }
}

/// <summary>
/// Revit-API-free parametric input extracted from a single stair landing (metric plan XY + host Z meters).
/// </summary>
public sealed class RawStairLandingInput
{
    public RawStairLandingInput(
        string landingId,
        IReadOnlyList<VerticalPoint2D> footprintExteriorRing,
        double elevationMeters,
        double thicknessMeters = 0.20d,
        IReadOnlyList<IReadOnlyList<VerticalPoint2D>>? footprintInteriorRings = null)
    {
        LandingId = string.IsNullOrWhiteSpace(landingId)
            ? throw new ArgumentException("LandingId is required.", nameof(landingId))
            : landingId.Trim();
        FootprintExteriorRing = footprintExteriorRing ?? throw new ArgumentNullException(nameof(footprintExteriorRing));
        FootprintInteriorRings = footprintInteriorRings ?? Array.Empty<IReadOnlyList<VerticalPoint2D>>();
        ElevationMeters = elevationMeters;
        ThicknessMeters = thicknessMeters > 0d ? thicknessMeters : 0.20d;
    }

    public string LandingId { get; }

    public IReadOnlyList<VerticalPoint2D> FootprintExteriorRing { get; }

    public IReadOnlyList<IReadOnlyList<VerticalPoint2D>> FootprintInteriorRings { get; }

    public double ElevationMeters { get; }

    public double ThicknessMeters { get; }
}

/// <summary>
/// One expanded placement storey of a <c>MultistoryStairs</c> assembly, preserving the Revit base level ID
/// for <c>:ms&lt;BaseLevelId&gt;</c> keying.
/// </summary>
public sealed class RawMultistoryStoreyInput
{
    public RawMultistoryStoreyInput(
        long baseLevelId,
        long? topLevelId,
        string baseLevelKey,
        string topLevelKey,
        double baseElevationMeters,
        double topElevationMeters)
    {
        BaseLevelId = baseLevelId;
        TopLevelId = topLevelId;
        BaseLevelKey = string.IsNullOrWhiteSpace(baseLevelKey)
            ? throw new ArgumentException("BaseLevelKey is required.", nameof(baseLevelKey))
            : baseLevelKey.Trim();
        TopLevelKey = string.IsNullOrWhiteSpace(topLevelKey)
            ? throw new ArgumentException("TopLevelKey is required.", nameof(topLevelKey))
            : topLevelKey.Trim();
        BaseElevationMeters = baseElevationMeters;
        TopElevationMeters = topElevationMeters;
    }

    public long BaseLevelId { get; }

    public long? TopLevelId { get; }

    public string BaseLevelKey { get; }

    public string TopLevelKey { get; }

    public double BaseElevationMeters { get; }

    public double TopElevationMeters { get; }
}

/// <summary>
/// Revit-API-free parametric assembly input for a single <c>Stairs</c> element (single-storey or <c>MultistoryStairs</c>).
/// </summary>
public sealed class RawStairAssemblyInput
{
    public RawStairAssemblyInput(
        string elementUniqueId,
        string baseLevelKey,
        double baseElevationMeters,
        string topLevelKey,
        double topElevationMeters,
        IReadOnlyList<RawStairRunInput> runs,
        IReadOnlyList<RawStairLandingInput>? landings = null,
        IReadOnlyList<RawMultistoryStoreyInput>? multistoryStoreys = null,
        string? multistoryKey = null)
    {
        ElementUniqueId = string.IsNullOrWhiteSpace(elementUniqueId)
            ? throw new ArgumentException("ElementUniqueId is required.", nameof(elementUniqueId))
            : elementUniqueId.Trim();
        BaseLevelKey = string.IsNullOrWhiteSpace(baseLevelKey)
            ? throw new ArgumentException("BaseLevelKey is required.", nameof(baseLevelKey))
            : baseLevelKey.Trim();
        BaseElevationMeters = baseElevationMeters;
        TopLevelKey = string.IsNullOrWhiteSpace(topLevelKey)
            ? throw new ArgumentException("TopLevelKey is required.", nameof(topLevelKey))
            : topLevelKey.Trim();
        TopElevationMeters = topElevationMeters;
        Runs = runs ?? throw new ArgumentNullException(nameof(runs));
        Landings = landings ?? Array.Empty<RawStairLandingInput>();
        MultistoryStoreys = multistoryStoreys ?? Array.Empty<RawMultistoryStoreyInput>();
        MultistoryKey = string.IsNullOrWhiteSpace(multistoryKey) ? null : multistoryKey!.Trim();
    }

    public string ElementUniqueId { get; }

    public string BaseLevelKey { get; }

    public double BaseElevationMeters { get; }

    public string TopLevelKey { get; }

    public double TopElevationMeters { get; }

    public IReadOnlyList<RawStairRunInput> Runs { get; }

    public IReadOnlyList<RawStairLandingInput> Landings { get; }

    public IReadOnlyList<RawMultistoryStoreyInput> MultistoryStoreys { get; }

    /// <summary>
    /// Optional shared multistory assembly key (e.g., from <c>Stairs.MultistoryStairsId</c>) so both
    /// pinned multistory storeys and unpinned separate <c>Stairs</c> members share stack identity.
    /// </summary>
    public string? MultistoryKey { get; }
}
