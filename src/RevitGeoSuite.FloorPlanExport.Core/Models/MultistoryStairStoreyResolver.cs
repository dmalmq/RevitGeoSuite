using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using RevitGeoSuite.FloorPlanExport.Core.Utilities;

namespace RevitGeoSuite.FloorPlanExport.Core.Models;

/// <summary>A level's Revit element id and project elevation (in feet).</summary>
public readonly struct LevelElevationEntry
{
    public LevelElevationEntry(long levelId, double elevationFeet)
    {
        LevelId = levelId;
        ElevationFeet = elevationFeet;
    }

    public long LevelId { get; }

    public double ElevationFeet { get; }
}

/// <summary>
/// One expanded storey of a <c>MultistoryStairs</c> element, keyed by its <see cref="BaseLevelId"/>
/// so lower and upper plan exports of the storey share <c>model|UniqueId:ms&lt;BaseLevelId&gt;|0</c>.
/// </summary>
public readonly struct MultistoryStairStorey
{
    public MultistoryStairStorey(
        long baseLevelId,
        long? topLevelId,
        double bottomElevationFeet,
        double topElevationFeet,
        double namedBaseElevationFeet,
        double? namedTopElevationFeet)
    {
        BaseLevelId = baseLevelId;
        TopLevelId = topLevelId;
        BottomElevationFeet = bottomElevationFeet;
        TopElevationFeet = topElevationFeet;
        NamedBaseElevationFeet = namedBaseElevationFeet;
        NamedTopElevationFeet = namedTopElevationFeet;
    }

    public long BaseLevelId { get; }

    public long? TopLevelId { get; }

    public double BottomElevationFeet { get; }

    public double TopElevationFeet { get; }

    public double NamedBaseElevationFeet { get; }

    public double? NamedTopElevationFeet { get; }
}

/// <summary>
/// Expands <c>MultistoryStairs</c> placement levels into individual storeys and resolves which
/// storeys are active (<see cref="StairFloorSide.Lower"/> and/or <see cref="StairFloorSide.Upper"/>)
/// on a given exported floor level.
/// </summary>
public static class MultistoryStairStoreyResolver
{
    public const double DefaultLevelMatchToleranceFeet = 0.15d;
    public const double DefaultSideToleranceFeet = 0.05d;

    /// <summary>
    /// Creates a deterministic, collision-free feature <c>id</c> for one floor view of an expanded
    /// <c>MultistoryStairs</c> storey, incorporating the link instance UniqueId and exported
    /// <paramref name="levelId"/> so dual-placed links and lower/upper ends never collide on
    /// <c>DuplicateStableId</c> while sharing the same <c>revit_key</c> across floors.
    /// </summary>
    public static string CreateStoreyFeatureId(
        string baseExportId,
        long baseLevelId,
        string levelId,
        string? linkInstanceUniqueId = null)
    {
        return DeterministicIdGenerator.CreateGuid(
            "stairs.ms",
            baseExportId ?? string.Empty,
            linkInstanceUniqueId ?? string.Empty,
            baseLevelId.ToString(CultureInfo.InvariantCulture),
            levelId ?? string.Empty);
    }

    /// <summary>
    /// Expands <paramref name="placementLevels"/> (from <c>MultistoryStairs.GetStairsPlacementLevels</c>)
    /// into ordered per-storey spans with matched top levels.
    /// </summary>
    public static IReadOnlyList<MultistoryStairStorey> ExpandStoreys(
        IReadOnlyList<LevelElevationEntry> placementLevels,
        IReadOnlyList<LevelElevationEntry> allDocumentLevels,
        ISet<long>? connectedLevelIds,
        double stairHeightFeet,
        double baseOffsetFeet = 0d,
        double levelToleranceFeet = DefaultLevelMatchToleranceFeet)
    {
        if (placementLevels == null || placementLevels.Count == 0)
        {
            return Array.Empty<MultistoryStairStorey>();
        }

        List<LevelElevationEntry> orderedPlacements = placementLevels
            .GroupBy(level => level.LevelId)
            .Select(group => group.First())
            .OrderBy(level => level.ElevationFeet)
            .ThenBy(level => level.LevelId)
            .ToList();

        List<LevelElevationEntry> orderedAllLevels = (allDocumentLevels ?? Array.Empty<LevelElevationEntry>())
            .GroupBy(level => level.LevelId)
            .Select(group => group.First())
            .OrderBy(level => level.ElevationFeet)
            .ThenBy(level => level.LevelId)
            .ToList();

        List<LevelElevationEntry> orderedConnectedLevels = connectedLevelIds != null && connectedLevelIds.Count > 0
            ? orderedAllLevels.Where(level => connectedLevelIds.Contains(level.LevelId)).ToList()
            : orderedPlacements;

        double tolerance = Math.Max(0.01d, levelToleranceFeet);
        List<MultistoryStairStorey> storeys = new(orderedPlacements.Count);

        for (int i = 0; i < orderedPlacements.Count; i++)
        {
            LevelElevationEntry placement = orderedPlacements[i];
            double bottomElevation = placement.ElevationFeet + baseOffsetFeet;
            double expectedTopLevelElevation = placement.ElevationFeet + stairHeightFeet;
            double expectedTopElevation = bottomElevation + stairHeightFeet;

            LevelElevationEntry? matchedTop = FindTopLevel(
                placement,
                expectedTopLevelElevation,
                expectedTopElevation,
                orderedConnectedLevels,
                orderedAllLevels,
                tolerance);

            long? topLevelId = matchedTop?.LevelId;
            double? namedTopElevation = matchedTop?.ElevationFeet;
            double topElevation = stairHeightFeet > tolerance
                ? expectedTopElevation
                : (namedTopElevation ?? expectedTopElevation);

            storeys.Add(new MultistoryStairStorey(
                placement.LevelId,
                topLevelId,
                bottomElevation,
                topElevation,
                placement.ElevationFeet,
                namedTopElevation));
        }

        return storeys;
    }

    /// <summary>
    /// Returns every storey active on <paramref name="hostLevelElevationFeet"/> together with the
    /// floor side (<see cref="StairFloorSide.Lower"/> for departing, <see cref="StairFloorSide.Upper"/>
    /// for arriving). On an intermediate floor of a multistory stair, both the arriving storey from
    /// below (<c>Upper</c>) and the departing storey going up (<c>Lower</c>) are returned.
    /// </summary>
    public static IReadOnlyList<(MultistoryStairStorey Storey, StairFloorSide Side)> ResolveActiveStoreysOnLevel(
        IReadOnlyList<MultistoryStairStorey> storeys,
        double hostLevelElevationFeet,
        double linkZOffsetFeet,
        Func<double, bool> sitsOnAnyLevel,
        double toleranceFeet = DefaultSideToleranceFeet)
    {
        if (storeys == null || storeys.Count == 0 || sitsOnAnyLevel == null)
        {
            return Array.Empty<(MultistoryStairStorey, StairFloorSide)>();
        }

        List<(MultistoryStairStorey Storey, StairFloorSide Side)> active = new();
        for (int i = 0; i < storeys.Count; i++)
        {
            MultistoryStairStorey storey = storeys[i];
            StairEnds ends = new(
                storey.BottomElevationFeet + linkZOffsetFeet,
                storey.TopElevationFeet + linkZOffsetFeet,
                storey.NamedBaseElevationFeet + linkZOffsetFeet,
                storey.NamedTopElevationFeet.HasValue ? storey.NamedTopElevationFeet.Value + linkZOffsetFeet : (double?)null);

            StairFloorSide? side = ends.SideOn(hostLevelElevationFeet, sitsOnAnyLevel, toleranceFeet);
            if (side.HasValue)
            {
                active.Add((storey, side.Value));
            }
        }

        return active;
    }

    private static LevelElevationEntry? FindTopLevel(
        LevelElevationEntry placement,
        double expectedTopLevelElevation,
        double expectedTopElevation,
        IReadOnlyList<LevelElevationEntry> connectedLevels,
        IReadOnlyList<LevelElevationEntry> allLevels,
        double tolerance)
    {
        // 1. Prefer a connected level above this placement that matches the stair's height.
        LevelElevationEntry? byConnectedHeight = FindNearestAboveWithinTolerance(
            connectedLevels,
            placement.ElevationFeet,
            expectedTopLevelElevation,
            expectedTopElevation,
            tolerance);
        if (byConnectedHeight.HasValue)
        {
            return byConnectedHeight;
        }

        // 2. Otherwise match any document level above this placement at the stair's top height.
        LevelElevationEntry? byAllLevelsHeight = FindNearestAboveWithinTolerance(
            allLevels,
            placement.ElevationFeet,
            expectedTopLevelElevation,
            expectedTopElevation,
            tolerance);
        if (byAllLevelsHeight.HasValue)
        {
            return byAllLevelsHeight;
        }

        // 3. Fallback: the next strictly higher connected level in the multistory stair group.
        for (int i = 0; i < connectedLevels.Count; i++)
        {
            if (connectedLevels[i].ElevationFeet > placement.ElevationFeet + tolerance)
            {
                return connectedLevels[i];
            }
        }

        return null;
    }

    private static LevelElevationEntry? FindNearestAboveWithinTolerance(
        IReadOnlyList<LevelElevationEntry> candidates,
        double baseElevation,
        double targetA,
        double targetB,
        double tolerance)
    {
        LevelElevationEntry? best = null;
        double bestError = double.MaxValue;
        for (int i = 0; i < candidates.Count; i++)
        {
            LevelElevationEntry candidate = candidates[i];
            if (candidate.ElevationFeet <= baseElevation + tolerance)
            {
                continue;
            }

            double error = Math.Min(
                Math.Abs(candidate.ElevationFeet - targetA),
                Math.Abs(candidate.ElevationFeet - targetB));
            if (error <= tolerance && error < bestError)
            {
                bestError = error;
                best = candidate;
            }
        }

        return best;
    }
}
