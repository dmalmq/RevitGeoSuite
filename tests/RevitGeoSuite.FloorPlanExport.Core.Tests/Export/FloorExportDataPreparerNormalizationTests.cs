using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NetTopologySuite.Geometries;
using NtsGeometry = NetTopologySuite.Geometries.Geometry;
using RevitGeoSuite.FloorPlanExport.Core.Geometry;
using RevitGeoSuite.FloorPlanExport.Core.Models;
using RevitGeoSuite.FloorPlanExport.Export;
using Xunit;

namespace RevitGeoSuite.FloorPlanExport.Core.Tests.Export;

public sealed class FloorExportDataPreparerNormalizationTests
{
    private const double ComparisonTolerance = 1e-6d;

    private static readonly MethodInfo NormalizeUnitFeaturesMethod =
        typeof(FloorExportDataPreparer).GetMethod(
            "NormalizeUnitFeatures",
            BindingFlags.NonPublic | BindingFlags.Static)
        ?? throw new InvalidOperationException("NormalizeUnitFeatures method was not found.");

    [Fact]
    public void NormalizeUnitFeatures_WhenRepairDisabled_KeepsNonVerticalBoundsUnchanged()
    {
        ExportPolygon left = CreateFeature("left", "nonpublic", 0d, 0d, 2d, 2d);
        ExportPolygon right = CreateFeature("right", "nonpublic", 2.10d, 0d, 4.10d, 2d);

        IReadOnlyList<ExportPolygon> normalized = Normalize(
            new[] { left, right },
            new GeometryRepairOptions
            {
                Enabled = false,
                MergeNearbyBoundaryThresholdMeters = 0.15d,
            }.GetEffectiveOptions());

        AssertBoundsEqual(GetBounds(left), GetBounds(FindById(normalized, "left")));
        AssertBoundsEqual(GetBounds(right), GetBounds(FindById(normalized, "right")));
    }

    [Fact]
    public void NormalizeUnitFeatures_WhenRepairEnabled_KeepsVerticalBoundsUnchanged()
    {
        ExportPolygon stair = CreateFeature("stair", "stairs", 0d, 0d, 2d, 2d);
        ExportPolygon escalator = CreateFeature("escalator", "escalator", 2.10d, 0d, 3.10d, 2d);

        IReadOnlyList<ExportPolygon> normalized = Normalize(
            new[] { stair, escalator },
            new GeometryRepairOptions
            {
                Enabled = true,
                MergeNearbyBoundaryThresholdMeters = 0.15d,
            }.GetEffectiveOptions());

        AssertBoundsEqual(GetBounds(stair), GetBounds(FindById(normalized, "stair")));
        AssertBoundsEqual(GetBounds(escalator), GetBounds(FindById(normalized, "escalator")));
    }

    [Fact]
    public void NormalizeUnitFeatures_WhenRepairEnabled_StillExpandsNonVerticalUnits()
    {
        ExportPolygon left = CreateFeature("left", "nonpublic", 0d, 0d, 2d, 2d);
        ExportPolygon right = CreateFeature("right", "nonpublic", 2.10d, 0d, 4.10d, 2d);

        IReadOnlyList<ExportPolygon> normalized = Normalize(
            new[] { left, right },
            new GeometryRepairOptions
            {
                Enabled = true,
                MergeNearbyBoundaryThresholdMeters = 0.15d,
            }.GetEffectiveOptions());

        ExportPolygon normalizedLeft = FindById(normalized, "left");
        ExportPolygon normalizedRight = FindById(normalized, "right");

        Assert.True(GetArea(normalizedLeft) > GetArea(left));
        Assert.True(GetArea(normalizedRight) > GetArea(right));
    }

    [Fact]
    public void NormalizeUnitFeatures_WhenRepairEnabled_KeepsColumnBoundsUnchanged()
    {
        ExportPolygon room = CreateFeature("room", "room", 0d, 0d, 4d, 4d);
        ExportPolygon column = CreateFeature("column", "column", 4.10d, 0d, 4.60d, 0.50d);

        IReadOnlyList<ExportPolygon> normalized = Normalize(
            new[] { room, column },
            new GeometryRepairOptions
            {
                Enabled = true,
                MergeNearbyBoundaryThresholdMeters = 0.15d,
            }.GetEffectiveOptions());

        AssertBoundsEqual(GetBounds(column), GetBounds(FindById(normalized, "column")));
    }

    [Fact]
    public void NormalizeUnitFeatures_TrimsOverlappingColumnFromRoomUnit()
    {
        ExportPolygon room = CreateFeature("room", "room", 0d, 0d, 4d, 4d);
        ExportPolygon column = CreateFeature("column", "column", 1d, 1d, 1.50d, 1.50d);

        IReadOnlyList<ExportPolygon> normalized = Normalize(
            new[] { room, column },
            new GeometryRepairOptions
            {
                Enabled = false,
                MergeNearbyBoundaryThresholdMeters = 0.15d,
            }.GetEffectiveOptions());

        ExportPolygon normalizedRoom = FindById(normalized, "room");
        ExportPolygon normalizedColumn = FindById(normalized, "column");

        AssertBoundsEqual(GetBounds(column), GetBounds(normalizedColumn));
        AssertApproximatelyEqual(GetArea(room) - GetArea(column), GetArea(normalizedRoom));
    }

    [Fact]
    public void NormalizeUnitFeatures_PreservesOpenSoffitSubtractionWithRepairEnabledConsistencyCheckAndMaxHoleSize()
    {
        // Concourse slab (0..12 x 0..6 = 72 m²), lower escalator footprint (2..5 x 2.4..3.6 = 3.6 m²),
        // adjacent < 2.0 m open-soffit subtraction (5..7 x 2.4..3.6 = 2.4 m²), and a detached smaller
        // open-soffit void (8..9 x 2.4..3.6 = 1.2 m²) that is smaller than MaxHoleSizeMeters = 5.0 m.
        ExportPolygon concourse = CreateFeature("concourse", "walkway", 0d, 0d, 12d, 6d);
        ExportPolygon escalator = CreateFeature("escalator", "escalator", 2d, 2.4d, 5d, 3.6d);

        GeometryFactory factory = new();
        NtsGeometry adjacentSoffit = CreateNtsRect(factory, 5d, 2.4d, 7d, 3.6d);
        NtsGeometry detachedSoffit = CreateNtsRect(factory, 8d, 2.4d, 9d, 3.6d);

        List<string> warnings = new();
        IReadOnlyList<ExportPolygon> normalized = Normalize(
            new[] { concourse, escalator },
            new GeometryRepairOptions
            {
                Enabled = true,
                MergeNearbyBoundaryThresholdMeters = 0.20d,
                MaxHoleSizeMeters = 5.0d,
            }.GetEffectiveOptions(),
            additionalNonWalkableSubtractions: new[] { adjacentSoffit, detachedSoffit },
            warnings: warnings);

        // ApplyVerticalDifferenceConsistencyCheck must NOT emit a false mismatch warning or restore the soffit voids.
        Assert.Empty(warnings);

        ExportPolygon normalizedConcourse = FindById(normalized, "concourse");
        ExportPolygon normalizedEscalator = FindById(normalized, "escalator");
        AssertBoundsEqual(GetBounds(escalator), GetBounds(normalizedEscalator));

        // CloseSmallGaps (Buffer(0.10 m)) must NOT encroach into either open-soffit void,
        // and MaxHoleSizeMeters = 5.0 m must NOT fill the intentional interior soffit cutouts.
        NtsGeometry concourseGeom = ToNtsGeometry(factory, normalizedConcourse);
        Assert.True(concourseGeom.Intersection(adjacentSoffit).Area <= 1e-6d, "Concourse encroached into adjacent open-soffit void.");
        Assert.True(concourseGeom.Intersection(detachedSoffit).Area <= 1e-6d, "Concourse filled or encroached into detached open-soffit void.");

        // Concourse expands outward by halfGap = 0.10 m around its outer perimeter ONLY, never into escalator or soffit voids.
        double expectedOuterArea = (12.2d * 6.2d) - ((4d - Math.PI) * 0.10d * 0.10d);
        double expectedCarvedArea = expectedOuterArea - GetArea(escalator) - adjacentSoffit.Area - detachedSoffit.Area;
        Assert.InRange(GetArea(normalizedConcourse), expectedCarvedArea - 0.05d, expectedCarvedArea + 0.05d);
    }

    private static IReadOnlyList<ExportPolygon> Normalize(
        IReadOnlyList<ExportPolygon> features,
        GeometryRepairOptions options,
        IReadOnlyList<NtsGeometry>? additionalNonWalkableSubtractions = null,
        List<string>? warnings = null)
    {
        object? result = NormalizeUnitFeaturesMethod.Invoke(
            null,
            new object?[]
            {
                features,
                options,
                new GeometryRepairResult(),
                warnings ?? new List<string>(),
                additionalNonWalkableSubtractions,
            });

        return Assert.IsAssignableFrom<IReadOnlyList<ExportPolygon>>(result);
    }

    private static NtsGeometry CreateNtsRect(GeometryFactory factory, double minX, double minY, double maxX, double maxY)
    {
        return factory.CreatePolygon(new[]
        {
            new Coordinate(minX, minY),
            new Coordinate(maxX, minY),
            new Coordinate(maxX, maxY),
            new Coordinate(minX, maxY),
            new Coordinate(minX, minY),
        });
    }

    private static NtsGeometry ToNtsGeometry(GeometryFactory factory, ExportPolygon feature)
    {
        List<NtsGeometry> parts = new();
        foreach (Polygon2D poly in feature.Polygons)
        {
            LinearRing shell = factory.CreateLinearRing(poly.ExteriorRing.Select(p => new Coordinate(p.X, p.Y)).ToArray());
            LinearRing[] holes = poly.InteriorRings
                .Select(ring => factory.CreateLinearRing(ring.Select(p => new Coordinate(p.X, p.Y)).ToArray()))
                .ToArray();
            parts.Add(factory.CreatePolygon(shell, holes));
        }

        return parts.Count == 1 ? parts[0] : factory.BuildGeometry(parts).Union();
    }

    private static ExportPolygon FindById(IEnumerable<ExportPolygon> features, string id)
    {
        return Assert.Single(features, feature => string.Equals(ReadId(feature), id, StringComparison.Ordinal));
    }

    private static string ReadId(ExportPolygon feature)
    {
        return Assert.IsType<string>(feature.Attributes["id"]);
    }

    private static ExportPolygon CreateFeature(
        string id,
        string category,
        double minX,
        double minY,
        double maxX,
        double maxY)
    {
        Polygon2D polygon = new(new[]
        {
            new Point2D(minX, minY),
            new Point2D(maxX, minY),
            new Point2D(maxX, maxY),
            new Point2D(minX, maxY),
            new Point2D(minX, minY),
        });

        Dictionary<string, object?> attributes = new(StringComparer.Ordinal)
        {
            ["id"] = id,
            ["category"] = category,
        };
        return new ExportPolygon(polygon, attributes);
    }

    private static Bounds GetBounds(ExportPolygon feature)
    {
        IEnumerable<Point2D> points = feature.Polygons.SelectMany(polygon => polygon.ExteriorRing);
        return new Bounds(
            points.Min(point => point.X),
            points.Min(point => point.Y),
            points.Max(point => point.X),
            points.Max(point => point.Y));
    }

    private static double GetArea(ExportPolygon feature)
    {
        return feature.Polygons.Sum(GetArea);
    }

    private static double GetArea(Polygon2D polygon)
    {
        return GetRingArea(polygon.ExteriorRing) - polygon.InteriorRings.Sum(GetRingArea);
    }

    private static double GetRingArea(IReadOnlyList<Point2D> ring)
    {
        double area = 0d;
        for (int i = 0; i < ring.Count - 1; i++)
        {
            area += (ring[i].X * ring[i + 1].Y) - (ring[i + 1].X * ring[i].Y);
        }

        return Math.Abs(area) * 0.5d;
    }

    private static void AssertBoundsEqual(Bounds expected, Bounds actual)
    {
        AssertApproximatelyEqual(expected.MinX, actual.MinX);
        AssertApproximatelyEqual(expected.MinY, actual.MinY);
        AssertApproximatelyEqual(expected.MaxX, actual.MaxX);
        AssertApproximatelyEqual(expected.MaxY, actual.MaxY);
    }

    private static void AssertApproximatelyEqual(double expected, double actual)
    {
        Assert.True(
            Math.Abs(expected - actual) <= ComparisonTolerance,
            $"Expected {expected} but found {actual}.");
    }

    private readonly struct Bounds
    {
        public Bounds(double minX, double minY, double maxX, double maxY)
        {
            MinX = minX;
            MinY = minY;
            MaxX = maxX;
            MaxY = maxY;
        }

        public double MinX { get; }

        public double MinY { get; }

        public double MaxX { get; }

        public double MaxY { get; }
    }
}
