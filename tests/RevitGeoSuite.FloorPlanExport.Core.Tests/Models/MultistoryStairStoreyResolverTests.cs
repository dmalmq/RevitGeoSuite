using System;
using System.Collections.Generic;
using System.Linq;
using RevitGeoSuite.FloorPlanExport.Core.Models;
using Xunit;

namespace RevitGeoSuite.FloorPlanExport.Core.Tests.Models;

public sealed class MultistoryStairStoreyResolverTests
{
    private const double StoreyHeightFeet = 13.12335958d; // 4.0 m

    [Fact]
    public void ExpandStoreys_ExpandsUniformMultistoryStairAndPairsIntermediateFloorsOneToOne()
    {
        LevelElevationEntry[] allLevels =
        {
            new(101L, 0d),
            new(102L, StoreyHeightFeet),
            new(103L, StoreyHeightFeet * 2d),
            new(104L, StoreyHeightFeet * 3d),
        };
        LevelElevationEntry[] placements =
        {
            allLevels[0],
            allLevels[1],
            allLevels[2],
        };
        HashSet<long> connected = new(allLevels.Select(l => l.LevelId));

        IReadOnlyList<MultistoryStairStorey> storeys = MultistoryStairStoreyResolver.ExpandStoreys(
            placements,
            allLevels,
            connected,
            StoreyHeightFeet);

        Assert.Equal(3, storeys.Count);
        Assert.Equal((101L, (long?)102L), (storeys[0].BaseLevelId, storeys[0].TopLevelId));
        Assert.Equal((102L, (long?)103L), (storeys[1].BaseLevelId, storeys[1].TopLevelId));
        Assert.Equal((103L, (long?)104L), (storeys[2].BaseLevelId, storeys[2].TopLevelId));

        Func<double, bool> sitsOnAny = elev => allLevels.Any(l => Math.Abs(l.ElevationFeet - elev) <= 0.05d);

        // Bottom level L1: only departing storey 101->102.
        var onL1 = MultistoryStairStoreyResolver.ResolveActiveStoreysOnLevel(storeys, 0d, 0d, sitsOnAny);
        Assert.Single(onL1);
        Assert.Equal((101L, StairFloorSide.Lower), (onL1[0].Storey.BaseLevelId, onL1[0].Side));

        // Intermediate level L2: BOTH arriving storey 101->102 (Upper) AND departing storey 102->103 (Lower).
        var onL2 = MultistoryStairStoreyResolver.ResolveActiveStoreysOnLevel(storeys, StoreyHeightFeet, 0d, sitsOnAny);
        Assert.Equal(2, onL2.Count);
        Assert.Equal((101L, StairFloorSide.Upper), (onL2[0].Storey.BaseLevelId, onL2[0].Side));
        Assert.Equal((102L, StairFloorSide.Lower), (onL2[1].Storey.BaseLevelId, onL2[1].Side));

        // Top level L4: only arriving storey 103->104.
        var onL4 = MultistoryStairStoreyResolver.ResolveActiveStoreysOnLevel(storeys, StoreyHeightFeet * 3d, 0d, sitsOnAny);
        Assert.Single(onL4);
        Assert.Equal((103L, StairFloorSide.Upper), (onL4[0].Storey.BaseLevelId, onL4[0].Side));

        // Keys for storey 101 on L1 (Lower) and L2 (Upper) pair 1:1 and remain distinct from storey 102 on L2.
        string key101OnL1 = RevitKey.CreateForMultistory("model", "uid-abc", onL1[0].Storey.BaseLevelId)!;
        string key101OnL2 = RevitKey.CreateForMultistory("model", "uid-abc", onL2[0].Storey.BaseLevelId)!;
        string key102OnL2 = RevitKey.CreateForMultistory("model", "uid-abc", onL2[1].Storey.BaseLevelId)!;
        Assert.Equal(key101OnL1, key101OnL2);
        Assert.NotEqual(key101OnL2, key102OnL2);
    }

    [Fact]
    public void ExpandStoreys_SkipsUnconnectedMezzanineBetweenStoreys()
    {
        LevelElevationEntry[] allLevels =
        {
            new(101L, 0d),
            new(150L, StoreyHeightFeet * 0.5d), // Unconnected mezzanine
            new(102L, StoreyHeightFeet),
            new(103L, StoreyHeightFeet * 2d),
        };
        LevelElevationEntry[] placements = { allLevels[0], allLevels[2] };
        HashSet<long> connected = new() { 101L, 102L, 103L };

        IReadOnlyList<MultistoryStairStorey> storeys = MultistoryStairStoreyResolver.ExpandStoreys(
            placements,
            allLevels,
            connected,
            StoreyHeightFeet);

        Assert.Equal(2, storeys.Count);
        Assert.Equal(102L, storeys[0].TopLevelId);
        Assert.Equal(103L, storeys[1].TopLevelId);
    }

    [Fact]
    public void ResolveActiveStoreysOnLevel_AppliesLinkZOffset()
    {
        LevelElevationEntry[] allLevels =
        {
            new(10L, 0d),
            new(20L, StoreyHeightFeet),
            new(30L, StoreyHeightFeet * 2d),
        };
        IReadOnlyList<MultistoryStairStorey> storeys = MultistoryStairStoreyResolver.ExpandStoreys(
            new[] { allLevels[0], allLevels[1] },
            allLevels,
            new HashSet<long> { 10L, 20L, 30L },
            StoreyHeightFeet);

        const double linkZOffset = 10.0d;
        Func<double, bool> sitsOnAnyHost = elev => allLevels.Any(l => Math.Abs((l.ElevationFeet + linkZOffset) - elev) <= 0.05d);
        var active = MultistoryStairStoreyResolver.ResolveActiveStoreysOnLevel(
            storeys,
            StoreyHeightFeet + linkZOffset,
            linkZOffset,
            sitsOnAnyHost);

        Assert.Equal(2, active.Count);
        Assert.Equal((10L, StairFloorSide.Upper), (active[0].Storey.BaseLevelId, active[0].Side));
        Assert.Equal((20L, StairFloorSide.Lower), (active[1].Storey.BaseLevelId, active[1].Side));
    }

    [Fact]
    public void CreateStoreyFeatureId_IsUniqueAcrossLevelsAndDualPlacedLinks()
    {
        string l1Host = MultistoryStairStoreyResolver.CreateStoreyFeatureId("base-id", 101L, "L1");
        string l2Host = MultistoryStairStoreyResolver.CreateStoreyFeatureId("base-id", 101L, "L2");
        string l2NextStorey = MultistoryStairStoreyResolver.CreateStoreyFeatureId("base-id", 102L, "L2");
        string l1LinkA = MultistoryStairStoreyResolver.CreateStoreyFeatureId("base-id", 101L, "L1", "link-a");
        string l1LinkB = MultistoryStairStoreyResolver.CreateStoreyFeatureId("base-id", 101L, "L1", "link-b");

        Assert.Equal(l1Host, MultistoryStairStoreyResolver.CreateStoreyFeatureId("base-id", 101L, "L1"));
        Assert.NotEqual(l1Host, l2Host);
        Assert.NotEqual(l2Host, l2NextStorey);
        Assert.NotEqual(l1Host, l1LinkA);
        Assert.NotEqual(l1LinkA, l1LinkB);
    }
}
