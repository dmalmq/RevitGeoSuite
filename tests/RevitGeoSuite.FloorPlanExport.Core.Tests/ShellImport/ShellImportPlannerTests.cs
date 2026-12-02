using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RevitGeoSuite.FloorPlanExport.Core.ShellImport;
using RevitGeoSuite.FloorPlanExport.Core.StarterKit;
using RevitGeoSuite.FloorPlanExport.Core.VerticalImport;
using Xunit;

namespace RevitGeoSuite.FloorPlanExport.Core.Tests.ShellImport;

public sealed class ShellImportPlannerTests
{
    private static readonly VerticalCirculationOrigin DefaultOrigin = new(139.7671, 35.6812, 0.0);

    private static VerticalImportTargetLevel[] StandardTargetLevels() =>
        new[]
        {
            new VerticalImportTargetLevel(101, "lvl-b1f", "B1F", -4.0, gisLevelId: "b1f", shortName: "B1F", ordinal: -1),
            new VerticalImportTargetLevel(102, "lvl-1f", "1F", 0.0, gisLevelId: "1f", shortName: "1F", ordinal: 0),
            new VerticalImportTargetLevel(103, "lvl-2f", "2F", 4.0, gisLevelId: "2f", shortName: "2F", ordinal: 1),
        };

    private static VerticalCirculationLevel[] StandardKanizuLevels() =>
        new[]
        {
            new VerticalCirculationLevel("b1f", "main", -1, "B1F", -4.0, 8.0, "set"),
            new VerticalCirculationLevel("1f", "main", 0, "1F", 0.0, 12.0, "set"),
            new VerticalCirculationLevel("2f", "main", 1, "2F", 4.0, 16.0, "set"),
        };

    [Fact]
    public void Walls_MapClassesToStarterKitTypesAndComputeExactGeometry()
    {
        StationShellWall perimeter = MakeWall("w-perim", "1f", StationWallClass.Perimeter, new Vec2D(0, 0), new Vec2D(10, 0), 0.25, 2.4);
        StationShellWall partition = MakeWall("w-part", "1f", StationWallClass.Partition, new Vec2D(0, 4), new Vec2D(0, 10), 0.15, 2.4);
        StationShellWall guard = MakeWall("w-guard", "2f", StationWallClass.Guard, new Vec2D(2, 2), new Vec2D(7, 2), 0.06, 1.1);

        ShellImportPlanOptions options = new()
        {
            PerimeterWallTypeId = 5001,
            FallbackBasicWallTypeName = "Generic - 200mm",
            FallbackBasicWallTypeId = 5099,
        };

        ShellImportPlan plan = ShellImportPlanner.Plan(
            MakeDoc(walls: new[] { perimeter, partition, guard }),
            StandardTargetLevels(),
            options: options);

        Assert.Equal(3, plan.Walls.Count);
        Assert.Equal(3, plan.CreateCount);
        Assert.Equal(0, plan.UnmatchedLevelCount);

        WallPlan pPlan = plan.Walls[0];
        Assert.Equal(WallBuildMode.NativeBasicWall, pPlan.BuildMode);
        Assert.Equal(ShellImportElementAction.Create, pPlan.Action);
        Assert.Equal("KNZ_Wall_Perimeter_250", pPlan.PreferredWallTypeName);
        Assert.Equal(5001L, pPlan.PreferredWallTypeId);
        Assert.Equal("Generic - 200mm", pPlan.FallbackWallTypeName);
        Assert.Equal(5099L, pPlan.FallbackWallTypeId);
        Assert.Equal(10.0, pPlan.LengthMeters, 6);
        Assert.Equal(10.0 * VerticalImportReferenceFrame.MetersToFeet, pPlan.LengthFeet, 5);
        Assert.Equal(2.4, pPlan.HeightMeters, 6);
        Assert.Equal(0.0, pPlan.YawRadians, 6);

        WallPlan partPlan = plan.Walls[1];
        Assert.Equal("KNZ_Wall_Partition_150", partPlan.PreferredWallTypeName);
        Assert.Equal(6.0, partPlan.LengthMeters, 6);
        Assert.Equal(Math.PI / 2.0, partPlan.YawRadians, 6);

        WallPlan gPlan = plan.Walls[2];
        Assert.Equal("KNZ_Wall_GlassGuard_1100", gPlan.PreferredWallTypeName);
        Assert.Equal(1.1, gPlan.HeightMeters, 6);
        Assert.Equal(4.0, gPlan.BaseElevationMeters, 6);
        Assert.Equal(5.1, gPlan.TopElevationMeters, 6);
        Assert.Equal(4.0 * VerticalImportReferenceFrame.MetersToFeet, gPlan.BaseElevationFeet, 5);
    }

    [Fact]
    public void Walls_SkipDegenerateMicroSegmentsAndClampShortHeight()
    {
        StationShellWall micro = MakeWall("w-micro", "1f", StationWallClass.Partition, new Vec2D(0, 0), new Vec2D(0.049, 0), 0.15, 2.4);
        StationShellWall exactMin = MakeWall("w-min", "1f", StationWallClass.Partition, new Vec2D(1, 0), new Vec2D(1.05, 0), 0.15, 0.15);

        ShellImportPlan plan = ShellImportPlanner.Plan(
            MakeDoc(walls: new[] { micro, exactMin }),
            StandardTargetLevels());

        WallPlan microPlan = plan.Walls[0];
        Assert.Equal(WallBuildMode.Skipped, microPlan.BuildMode);
        Assert.Equal(ShellImportElementAction.SkipInvalid, microPlan.Action);
        Assert.Contains("shellImport.warn.wallTooShort", microPlan.WarningKeys);
        Assert.Contains(plan.Warnings, w => w.Code == "SH-WL-002" && w.ItemId == "w-micro");

        WallPlan minPlan = plan.Walls[1];
        Assert.Equal(WallBuildMode.NativeBasicWall, minPlan.BuildMode);
        Assert.Equal(ShellImportElementAction.Create, minPlan.Action);
        Assert.True(minPlan.WasHeightClamped);
        Assert.Equal(0.30, minPlan.HeightMeters, 6);
        Assert.Contains("shellImport.warn.wallHeightClamped", minPlan.WarningKeys);
        Assert.Contains(plan.Warnings, w => w.Code == "SH-WL-003" && w.ItemId == "w-min");
    }

    [Fact]
    public void Elevations_AnchorDirectlyToMatchedTargetLevelFeet_NeverSubtractedByAnchorElevationMeters()
    {
        // Regression guard for PR #111 pitfall:
        // AnchorElevationMeters = 12.0 m (T.P.), AnchorZFeet = 0.0 ft, while Revit TargetLevel B1F is at local -4.0 m (-13.123 ft).
        VerticalImportReferenceFrame frame = new()
        {
            ProjectEpsg = 0,
            AnchorEastingMeters = 0.0,
            AnchorNorthingMeters = 0.0,
            AnchorElevationMeters = 12.0,
            AnchorXFeet = 0.0,
            AnchorYFeet = 0.0,
            AnchorZFeet = 0.0,
        };

        StationShellWall wall = MakeWall("w-b1f", "b1f", StationWallClass.Perimeter, new Vec2D(0, 0), new Vec2D(8, 0), 0.25, 2.8, z0: -4.0);
        StationShellOpening door = MakeOpening("op-b1f", "b1f", "w-b1f", 4.0, new Vec2D(4, 0), 1.2, 2.1, 0.1, "pedestrian", StationOpeningDoorKind.Swing);
        StationShellTicketGate gate = MakeGate("g-b1f", "b1f", new Vec2D(4, 3), new Vec2D(1, 0), 3.2, 1.6, 1.02, 3);

        ShellImportPlan plan = ShellImportPlanner.Plan(
            MakeDoc(walls: new[] { wall }, openings: new[] { door }, gates: new[] { gate }),
            StandardTargetLevels(),
            referenceFrame: frame);

        double expectedB1fFeet = -4.0 * VerticalImportReferenceFrame.MetersToFeet;

        WallPlan wp = Assert.Single(plan.Walls);
        Assert.Equal(expectedB1fFeet, wp.BaseElevationFeet, 6);
        Assert.Equal(expectedB1fFeet + (2.8 * VerticalImportReferenceFrame.MetersToFeet), wp.TopElevationFeet, 6);

        OpeningPlan op = Assert.Single(plan.Openings);
        Assert.Equal(expectedB1fFeet, op.BaseElevationFeet, 6);
        Assert.Equal(expectedB1fFeet + (0.1 * VerticalImportReferenceFrame.MetersToFeet), op.SillElevationFeet, 6);

        TicketGatePlan gp = Assert.Single(plan.TicketGates);
        Assert.Equal(expectedB1fFeet, gp.BaseElevationFeet, 6);
        Assert.Equal(expectedB1fFeet + (1.02 * VerticalImportReferenceFrame.MetersToFeet), gp.TopElevationFeet, 6);
    }

    [Theory]
    [InlineData(StationOpeningDoorKind.Swing, "pedestrian", StarterKitCatalogSelector.DoorSwingId, "swinging", "pedestrian", "none")]
    [InlineData(StationOpeningDoorKind.Slide, "pedestrian", StarterKitCatalogSelector.DoorSlideId, "sliding", "pedestrian", "none")]
    [InlineData(StationOpeningDoorKind.Auto, "pedestrian.principal", StarterKitCatalogSelector.DoorAutoId, "automatic", "pedestrian.principal", "none")]
    [InlineData(StationOpeningDoorKind.Shutter, "service", StarterKitCatalogSelector.ShutterId, "shutter", "service", "scheduled")]
    [InlineData(StationOpeningDoorKind.Opening, "pedestrian", StarterKitCatalogSelector.OpeningId, "open", "pedestrian", "none")]
    [InlineData(StationOpeningDoorKind.TransitGate, "pedestrian.transit", StarterKitCatalogSelector.OpeningId, "open", "pedestrian.transit", "none")]
    [InlineData(StationOpeningDoorKind.Swing, "emergencyexit", StarterKitCatalogSelector.DoorSwingId, "swinging", "emergencyexit", "emergency")]
    public void HostedOpenings_MapDoorKindAndCategoryToExactStarterKitFamilyAndRoundTripMetadata(
        StationOpeningDoorKind kind,
        string category,
        string expectedFamily,
        string expectedGisDoor,
        string expectedGisCategory,
        string expectedAccessCon)
    {
        StationShellWall wall = MakeWall("w1", "1f", StationWallClass.Partition, new Vec2D(0, 0), new Vec2D(10, 0), 0.15, 2.4);
        StationShellOpening opening = MakeOpening(
            "op1",
            "1f",
            "w1",
            5.0,
            new Vec2D(5, 0),
            1.5,
            2.1,
            0.0,
            category,
            kind,
            name: "Main Entry",
            sourceOpeningId: "src-op-1",
            sourceRevitKey: "stn|op-1|0");

        ShellImportPlan plan = ShellImportPlanner.Plan(
            MakeDoc(walls: new[] { wall }, openings: new[] { opening }),
            StandardTargetLevels());

        OpeningPlan op = Assert.Single(plan.Openings);
        Assert.Equal(OpeningBuildMode.HostedDoorFamily, op.BuildMode);
        Assert.Equal(ShellImportElementAction.Create, op.Action);
        Assert.Equal(expectedFamily, op.FamilyName);
        Assert.Equal(expectedGisDoor, op.Metadata.GisDoor);
        Assert.Equal(expectedGisCategory, op.Metadata.GisOpeningCategory);
        Assert.Equal(expectedAccessCon, op.Metadata.GisAccessCon);
        Assert.Equal("src-op-1", op.Metadata.GisId);
        Assert.Equal("stn|op-1|0", op.Metadata.GisRevitKey);
        Assert.Equal("Main Entry", op.Metadata.Name);
        Assert.Equal("1f", op.Metadata.LevelId);
        Assert.Equal(1500.0, op.DimensionsMm["Width"], 1);
        Assert.Equal(2100.0, op.DimensionsMm["Height"], 1);
        Assert.Equal(1, plan.GetHostedOpeningCount("w1"));
    }

    [Fact]
    public void HostedOpening_ClampsWidthOffsetAndHeightInsideHostWallSafetyMargin()
    {
        // Wall length 2.0 m, height 2.0 m; opening requests width 2.2 m at offset 0.1 m and height 2.4 m.
        StationShellWall wall = MakeWall("w1", "1f", StationWallClass.Partition, new Vec2D(0, 5), new Vec2D(2.0, 5), 0.15, 2.0);
        StationShellOpening opening = MakeOpening("op-wide", "1f", "w1", 0.1, new Vec2D(0.1, 5), 2.2, 2.4, 0.0, "pedestrian", StationOpeningDoorKind.Slide);

        ShellImportPlan plan = ShellImportPlanner.Plan(
            MakeDoc(walls: new[] { wall }, openings: new[] { opening }),
            StandardTargetLevels());

        OpeningPlan op = Assert.Single(plan.Openings);
        Assert.Equal(OpeningBuildMode.HostedDoorFamily, op.BuildMode);
        Assert.Equal(ShellImportElementAction.Create, op.Action);
        Assert.True(op.WasWidthClamped);
        Assert.True(op.WasOffsetClamped);
        Assert.True(op.WasHeightClamped);
        Assert.Equal(1.9, op.WidthMeters, 6); // 2.0 - 0.10 safety margin
        Assert.Equal(1.0, op.HostWallOffsetMeters!.Value, 6); // centered to keep 0.05 m clearance on each end
        Assert.Equal(2.0, op.HeightMeters, 6);
        Assert.Equal(1.0, op.Center.EastingMeters, 6);
        Assert.Equal(5.0, op.Center.NorthingMeters, 6);
        Assert.Contains("shellImport.warn.openingWidthClamped", op.WarningKeys);
        Assert.Contains("shellImport.warn.openingOffsetClamped", op.WarningKeys);
        Assert.Contains("shellImport.warn.openingHeightClamped", op.WarningKeys);
    }

    [Fact]
    public void HostedOpening_SkipsWhenHostWallTooShortForSafeCut()
    {
        // Wall length 0.25 m is >= 0.05 m (valid wall), but 0.25 - 0.10 = 0.15 m < 0.20 m min opening width.
        StationShellWall shortWall = MakeWall("w-short", "1f", StationWallClass.Partition, new Vec2D(0, 0), new Vec2D(0.25, 0), 0.15, 2.4);
        StationShellOpening opening = MakeOpening("op-no-fit", "1f", "w-short", 0.125, new Vec2D(0.125, 0), 0.9, 2.1, 0.0, "pedestrian", StationOpeningDoorKind.Swing);

        ShellImportPlan plan = ShellImportPlanner.Plan(
            MakeDoc(walls: new[] { shortWall }, openings: new[] { opening }),
            StandardTargetLevels());

        WallPlan wp = Assert.Single(plan.Walls);
        Assert.Equal(ShellImportElementAction.Create, wp.Action);

        OpeningPlan op = Assert.Single(plan.Openings);
        Assert.Equal(OpeningBuildMode.Skipped, op.BuildMode);
        Assert.Equal(ShellImportElementAction.SkipInvalid, op.Action);
        Assert.Contains("shellImport.warn.openingHostWallTooShort", op.WarningKeys);
    }

    [Fact]
    public void Openings_HandleUnhostedMissingAndSkippedHostWallsGracefully()
    {
        StationShellWall microWall = MakeWall("w-micro", "1f", StationWallClass.Partition, new Vec2D(0, 0), new Vec2D(0.02, 0), 0.15, 2.4);
        StationShellWall disabledGuard = MakeWall("w-guard", "1f", StationWallClass.Guard, new Vec2D(0, 2), new Vec2D(5, 2), 0.06, 1.1);

        StationShellOpening freestandingTransit = MakeOpening("op-transit", "1f", null, null, new Vec2D(3, 1), 4.0, 2.1, 0.0, "pedestrian.transit", StationOpeningDoorKind.TransitGate);
        StationShellOpening missingHost = MakeOpening("op-missing", "1f", "wall:does-not-exist", 1.0, new Vec2D(1, 1), 1.0, 2.1, 0.0, "pedestrian", StationOpeningDoorKind.Swing);
        StationShellOpening skippedHost = MakeOpening("op-on-micro", "1f", "w-micro", 0.01, new Vec2D(0.01, 0), 0.9, 2.1, 0.0, "pedestrian", StationOpeningDoorKind.Swing);
        StationShellOpening disabledHost = MakeOpening("op-on-guard", "1f", "w-guard", 2.5, new Vec2D(2.5, 2), 1.0, 1.1, 0.0, "pedestrian", StationOpeningDoorKind.Opening);

        ShellImportPlanOptions options = new() { IncludeGuardWalls = false };

        ShellImportPlan plan = ShellImportPlanner.Plan(
            MakeDoc(
                walls: new[] { microWall, disabledGuard },
                openings: new[] { freestandingTransit, missingHost, skippedHost, disabledHost }),
            StandardTargetLevels(),
            options: options);

        Assert.Equal(4, plan.UnhostedOpeningCount);
        Assert.Equal(0, plan.HostedOpeningCount);

        Assert.Equal(OpeningBuildMode.UnhostedOpening, plan.Openings[0].BuildMode);
        Assert.Equal(ShellImportElementAction.SkipUnhosted, plan.Openings[0].Action);
        Assert.Contains("shellImport.warn.openingUnhosted", plan.Openings[0].WarningKeys);

        Assert.Equal(OpeningBuildMode.UnhostedOpening, plan.Openings[1].BuildMode);
        Assert.Equal(ShellImportElementAction.SkipUnhosted, plan.Openings[1].Action);
        Assert.Contains("shellImport.warn.openingHostWallMissing", plan.Openings[1].WarningKeys);

        Assert.Equal(OpeningBuildMode.UnhostedOpening, plan.Openings[2].BuildMode);
        Assert.Equal(ShellImportElementAction.SkipUnhosted, plan.Openings[2].Action);
        Assert.Contains("shellImport.warn.openingHostWallSkipped", plan.Openings[2].WarningKeys);

        Assert.Equal(OpeningBuildMode.UnhostedOpening, plan.Openings[3].BuildMode);
        Assert.Equal(ShellImportElementAction.SkipDisabled, plan.Openings[3].Action);
        Assert.Contains("shellImport.warn.openingHostWallSkipped", plan.Openings[3].WarningKeys);
    }

    [Fact]
    public void Openings_EmitOverlapDiagnosticWarningWhenTwoDoorsOverlapOnSameWall()
    {
        StationShellWall wall = MakeWall("w1", "1f", StationWallClass.Partition, new Vec2D(0, 0), new Vec2D(10, 0), 0.15, 2.4);
        StationShellOpening op1 = MakeOpening("op1", "1f", "w1", 3.0, new Vec2D(3, 0), 2.0, 2.1, 0.0, "pedestrian", StationOpeningDoorKind.Slide);
        StationShellOpening op2 = MakeOpening("op2", "1f", "w1", 4.5, new Vec2D(4.5, 0), 2.0, 2.1, 0.0, "pedestrian", StationOpeningDoorKind.Slide);

        ShellImportPlan plan = ShellImportPlanner.Plan(
            MakeDoc(walls: new[] { wall }, openings: new[] { op1, op2 }),
            StandardTargetLevels());

        Assert.Contains(plan.Warnings, w => w.Code == "SH-OP-008" && w.ItemId == "op2");
    }

    [Theory]
    [InlineData(1.0, 0.0, 0.0)]
    [InlineData(0.0, 1.0, Math.PI / 2.0)]
    [InlineData(-1.0, 0.0, Math.PI)]
    [InlineData(0.0, -1.0, -Math.PI / 2.0)]
    public void TicketGate_AlignsLocalXWithWidthAxisAndLocalYWithDepthAxis(double ux, double uy, double expectedYawRad)
    {
        // KNZ_FIX_TicketGateBank: origin (0,0,0) at lower-left corner, +X = bank width (u_axis), +Y = walk-through depth (v_axis).
        Vec2D center = new(10.0, 20.0);
        Vec2D u = new Vec2D(ux, uy).Normalized();
        Vec2D v = new(-u.Y, u.X);

        StationShellTicketGate gate = MakeGate("g1", "1f", center, u, width: 4.8, depth: 1.6, height: 1.02, lanes: 5);
        ShellImportPlan plan = ShellImportPlanner.Plan(
            MakeDoc(gates: new[] { gate }),
            StandardTargetLevels());

        TicketGatePlan gp = Assert.Single(plan.TicketGates);
        Assert.Equal(TicketGateBuildMode.FamilyInstance, gp.BuildMode);
        Assert.Equal(ShellImportElementAction.Create, gp.Action);
        Assert.Equal(StarterKitCatalogSelector.TicketGateBankId, gp.FamilyName);
        Assert.Equal("5-Lane", gp.PreferredFamilyTypeName);
        Assert.Equal(5, gp.LaneCount);
        Assert.Equal(5, gp.ClampedVariantLaneCount);
        Assert.Equal(expectedYawRad, gp.FamilyRotationRadians, 6);

        // Verify placement origin is center - halfWidth*u - halfDepth*v
        Vec2D expectedOrigin = center - (2.4 * u) - (0.8 * v);
        Assert.Equal(expectedOrigin.X, gp.PlacementOrigin.EastingMeters, 6);
        Assert.Equal(expectedOrigin.Y, gp.PlacementOrigin.NorthingMeters, 6);

        // Verify rotating family local (+width, +depth) by FamilyRotationRadians from PlacementOrigin recovers opposite corner c2.
        double cos = Math.Cos(gp.FamilyRotationRadians);
        double sin = Math.Sin(gp.FamilyRotationRadians);
        double farX = gp.PlacementOrigin.EastingMeters + (4.8 * cos) - (1.6 * sin);
        double farY = gp.PlacementOrigin.NorthingMeters + (4.8 * sin) + (1.6 * cos);
        Vec2D expectedMid = new((gp.PlacementOrigin.EastingMeters + farX) * 0.5, (gp.PlacementOrigin.NorthingMeters + farY) * 0.5);
        Assert.Equal(center.X, expectedMid.X, 6);
        Assert.Equal(center.Y, expectedMid.Y, 6);

        // Verify DirectShape fallback footprint ring is valid CCW 4-corner polygon with exact area.
        Assert.NotNull(gp.FootprintRing);
        Assert.Equal(4, gp.FootprintRing!.Vertices.Count);
        Assert.Equal(4.8 * 1.6, gp.FootprintRing.AreaSquareMeters, 6);

        // Verify round-trip shared parameter metadata.
        Assert.Equal("ticket_gate", gp.Metadata.GisKind);
        Assert.Equal("fixture", gp.Metadata.GisCategory);
        Assert.Equal("turnstile", gp.Metadata.GisFixtureType);
        Assert.Equal("fix-g1", gp.Metadata.GisId);
        Assert.Equal("stn|g1|0", gp.Metadata.GisRevitKey);
        Assert.Equal("1f", gp.Metadata.LevelId);
        Assert.Equal(4800.0, gp.DimensionsMm["Width"], 1);
        Assert.Equal(1600.0, gp.DimensionsMm["Depth"], 1);
        Assert.Equal(1020.0, gp.DimensionsMm["Height"], 1);
    }

    [Fact]
    public void TicketGate_FallsBackToDirectShapeWhenFamilyUnavailableAndClampsExcessiveLaneVariant()
    {
        StationShellTicketGate bigBank = MakeGate("g-big", "1f", new Vec2D(5, 5), new Vec2D(1, 0), width: 12.0, depth: 1.6, height: 1.02, lanes: 14);

        ShellImportPlanOptions options = new() { TicketGateFamilyAvailable = false };
        ShellImportPlan plan = ShellImportPlanner.Plan(
            MakeDoc(gates: new[] { bigBank }),
            StandardTargetLevels(),
            options: options);

        TicketGatePlan gp = Assert.Single(plan.TicketGates);
        Assert.Equal(TicketGateBuildMode.FallbackDirectShape, gp.BuildMode);
        Assert.Equal(1, plan.DirectShapeFallbackGateCount);
        Assert.Equal(14, gp.LaneCount);
        Assert.Equal(10, gp.ClampedVariantLaneCount);
        Assert.Equal("10-Lane", gp.PreferredFamilyTypeName);
        Assert.Equal(12.0, gp.WidthMeters, 6);
        Assert.NotNull(gp.FootprintRing);
        Assert.Contains("shellImport.warn.ticketGateLaneCountClamped", gp.WarningKeys);
        Assert.Contains("shellImport.warn.ticketGateFamilyFallback", gp.WarningKeys);
    }

    [Fact]
    public void RotatedProjectNorthFrame_KeepsHostedOpeningStrictlyCollinearWithWallAndRotatesTicketGate()
    {
        // Rotate Shared East/North by +30 degrees into Revit local X/Y.
        double angle = Math.PI / 6.0;
        double c = Math.Cos(angle);
        double s = Math.Sin(angle);
        VerticalImportReferenceFrame frame = new()
        {
            ProjectEpsg = 0,
            AnchorEastingMeters = 100.0,
            AnchorNorthingMeters = 200.0,
            AnchorXFeet = 10.0,
            AnchorYFeet = 20.0,
            SharedEastToLocalX = c,
            SharedEastToLocalY = s,
            SharedNorthToLocalX = -s,
            SharedNorthToLocalY = c,
        };

        StationShellWall wall = MakeWall("w1", "1f", StationWallClass.Perimeter, new Vec2D(100, 200), new Vec2D(110, 200), 0.25, 2.4);
        StationShellOpening op = MakeOpening("op1", "1f", "w1", 4.0, new Vec2D(104, 200), 1.8, 2.1, 0.0, "pedestrian", StationOpeningDoorKind.Auto);
        StationShellTicketGate gate = MakeGate("g1", "1f", new Vec2D(105, 205), new Vec2D(1, 0), 3.2, 1.6, 1.02, 3);

        ShellImportPlan plan = ShellImportPlanner.Plan(
            MakeDoc(walls: new[] { wall }, openings: new[] { op }, gates: new[] { gate }),
            StandardTargetLevels(),
            referenceFrame: frame);

        WallPlan wp = Assert.Single(plan.Walls);
        OpeningPlan opPlan = Assert.Single(plan.Openings);
        TicketGatePlan gp = Assert.Single(plan.TicketGates);

        Assert.Equal(angle, wp.YawRadians, 6);
        Assert.Equal(angle, gp.FamilyRotationRadians, 6);

        // Verify opening center lies strictly on wall segment in Revit local feet (cross product == 0).
        double wx = wp.End.XFeet - wp.Start.XFeet;
        double wy = wp.End.YFeet - wp.Start.YFeet;
        double ox = opPlan.Center.XFeet - wp.Start.XFeet;
        double oy = opPlan.Center.YFeet - wp.Start.YFeet;
        double cross = Math.Abs((wx * oy) - (wy * ox));
        Assert.True(cross < 1e-6, $"Expected opening center strictly on host wall centerline, cross={cross}");
    }

    [Fact]
    public void IdempotentLinkFile_SupportsCreateSkipExistingUpdateAndCascadesHostWallUpdatesToDoors()
    {
        StationShellWall wall = MakeWall("w1", "1f", StationWallClass.Partition, new Vec2D(0, 0), new Vec2D(10, 0), 0.15, 2.4);
        StationShellOpening door = MakeOpening("op1", "1f", "w1", 5.0, new Vec2D(5, 0), 1.5, 2.1, 0.0, "pedestrian", StationOpeningDoorKind.Swing);
        StationShellTicketGate gate = MakeGate("g1", "1f", new Vec2D(5, 3), new Vec2D(1, 0), 3.2, 1.6, 1.02, 3);

        StationShellDocument docV1 = MakeDoc(walls: new[] { wall }, openings: new[] { door }, gates: new[] { gate });
        ShellImportPlan plan1 = ShellImportPlanner.Plan(docV1, StandardTargetLevels());
        Assert.Equal(3, plan1.CreateCount);
        Assert.Equal(0, plan1.UpdateCount);
        Assert.Equal(0, plan1.SkipCount);

        string tempDir = Path.Combine(Path.GetTempPath(), "rgs-shell-link-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string sourcePath = Path.Combine(tempDir, "station_shell.json");
            string linkPath = ShellImportLinkFile.PathFor(sourcePath);
            Assert.EndsWith(".shell-import.json", linkPath, StringComparison.Ordinal);

            ShellImportLinkFile link = new()
            {
                CreatedUtc = "2026-12-02T00:00:00Z",
                Source = new ShellImportLinkSource { Path = sourcePath, StationName = "Test Station" },
                Model = new ShellImportLinkModel { Title = "Test.rvt" },
                Elements = new List<ShellImportLinkElement>
                {
                    new()
                    {
                        CanonicalId = plan1.Walls[0].Id,
                        Kind = "wall",
                        GisId = plan1.Walls[0].Metadata.GisId,
                        ElementUniqueId = "uid-wall-1",
                        ElementId = 1001,
                        BuildMode = plan1.Walls[0].BuildMode.ToString(),
                        FamilyOrTypeName = plan1.Walls[0].PreferredWallTypeName,
                        LevelId = plan1.Walls[0].Metadata.LevelId,
                        ContentHash = plan1.Walls[0].Metadata.ContentHash,
                    },
                    new()
                    {
                        CanonicalId = plan1.Openings[0].Id,
                        Kind = "opening",
                        GisId = plan1.Openings[0].Metadata.GisId,
                        ElementUniqueId = "uid-door-1",
                        ElementId = 1002,
                        BuildMode = plan1.Openings[0].BuildMode.ToString(),
                        FamilyOrTypeName = plan1.Openings[0].FamilyName,
                        LevelId = plan1.Openings[0].Metadata.LevelId,
                        HostWallCanonicalId = plan1.Openings[0].HostWallId,
                        ContentHash = plan1.Openings[0].Metadata.ContentHash,
                    },
                    new()
                    {
                        CanonicalId = plan1.TicketGates[0].Id,
                        Kind = "ticket_gate",
                        GisId = plan1.TicketGates[0].Metadata.GisId,
                        ElementUniqueId = "uid-gate-1",
                        ElementId = 1003,
                        BuildMode = plan1.TicketGates[0].BuildMode.ToString(),
                        FamilyOrTypeName = plan1.TicketGates[0].FamilyName,
                        LevelId = plan1.TicketGates[0].Metadata.LevelId,
                        ContentHash = plan1.TicketGates[0].Metadata.ContentHash,
                    },
                },
            };

            // Atomic write & reload (including overwrite test).
            link.Save(linkPath);
            link.Save(linkPath);
            ShellImportLinkFile reloaded = ShellImportLinkFile.Load(linkPath);
            Assert.Equal(3, reloaded.Elements.Count);

            // Second plan with identical doc -> all SkipExisting!
            ShellImportPlan plan2 = ShellImportPlanner.Plan(docV1, StandardTargetLevels(), existingLink: reloaded);
            Assert.Equal(0, plan2.CreateCount);
            Assert.Equal(0, plan2.UpdateCount);
            Assert.Equal(3, plan2.SkipCount);
            Assert.All(plan2.Walls, w => Assert.Equal(ShellImportElementAction.SkipExisting, w.Action));
            Assert.All(plan2.Openings, o => Assert.Equal(ShellImportElementAction.SkipExisting, o.Action));
            Assert.All(plan2.TicketGates, g => Assert.Equal(ShellImportElementAction.SkipExisting, g.Action));

            // Third plan: host wall height changes (2.4 -> 3.0 m), door unchanged, gate unchanged.
            // Wall must become Update, hosted door must ALSO become Update (so it is recreated on the replacement host wall), gate stays SkipExisting!
            StationShellWall tallerWall = MakeWall("w1", "1f", StationWallClass.Partition, new Vec2D(0, 0), new Vec2D(10, 0), 0.15, 3.0);
            StationShellDocument docV2 = MakeDoc(walls: new[] { tallerWall }, openings: new[] { door }, gates: new[] { gate });
            ShellImportPlan plan3 = ShellImportPlanner.Plan(docV2, StandardTargetLevels(), existingLink: reloaded);

            Assert.Equal(ShellImportElementAction.Update, plan3.Walls[0].Action);
            Assert.Equal("uid-wall-1", plan3.Walls[0].ExistingElementUniqueId);
            Assert.Equal(ShellImportElementAction.Update, plan3.Openings[0].Action);
            Assert.Equal("uid-door-1", plan3.Openings[0].ExistingElementUniqueId);
            Assert.Equal(ShellImportElementAction.SkipExisting, plan3.TicketGates[0].Action);

            // With UpdateExistingOnChange = false, all linked elements stay SkipExisting.
            ShellImportPlan plan4 = ShellImportPlanner.Plan(
                docV2,
                StandardTargetLevels(),
                options: new ShellImportPlanOptions { UpdateExistingOnChange = false },
                existingLink: reloaded);
            Assert.Equal(0, plan4.UpdateCount);
            Assert.Equal(3, plan4.SkipCount);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void LinkFile_RejectsWrongFormatOrUnsupportedVersion()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "rgs-shell-link-bad-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string badFormatPath = Path.Combine(tempDir, "bad-format.shell-import.json");
            File.WriteAllText(badFormatPath, """{"format":"wrong.format","version":1}""");
            Assert.Throws<InvalidDataException>(() => ShellImportLinkFile.Load(badFormatPath));

            string futureVersionPath = Path.Combine(tempDir, "future.shell-import.json");
            File.WriteAllText(futureVersionPath, """{"format":"revitgeosuite.station-shell-import","version":99}""");
            Assert.Throws<InvalidDataException>(() => ShellImportLinkFile.Load(futureVersionPath));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private static StationShellDocument MakeDoc(
        IReadOnlyList<StationShellWall>? walls = null,
        IReadOnlyList<StationShellOpening>? openings = null,
        IReadOnlyList<StationShellTicketGate>? gates = null) =>
        new(
            StationShellDocument.ExpectedSchema,
            StationShellDocument.SupportedSchemaVersion,
            "Test Station",
            "EPSG:4326",
            "enu_meters",
            DefaultOrigin,
            12.0,
            StandardKanizuLevels(),
            walls ?? Array.Empty<StationShellWall>(),
            openings ?? Array.Empty<StationShellOpening>(),
            gates ?? Array.Empty<StationShellTicketGate>());

    private static StationShellWall MakeWall(
        string id,
        string levelId,
        StationWallClass wallClass,
        Vec2D start,
        Vec2D end,
        double thickness,
        double height,
        double z0 = 0.0) =>
        new(
            id,
            "main",
            levelId,
            wallClass,
            start,
            end,
            startWgs84: null,
            endWgs84: null,
            lengthMeters: (end - start).Length,
            thicknessMeters: thickness,
            heightMeters: height,
            z0Meters: z0,
            z1Meters: z0 + height,
            sourceUnitIds: new[] { "u-a", "u-b" },
            sourceRevitKeys: new[] { "stn|w|0" });

    private static StationShellOpening MakeOpening(
        string id,
        string levelId,
        string? hostWallId,
        double? hostWallOffset,
        Vec2D center,
        double width,
        double height,
        double sill,
        string category,
        StationOpeningDoorKind doorKind,
        string name = "Door",
        string sourceOpeningId = "",
        string? sourceRevitKey = null) =>
        new(
            id,
            "main",
            levelId,
            hostWallId,
            hostWallOffset,
            center,
            centerWgs84: null,
            startXy: new Vec2D(center.X - (width * 0.5), center.Y),
            endXy: new Vec2D(center.X + (width * 0.5), center.Y),
            startWgs84: null,
            endWgs84: null,
            widthMeters: width,
            heightMeters: height,
            sillHeightMeters: sill,
            category: category,
            doorKind: doorKind,
            name: name,
            sourceOpeningId: string.IsNullOrEmpty(sourceOpeningId) ? id : sourceOpeningId,
            sourceRevitKey: sourceRevitKey);

    private static StationShellTicketGate MakeGate(
        string id,
        string levelId,
        Vec2D center,
        Vec2D uAxis,
        double width,
        double depth,
        double height,
        int lanes)
    {
        Vec2D u = uAxis.Normalized();
        Vec2D v = new(-u.Y, u.X);
        return new StationShellTicketGate(
            id,
            "main",
            levelId,
            new VerticalCirculationObb(center, null, u, v, width * 0.5, depth * 0.5),
            width,
            depth,
            height,
            lanes,
            "Ticket Gate Bank",
            new[] { "fix-" + id },
            "op-" + id,
            new[] { "stn|" + id + "|0" });
    }
}
