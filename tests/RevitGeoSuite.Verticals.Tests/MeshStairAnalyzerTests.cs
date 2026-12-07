using System;
using System.Collections.Generic;
using System.Linq;
using RevitGeoSuite.Verticals.Adapters;
using RevitGeoSuite.Verticals.Geometry;
using RevitGeoSuite.Verticals.Mesh;
using RevitGeoSuite.Verticals.Projection;
using RevitGeoSuite.Verticals.Specs;
using RevitGeoSuite.Verticals.Topology;
using Xunit;

namespace RevitGeoSuite.Verticals.Tests;

public sealed class MeshStairAnalyzerTests
{
    [Theory]
    [InlineData(StairProjectionProfile.ReferenceGdb)]
    [InlineData(StairProjectionProfile.CutPlane)]
    public void StraightSteppedMesh_ExtractsWalkableTreadsAndProjectsCleanly(StairProjectionProfile profile)
    {
        // 16 treads climbing +X from x=0..4.8 m, width 2.0 m (y=0..2.0 m), rising z=0.20..3.20 m.
        // Includes vertical riser faces (normal.Z = 0) and underside soffit faces (normal.Z < 0) that MUST be ignored.
        List<MeshTriangle3D> tris = new List<MeshTriangle3D>();
        BuildStraightRunMesh(
            tris,
            startX: 0d,
            startY: 0d,
            dirX: 1d,
            dirY: 0d,
            width: 2.0d,
            treadDepth: 0.30d,
            riserHeight: 0.20d,
            stepCount: 16,
            baseZ: 0d,
            includeRisersAndSoffit: true);

        KnownLevelElevation[] levels =
        {
            new KnownLevelElevation("L1", 0d),
            new KnownLevelElevation("L2", 3.2d),
        };

        MeshStairAnalysisResult result = MeshStairAnalyzer.Analyze("ds-straight-1", tris, levels);

        Assert.True(result.Success);
        Assert.NotNull(result.Spec);
        Assert.Equal(16, result.ExtractedTreadCount);
        Assert.Equal(0, result.ExtractedLandingCount);
        Assert.Equal("L1", result.Spec!.BaseLevelId);
        Assert.Equal("L2", result.Spec.TopLevelId);
        Assert.Equal(0d, result.Spec.BaseElevationMeters, 3);
        Assert.Equal(3.2d, result.Spec.TopElevationMeters, 3);

        StairRunSpec run = Assert.Single(result.Spec.Runs);
        Assert.Equal(2.0d, run.ActualRunWidthMeters, 2);
        Assert.Equal(9.6d, run.Footprint.AreaSquareMeters, 2);

        StairTopology topology = StairTopologyBuilder.Build(result.Spec);
        Assert.Equal(StairKind.Straight, topology.StairKind);

        StairProjectionOptions options = new StairProjectionOptions { Profile = profile };
        IReadOnlyList<StairFloorProjection> floors = StairPlanProjector.Project(result.Spec, options);
        Assert.Equal(2, floors.Count);
        StairTestFixtures.AssertAllPolygonsValidAndNonOverlapping(floors[0]);
        StairTestFixtures.AssertAllPolygonsValidAndNonOverlapping(floors[1]);
        Assert.Equal(9.6d, StairTestFixtures.ComputeUnionArea(floors[0], floors[1]), 2);

        IReadOnlyList<PlannedStairMouthOpening> lowerMouths = StairExportFeaturePlanner.PlanMouthOpenings(floors[0]);
        IReadOnlyList<PlannedStairMouthOpening> upperMouths = StairExportFeaturePlanner.PlanMouthOpenings(floors[1]);
        PlannedStairMouthOpening entry = Assert.Single(lowerMouths);
        PlannedStairMouthOpening exit = Assert.Single(upperMouths);
        Assert.Equal(0d, entry.Segment.Midpoint.X, 2);
        Assert.Equal(4.8d, exit.Segment.Midpoint.X, 2);
    }

    [Fact]
    public void RotatedDiagonalSteppedMesh_PreservesWidthClimbDirectionAndMouthAlignment()
    {
        double angleRad = 37.0d * (Math.PI / 180d);
        double dirX = Math.Cos(angleRad);
        double dirY = Math.Sin(angleRad);

        List<MeshTriangle3D> tris = new List<MeshTriangle3D>();
        BuildStraightRunMesh(
            tris,
            startX: 2.0d,
            startY: 3.0d,
            dirX: dirX,
            dirY: dirY,
            width: 1.8d,
            treadDepth: 0.30d,
            riserHeight: 0.20d,
            stepCount: 15,
            baseZ: 0d,
            includeRisersAndSoffit: true);

        MeshStairAnalysisResult result = MeshStairAnalyzer.Analyze("rotated-mesh-37", tris);
        Assert.True(result.Success);
        StairRunSpec run = Assert.Single(result.Spec!.Runs);
        Assert.Equal(1.8d, run.ActualRunWidthMeters, 2);

        VerticalPoint2D climbUnit = (run.RunPath[run.RunPath.Count - 1] - run.RunPath[0]).Normalized();
        Assert.Equal(dirX, climbUnit.X, 2);
        Assert.Equal(dirY, climbUnit.Y, 2);

        IReadOnlyList<StairFloorProjection> floors = StairPlanProjector.Project(result.Spec, StairProjectionOptions.DefaultCutPlane);
        StairTestFixtures.AssertAllPolygonsValidAndNonOverlapping(floors[0]);
        StairTestFixtures.AssertAllPolygonsValidAndNonOverlapping(floors[1]);
        Assert.Equal(0d, StairTestFixtures.ComputeOverlapArea(floors[0], floors[1]), 4);
        Assert.Single(floors[0].Mouths, m => m.Role == MouthRole.Entry);
        Assert.Single(floors[1].Mouths, m => m.Role == MouthRole.Exit);
    }

    [Fact]
    public void LShapedSteppedMeshWithLanding_ReconstructsTwoRunsAndCornerLanding()
    {
        List<MeshTriangle3D> tris = new List<MeshTriangle3D>();

        // Run 1: 8 treads climbing +X from x=0..2.4, y=0..1.5, z=0.20..1.60.
        BuildStraightRunMesh(tris, 0d, 0d, 1d, 0d, width: 1.5d, treadDepth: 0.30d, riserHeight: 0.20d, stepCount: 8, baseZ: 0d, includeRisersAndSoffit: true);

        // Corner landing at z = 1.80: x in [2.4, 3.9], y in [0, 1.5] (1.5 x 1.5 = 2.25 m²).
        AddHorizontalQuad(tris, 2.4d, 0d, 3.9d, 1.5d, z: 1.80d);

        // Run 2: 8 treads climbing +Y from y=1.5..3.9, x in [2.4, 3.9], z=2.00..3.40.
        BuildStraightRunMesh(tris, 3.9d, 1.5d, 0d, 1d, width: 1.5d, treadDepth: 0.30d, riserHeight: 0.20d, stepCount: 8, baseZ: 1.80d, includeRisersAndSoffit: true);

        KnownLevelElevation[] levels =
        {
            new KnownLevelElevation("L1", 0d),
            new KnownLevelElevation("L2", 3.6d),
        };

        MeshStairAnalysisResult result = MeshStairAnalyzer.Analyze("gm-l-stair", tris, levels);

        Assert.True(result.Success);
        Assert.NotNull(result.Spec);
        Assert.Equal(2, result.Spec!.Runs.Count);
        Assert.Single(result.Spec.Landings);

        StairTopology topology = StairTopologyBuilder.Build(result.Spec);
        Assert.Equal(StairKind.L, topology.StairKind);

        IReadOnlyList<StairFloorProjection> floors = StairPlanProjector.Project(result.Spec, StairProjectionOptions.DefaultCutPlane);
        Assert.Equal(2, floors.Count);
        StairTestFixtures.AssertAllPolygonsValidAndNonOverlapping(floors[0]);
        StairTestFixtures.AssertAllPolygonsValidAndNonOverlapping(floors[1]);
        Assert.Equal(0d, StairTestFixtures.ComputeOverlapArea(floors[0], floors[1]), 4);
        Assert.Single(floors[0].Mouths, m => m.Role == MouthRole.Entry);
        Assert.Single(floors[1].Mouths, m => m.Role == MouthRole.Exit);
    }

    [Fact]
    public void UShapedSwitchbackMesh_ReconstructsTwoOppositeRunsAndWideLanding()
    {
        List<MeshTriangle3D> tris = new List<MeshTriangle3D>();

        // Run 1: 8 treads climbing +X from x=0..2.4, y in [0, 1.5], z=0.20..1.60.
        BuildStraightRunMesh(tris, 0d, 0d, 1d, 0d, width: 1.5d, treadDepth: 0.30d, riserHeight: 0.20d, stepCount: 8, baseZ: 0d, includeRisersAndSoffit: false);

        // Wide intermediate landing at z=1.80: x in [2.4, 3.9], y in [0, 3.4] (area = 5.10 m²).
        AddHorizontalQuad(tris, 2.4d, 0d, 3.9d, 3.4d, z: 1.80d);

        // Run 2: 8 treads climbing -X from x=2.4..0.0, y in [1.9, 3.4], z=2.00..3.40.
        BuildStraightRunMesh(tris, 2.4d, 3.4d, -1d, 0d, width: 1.5d, treadDepth: 0.30d, riserHeight: 0.20d, stepCount: 8, baseZ: 1.80d, includeRisersAndSoffit: false);

        MeshStairAnalysisResult result = MeshStairAnalyzer.Analyze("ds-u-stair", tris);

        Assert.True(result.Success);
        Assert.Equal(2, result.Spec!.Runs.Count);
        Assert.Single(result.Spec.Landings);

        StairTopology topology = StairTopologyBuilder.Build(result.Spec);
        Assert.Equal(StairKind.U, topology.StairKind);

        IReadOnlyList<StairFloorProjection> floors = StairPlanProjector.Project(result.Spec);
        StairTestFixtures.AssertAllPolygonsValidAndNonOverlapping(floors[0]);
        StairTestFixtures.AssertAllPolygonsValidAndNonOverlapping(floors[1]);
    }

    [Fact]
    public void OpenRiserSteppedMeshWithSmallHorizontalGaps_ClosesIntoSingleCohesiveRunFootprint()
    {
        List<MeshTriangle3D> tris = new List<MeshTriangle3D>();
        for (int i = 0; i < 10; i++)
        {
            double x0 = i * 0.30d;
            double x1 = x0 + 0.28d; // 2 cm open gap between consecutive treads
            double z = (i + 1) * 0.18d;
            AddHorizontalQuad(tris, x0, 0d, x1, 1.4d, z);
        }

        MeshStairAnalysisResult result = MeshStairAnalyzer.Analyze("open-riser-mesh", tris);
        Assert.True(result.Success);
        StairRunSpec run = Assert.Single(result.Spec!.Runs);
        Assert.True(run.Footprint.AreaSquareMeters >= 3.8d);
    }

    [Fact]
    public void SlopedMonolithicProxyMesh_ReconstructsClimbDirectionAndProjectsCleanly()
    {
        // Single inclined ramp proxy climbing +X from x=0..5.0 m, z=0..3.0 m (slope angle ~31 deg -> normal.Z ~0.857 > 0.70).
        VerticalPoint3D p00 = new VerticalPoint3D(0d, 0d, 0d);
        VerticalPoint3D p10 = new VerticalPoint3D(5.0d, 0d, 3.0d);
        VerticalPoint3D p11 = new VerticalPoint3D(5.0d, 1.8d, 3.0d);
        VerticalPoint3D p01 = new VerticalPoint3D(0d, 1.8d, 0d);

        MeshTriangle3D[] tris =
        {
            new MeshTriangle3D(p00, p10, p11),
            new MeshTriangle3D(p00, p11, p01),
        };

        Assert.True(tris[0].Normal.Z > 0.70d);

        MeshStairAnalysisResult result = MeshStairAnalyzer.Analyze("sloped-proxy", tris);
        Assert.True(result.Success);
        Assert.Contains(result.Diagnostics, d => d.Code == "MESH_SLOPED_FALLBACK_USED");

        StairRunSpec run = Assert.Single(result.Spec!.Runs);
        Assert.True(run.IsMonolithic);
        Assert.True(run.RunPath[run.RunPath.Count - 1].X > run.RunPath[0].X);

        IReadOnlyList<StairFloorProjection> floors = StairPlanProjector.Project(result.Spec, StairProjectionOptions.DefaultCutPlane);
        Assert.Equal(2, floors.Count);
        StairTestFixtures.AssertAllPolygonsValidAndNonOverlapping(floors[0]);
        StairTestFixtures.AssertAllPolygonsValidAndNonOverlapping(floors[1]);
        Assert.Equal(0d, StairTestFixtures.ComputeOverlapArea(floors[0], floors[1]), 4);
    }

    [Fact]
    public void StackedMeshStairwell_ProjectsThroughProjectStackWithZeroOverlapOnIntermediateFloor()
    {
        KnownLevelElevation[] levels =
        {
            new KnownLevelElevation("L1", 0d),
            new KnownLevelElevation("L2", 3.2d),
            new KnownLevelElevation("L3", 6.4d),
        };

        List<MeshTriangle3D> lowerTris = new List<MeshTriangle3D>();
        BuildStraightRunMesh(lowerTris, 0d, 0d, 1d, 0d, 2.0d, 0.30d, 0.20d, 16, baseZ: 0d, includeRisersAndSoffit: false);

        List<MeshTriangle3D> upperTris = new List<MeshTriangle3D>();
        BuildStraightRunMesh(upperTris, 0d, 0d, 1d, 0d, 2.0d, 0.30d, 0.20d, 16, baseZ: 3.2d, includeRisersAndSoffit: false);

        MeshStairAnalysisResult lowRes = MeshStairAnalyzer.Analyze("mesh-stack-12", lowerTris, levels);
        MeshStairAnalysisResult highRes = MeshStairAnalyzer.Analyze("mesh-stack-23", upperTris, levels);
        Assert.True(lowRes.Success);
        Assert.True(highRes.Success);

        IReadOnlyList<StairFloorProjection> floors = StairPlanProjector.ProjectStack(
            new[] { lowRes.Spec!, highRes.Spec! },
            StairProjectionOptions.DefaultReferenceGdb);

        Assert.Equal(3, floors.Count);
        StairFloorProjection l2 = floors[1];
        Assert.Equal("L2", l2.LevelId);
        StairTestFixtures.AssertAllPolygonsValidAndNonOverlapping(l2);
        Assert.Equal(9.6d, StairTestFixtures.TotalUnitArea(l2), 2);
        Assert.Single(l2.Mouths, m => m.Role == MouthRole.Entry);
        Assert.Single(l2.Mouths, m => m.Role == MouthRole.Exit);
    }

    [Fact]
    public void DegenerateMeshes_ReturnStructuredFailureDiagnosticsWithoutThrowing()
    {
        // 1. Empty mesh.
        MeshStairAnalysisResult empty = MeshStairAnalyzer.Analyze("empty", Array.Empty<MeshTriangle3D>());
        Assert.False(empty.Success);
        Assert.Contains(empty.Diagnostics, d => d.Code == "MESH_NO_TRIANGLES");

        // 2. Vertical walls & downward soffits only (normal.Z <= 0.70).
        MeshTriangle3D verticalWall = new MeshTriangle3D(
            new VerticalPoint3D(0d, 0d, 0d),
            new VerticalPoint3D(4d, 0d, 0d),
            new VerticalPoint3D(4d, 0d, 3d));
        MeshTriangle3D downwardFace = new MeshTriangle3D(
            new VerticalPoint3D(0d, 0d, 2d),
            new VerticalPoint3D(0d, 2d, 2d),
            new VerticalPoint3D(4d, 2d, 2d));
        MeshStairAnalysisResult nonWalkable = MeshStairAnalyzer.Analyze("walls-only", new[] { verticalWall, downwardFace });
        Assert.False(nonWalkable.Success);
        Assert.Equal(0, nonWalkable.WalkableTriangleCount);
        Assert.Contains(nonWalkable.Diagnostics, d => d.Code == "MESH_NO_WALKABLE_FACES");

        // 3. Flat slab (walkable upward faces but zero vertical rise).
        List<MeshTriangle3D> flatSlab = new List<MeshTriangle3D>();
        AddHorizontalQuad(flatSlab, 0d, 0d, 5d, 3d, z: 0d);
        MeshStairAnalysisResult flat = MeshStairAnalyzer.Analyze("flat-slab", flatSlab);
        Assert.False(flat.Success);
        Assert.Contains(flat.Diagnostics, d => d.Code == "MESH_INSUFFICIENT_RISE");

        // 4. NaN / degenerate zero-area triangles.
        MeshTriangle3D nanTri = new MeshTriangle3D(
            new VerticalPoint3D(double.NaN, 0d, 0d),
            new VerticalPoint3D(1d, 0d, 0d),
            new VerticalPoint3D(1d, 1d, 0d));
        MeshStairAnalysisResult invalid = MeshStairAnalyzer.Analyze("nan-mesh", new[] { nanTri });
        Assert.False(invalid.Success);
    }

    [Fact]
    public void MirroredMeshTransform_OrientationParityRestoresUpwardNormalsAndReconstructsFlight()
    {
        // Build a standard stair mesh, then mirror across X: (x, y, z) -> (-x, y, z) (HasReflection = true).
        List<MeshTriangle3D> sourceTris = new List<MeshTriangle3D>();
        BuildStraightRunMesh(sourceTris, 0d, 0d, 1d, 0d, 2.0d, 0.30d, 0.20d, 14, baseZ: 0d, includeRisersAndSoffit: true);

        VerticalPoint3D Mirror(VerticalPoint3D p) => new VerticalPoint3D(-p.X, p.Y, p.Z);

        bool isReflected = MeshTriangle3D.IsOrientationReflected(
            Mirror(new VerticalPoint3D(0d, 0d, 0d)),
            Mirror(new VerticalPoint3D(1d, 0d, 0d)),
            Mirror(new VerticalPoint3D(0d, 1d, 0d)),
            Mirror(new VerticalPoint3D(0d, 0d, 1d)));
        Assert.True(isReflected);

        // Non-reflected identity must return false.
        Assert.False(MeshTriangle3D.IsOrientationReflected(
            new VerticalPoint3D(0d, 0d, 0d),
            new VerticalPoint3D(1d, 0d, 0d),
            new VerticalPoint3D(0d, 1d, 0d),
            new VerticalPoint3D(0d, 0d, 1d)));

        // Without flipping winding, mirrored upward treads would have Normal.Z = -1 and fail!
        List<MeshTriangle3D> unflippedMirrored = sourceTris
            .Select(t => new MeshTriangle3D(Mirror(t.A), Mirror(t.B), Mirror(t.C)))
            .ToList();
        Assert.True(unflippedMirrored[0].Normal.Z < -0.70d);

        // With FromMappedVertices(..., flipWinding: isReflected), upward treads keep Normal.Z = +1!
        List<MeshTriangle3D> correctedMirrored = sourceTris
            .Select(t => MeshTriangle3D.FromMappedVertices(Mirror(t.A), Mirror(t.B), Mirror(t.C), flipWinding: isReflected))
            .ToList();
        Assert.True(correctedMirrored[0].Normal.Z > 0.70d);

        MeshStairAnalysisResult result = MeshStairAnalyzer.Analyze("mirrored-link-stair", correctedMirrored);
        Assert.True(result.Success);
        StairRunSpec run = Assert.Single(result.Spec!.Runs);
        Assert.Equal(2.0d, run.ActualRunWidthMeters, 2);
        // Mirrored run now climbs -X from x = 0 to x = -4.2 m.
        Assert.True(run.RunPath[run.RunPath.Count - 1].X < run.RunPath[0].X);

        IReadOnlyList<StairFloorProjection> floors = StairPlanProjector.Project(result.Spec, StairProjectionOptions.DefaultCutPlane);
        StairTestFixtures.AssertAllPolygonsValidAndNonOverlapping(floors[0]);
        StairTestFixtures.AssertAllPolygonsValidAndNonOverlapping(floors[1]);
        Assert.Single(floors[0].Mouths, m => m.Role == MouthRole.Entry);
        Assert.Single(floors[1].Mouths, m => m.Role == MouthRole.Exit);
    }

    [Fact]
    public void UShapedSlopedRampProxyMesh_ClustersOppositeFlightsAndLandingWithoutNormalCancellation()
    {
        List<MeshTriangle3D> tris = new List<MeshTriangle3D>();

        // Flight 1: inclined ramp climbing +X from x=0..3.6, y in [0, 1.5], z=0.0..1.80.
        AddSlopedQuad(
            tris,
            new VerticalPoint3D(0.0d, 0.0d, 0.0d),
            new VerticalPoint3D(3.6d, 0.0d, 1.8d),
            new VerticalPoint3D(3.6d, 1.5d, 1.8d),
            new VerticalPoint3D(0.0d, 1.5d, 0.0d));

        // Wide horizontal intermediate landing at z = 1.80: x in [3.6, 5.1], y in [0, 3.4].
        AddHorizontalQuad(tris, 3.6d, 0.0d, 5.1d, 3.4d, z: 1.8d);

        // Flight 2: inclined ramp climbing -X from x=3.6..0.0, y in [1.9, 3.4], z=1.80..3.60.
        AddSlopedQuad(
            tris,
            new VerticalPoint3D(3.6d, 3.4d, 1.8d),
            new VerticalPoint3D(0.0d, 3.4d, 3.6d),
            new VerticalPoint3D(0.0d, 1.9d, 3.6d),
            new VerticalPoint3D(3.6d, 1.9d, 1.8d));

        KnownLevelElevation[] levels =
        {
            new KnownLevelElevation("L1", 0.0d),
            new KnownLevelElevation("L2", 3.6d),
        };

        MeshStairAnalysisResult result = MeshStairAnalyzer.Analyze("u-sloped-proxy", tris, levels);

        Assert.True(result.Success);
        Assert.NotNull(result.Spec);
        Assert.Equal(2, result.Spec!.Runs.Count);
        Assert.Single(result.Spec.Landings);
        Assert.Equal("L1", result.Spec.BaseLevelId);
        Assert.Equal("L2", result.Spec.TopLevelId);

        // Run 1 climbs +X, Run 2 climbs -X (opposing normals did NOT cancel!).
        VerticalPoint2D dir1 = (result.Spec.Runs[0].RunPath[1] - result.Spec.Runs[0].RunPath[0]).Normalized();
        VerticalPoint2D dir2 = (result.Spec.Runs[1].RunPath[1] - result.Spec.Runs[1].RunPath[0]).Normalized();
        Assert.True(dir1.X > 0.95d);
        Assert.True(dir2.X < -0.95d);

        StairTopology topology = StairTopologyBuilder.Build(result.Spec);
        Assert.Equal(StairKind.U, topology.StairKind);

        IReadOnlyList<StairFloorProjection> floors = StairPlanProjector.Project(result.Spec, StairProjectionOptions.DefaultCutPlane);
        Assert.Equal(2, floors.Count);
        StairTestFixtures.AssertAllPolygonsValidAndNonOverlapping(floors[0]);
        StairTestFixtures.AssertAllPolygonsValidAndNonOverlapping(floors[1]);
        Assert.Equal(0d, StairTestFixtures.ComputeOverlapArea(floors[0], floors[1]), 4);
        Assert.Single(floors[0].Mouths, m => m.Role == MouthRole.Entry);
        Assert.Single(floors[1].Mouths, m => m.Role == MouthRole.Exit);
    }

    [Fact]
    public void DenseMeshExceedingMaxTriangleCount_ReturnsBudgetDiagnosticWithoutThrowing()
    {
        List<MeshTriangle3D> dense = new List<MeshTriangle3D>(200);
        BuildStraightRunMesh(dense, 0d, 0d, 1d, 0d, 2.0d, 0.30d, 0.20d, stepCount: 40, baseZ: 0d, includeRisersAndSoffit: true);
        Assert.True(dense.Count > 100);

        MeshStairAnalysisResult result = MeshStairAnalyzer.Analyze(
            "dense-mesh",
            dense,
            options: new MeshStairAnalysisOptions { MaxTriangleCount = 100 });

        Assert.False(result.Success);
        Assert.Contains(result.Diagnostics, d => d.Code == "MESH_TRIANGLE_BUDGET_EXCEEDED");
    }

    private static void AddSlopedQuad(
        List<MeshTriangle3D> target,
        VerticalPoint3D a,
        VerticalPoint3D b,
        VerticalPoint3D c,
        VerticalPoint3D d)
    {
        target.Add(new MeshTriangle3D(a, b, c));
        target.Add(new MeshTriangle3D(a, c, d));
    }

    private static void BuildStraightRunMesh(
        List<MeshTriangle3D> target,
        double startX,
        double startY,
        double dirX,
        double dirY,
        double width,
        double treadDepth,
        double riserHeight,
        int stepCount,
        double baseZ,
        bool includeRisersAndSoffit)
    {
        VerticalPoint2D dir = new VerticalPoint2D(dirX, dirY).Normalized();
        VerticalPoint2D left = dir.PerpendicularLeft().Normalized();
        VerticalPoint2D origin = new VerticalPoint2D(startX, startY);

        for (int i = 0; i < stepCount; i++)
        {
            double s0 = i * treadDepth;
            double s1 = (i + 1) * treadDepth;
            double z = baseZ + ((i + 1) * riserHeight);
            double zPrev = baseZ + (i * riserHeight);

            VerticalPoint2D a2 = origin + (dir * s0);
            VerticalPoint2D b2 = origin + (dir * s1);
            VerticalPoint2D c2 = b2 + (left * width);
            VerticalPoint2D d2 = a2 + (left * width);

            VerticalPoint3D a = new VerticalPoint3D(a2.X, a2.Y, z);
            VerticalPoint3D b = new VerticalPoint3D(b2.X, b2.Y, z);
            VerticalPoint3D c = new VerticalPoint3D(c2.X, c2.Y, z);
            VerticalPoint3D d = new VerticalPoint3D(d2.X, d2.Y, z);

            // Upward walkable tread (CCW looking down -> normal.Z = +1).
            target.Add(new MeshTriangle3D(a, b, c));
            target.Add(new MeshTriangle3D(a, c, d));

            if (includeRisersAndSoffit)
            {
                // Vertical riser face (normal.Z = 0).
                VerticalPoint3D aLow = new VerticalPoint3D(a2.X, a2.Y, zPrev);
                VerticalPoint3D dLow = new VerticalPoint3D(d2.X, d2.Y, zPrev);
                target.Add(new MeshTriangle3D(aLow, a, d));
                target.Add(new MeshTriangle3D(aLow, d, dLow));

                // Downward soffit face (normal.Z = -1).
                VerticalPoint3D aBot = new VerticalPoint3D(a2.X, a2.Y, zPrev - 0.15d);
                VerticalPoint3D bBot = new VerticalPoint3D(b2.X, b2.Y, z - 0.15d);
                VerticalPoint3D cBot = new VerticalPoint3D(c2.X, c2.Y, z - 0.15d);
                VerticalPoint3D dBot = new VerticalPoint3D(d2.X, d2.Y, zPrev - 0.15d);
                target.Add(new MeshTriangle3D(aBot, cBot, bBot));
                target.Add(new MeshTriangle3D(aBot, dBot, cBot));
            }
        }
    }

    private static void AddHorizontalQuad(
        List<MeshTriangle3D> target,
        double minX,
        double minY,
        double maxX,
        double maxY,
        double z)
    {
        VerticalPoint3D a = new VerticalPoint3D(minX, minY, z);
        VerticalPoint3D b = new VerticalPoint3D(maxX, minY, z);
        VerticalPoint3D c = new VerticalPoint3D(maxX, maxY, z);
        VerticalPoint3D d = new VerticalPoint3D(minX, maxY, z);
        target.Add(new MeshTriangle3D(a, b, c));
        target.Add(new MeshTriangle3D(a, c, d));
    }
}
