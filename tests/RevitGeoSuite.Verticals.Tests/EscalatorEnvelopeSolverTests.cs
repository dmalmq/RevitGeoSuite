using System;
using System.Collections.Generic;
using System.Linq;
using RevitGeoSuite.Verticals.Adapters;
using RevitGeoSuite.Verticals.Diagnostics;
using RevitGeoSuite.Verticals.Escalators;
using RevitGeoSuite.Verticals.Geometry;
using RevitGeoSuite.Verticals.Mesh;
using RevitGeoSuite.Verticals.Projection;
using RevitGeoSuite.Verticals.Topology;
using Xunit;

namespace RevitGeoSuite.Verticals.Tests;

public sealed class EscalatorEnvelopeSolverTests
{
    private static readonly IReadOnlyList<KnownLevelElevation> ThreeFloorLevels = new[]
    {
        new KnownLevelElevation("L1", 0.0d),
        new KnownLevelElevation("L2", 4.5d),
        new KnownLevelElevation("L3", 9.0d),
    };

    [Fact]
    public void SolveFromMesh_FiltersPitTrussAndEndBrackets_MeasuresInterior16To84WidthAccurately()
    {
        // Rotated 33° escalator: 10.0 m long, 1.20 m body width, 0.0 m -> 4.5 m rise,
        // with wide 2.80 m flared end brackets at 0%-11% and 89%-100%, deep -1.20 m pit box,
        // downward/vertical truss faces, and +1.05 m side handrail top caps.
        double angleRad = 33.0d * (Math.PI / 180.0d);
        List<MeshTriangle3D> triangles = BuildRealisticEscalatorMesh(
            originX: 12.0d,
            originY: -4.0d,
            angleRad: angleRad,
            lengthMeters: 10.0d,
            bodyWidthMeters: 1.20d,
            baseZMeters: 0.0d,
            topZMeters: 4.5d,
            bottomCombLength: 1.20d,
            topCombLength: 1.20d,
            includePitAndTruss: true,
            includeFlaredEndBrackets: true,
            flaredBracketWidthMeters: 2.80d,
            includeSideHandrailCaps: true);

        EscalatorEnvelopeResult result = EscalatorEnvelopeSolver.SolveFromMesh(
            elementKey: "esc-rotated-brackets",
            triangles: triangles,
            knownLevels: ThreeFloorLevels,
            baseLevelElevationHintMeters: 0.0d,
            declaredKind: MovingCirculationKind.Escalator,
            direction: "up");

        Assert.True(result.Success);
        Assert.NotNull(result.Obb);
        Assert.Equal(MovingCirculationKind.Escalator, result.Kind);
        Assert.False(result.IsFlatMovingWalkway);
        Assert.Equal("up", result.Direction);
        Assert.True(result.FilteredPitTriangleCount > 0, "Pit triangles below baseLevelZ - 0.15 m should be filtered.");
        Assert.True(result.HasDetectedBottomComb);
        Assert.True(result.HasDetectedTopComb);

        // Interior 16%-84% width must reflect 1.20 m body width, NOT 2.80 m flared end brackets!
        Assert.InRange(result.Obb!.WidthMeters, 1.16d, 1.24d);
        Assert.InRange(result.Obb.LengthMeters, 9.85d, 10.15d);

        // Longitudinal axis must recover 33° orientation accurately despite end brackets.
        VerticalPoint2D expectedAxis = new VerticalPoint2D(Math.Cos(angleRad), Math.Sin(angleRad));
        double alignment = VerticalPoint2D.Dot(result.Obb.LongitudinalAxis, expectedAxis);
        Assert.True(alignment > 0.999d, $"Expected longitudinal axis aligned with 33°, dot={alignment:F5}");

        // Comb elevations must match 0.0 m and 4.5 m cleanly (unaffected by -1.2 m pit or +1.05 m handrail caps).
        Assert.Equal("L1", result.BaseLevelId);
        Assert.Equal("L2", result.TopLevelId);
        Assert.Equal(EscalatorLevelSnapStatus.Snapped, result.BaseSnapStatus);
        Assert.Equal(EscalatorLevelSnapStatus.Snapped, result.TopSnapStatus);
        Assert.Equal(2, result.FloorProjections.Count);
    }

    [Fact]
    public void SolveFromMesh_LowPolyTwoTriangleSlopedProxy_MeasuresWidthWithoutInteriorVertices()
    {
        // Only 2 inclined upward triangles spanning 0..10 m with ZERO interior mesh vertices.
        List<MeshTriangle3D> tris = new List<MeshTriangle3D>();
        AddQuad(
            tris,
            new VerticalPoint3D(0d, -0.60d, 0.0d),
            new VerticalPoint3D(10d, -0.60d, 4.5d),
            new VerticalPoint3D(10d, 0.60d, 4.5d),
            new VerticalPoint3D(0d, 0.60d, 0.0d));

        EscalatorEnvelopeResult result = EscalatorEnvelopeSolver.SolveFromMesh(
            elementKey: "esc-lowpoly",
            triangles: tris,
            knownLevels: ThreeFloorLevels,
            baseLevelElevationHintMeters: 0.0d);

        Assert.True(result.Success);
        Assert.NotNull(result.Obb);
        Assert.InRange(result.Obb!.WidthMeters, 1.18d, 1.22d);
        Assert.InRange(result.Obb.LengthMeters, 9.95d, 10.05d);
        Assert.Equal("L1", result.BaseLevelId);
        Assert.Equal("L2", result.TopLevelId);
    }

    [Theory]
    [InlineData(4.20d, EscalatorLevelSnapStatus.Snapped, "L2", false)]
    [InlineData(3.90d, EscalatorLevelSnapStatus.SnappedWithWarning, "L2", true)]
    [InlineData(3.20d, EscalatorLevelSnapStatus.Unresolved, null, true)]
    public void SolveFromMesh_CombPlateauSnapping_Enforces35cmSnapAnd80cmWarnReplacingLegacy250cm(
        double rawTopZ,
        EscalatorLevelSnapStatus expectedStatus,
        string? expectedTopLevelId,
        bool expectWarning)
    {
        List<MeshTriangle3D> triangles = BuildRealisticEscalatorMesh(
            originX: 0d,
            originY: 0d,
            angleRad: 0d,
            lengthMeters: 9.0d,
            bodyWidthMeters: 1.20d,
            baseZMeters: 0.0d,
            topZMeters: rawTopZ,
            bottomCombLength: 1.0d,
            topCombLength: 1.0d);

        EscalatorEnvelopeResult result = EscalatorEnvelopeSolver.SolveFromMesh(
            elementKey: "esc-snap-check",
            triangles: triangles,
            knownLevels: ThreeFloorLevels,
            baseLevelElevationHintMeters: 0.0d);

        Assert.True(result.Success);
        Assert.Equal(expectedStatus, result.TopSnapStatus);
        Assert.Equal(expectedTopLevelId, result.TopLevelId);

        if (expectWarning)
        {
            string expectedCode = expectedStatus == EscalatorLevelSnapStatus.SnappedWithWarning
                ? "ESCALATOR_LEVEL_SNAP_WARN"
                : "ESCALATOR_LEVEL_UNRESOLVED";
            Assert.Contains(result.Diagnostics, d => d.Code == expectedCode && d.Severity == VerticalDiagnosticSeverity.Warning);
        }
        else
        {
            Assert.DoesNotContain(result.Diagnostics, d => d.Severity == VerticalDiagnosticSeverity.Warning);
        }
    }

    [Fact]
    public void SolveFromMesh_CombPlateauMouths_EmitExactEntryAndExitSegmentsAndDeduplicateExistingDoors()
    {
        List<MeshTriangle3D> triangles = BuildRealisticEscalatorMesh(
            originX: 0d,
            originY: 0d,
            angleRad: 0d,
            lengthMeters: 10.0d,
            bodyWidthMeters: 1.20d,
            baseZMeters: 0.0d,
            topZMeters: 4.5d,
            bottomCombLength: 1.2d,
            topCombLength: 1.2d);

        EscalatorEnvelopeResult result = EscalatorEnvelopeSolver.SolveFromMesh(
            elementKey: "esc-mouths",
            triangles: triangles,
            knownLevels: ThreeFloorLevels,
            baseLevelElevationHintMeters: 0.0d,
            direction: "up");

        Assert.True(result.Success);
        EscalatorFloorProjection? lower = result.FindProjectionForLevel("L1", 0.0d);
        EscalatorFloorProjection? upper = result.FindProjectionForLevel("L2", 4.5d);
        Assert.NotNull(lower);
        Assert.NotNull(upper);

        Assert.Single(lower!.Mouths);
        Assert.Equal(MouthRole.Entry, lower.Mouths[0].Role);
        Assert.InRange(lower.Mouths[0].Midpoint.X, -0.05d, 0.05d);
        Assert.InRange(lower.Mouths[0].WidthMeters, 1.18d, 1.22d);

        Assert.Single(upper!.Mouths);
        Assert.Equal(MouthRole.Exit, upper.Mouths[0].Role);
        Assert.InRange(upper.Mouths[0].Midpoint.X, 9.95d, 10.05d);
        Assert.InRange(upper.Mouths[0].WidthMeters, 1.18d, 1.22d);

        // Mouth planner emits Entry cleanly and suppresses duplicate when an existing opening overlaps it.
        IReadOnlyList<PlannedStairMouthOpening> plannedFresh = StairExportFeaturePlanner.PlanEscalatorMouthOpenings(lower);
        Assert.Single(plannedFresh);

        IReadOnlyList<PlannedStairMouthOpening> plannedWithExisting = StairExportFeaturePlanner.PlanEscalatorMouthOpenings(
            lower,
            existingOpenings: new[] { lower.Mouths[0].Segment });
        Assert.Empty(plannedWithExisting);
    }

    [Fact]
    public void ExpressAtriumEscalator_1FTo3F_SuppressesPhantomUnitOnSkipped2F()
    {
        List<MeshTriangle3D> triangles = BuildRealisticEscalatorMesh(
            originX: 0d,
            originY: 0d,
            angleRad: 0d,
            lengthMeters: 18.0d,
            bodyWidthMeters: 1.20d,
            baseZMeters: 0.0d,
            topZMeters: 9.0d,
            bottomCombLength: 1.5d,
            topCombLength: 1.5d);

        EscalatorEnvelopeResult result = EscalatorEnvelopeSolver.SolveFromMesh(
            elementKey: "esc-express-1f-3f",
            triangles: triangles,
            knownLevels: ThreeFloorLevels,
            baseLevelElevationHintMeters: 0.0d,
            direction: "up");

        Assert.True(result.Success);
        Assert.Equal("L1", result.BaseLevelId);
        Assert.Equal("L3", result.TopLevelId);
        Assert.Equal(2, result.FloorProjections.Count);
        Assert.Contains("L2", result.SuppressedIntermediateLevelIds);
        Assert.Contains(result.Diagnostics, d => d.Code == "ESCALATOR_EXPRESS_SKIPPED_LEVELS");

        // Zero units & zero openings emitted on skipped intermediate floor L2 (4.5 m)!
        Assert.Null(result.FindProjectionForLevel("L2", 4.5d));

        EscalatorFloorProjection? p1 = result.FindProjectionForLevel("L1", 0.0d);
        EscalatorFloorProjection? p3 = result.FindProjectionForLevel("L3", 9.0d);
        Assert.NotNull(p1);
        Assert.NotNull(p3);
        Assert.Equal("L3", p1!.ToLevelId);
        Assert.Equal("L1", p3!.ToLevelId);
    }

    [Fact]
    public void MirroredTransformParity_FlippingWindingOnReflectedBasisPreservesWalkableEnvelope()
    {
        List<MeshTriangle3D> source = BuildRealisticEscalatorMesh(
            originX: 5.0d,
            originY: 2.0d,
            angleRad: 0.25d,
            lengthMeters: 10.0d,
            bodyWidthMeters: 1.20d,
            baseZMeters: 0.0d,
            topZMeters: 4.5d,
            bottomCombLength: 1.2d,
            topCombLength: 1.2d);

        static VerticalPoint3D MirrorX(VerticalPoint3D p) => new VerticalPoint3D(-p.X, p.Y, p.Z);

        bool reflected = MeshTriangle3D.IsOrientationReflected(
            MirrorX(new VerticalPoint3D(0d, 0d, 0d)),
            MirrorX(new VerticalPoint3D(1d, 0d, 0d)),
            MirrorX(new VerticalPoint3D(0d, 1d, 0d)),
            MirrorX(new VerticalPoint3D(0d, 0d, 1d)));
        Assert.True(reflected);

        List<MeshTriangle3D> properlyFlipped = source
            .Select(t => MeshTriangle3D.FromMappedVertices(MirrorX(t.A), MirrorX(t.B), MirrorX(t.C), flipWinding: reflected))
            .ToList();
        List<MeshTriangle3D> unflippedBroken = source
            .Select(t => new MeshTriangle3D(MirrorX(t.A), MirrorX(t.B), MirrorX(t.C)))
            .ToList();

        EscalatorEnvelopeResult mirroredOk = EscalatorEnvelopeSolver.SolveFromMesh(
            "esc-mirrored-ok",
            properlyFlipped,
            ThreeFloorLevels,
            baseLevelElevationHintMeters: 0.0d);
        Assert.True(mirroredOk.Success);
        Assert.InRange(mirroredOk.Obb!.WidthMeters, 1.18d, 1.22d);
        Assert.InRange(mirroredOk.Obb.LengthMeters, 9.90d, 10.10d);
        Assert.Equal("L1", mirroredOk.BaseLevelId);
        Assert.Equal("L2", mirroredOk.TopLevelId);

        // Without winding flip, upward faces invert to normal.Z < 0 and are rejected.
        EscalatorEnvelopeResult mirroredUnflipped = EscalatorEnvelopeSolver.SolveFromMesh(
            "esc-mirrored-broken",
            unflippedBroken,
            ThreeFloorLevels,
            baseLevelElevationHintMeters: 0.0d);
        Assert.False(mirroredUnflipped.Success);
        Assert.Contains(mirroredUnflipped.Diagnostics, d => d.Code == "ESC_NO_WALKABLE_FACES");
    }

    [Fact]
    public void FloorPartitioningAndUpperSlabCutoff_NoRawFullRectangleDuplication()
    {
        List<MeshTriangle3D> triangles = BuildRealisticEscalatorMesh(
            originX: 0d,
            originY: 0d,
            angleRad: 0d,
            lengthMeters: 10.0d,
            bodyWidthMeters: 1.20d,
            baseZMeters: 0.0d,
            topZMeters: 4.5d,
            bottomCombLength: 1.0d,
            topCombLength: 1.0d);

        // First: no upper slab -> exact non-overlapping 50/50 split in ReferenceGdb.
        EscalatorEnvelopeResult plain = EscalatorEnvelopeSolver.SolveFromMesh(
            "esc-split",
            triangles,
            ThreeFloorLevels,
            baseLevelElevationHintMeters: 0.0d);

        Assert.True(plain.Success);
        EscalatorFloorProjection lower = plain.FindProjectionForLevel("L1", 0.0d)!;
        EscalatorFloorProjection upper = plain.FindProjectionForLevel("L2", 4.5d)!;
        double fullArea = plain.Obb!.FullPolygon.AreaSquareMeters;
        Assert.InRange(lower.Footprint.AreaSquareMeters, (fullArea * 0.5d) - 0.1d, (fullArea * 0.5d) + 0.1d);
        Assert.InRange(upper.Footprint.AreaSquareMeters, (fullArea * 0.5d) - 0.1d, (fullArea * 0.5d) + 0.1d);
        Assert.True(lower.Footprint.AreaSquareMeters < fullArea * 0.75d, "Must not duplicate full rectangle on lower floor.");
        Assert.True(upper.Footprint.AreaSquareMeters < fullArea * 0.75d, "Must not duplicate full rectangle on upper floor.");

        // Second: upper slab overhangs X in [3.5, 12.0], trimming lower floor from [0, 5.0] to [0, 3.5].
        VerticalPolygon2D upperSlab = MakeRect(3.5d, -2.0d, 12.0d, 2.0d);
        EscalatorEnvelopeResult trimmed = EscalatorEnvelopeSolver.SolveFromMesh(
            "esc-slab-cutoff",
            triangles,
            ThreeFloorLevels,
            baseLevelElevationHintMeters: 0.0d,
            upperSlabPolygons: new[] { upperSlab });

        EscalatorFloorProjection lowerTrimmed = trimmed.FindProjectionForLevel("L1", 0.0d)!;
        (double minX, _, double maxX, _) = lowerTrimmed.Footprint.GetBounds();
        Assert.InRange(minX, -0.05d, 0.05d);
        Assert.InRange(maxX, 3.45d, 3.55d);
    }

    [Fact]
    public void FlatAndGentlySlopedMovingWalkways_ArePreservedWithoutMisclassification()
    {
        // Flat moving walkway (Δz = 0.0 m) with elevated side handrail caps at +1.0 m.
        List<MeshTriangle3D> flatTris = BuildFlatMovingWalkwayMesh(
            lengthMeters: 18.0d,
            widthMeters: 1.40d,
            elevationMeters: 0.0d,
            includeSideHandrails: true);

        EscalatorEnvelopeResult flatResult = EscalatorEnvelopeSolver.SolveFromMesh(
            elementKey: "mw-flat",
            triangles: flatTris,
            knownLevels: ThreeFloorLevels,
            baseLevelElevationHintMeters: 0.0d,
            declaredKind: null,
            direction: "both");

        Assert.True(flatResult.Success);
        Assert.Equal(MovingCirculationKind.MovingWalkway, flatResult.Kind);
        Assert.True(flatResult.IsFlatMovingWalkway);
        Assert.Equal("both", flatResult.Direction);
        Assert.Single(flatResult.FloorProjections);

        EscalatorFloorProjection flatProj = flatResult.FloorProjections[0];
        Assert.True(flatProj.IsSingleFloorMovingWalkway);
        Assert.Null(flatProj.ToLevelId);
        Assert.Equal(2, flatProj.Mouths.Count);
        Assert.Contains(flatProj.Mouths, m => m.Role == MouthRole.Entry);
        Assert.Contains(flatProj.Mouths, m => m.Role == MouthRole.Exit);
        Assert.InRange(flatResult.Obb!.LengthMeters, 17.9d, 18.1d);
        Assert.InRange(flatResult.Obb.WidthMeters, 1.36d, 1.44d);

        // Gently sloped moving walkway (~9.5° incline, 2.0 m rise over 12.0 m).
        KnownLevelElevation[] splitLevels =
        {
            new KnownLevelElevation("L1", 0.0d),
            new KnownLevelElevation("L1M", 2.0d),
        };
        List<MeshTriangle3D> slopedTris = BuildRealisticEscalatorMesh(
            originX: 0d,
            originY: 0d,
            angleRad: 0d,
            lengthMeters: 12.0d,
            bodyWidthMeters: 1.40d,
            baseZMeters: 0.0d,
            topZMeters: 2.0d,
            bottomCombLength: 1.0d,
            topCombLength: 1.0d);

        EscalatorEnvelopeResult slopedResult = EscalatorEnvelopeSolver.SolveFromMesh(
            elementKey: "mw-sloped",
            triangles: slopedTris,
            knownLevels: splitLevels,
            baseLevelElevationHintMeters: 0.0d,
            declaredKind: null,
            direction: "up");

        Assert.True(slopedResult.Success);
        Assert.Equal(MovingCirculationKind.MovingWalkway, slopedResult.Kind);
        Assert.False(slopedResult.IsFlatMovingWalkway);
        Assert.Equal(2, slopedResult.FloorProjections.Count);
        Assert.Equal("L1M", slopedResult.FindProjectionForLevel("L1", 0.0d)!.ToLevelId);
    }

    [Fact]
    public void ReferenceGdbVsCutPlane_OpenSoffitSubtractionOnlyAppliesInCutPlaneWhenEnabled()
    {
        EscalatorEnvelopeSpec spec = new EscalatorEnvelopeSpec(
            elementKey: "esc-soffit",
            center: new VerticalPoint2D(5.0d, 0.0d),
            longitudinalAxis: new VerticalPoint2D(1.0d, 0.0d),
            lengthMeters: 10.0d,
            widthMeters: 1.20d,
            baseElevationMeters: 0.0d,
            topElevationMeters: 4.5d,
            kind: MovingCirculationKind.Escalator,
            direction: "up",
            bottomCombLengthMeters: 1.0d,
            topCombLengthMeters: 1.0d,
            trussDepthMeters: 0.90d);

        // ReferenceGdb ignores SubtractOpenSoffitInCutPlane to keep strict default delivery parity.
        EscalatorEnvelopeResult refGdb = EscalatorEnvelopeSolver.SolveFromEnvelopeSpec(
            spec,
            ThreeFloorLevels,
            options: new EscalatorAnalysisOptions
            {
                ProjectionProfile = StairProjectionProfile.ReferenceGdb,
                SubtractOpenSoffitInCutPlane = true,
            });
        EscalatorFloorProjection refLower = refGdb.FindProjectionForLevel("L1", 0.0d)!;
        Assert.Null(refLower.BreakLine);
        Assert.Null(refLower.LowHeadroomSoffitFootprint);
        Assert.InRange(refLower.Footprint.GetBounds().MaxX, 4.95d, 5.05d);

        // CutPlane without soffit subtraction: cuts at z = 1.20 m -> uCut = 1.0 + (1.2 / 4.5) * 8.0 = 3.133 m.
        EscalatorEnvelopeResult cutNoSoffit = EscalatorEnvelopeSolver.SolveFromEnvelopeSpec(
            spec,
            ThreeFloorLevels,
            options: new EscalatorAnalysisOptions
            {
                ProjectionProfile = StairProjectionProfile.CutPlane,
                SubtractOpenSoffitInCutPlane = false,
            });
        EscalatorFloorProjection cutLowerNoSoffit = cutNoSoffit.FindProjectionForLevel("L1", 0.0d)!;
        EscalatorFloorProjection cutUpperNoSoffit = cutNoSoffit.FindProjectionForLevel("L2", 4.5d)!;
        Assert.NotNull(cutLowerNoSoffit.BreakLine);
        Assert.NotNull(cutUpperNoSoffit.BreakLine);
        Assert.Null(cutLowerNoSoffit.LowHeadroomSoffitFootprint);
        Assert.InRange(cutLowerNoSoffit.Footprint.GetBounds().MaxX, 3.10d, 3.17d);
        Assert.InRange(cutUpperNoSoffit.Footprint.GetBounds().MinX, 3.10d, 3.17d);

        // CutPlane WITH < 2.0 m open-soffit subtraction:
        // z_soffit(u) = 2.0 m -> z_walkable(u) = 2.90 m -> uSoffitClear = 1.0 + (2.9 / 4.5) * 8.0 = 6.156 m.
        EscalatorEnvelopeResult cutWithSoffit = EscalatorEnvelopeSolver.SolveFromEnvelopeSpec(
            spec,
            ThreeFloorLevels,
            options: new EscalatorAnalysisOptions
            {
                ProjectionProfile = StairProjectionProfile.CutPlane,
                SubtractOpenSoffitInCutPlane = true,
            });
        EscalatorFloorProjection cutLowerWithSoffit = cutWithSoffit.FindProjectionForLevel("L1", 0.0d)!;
        Assert.NotNull(cutLowerWithSoffit.LowHeadroomSoffitFootprint);
        (double soffitMinX, _, double soffitMaxX, _) = cutLowerWithSoffit.LowHeadroomSoffitFootprint!.GetBounds();
        Assert.InRange(soffitMinX, 3.10d, 3.17d);
        Assert.InRange(soffitMaxX, 6.12d, 6.20d);

        // Subtracting from a concourse slab removes ONLY the < 2.0 m headroom band while leaving [6.16, 10.0] walkable!
        VerticalPolygon2D concourse = MakeRect(0.0d, -3.0d, 10.0d, 3.0d);
        IReadOnlyList<VerticalPolygon2D> carved = EscalatorEnvelopeSolver.SubtractLowHeadroomSoffit(concourse, cutLowerWithSoffit);
        double expectedArea = concourse.AreaSquareMeters - cutLowerWithSoffit.LowHeadroomSoffitFootprint.AreaSquareMeters;
        Assert.InRange(carved.Sum(p => p.AreaSquareMeters), expectedArea - 0.05d, expectedArea + 0.05d);
    }

    [Fact]
    public void TwinBankDisaggregator_ExpandsNestedLanesFiltersAccessoriesAndDeduplicatesSharedChildren()
    {
        // Parent twin-bank (id=100) has 2 valid escalator lanes (101=up, 102=down) and 1 small decorative sign (103).
        // Shared nested child 101 ALSO appears directly in topLevelMovingCirculation (as Revit's collector does).
        EscalatorComponentDescriptor laneUp = new EscalatorComponentDescriptor(
            elementId: 101,
            familyName: "Nested_Escalator_Lane",
            category: "escalator",
            direction: "up",
            isExplicitMovingCirculation: true,
            estimatedWidthMeters: 1.20d,
            estimatedFootprintAreaSquareMeters: 12.0d,
            hasWalkableGeometry: true,
            parentElementId: 100);
        EscalatorComponentDescriptor laneDown = new EscalatorComponentDescriptor(
            elementId: 102,
            familyName: "Nested_Escalator_Lane",
            category: null, // Inherits category from parent
            direction: "down",
            isExplicitMovingCirculation: false,
            estimatedWidthMeters: 1.20d,
            estimatedFootprintAreaSquareMeters: 12.0d,
            hasWalkableGeometry: true,
            parentElementId: 100);
        EscalatorComponentDescriptor safetySign = new EscalatorComponentDescriptor(
            elementId: 103,
            familyName: "Safety_Sign_Accessory",
            category: null,
            direction: null,
            isExplicitMovingCirculation: false,
            estimatedWidthMeters: 0.18d,
            estimatedFootprintAreaSquareMeters: 0.04d,
            hasWalkableGeometry: false,
            parentElementId: 100);
        EscalatorComponentDescriptor parentBank = new EscalatorComponentDescriptor(
            elementId: 100,
            familyName: "Twin_Escalator_Bank",
            category: "escalator",
            direction: null,
            isExplicitMovingCirculation: true,
            estimatedWidthMeters: 2.80d,
            estimatedFootprintAreaSquareMeters: 28.0d,
            hasWalkableGeometry: true,
            subComponentIds: new long[] { 101, 102, 103 });

        // Also a standalone single escalator (id=200) with only a decorative sign subcomponent (id=201) -> NOT disaggregated.
        EscalatorComponentDescriptor singleSign = new EscalatorComponentDescriptor(
            elementId: 201,
            familyName: "Handrail_Guard",
            category: null,
            direction: null,
            isExplicitMovingCirculation: false,
            estimatedWidthMeters: 0.10d,
            estimatedFootprintAreaSquareMeters: 0.02d,
            hasWalkableGeometry: false,
            parentElementId: 200);
        EscalatorComponentDescriptor singleEsc = new EscalatorComponentDescriptor(
            elementId: 200,
            familyName: "Single_Escalator",
            category: "escalator",
            direction: "up",
            isExplicitMovingCirculation: true,
            estimatedWidthMeters: 1.20d,
            estimatedFootprintAreaSquareMeters: 12.0d,
            hasWalkableGeometry: true,
            subComponentIds: new long[] { 201 });

        Dictionary<long, EscalatorComponentDescriptor> subLookup = new Dictionary<long, EscalatorComponentDescriptor>
        {
            [101] = laneUp,
            [102] = laneDown,
            [103] = safetySign,
            [201] = singleSign,
        };

        EscalatorDisaggregationResult res = EscalatorBankDisaggregator.Disaggregate(
            new[] { parentBank, laneUp, singleEsc },
            subLookup);

        Assert.Equal(3, res.Targets.Count);
        Assert.DoesNotContain(res.Targets, t => t.ElementId == 100);
        Assert.DoesNotContain(res.Targets, t => t.ElementId == 103);

        DisaggregatedEscalatorTarget t101 = Assert.Single(res.Targets, t => t.ElementId == 101);
        Assert.Equal("up", t101.EffectiveDirection);
        Assert.Equal(100L, t101.DisaggregatedFromParentId);
        Assert.Equal(2, t101.BankCount);

        DisaggregatedEscalatorTarget t102 = Assert.Single(res.Targets, t => t.ElementId == 102);
        Assert.Equal("down", t102.EffectiveDirection);
        Assert.Equal("escalator", t102.EffectiveCategory);
        Assert.Equal(100L, t102.DisaggregatedFromParentId);

        DisaggregatedEscalatorTarget t200 = Assert.Single(res.Targets, t => t.ElementId == 200);
        Assert.Null(t200.DisaggregatedFromParentId);
        Assert.Equal(1, t200.BankCount);

        Assert.Contains(100L, res.ConsumedElementIds);
        Assert.Contains(101L, res.ConsumedElementIds);
        Assert.Contains(102L, res.ConsumedElementIds);
    }

    [Fact]
    public void ProfileCatalog_ParsesJsonMatchesWildcardsAndComputesLocalOffsets()
    {
        const string json = @"{
            ""schemaVersion"": 1,
            ""profiles"": [
                {
                    ""familyNamePattern"": ""Generic_Esc_*"",
                    ""typeNamePattern"": ""*1200*"",
                    ""kind"": ""escalator"",
                    ""widthMeters"": 1.20,
                    ""lengthMeters"": 9.60,
                    ""riseMeters"": 4.50,
                    ""localLongitudinalAxis"": ""+Y"",
                    ""originAlignment"": ""lowerRight"",
                    ""defaultDirection"": ""up""
                },
                {
                    ""familyNamePattern"": ""Walkway_Flat"",
                    ""kind"": ""moving_walkway"",
                    ""widthMeters"": 1.40,
                    ""lengthMeters"": 15.0,
                    ""riseMeters"": 0.0,
                    ""localLongitudinalAxis"": ""+X"",
                    ""originAlignment"": ""lowerCenter""
                }
            ]
        }";

        Assert.True(EscalatorProfileCatalog.TryParseJson(json, out EscalatorProfileCatalog catalog, out string? error));
        Assert.Null(error);
        Assert.Equal(2, catalog.Count);

        EscalatorFamilyProfile? matchedEsc = catalog.Match("Generic_Esc_SeriesA", "Type_1200mm");
        Assert.NotNull(matchedEsc);
        Assert.Equal(MovingCirculationKind.Escalator, matchedEsc!.ResolveKind());
        Assert.Equal(EscalatorLocalAxis.PositiveY, matchedEsc.ResolveLocalAxis());
        Assert.Equal(EscalatorOriginAlignment.LowerRightCorner, matchedEsc.ResolveOriginAlignment());

        // Starter Kit / lowerRight convention: origin at (0,0), width along +X [0..1.2], length along +Y [0..9.6] -> center (0.6, 4.8).
        (double cx, double cy) = EscalatorFamilyProfile.ComputeLocalCenterOffset(
            matchedEsc.ResolveLocalAxis(),
            matchedEsc.ResolveOriginAlignment(),
            1.20d,
            9.60d);
        Assert.InRange(cx, 0.59d, 0.61d);
        Assert.InRange(cy, 4.79d, 4.81d);

        // Non-matching type pattern returns null.
        Assert.Null(catalog.Match("Generic_Esc_SeriesA", "Type_800mm"));

        // Invalid JSON fails cleanly without throwing.
        Assert.False(EscalatorProfileCatalog.TryParseJson("{ broken json", out EscalatorProfileCatalog badCatalog, out string? badError));
        Assert.NotNull(badError);
        Assert.Equal(0, badCatalog.Count);
    }

    [Fact]
    public void DegenerateAndEmptyMeshes_FailGracefullyWithStructuredDiagnostics()
    {
        // Empty mesh.
        EscalatorEnvelopeResult empty = EscalatorEnvelopeSolver.SolveFromMesh("esc-empty", Array.Empty<MeshTriangle3D>());
        Assert.False(empty.Success);
        Assert.Contains(empty.Diagnostics, d => d.Code == "ESC_NO_TRIANGLES");

        // Downward-only truss faces (no upward faces).
        List<MeshTriangle3D> downwardOnly = new List<MeshTriangle3D>();
        AddQuad(
            downwardOnly,
            new VerticalPoint3D(0d, 0d, 0d),
            new VerticalPoint3D(0d, 1.2d, 0d),
            new VerticalPoint3D(10d, 1.2d, 0d),
            new VerticalPoint3D(10d, 0d, 0d));
        EscalatorEnvelopeResult noUp = EscalatorEnvelopeSolver.SolveFromMesh("esc-downward", downwardOnly);
        Assert.False(noUp.Success);
        Assert.Contains(noUp.Diagnostics, d => d.Code == "ESC_NO_WALKABLE_FACES");

        // Pit-only upward faces below baseLevelZ - 0.15 m.
        List<MeshTriangle3D> pitOnly = new List<MeshTriangle3D>();
        AddQuad(
            pitOnly,
            new VerticalPoint3D(0d, 0d, -1.2d),
            new VerticalPoint3D(4d, 0d, -1.2d),
            new VerticalPoint3D(4d, 1.2d, -1.2d),
            new VerticalPoint3D(0d, 1.2d, -1.2d));
        EscalatorEnvelopeResult pitRes = EscalatorEnvelopeSolver.SolveFromMesh(
            "esc-pit-only",
            pitOnly,
            ThreeFloorLevels,
            baseLevelElevationHintMeters: 0.0d);
        Assert.False(pitRes.Success);
        Assert.Equal(2, pitRes.FilteredPitTriangleCount);
        Assert.Contains(pitRes.Diagnostics, d => d.Code == "ESC_NO_WALKABLE_FACES");

        // Triangle budget exceeded.
        EscalatorEnvelopeResult overBudget = EscalatorEnvelopeSolver.SolveFromMesh(
            "esc-over-budget",
            Enumerable.Repeat(pitOnly[0], 150).ToList(),
            options: new EscalatorAnalysisOptions { MaxTriangleCount = 100 });
        Assert.False(overBudget.Success);
        Assert.Contains(overBudget.Diagnostics, d => d.Code == "ESC_TRIANGLE_BUDGET_EXCEEDED");
    }

    [Fact]
    public void SteppedEscalatorMesh_WithDiscreteTreads_DetectsTerminalCombPlateausAndExactRise()
    {
        // High-poly style escalator: bottom comb (0..1.2 m, Z=0), 18 discrete horizontal step treads
        // (normal.Z = +1.0!), and top comb (8.8..10.0 m, Z=4.5 m), plus vertical risers & side handrail caps.
        List<MeshTriangle3D> tris = new List<MeshTriangle3D>();
        const double halfW = 0.60d;
        const double treadHalfW = 0.50d;

        // Bottom comb plateau.
        AddQuad(
            tris,
            new VerticalPoint3D(0.0d, -halfW, 0.0d),
            new VerticalPoint3D(1.2d, -halfW, 0.0d),
            new VerticalPoint3D(1.2d, halfW, 0.0d),
            new VerticalPoint3D(0.0d, halfW, 0.0d));

        // 18 discrete steps across u in [1.2, 8.8], z in (0, 4.5).
        int stepCount = 18;
        double stepDu = (8.8d - 1.2d) / stepCount;
        double stepDz = 4.5d / (stepCount + 1);
        for (int s = 0; s < stepCount; s++)
        {
            double u0 = 1.2d + (s * stepDu);
            double u1 = u0 + stepDu;
            double z = (s + 1) * stepDz;
            AddQuad(
                tris,
                new VerticalPoint3D(u0, -treadHalfW, z),
                new VerticalPoint3D(u1, -treadHalfW, z),
                new VerticalPoint3D(u1, treadHalfW, z),
                new VerticalPoint3D(u0, treadHalfW, z));
        }

        // Top comb plateau.
        AddQuad(
            tris,
            new VerticalPoint3D(8.8d, -halfW, 4.5d),
            new VerticalPoint3D(10.0d, -halfW, 4.5d),
            new VerticalPoint3D(10.0d, halfW, 4.5d),
            new VerticalPoint3D(8.8d, halfW, 4.5d));

        // Elevated narrow side handrail top rails (+1.0 m above top comb).
        AddQuad(
            tris,
            new VerticalPoint3D(8.8d, -halfW, 5.5d),
            new VerticalPoint3D(10.0d, -halfW, 5.5d),
            new VerticalPoint3D(10.0d, -halfW + 0.07d, 5.5d),
            new VerticalPoint3D(8.8d, -halfW + 0.07d, 5.5d));

        EscalatorEnvelopeResult result = EscalatorEnvelopeSolver.SolveFromMesh(
            "esc-stepped",
            tris,
            ThreeFloorLevels,
            baseLevelElevationHintMeters: 0.0d,
            direction: "上り");

        Assert.True(result.Success);
        Assert.Equal("up", result.Direction);
        Assert.True(result.HasDetectedBottomComb);
        Assert.True(result.HasDetectedTopComb);
        Assert.Equal("L1", result.BaseLevelId);
        Assert.Equal("L2", result.TopLevelId);
        Assert.InRange(result.BaseElevationMeters, -0.01d, 0.01d);
        Assert.InRange(result.TopElevationMeters, 4.49d, 4.51d);
        Assert.InRange(result.Obb!.LengthMeters, 9.95d, 10.05d);
    }

    [Fact]
    public void DisaggregatedTwinBank_SideBySideUpAndDownLanes_EmitDistinctNonOverlappingUnitsAndMouths()
    {
        List<MeshTriangle3D> leftUpTris = BuildRealisticEscalatorMesh(
            originX: 0d,
            originY: -0.90d,
            angleRad: 0d,
            lengthMeters: 10.0d,
            bodyWidthMeters: 1.20d,
            baseZMeters: 0.0d,
            topZMeters: 4.5d,
            bottomCombLength: 1.2d,
            topCombLength: 1.2d);
        List<MeshTriangle3D> rightDownTris = BuildRealisticEscalatorMesh(
            originX: 0d,
            originY: 0.90d,
            angleRad: 0d,
            lengthMeters: 10.0d,
            bodyWidthMeters: 1.20d,
            baseZMeters: 0.0d,
            topZMeters: 4.5d,
            bottomCombLength: 1.2d,
            topCombLength: 1.2d);

        EscalatorEnvelopeResult upRes = EscalatorEnvelopeSolver.SolveFromMesh(
            "twin-lane-up",
            leftUpTris,
            ThreeFloorLevels,
            baseLevelElevationHintMeters: 0.0d,
            direction: "up");
        EscalatorEnvelopeResult downRes = EscalatorEnvelopeSolver.SolveFromMesh(
            "twin-lane-down",
            rightDownTris,
            ThreeFloorLevels,
            baseLevelElevationHintMeters: 0.0d,
            direction: "down");

        Assert.True(upRes.Success);
        Assert.True(downRes.Success);
        Assert.Equal("up", upRes.Direction);
        Assert.Equal("down", downRes.Direction);

        EscalatorFloorProjection upL1 = upRes.FindProjectionForLevel("L1", 0.0d)!;
        EscalatorFloorProjection downL1 = downRes.FindProjectionForLevel("L1", 0.0d)!;

        // Distinct non-overlapping footprints on L1 (separated across Y = 0).
        Assert.True(upL1.Footprint.GetBounds().MaxY < downL1.Footprint.GetBounds().MinY);

        // Distinct entry mouths (separated by 1.80 m laterally, neither deduplicated against the other).
        IReadOnlyList<PlannedStairMouthOpening> upMouths = StairExportFeaturePlanner.PlanEscalatorMouthOpenings(upL1);
        IReadOnlyList<PlannedStairMouthOpening> downMouths = StairExportFeaturePlanner.PlanEscalatorMouthOpenings(
            downL1,
            existingOpenings: upMouths.Select(m => m.Segment).ToList());
        Assert.Single(upMouths);
        Assert.Single(downMouths);
    }

    [Fact]
    public void UpperSlabFullOcclusionFallback_AndDirectionNormalization()
    {
        Assert.Equal("up", EscalatorEnvelopeSolver.NormalizeDirection("上り"));
        Assert.Equal("down", EscalatorEnvelopeSolver.NormalizeDirection("下り"));
        Assert.Equal("both", EscalatorEnvelopeSolver.NormalizeDirection("両方向"));
        Assert.Equal("both", EscalatorEnvelopeSolver.NormalizeDirection("reversible"));
        Assert.Null(EscalatorEnvelopeSolver.NormalizeDirection("sideways"));

        EscalatorEnvelopeSpec spec = new EscalatorEnvelopeSpec(
            elementKey: "esc-starterkit-express",
            center: new VerticalPoint2D(9.0d, 0.0d),
            longitudinalAxis: new VerticalPoint2D(1.0d, 0.0d),
            lengthMeters: 18.0d,
            widthMeters: 1.20d,
            baseElevationMeters: 0.0d,
            topElevationMeters: 9.0d,
            kind: MovingCirculationKind.Escalator,
            direction: "down",
            sourceKind: EscalatorSolverSourceKind.StarterKitFootprint);

        // Upper slab erroneously covers the entire lower footprint -> emit warning and retain unclipped footprint.
        VerticalPolygon2D badSlab = MakeRect(-5.0d, -5.0d, 25.0d, 5.0d);
        EscalatorEnvelopeResult res = EscalatorEnvelopeSolver.SolveFromEnvelopeSpec(
            spec,
            ThreeFloorLevels,
            upperSlabPolygons: new[] { badSlab });

        Assert.True(res.Success);
        Assert.Equal(EscalatorSolverSourceKind.StarterKitFootprint, res.SourceKind);
        Assert.Contains("L2", res.SuppressedIntermediateLevelIds);
        Assert.Null(res.FindProjectionForLevel("L2", 4.5d));
        Assert.Contains(res.Diagnostics, d => d.Code == "ESCALATOR_UPPER_SLAB_FULL_OCCLUSION");
        Assert.True(res.FindProjectionForLevel("L1", 0.0d)!.Footprint.AreaSquareMeters > 5.0d);
    }

    [Fact]
    public void TopDownUpperLevelHostedEscalator_IgnoresUpperBaseHintAndSolvesFullFlight()
    {
        // Escalator hosted on upper level L2 (+4.5 m) descending to L1 (0.0 m):
        // passing baseLevelElevationHintMeters = 4.5 m must NOT delete the descending flight as pit triangles.
        List<MeshTriangle3D> triangles = BuildRealisticEscalatorMesh(
            originX: 0d,
            originY: 0d,
            angleRad: 0d,
            lengthMeters: 10.0d,
            bodyWidthMeters: 1.20d,
            baseZMeters: 0.0d,
            topZMeters: 4.5d,
            bottomCombLength: 1.2d,
            topCombLength: 1.2d);

        EscalatorEnvelopeResult topDown = EscalatorEnvelopeSolver.SolveFromMesh(
            elementKey: "esc-top-down-hosted",
            triangles: triangles,
            knownLevels: ThreeFloorLevels,
            baseLevelElevationHintMeters: 4.5d,
            declaredKind: MovingCirculationKind.Escalator,
            direction: "down");

        Assert.True(topDown.Success);
        Assert.Equal(0, topDown.FilteredPitTriangleCount);
        Assert.Contains(topDown.Diagnostics, d => d.Code == "ESC_BASE_HINT_IGNORED_TOPDOWN");
        Assert.Equal("L1", topDown.BaseLevelId);
        Assert.Equal("L2", topDown.TopLevelId);
        Assert.InRange(topDown.Obb!.LengthMeters, 9.90d, 10.10d);
        Assert.Equal(2, topDown.FloorProjections.Count);

        // Contrast: a real deep flat pit floor (-1.8 m) below a normal bottom-hosted flight IS still filtered out.
        List<MeshTriangle3D> withDeepPit = new List<MeshTriangle3D>(triangles);
        AddQuad(
            withDeepPit,
            new VerticalPoint3D(-0.5d, -0.8d, -1.8d),
            new VerticalPoint3D(2.0d, -0.8d, -1.8d),
            new VerticalPoint3D(2.0d, 0.8d, -1.8d),
            new VerticalPoint3D(-0.5d, 0.8d, -1.8d));

        EscalatorEnvelopeResult bottomHosted = EscalatorEnvelopeSolver.SolveFromMesh(
            elementKey: "esc-bottom-hosted-deep-pit",
            triangles: withDeepPit,
            knownLevels: ThreeFloorLevels,
            baseLevelElevationHintMeters: 0.0d);

        Assert.True(bottomHosted.Success);
        Assert.True(bottomHosted.FilteredPitTriangleCount > 0);
        Assert.DoesNotContain(bottomHosted.Diagnostics, d => d.Code == "ESC_BASE_HINT_IGNORED_TOPDOWN");
        Assert.Equal("L1", bottomHosted.BaseLevelId);
        Assert.Equal("L2", bottomHosted.TopLevelId);
    }

    [Fact]
    public void BeveledCombPlatesWithDiscreteSteps_NeverAmputateCombLandingsOrPullMouthsInward()
    {
        // Escalator 0..10 m with slightly beveled comb plates (normal.Z ~ 0.96 <= 0.98) at [0..1.2] & [8.8..10.0]
        // plus 18 discrete horizontal step treads (normal.Z == 1.0) across [1.2..8.8].
        // Step #1 and Step #18 must NOT be mistaken for comb plateaus or pull uStart/uEnd inward by 2.4 m!
        List<MeshTriangle3D> tris = new List<MeshTriangle3D>();
        const double halfW = 0.60d;
        const double treadHalfW = 0.50d;

        // Slightly beveled bottom comb (rises 0.25 m over 1.2 m -> normal.Z ~ 0.979 <= 0.98, ZSpan = 0.25 > 0.05).
        AddQuad(
            tris,
            new VerticalPoint3D(0.0d, -halfW, 0.0d),
            new VerticalPoint3D(1.2d, -halfW, 0.22d),
            new VerticalPoint3D(1.2d, halfW, 0.22d),
            new VerticalPoint3D(0.0d, halfW, 0.0d));

        // 18 flat horizontal step treads across u in [1.2, 8.8].
        int stepCount = 18;
        double stepDu = (8.8d - 1.2d) / stepCount;
        double stepDz = (4.28d - 0.22d) / (stepCount + 1);
        for (int s = 0; s < stepCount; s++)
        {
            double u0 = 1.2d + (s * stepDu);
            double u1 = u0 + stepDu;
            double z = 0.22d + ((s + 1) * stepDz);
            AddQuad(
                tris,
                new VerticalPoint3D(u0, -treadHalfW, z),
                new VerticalPoint3D(u1, -treadHalfW, z),
                new VerticalPoint3D(u1, treadHalfW, z),
                new VerticalPoint3D(u0, treadHalfW, z));
        }

        // Slightly beveled top comb (rises 4.28 -> 4.50 over [8.8..10.0], ZSpan = 0.22 > 0.05).
        AddQuad(
            tris,
            new VerticalPoint3D(8.8d, -halfW, 4.28d),
            new VerticalPoint3D(10.0d, -halfW, 4.50d),
            new VerticalPoint3D(10.0d, halfW, 4.50d),
            new VerticalPoint3D(8.8d, halfW, 4.28d));

        EscalatorEnvelopeResult result = EscalatorEnvelopeSolver.SolveFromMesh(
            elementKey: "esc-beveled-combs",
            triangles: tris,
            knownLevels: ThreeFloorLevels,
            baseLevelElevationHintMeters: 0.0d);

        Assert.True(result.Success);
        Assert.Equal("L1", result.BaseLevelId);
        Assert.Equal("L2", result.TopLevelId);
        // Full 10.0 m length preserved (not amputated to 7.6 m).
        Assert.InRange(result.Obb!.LengthMeters, 9.95d, 10.05d);

        EscalatorFloorProjection lower = result.FindProjectionForLevel("L1", 0.0d)!;
        EscalatorFloorProjection upper = result.FindProjectionForLevel("L2", 4.5d)!;
        Assert.InRange(lower.Mouths[0].Midpoint.X, -0.05d, 0.05d);
        Assert.InRange(upper.Mouths[0].Midpoint.X, 9.95d, 10.05d);

        // Verify upper-floor mouth lies directly on L2's footprint boundary and survives visibility clipping.
        Assert.True(StairExportFeaturePlanner.TryClipMouthToVisiblePolygons(
            upper.Mouths[0].Segment,
            new[] { upper.Footprint },
            out VerticalSegment2D clippedExit));
        Assert.InRange(clippedExit.Length, 1.00d, 1.25d);
    }

    [Fact]
    public void Narrow600mmStepEscalator_CentroidCorridorFilterExcludesInnerBalustradeCaps()
    {
        // Narrow 600 mm-step escalator: overall width 1.15 m (v in [-0.575, +0.575]),
        // step treads |v| <= 0.30 m, wide inner balustrade/handrail deck caps at |v| in [0.33, 0.575]
        // (centroid |v| = 0.4525 > 0.22 * 1.15 = 0.253 m) sitting at Z = topZ + 1.05 m = 5.55 m.
        List<MeshTriangle3D> tris = new List<MeshTriangle3D>();
        const double halfOuter = 0.575d;
        const double treadHalf = 0.30d;
        const double capInner = 0.33d;

        // Bottom comb (full tread width).
        AddQuad(
            tris,
            new VerticalPoint3D(0.0d, -treadHalf, 0.0d),
            new VerticalPoint3D(1.2d, -treadHalf, 0.0d),
            new VerticalPoint3D(1.2d, treadHalf, 0.0d),
            new VerticalPoint3D(0.0d, treadHalf, 0.0d));

        // Inclined treads.
        AddQuad(
            tris,
            new VerticalPoint3D(1.2d, -treadHalf, 0.0d),
            new VerticalPoint3D(8.8d, -treadHalf, 4.5d),
            new VerticalPoint3D(8.8d, treadHalf, 4.5d),
            new VerticalPoint3D(1.2d, treadHalf, 0.0d));

        // Top comb.
        AddQuad(
            tris,
            new VerticalPoint3D(8.8d, -treadHalf, 4.5d),
            new VerticalPoint3D(10.0d, -treadHalf, 4.5d),
            new VerticalPoint3D(10.0d, treadHalf, 4.5d),
            new VerticalPoint3D(8.8d, treadHalf, 4.5d));

        // Wide balustrade deck & handrail top caps on both sides spanning |v| in [0.33, 0.575] at +1.05 m.
        AddQuad(
            tris,
            new VerticalPoint3D(0.0d, -halfOuter, 1.05d),
            new VerticalPoint3D(1.2d, -halfOuter, 1.05d),
            new VerticalPoint3D(1.2d, -capInner, 1.05d),
            new VerticalPoint3D(0.0d, -capInner, 1.05d));
        AddQuad(
            tris,
            new VerticalPoint3D(0.0d, capInner, 1.05d),
            new VerticalPoint3D(1.2d, capInner, 1.05d),
            new VerticalPoint3D(1.2d, halfOuter, 1.05d),
            new VerticalPoint3D(0.0d, halfOuter, 1.05d));
        AddQuad(
            tris,
            new VerticalPoint3D(1.2d, -halfOuter, 1.05d),
            new VerticalPoint3D(8.8d, -halfOuter, 5.55d),
            new VerticalPoint3D(8.8d, -capInner, 5.55d),
            new VerticalPoint3D(1.2d, -capInner, 1.05d));
        AddQuad(
            tris,
            new VerticalPoint3D(1.2d, capInner, 1.05d),
            new VerticalPoint3D(8.8d, capInner, 5.55d),
            new VerticalPoint3D(8.8d, halfOuter, 5.55d),
            new VerticalPoint3D(1.2d, halfOuter, 1.05d));
        AddQuad(
            tris,
            new VerticalPoint3D(8.8d, -halfOuter, 5.55d),
            new VerticalPoint3D(10.0d, -halfOuter, 5.55d),
            new VerticalPoint3D(10.0d, -capInner, 5.55d),
            new VerticalPoint3D(8.8d, -capInner, 5.55d));
        AddQuad(
            tris,
            new VerticalPoint3D(8.8d, capInner, 5.55d),
            new VerticalPoint3D(10.0d, capInner, 5.55d),
            new VerticalPoint3D(10.0d, halfOuter, 5.55d),
            new VerticalPoint3D(8.8d, halfOuter, 5.55d));

        EscalatorEnvelopeResult result = EscalatorEnvelopeSolver.SolveFromMesh(
            elementKey: "esc-narrow-600mm",
            triangles: tris,
            knownLevels: ThreeFloorLevels,
            baseLevelElevationHintMeters: 0.0d);

        Assert.True(result.Success);
        Assert.InRange(result.Obb!.WidthMeters, 1.12d, 1.18d);
        Assert.Equal("L1", result.BaseLevelId);
        Assert.Equal("L2", result.TopLevelId);
        Assert.Equal(EscalatorLevelSnapStatus.Snapped, result.TopSnapStatus);
        Assert.InRange(result.TopElevationMeters, 4.49d, 4.51d);
        Assert.Equal(2, result.FloorProjections.Count);
    }

    [Fact]
    public void TwinBankDisaggregator_RejectsSlenderBalustradeSubComponentsAndKeepsParentEscalator()
    {
        // Single escalator rotated in world space with two slender 10 m x 0.05 m balustrade subcomponents
        // measured in local XY basis (width = 0.05 m, hasWalkableGeometry = false).
        EscalatorComponentDescriptor leftBalustrade = new EscalatorComponentDescriptor(
            elementId: 301,
            familyName: "Balustrade_Glass_Sub",
            category: null,
            direction: null,
            isExplicitMovingCirculation: false,
            estimatedWidthMeters: 0.05d,
            estimatedFootprintAreaSquareMeters: 0.50d,
            hasWalkableGeometry: false,
            parentElementId: 300);
        EscalatorComponentDescriptor rightBalustrade = new EscalatorComponentDescriptor(
            elementId: 302,
            familyName: "Balustrade_Glass_Sub",
            category: null,
            direction: null,
            isExplicitMovingCirculation: false,
            estimatedWidthMeters: 0.05d,
            estimatedFootprintAreaSquareMeters: 0.50d,
            hasWalkableGeometry: false,
            parentElementId: 300);
        EscalatorComponentDescriptor parentEscalator = new EscalatorComponentDescriptor(
            elementId: 300,
            familyName: "Rotated_Single_Escalator",
            category: "escalator",
            direction: "up",
            isExplicitMovingCirculation: true,
            estimatedWidthMeters: 1.20d,
            estimatedFootprintAreaSquareMeters: 12.0d,
            hasWalkableGeometry: true,
            subComponentIds: new long[] { 301, 302 });

        Dictionary<long, EscalatorComponentDescriptor> subLookup = new Dictionary<long, EscalatorComponentDescriptor>
        {
            [301] = leftBalustrade,
            [302] = rightBalustrade,
        };

        EscalatorDisaggregationResult res = EscalatorBankDisaggregator.Disaggregate(
            new[] { parentEscalator },
            subLookup);

        DisaggregatedEscalatorTarget sole = Assert.Single(res.Targets);
        Assert.Equal(300L, sole.ElementId);
        Assert.Null(sole.DisaggregatedFromParentId);
        Assert.Equal("up", sole.EffectiveDirection);
    }

    private static List<MeshTriangle3D> BuildRealisticEscalatorMesh(
        double originX,
        double originY,
        double angleRad,
        double lengthMeters,
        double bodyWidthMeters,
        double baseZMeters,
        double topZMeters,
        double bottomCombLength,
        double topCombLength,
        bool includePitAndTruss = false,
        bool includeFlaredEndBrackets = false,
        double flaredBracketWidthMeters = 2.60d,
        bool includeSideHandrailCaps = false)
    {
        double cos = Math.Cos(angleRad);
        double sin = Math.Sin(angleRad);
        double halfW = bodyWidthMeters * 0.5d;

        VerticalPoint3D Map(double u, double v, double z) =>
            new VerticalPoint3D(
                originX + (u * cos) - (v * sin),
                originY + (u * sin) + (v * cos),
                z);

        List<MeshTriangle3D> tris = new List<MeshTriangle3D>();

        // Bottom comb plateau (normal.Z = +1.0 > 0.98).
        AddQuad(
            tris,
            Map(0d, -halfW, baseZMeters),
            Map(bottomCombLength, -halfW, baseZMeters),
            Map(bottomCombLength, halfW, baseZMeters),
            Map(0d, halfW, baseZMeters));

        // Inclined step belt (normal.Z > 0.50).
        double inclineEnd = lengthMeters - topCombLength;
        AddQuad(
            tris,
            Map(bottomCombLength, -halfW, baseZMeters),
            Map(inclineEnd, -halfW, topZMeters),
            Map(inclineEnd, halfW, topZMeters),
            Map(bottomCombLength, halfW, baseZMeters));

        // Top comb plateau (normal.Z = +1.0 > 0.98).
        AddQuad(
            tris,
            Map(inclineEnd, -halfW, topZMeters),
            Map(lengthMeters, -halfW, topZMeters),
            Map(lengthMeters, halfW, topZMeters),
            Map(inclineEnd, halfW, topZMeters));

        if (includePitAndTruss)
        {
            // Deep pit floor at baseZ - 1.20 m (upward normal, must be filtered out by < baseLevelZ - 0.15 m!).
            AddQuad(
                tris,
                Map(-0.4d, -halfW - 0.3d, baseZMeters - 1.20d),
                Map(2.0d, -halfW - 0.3d, baseZMeters - 1.20d),
                Map(2.0d, halfW + 0.3d, baseZMeters - 1.20d),
                Map(-0.4d, halfW + 0.3d, baseZMeters - 1.20d));

            // Downward truss soffit below inclined belt (normal.Z < -0.50).
            AddQuad(
                tris,
                Map(bottomCombLength, halfW, baseZMeters - 0.90d),
                Map(inclineEnd, halfW, topZMeters - 0.90d),
                Map(inclineEnd, -halfW, topZMeters - 0.90d),
                Map(bottomCombLength, -halfW, baseZMeters - 0.90d));

            // Vertical truss side cheek (normal.Z == 0).
            AddQuad(
                tris,
                Map(bottomCombLength, -halfW, baseZMeters - 0.90d),
                Map(inclineEnd, -halfW, topZMeters - 0.90d),
                Map(inclineEnd, -halfW, topZMeters),
                Map(bottomCombLength, -halfW, baseZMeters));
        }

        if (includeFlaredEndBrackets)
        {
            double flareHalf = flaredBracketWidthMeters * 0.5d;
            // Lower flared end collar (0%..10% of length).
            double lowerEndU = lengthMeters * 0.10d;
            AddQuad(
                tris,
                Map(0d, -flareHalf, baseZMeters + 0.02d),
                Map(lowerEndU, -flareHalf, baseZMeters + 0.02d),
                Map(lowerEndU, -halfW, baseZMeters + 0.02d),
                Map(0d, -halfW, baseZMeters + 0.02d));
            AddQuad(
                tris,
                Map(0d, halfW, baseZMeters + 0.02d),
                Map(lowerEndU, halfW, baseZMeters + 0.02d),
                Map(lowerEndU, flareHalf, baseZMeters + 0.02d),
                Map(0d, flareHalf, baseZMeters + 0.02d));

            // Upper flared end collar (90%..100% of length).
            double upperStartU = lengthMeters * 0.90d;
            AddQuad(
                tris,
                Map(upperStartU, -flareHalf, topZMeters + 0.02d),
                Map(lengthMeters, -flareHalf, topZMeters + 0.02d),
                Map(lengthMeters, -halfW, topZMeters + 0.02d),
                Map(upperStartU, -halfW, topZMeters + 0.02d));
            AddQuad(
                tris,
                Map(upperStartU, halfW, topZMeters + 0.02d),
                Map(lengthMeters, halfW, topZMeters + 0.02d),
                Map(lengthMeters, flareHalf, topZMeters + 0.02d),
                Map(upperStartU, flareHalf, topZMeters + 0.02d));
        }

        if (includeSideHandrailCaps)
        {
            // Narrow 0.08 m handrail top rails sitting +1.05 m above the top comb on the outer edges.
            double railW = 0.08d;
            AddQuad(
                tris,
                Map(inclineEnd, -halfW, topZMeters + 1.05d),
                Map(lengthMeters, -halfW, topZMeters + 1.05d),
                Map(lengthMeters, -halfW + railW, topZMeters + 1.05d),
                Map(inclineEnd, -halfW + railW, topZMeters + 1.05d));
            AddQuad(
                tris,
                Map(inclineEnd, halfW - railW, topZMeters + 1.05d),
                Map(lengthMeters, halfW - railW, topZMeters + 1.05d),
                Map(lengthMeters, halfW, topZMeters + 1.05d),
                Map(inclineEnd, halfW, topZMeters + 1.05d));
        }

        return tris;
    }

    private static List<MeshTriangle3D> BuildFlatMovingWalkwayMesh(
        double lengthMeters,
        double widthMeters,
        double elevationMeters,
        bool includeSideHandrails)
    {
        double halfW = widthMeters * 0.5d;
        List<MeshTriangle3D> tris = new List<MeshTriangle3D>();

        // Flat deck with normal.Z = +1.0.
        AddQuad(
            tris,
            new VerticalPoint3D(0d, -halfW, elevationMeters),
            new VerticalPoint3D(lengthMeters, -halfW, elevationMeters),
            new VerticalPoint3D(lengthMeters, halfW, elevationMeters),
            new VerticalPoint3D(0d, halfW, elevationMeters));

        if (includeSideHandrails)
        {
            double railW = 0.08d;
            AddQuad(
                tris,
                new VerticalPoint3D(0.2d, -halfW, elevationMeters + 1.0d),
                new VerticalPoint3D(lengthMeters - 0.2d, -halfW, elevationMeters + 1.0d),
                new VerticalPoint3D(lengthMeters - 0.2d, -halfW + railW, elevationMeters + 1.0d),
                new VerticalPoint3D(0.2d, -halfW + railW, elevationMeters + 1.0d));
            AddQuad(
                tris,
                new VerticalPoint3D(0.2d, halfW - railW, elevationMeters + 1.0d),
                new VerticalPoint3D(lengthMeters - 0.2d, halfW - railW, elevationMeters + 1.0d),
                new VerticalPoint3D(lengthMeters - 0.2d, halfW, elevationMeters + 1.0d),
                new VerticalPoint3D(0.2d, halfW, elevationMeters + 1.0d));
        }

        return tris;
    }

    private static void AddQuad(
        List<MeshTriangle3D> target,
        VerticalPoint3D p0,
        VerticalPoint3D p1,
        VerticalPoint3D p2,
        VerticalPoint3D p3)
    {
        target.Add(new MeshTriangle3D(p0, p1, p2));
        target.Add(new MeshTriangle3D(p0, p2, p3));
    }

    private static VerticalPolygon2D MakeRect(double minX, double minY, double maxX, double maxY)
    {
        return new VerticalPolygon2D(new[]
        {
            new VerticalPoint2D(minX, minY),
            new VerticalPoint2D(maxX, minY),
            new VerticalPoint2D(maxX, maxY),
            new VerticalPoint2D(minX, maxY),
            new VerticalPoint2D(minX, minY),
        });
    }
}
