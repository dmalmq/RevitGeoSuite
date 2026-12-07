using System.Collections.Generic;
using RevitGeoSuite.FloorPlanExport.Core.GeoPackage;
using RevitGeoSuite.FloorPlanExport.Core.Models;
using RevitGeoSuite.Verticals.Attributes;
using Xunit;

namespace RevitGeoSuite.FloorPlanExport.Core.Tests.Models;

public sealed class VerticalKeyReconcilerTests
{
    private static readonly Polygon2D UnitSquare = new(new[]
    {
        new Point2D(0, 0),
        new Point2D(2, 0),
        new Point2D(2, 2),
        new Point2D(0, 2),
    });

    [Fact]
    public void EnsureUniqueAndReconcile_DistinctElementCollision_UpdatesVcGroupAndReturnsRekeyMap()
    {
        ExportLayer layer = CreateLayer();
        const string collidingKey = "m1|elem-a|0";

        // Non-vertical feature holds collidingKey first.
        layer.AddFeature(new ExportPolygon(UnitSquare, new Dictionary<string, object?>
        {
            [RevitKey.AttributeName] = collidingKey,
            ["level_id"] = "L1",
            ["source_element_id"] = 100L,
            ["source_document_key"] = "host",
            ["category"] = "room",
        }));

        // Distinct stair element collides on collidingKey.
        layer.AddFeature(new ExportPolygon(UnitSquare, new Dictionary<string, object?>
        {
            [RevitKey.AttributeName] = collidingKey,
            ["level_id"] = "L1",
            ["source_element_id"] = 200L,
            ["source_document_key"] = "host",
            ["category"] = "stairs",
            [VerticalCirculationAttributes.GroupField] = collidingKey,
        }));

        ExportLayer reconciled = VerticalKeyReconciler.EnsureUniqueAndReconcile(
            layer,
            out IReadOnlyDictionary<string, string> rekeyedGroups);

        Assert.Equal("m1|elem-a|0", reconciled.Features[0].Attributes[RevitKey.AttributeName]);
        Assert.Equal("m1|elem-a|1", reconciled.Features[1].Attributes[RevitKey.AttributeName]);
        Assert.Equal("m1|elem-a|1", reconciled.Features[1].Attributes[VerticalCirculationAttributes.GroupField]);
        Assert.Single(rekeyedGroups);
        Assert.Equal("m1|elem-a|1", rekeyedGroups[collidingKey]);
    }

    [Fact]
    public void EnsureUniqueAndReconcile_SameElementMultiPartSplit_PreservesSharedVcGroup()
    {
        ExportLayer layer = CreateLayer();
        const string stairKey = "m1|stair-1|0";

        // Two polygons split from the SAME stair element on the same floor.
        layer.AddFeature(new ExportPolygon(UnitSquare, new Dictionary<string, object?>
        {
            [RevitKey.AttributeName] = stairKey,
            ["level_id"] = "L1",
            ["source_element_id"] = 300L,
            ["source_document_key"] = "host",
            ["category"] = "stairs",
            [VerticalCirculationAttributes.GroupField] = stairKey,
        }));
        layer.AddFeature(new ExportPolygon(UnitSquare, new Dictionary<string, object?>
        {
            [RevitKey.AttributeName] = stairKey,
            ["level_id"] = "L1",
            ["source_element_id"] = 300L,
            ["source_document_key"] = "host",
            ["category"] = "stairs",
            [VerticalCirculationAttributes.GroupField] = stairKey,
        }));

        ExportLayer reconciled = VerticalKeyReconciler.EnsureUniqueAndReconcile(
            layer,
            out IReadOnlyDictionary<string, string> rekeyedGroups);

        Assert.Equal("m1|stair-1|0", reconciled.Features[0].Attributes[RevitKey.AttributeName]);
        Assert.Equal("m1|stair-1|1", reconciled.Features[1].Attributes[RevitKey.AttributeName]);
        Assert.Equal(stairKey, reconciled.Features[0].Attributes[VerticalCirculationAttributes.GroupField]);
        Assert.Equal(stairKey, reconciled.Features[1].Attributes[VerticalCirculationAttributes.GroupField]);
        Assert.Empty(rekeyedGroups);
    }

    [Fact]
    public void ResolveShaftGroupKey_CollapsesMultiPartElevatorPartsToCanonicalBaseKey()
    {
        ExportPolygon part0 = new(UnitSquare, new Dictionary<string, object?>
        {
            [RevitKey.AttributeName] = "m1|elev-1|0",
            ["category"] = VerticalCirculation.ElevatorCategory,
        });
        ExportPolygon part1 = new(UnitSquare, new Dictionary<string, object?>
        {
            [RevitKey.AttributeName] = "m1|elev-1|1",
            ["category"] = VerticalCirculation.ElevatorCategory,
        });

        Assert.Equal("m1|elev-1|0", VerticalKeyReconciler.ResolveShaftGroupKey(part0));
        Assert.Equal("m1|elev-1|0", VerticalKeyReconciler.ResolveShaftGroupKey(part1));
    }

    private static ExportLayer CreateLayer()
    {
        return new ExportLayer(
            "unit",
            GpkgGeometryType.MultiPolygon,
            new[]
            {
                new AttributeDefinition(RevitKey.AttributeName, ExportAttributeType.Text),
                new AttributeDefinition("level_id", ExportAttributeType.Text),
                new AttributeDefinition("category", ExportAttributeType.Text),
                new AttributeDefinition(VerticalCirculationAttributes.GroupField, ExportAttributeType.Text),
            });
    }
}
