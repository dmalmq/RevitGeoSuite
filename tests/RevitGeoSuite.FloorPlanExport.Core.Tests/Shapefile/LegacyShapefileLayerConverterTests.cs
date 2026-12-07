using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RevitGeoSuite.FloorPlanExport.Core.GeoPackage;
using RevitGeoSuite.FloorPlanExport.Core.Models;
using RevitGeoSuite.FloorPlanExport.Core.Shapefile;
using Xunit;

namespace RevitGeoSuite.FloorPlanExport.Core.Tests.Shapefile;

public sealed class LegacyShapefileLayerConverterTests
{
    private static Polygon2D SamplePolygon() => new(new[]
    {
        new Point2D(0, 0),
        new Point2D(10, 0),
        new Point2D(10, 10),
        new Point2D(0, 10),
        new Point2D(0, 0),
    });

    private static LineString2D SampleLine() => new(new[]
    {
        new Point2D(0, 0),
        new Point2D(5, 0),
    });

    [Theory]
    [InlineData("unit", "Space")]
    [InlineData("level", "Floor")]
    [InlineData("detail", "Drawing")]
    [InlineData("opening", "Opening")]
    [InlineData("fixture", "Fixture")]
    public void LegacyLayerName_MapsImdfNamesToOldNames(string input, string expected)
    {
        Assert.Equal(expected, LegacyShapefileLayerConverter.LegacyLayerName(input));
    }

    [Theory]
    [InlineData("5F", null, null, "5")]
    [InlineData("B1F", null, null, "B1")]
    [InlineData("M2F", null, null, "M2")]
    [InlineData("GF", null, null, "1")]
    [InlineData("BuildingA 3F", null, null, "3")]
    [InlineData("Plan - 5階", null, null, "5")]
    [InlineData("Plan 地下2階", null, null, "B2")]
    [InlineData(null, "Ground", 0, "1")]
    [InlineData(null, "Basement", -1, "B1")]
    public void ResolveFloorToken_ExtractsCleanLegacyToken(
        string? viewName,
        string? levelName,
        int? ordinal,
        string expected)
    {
        Assert.Equal(expected, LegacyShapefileLayerConverter.ResolveFloorToken(viewName, levelName, ordinal));
    }

    [Theory]
    [InlineData("B1F Platform Plan", "Level 3F", null, "B1")]
    [InlineData("Concourse 2F", "GL", 0, "2")]
    [InlineData("Plan 地下1階", "4F", null, "B1")]
    public void ResolveFloorToken_PrefersViewNameOverLevelName(
        string viewName,
        string levelName,
        int? ordinal,
        string expected)
    {
        Assert.Equal(expected, LegacyShapefileLayerConverter.ResolveFloorToken(viewName, levelName, ordinal));
    }

    [Theory]
    [InlineData("Concourse Plan", "3F", 7, "3")]
    [InlineData("", "M2F", null, "M2")]
    [InlineData(null, "B2F", null, "B2")]
    public void ResolveFloorToken_FallsBackToLevelNameWhenViewNameHasNoToken(
        string? viewName,
        string levelName,
        int? ordinal,
        string expected)
    {
        Assert.Equal(expected, LegacyShapefileLayerConverter.ResolveFloorToken(viewName, levelName, ordinal));
    }

    [Theory]
    [InlineData("Concourse Plan", "Upper Deck", null, "Concourse Plan")]
    [InlineData(null, "Upper Deck", null, "Upper Deck")]
    [InlineData(null, null, null, "1")]
    public void ResolveFloorToken_RawFallbackUsesViewNameFirst(
        string? viewName,
        string? levelName,
        int? ordinal,
        string expected)
    {
        Assert.Equal(expected, LegacyShapefileLayerConverter.ResolveFloorToken(viewName, levelName, ordinal));
    }

    [Fact]
    public void ConvertSpaceLayer_ProducesExactLegacyColumnsBCodesAndClassicColor2()
    {
        ExportLayer units = new("unit", GpkgGeometryType.MultiPolygon, new[]
        {
            new AttributeDefinition("id", ExportAttributeType.Text),
            new AttributeDefinition("category", ExportAttributeType.Text),
            new AttributeDefinition("restrict", ExportAttributeType.Text),
            new AttributeDefinition("floor_type", ExportAttributeType.Text),
            new AttributeDefinition("name", ExportAttributeType.Text),
            new AttributeDefinition("level_id", ExportAttributeType.Text),
        });

        units.AddFeature(new ExportPolygon(SamplePolygon(), new Dictionary<string, object?>
        {
            ["id"] = "u-1",
            ["category"] = "retail",
            ["restrict"] = "",
            ["floor_type"] = "free",
            ["name"] = "Shop A",
            ["level_id"] = "lvl-5",
        }));
        units.AddFeature(new ExportPolygon(SamplePolygon(), new Dictionary<string, object?>
        {
            ["id"] = "u-2",
            ["category"] = "walkway",
            ["restrict"] = "",
            ["floor_type"] = "free",
            ["name"] = "",
            ["level_id"] = "lvl-5",
        }));
        units.AddFeature(new ExportPolygon(SamplePolygon(), new Dictionary<string, object?>
        {
            ["id"] = "u-3",
            ["category"] = "restroom.female",
            ["restrict"] = "",
            ["floor_type"] = "free",
            ["name"] = "",
            ["level_id"] = "lvl-5",
        }));
        units.AddFeature(new ExportPolygon(SamplePolygon(), new Dictionary<string, object?>
        {
            ["id"] = "u-4",
            ["category"] = "nonpublic",
            ["restrict"] = "employeesonly",
            ["floor_type"] = "",
            ["name"] = "Back Room",
            ["level_id"] = "lvl-5",
        }));
        units.AddFeature(new ExportPolygon(SamplePolygon(), new Dictionary<string, object?>
        {
            ["id"] = "u-5",
            ["category"] = "escalator",
            ["restrict"] = "",
            ["floor_type"] = "",
            ["name"] = "",
            ["level_id"] = "lvl-5",
        }));

        ExportLayer space = LegacyShapefileLayerConverter.Convert(units);

        Assert.Equal("Space", space.Name);
        Assert.Equal(
            new[] { "id", "category", "floor_id", "name", "restricted", "suite", "nonpublic", "toll", "source", "color2" },
            space.Attributes.Select(a => a.Name).ToArray());
        Assert.All(space.Attributes, a => Assert.True(a.Name.Length <= 10));

        IReadOnlyDictionary<string, object?> shop = space.Features[0].Attributes;
        Assert.Equal("B001", shop["category"]);
        Assert.Equal("lvl-5", shop["floor_id"]);
        Assert.Equal("Shop A", shop["name"]);
        Assert.Equal("2", shop["restricted"]);
        Assert.Equal("", shop["suite"]);
        Assert.Equal("2", shop["nonpublic"]);
        Assert.Equal("3", shop["toll"]);
        Assert.Equal("2", shop["source"]);
        Assert.Equal("薄空", shop["color2"]);

        IReadOnlyDictionary<string, object?> walkway = space.Features[1].Attributes;
        Assert.Equal("B029", walkway["category"]);
        Assert.Equal("ラチ外白", walkway["color2"]);

        IReadOnlyDictionary<string, object?> restroom = space.Features[2].Attributes;
        Assert.Equal("B008", restroom["category"]);
        Assert.Equal("トイレ", restroom["color2"]);

        IReadOnlyDictionary<string, object?> nonpublic = space.Features[3].Attributes;
        Assert.Equal("B026", nonpublic["category"]);
        Assert.Equal("1", nonpublic["restricted"]);
        Assert.Equal("1", nonpublic["nonpublic"]);
        Assert.Equal("薄鼠", nonpublic["color2"]);

        IReadOnlyDictionary<string, object?> escalator = space.Features[4].Attributes;
        Assert.Equal("B023", escalator["category"]);
        Assert.Equal("白", escalator["color2"]);
    }

    [Fact]
    public void ConvertFloorFixtureOpeningAndDrawingLayers_ProduceExactLegacySchemas()
    {
        ExportLayer level = new("level", GpkgGeometryType.MultiPolygon, new[]
        {
            new AttributeDefinition("id", ExportAttributeType.Text),
            new AttributeDefinition("level_name", ExportAttributeType.Text),
            new AttributeDefinition("gis_short_name", ExportAttributeType.Text),
            new AttributeDefinition("ordinal", ExportAttributeType.Integer),
        });
        level.AddFeature(new ExportPolygon(SamplePolygon(), new Dictionary<string, object?>
        {
            ["id"] = "lvl-0",
            ["level_name"] = "1F",
            ["gis_short_name"] = "1F",
            ["ordinal"] = 0,
        }));

        ExportLayer floor = LegacyShapefileLayerConverter.Convert(level);
        Assert.Equal("Floor", floor.Name);
        Assert.Equal(
            new[] { "id", "category", "name", "ordinal", "short_name", "source" },
            floor.Attributes.Select(a => a.Name).ToArray());
        Assert.Equal("1", floor.Features[0].Attributes["category"]);
        Assert.Equal(0, floor.Features[0].Attributes["ordinal"]);
        Assert.Equal("2", floor.Features[0].Attributes["source"]);

        ExportLayer fixture = new("fixture", GpkgGeometryType.MultiPolygon, new[]
        {
            new AttributeDefinition("id", ExportAttributeType.Text),
            new AttributeDefinition("type", ExportAttributeType.Text),
            new AttributeDefinition("level_id", ExportAttributeType.Text),
        });
        fixture.AddFeature(new ExportPolygon(SamplePolygon(), new Dictionary<string, object?>
        {
            ["id"] = "fx-1",
            ["type"] = "ticketgate",
            ["level_id"] = "lvl-0",
        }));
        ExportLayer legacyFixture = LegacyShapefileLayerConverter.Convert(fixture);
        Assert.Equal("Fixture", legacyFixture.Name);
        Assert.Equal("C104", legacyFixture.Features[0].Attributes["category"]);
        Assert.Equal("2", legacyFixture.Features[0].Attributes["source"]);

        ExportLayer opening = new("opening", GpkgGeometryType.LineString, new[]
        {
            new AttributeDefinition("id", ExportAttributeType.Text),
            new AttributeDefinition("level_id", ExportAttributeType.Text),
        });
        opening.AddFeature(new ExportLineString(SampleLine(), new Dictionary<string, object?>
        {
            ["id"] = "op-1",
            ["level_id"] = "lvl-0",
        }));
        ExportLayer legacyOpening = LegacyShapefileLayerConverter.Convert(opening);
        Assert.Equal("Opening", legacyOpening.Name);
        Assert.Equal(
            new[] { "id", "floor_id", "name", "source" },
            legacyOpening.Attributes.Select(a => a.Name).ToArray());

        ExportLayer detail = new("detail", GpkgGeometryType.LineString, new[]
        {
            new AttributeDefinition("id", ExportAttributeType.Text),
            new AttributeDefinition("level_id", ExportAttributeType.Text),
        });
        detail.AddFeature(new ExportLineString(SampleLine(), new Dictionary<string, object?>
        {
            ["id"] = "dt-1",
            ["level_id"] = "lvl-0",
        }));
        ExportLayer legacyDrawing = LegacyShapefileLayerConverter.Convert(detail);
        Assert.Equal("Drawing", legacyDrawing.Name);
        Assert.Equal(
            new[] { "id", "floor_id", "source" },
            legacyDrawing.Attributes.Select(a => a.Name).ToArray());
    }

    [Fact]
    public void ShapefileWriter_WritesLegacySpaceLayerWithUtf8Color2()
    {
        ExportLayer units = new("unit", GpkgGeometryType.MultiPolygon, new[]
        {
            new AttributeDefinition("id", ExportAttributeType.Text),
            new AttributeDefinition("category", ExportAttributeType.Text),
            new AttributeDefinition("level_id", ExportAttributeType.Text),
        });
        units.AddFeature(new ExportPolygon(SamplePolygon(), new Dictionary<string, object?>
        {
            ["id"] = "u-1",
            ["category"] = "retail",
            ["level_id"] = "lvl-5",
        }));

        ExportLayer space = LegacyShapefileLayerConverter.Convert(units);
        string tempDir = Path.Combine(Path.GetTempPath(), $"rgs-legacy-shp-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(tempDir);
            string shpPath = Path.Combine(tempDir, "TestBuilding_5_Space.shp");
            new ShapefileWriter().Write(shpPath, 6677, new[] { space });

            Assert.True(File.Exists(shpPath));
            Assert.True(File.Exists(Path.ChangeExtension(shpPath, ".dbf")));
            Assert.True(File.Exists(Path.ChangeExtension(shpPath, ".shx")));
            Assert.True(File.Exists(Path.ChangeExtension(shpPath, ".prj")));
            Assert.Equal("UTF-8", File.ReadAllText(Path.ChangeExtension(shpPath, ".cpg")));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }
}
