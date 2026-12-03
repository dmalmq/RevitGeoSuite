using System;
using System.Collections.Generic;
using RevitGeoSuite.FloorPlanExport.Core.Assignments;
using RevitGeoSuite.FloorPlanExport.Core.Models;
using RevitGeoSuite.FloorPlanExport.Core.Preview;
using Xunit;

namespace RevitGeoSuite.FloorPlanExport.Core.Tests.Preview;

public sealed class PreviewCategoryAssignmentRouterTests
{
    [Fact]
    public void HybridMode_FloorFallbackKey_RoutesToFloorSessionAndReprojectsToAssignedCategory()
    {
        PreviewCategoryAssignmentSession floorSession = new();
        PreviewCategoryAssignmentSession roomSession = new();

        PreviewCategoryAssignmentRouter.StageOverride(
            UnitAttributeSource.Hybrid,
            floorSession,
            roomSession,
            "FL-Retail-Type",
            "retail",
            new[] { "floor" });

        Assert.True(floorSession.HasPendingChanges);
        Assert.False(roomSession.HasPendingChanges);

        PreviewCategoryReprojector reprojector = new(
            ZoneCatalog.CreateDefault(),
            floorSession.GetEffectiveOverrides(),
            roomSession.GetEffectiveOverrides());

        ReprojectedPreviewCategory resolved = reprojector.Reproject(
            "floor",
            "FL-Retail-Type",
            assignmentParsedCandidate: null,
            assignmentParameterName: null);

        Assert.Equal("retail", resolved.Category);
        Assert.False(resolved.IsUnassigned);
        Assert.Equal(FloorCategoryResolutionSource.Override, resolved.ResolutionSource);

        // Clearing the same floor-fallback key removes the floor override and reverts to unspecified.
        floorSession.ApplyPendingChanges();
        PreviewCategoryAssignmentRouter.StageClearOverride(
            UnitAttributeSource.Hybrid,
            floorSession,
            roomSession,
            "FL-Retail-Type",
            new[] { "floor" });

        PreviewCategoryReprojector cleared = new(
            ZoneCatalog.CreateDefault(),
            floorSession.GetEffectiveOverrides(),
            roomSession.GetEffectiveOverrides());

        ReprojectedPreviewCategory reverted = cleared.Reproject(
            "floor",
            "FL-Retail-Type",
            assignmentParsedCandidate: null,
            assignmentParameterName: null);

        Assert.Equal("unspecified", reverted.Category);
        Assert.True(reverted.IsUnassigned);
    }

    [Fact]
    public void HybridMode_RoomDerivedKey_RoutesToRoomSessionOnly()
    {
        PreviewCategoryAssignmentSession floorSession = new();
        PreviewCategoryAssignmentSession roomSession = new();

        PreviewCategoryAssignmentRouter.StageOverride(
            UnitAttributeSource.Hybrid,
            floorSession,
            roomSession,
            "Concourse Hall",
            "walkway",
            new[] { "room" });

        Assert.False(floorSession.HasPendingChanges);
        Assert.True(roomSession.HasPendingChanges);

        PreviewCategoryReprojector reprojector = new(
            ZoneCatalog.CreateDefault(),
            floorSession.GetEffectiveOverrides(),
            roomSession.GetEffectiveOverrides());

        ReprojectedPreviewCategory resolved = reprojector.Reproject(
            "room",
            "Concourse Hall",
            assignmentParsedCandidate: null,
            assignmentParameterName: "Name");

        Assert.Equal("walkway", resolved.Category);
        Assert.Equal(FloorCategoryResolutionSource.Override, resolved.ResolutionSource);
    }

    [Fact]
    public void HybridMode_KeyUsedByBothFloorAndRoom_RoutesToBothSessions()
    {
        PreviewCategoryAssignmentSession floorSession = new();
        PreviewCategoryAssignmentSession roomSession = new();

        PreviewCategoryAssignmentRouter.StageOverride(
            UnitAttributeSource.Hybrid,
            floorSession,
            roomSession,
            "SharedZone",
            "retail",
            new[] { "floor", "room" });

        Assert.Equal("retail", floorSession.GetEffectiveOverrides()["SharedZone"]);
        Assert.Equal("retail", roomSession.GetEffectiveOverrides()["SharedZone"]);
    }

    [Fact]
    public void HybridMode_MissingSourceKinds_RoutesToBothSessionsSoNeitherFallbackDropsOverride()
    {
        (bool targetFloor, bool targetRoom) = PreviewCategoryAssignmentRouter.ResolveTargets(
            UnitAttributeSource.Hybrid,
            Array.Empty<string?>());

        Assert.True(targetFloor);
        Assert.True(targetRoom);
    }

    [Fact]
    public void FloorsAndRoomsModes_WithoutSourceKinds_RouteToOwnSessionOnly()
    {
        Assert.Equal(
            (true, false),
            PreviewCategoryAssignmentRouter.ResolveTargets(UnitAttributeSource.Floors, null));
        Assert.Equal(
            (false, true),
            PreviewCategoryAssignmentRouter.ResolveTargets(UnitAttributeSource.Rooms, null));
    }
}
