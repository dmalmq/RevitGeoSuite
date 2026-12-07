using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;
using RevitGeoSuite.FloorPlanExport.Core.Preview;
using RevitGeoSuite.FloorPlanExport.Core.Qgis;
using Xunit;

namespace RevitGeoSuite.FloorPlanExport.Core.Tests.Qgis;

public sealed class QgisProjectTests
{
    private static readonly Bounds2D Extent = new(100, 200, 300, 400);

    private static List<QgisFloorSource> Floors() => new()
    {
        new QgisFloorSource(11, "B1 Plan - Platform", "lvl-b1", -1, new[]
        {
            new QgisUnitColor("u-1", "platform", "#FFF6F3"),
            new QgisUnitColor("u-2", "walkway", "#FEFEF2"),
        }),
        new QgisFloorSource(12, "GF Plan - Concourse", "lvl-1", 0, new[]
        {
            new QgisUnitColor("u-3", "walkway", "#FEFEF2"),
            new QgisUnitColor("u-4", "ramp", "#FEFEF2"),
            new QgisUnitColor("u-5", "retail", "#F3FCFF"),
            new QgisUnitColor("u-6", "unspecified", string.Empty),
        }),
        new QgisFloorSource(13, "2F Plan - Deck", "lvl-2", 1, new[]
        {
            new QgisUnitColor("u-7", "nonpublic", "#979797"),
        }),
    };

    private static QgisArtifactSource PerViewGeoPackage(long viewId, string fileName) => new(
        fileName,
        isShapefile: false,
        isLegacy: false,
        new[] { viewId },
        new[]
        {
            new QgisArtifactLayer("level", QgisLayerKind.Level),
            new QgisArtifactLayer("unit", QgisLayerKind.Unit, "preview_fill_color"),
            new QgisArtifactLayer("opening", QgisLayerKind.Opening),
        });

    [Fact]
    public void Plan_GroupsLayersByFloorUnderTheViewNameTopFloorFirst()
    {
        QgisProject project = QgisProjectPlanner.Plan("Sample", 6677, null, Extent, Floors(), new[]
        {
            PerViewGeoPackage(11, "Sample_B1.gpkg"),
            PerViewGeoPackage(12, "Sample_GF.gpkg"),
            PerViewGeoPackage(13, "Sample_2F.gpkg"),
        });

        Assert.Equal(new[] { "2F Plan - Deck", "GF Plan - Concourse", "B1 Plan - Platform" }, project.Floors.Select(floor => floor.Name));
        Assert.Equal(1, project.VisibleFloorIndex);

        QgisFloorGroup ground = project.Floors[1];
        Assert.Equal(new[] { "opening", "unit", "level" }, ground.Layers.Select(layer => layer.Name));
        Assert.Equal("./Sample_GF.gpkg|layername=unit", ground.Layers[1].DataSource);
        // QGIS replaces ids shorter than about eleven characters, orphaning the layer tree.
        List<string> ids = project.Floors.SelectMany(floor => floor.Layers).Select(layer => layer.Id).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.All(ids, id => Assert.True(id.Length >= 16, id));
    }

    [Fact]
    public void Plan_GivesUnitsOneRulePerPreviewColourLabelledWithItsCategories()
    {
        QgisProject project = QgisProjectPlanner.Plan("Sample", 6677, null, Extent, Floors(), new[] { PerViewGeoPackage(12, "Sample_GF.gpkg") });

        IReadOnlyList<QgisColorRule> rules = project.Floors.Single().Layers.Single(layer => layer.Kind == QgisLayerKind.Unit).ColorRules;

        Assert.Equal(2, rules.Count);
        Assert.Equal("ramp, walkway", rules[0].Label);
        Assert.Equal("#FEFEF2", rules[0].FillHex);
        Assert.Equal("\"preview_fill_color\" = '#FEFEF2'", rules[0].Filter);
        Assert.Equal("retail", rules[1].Label);
    }

    [Fact]
    public void Plan_FiltersAFileThatHoldsEveryFloorByLevel()
    {
        QgisArtifactSource building = new(
            "Sample_building.gpkg",
            isShapefile: false,
            isLegacy: false,
            new long[] { 11, 12, 13 },
            new[]
            {
                new QgisArtifactLayer("unit", QgisLayerKind.Unit, "preview_fill_color"),
                new QgisArtifactLayer("level", QgisLayerKind.Level),
            });

        QgisProject project = QgisProjectPlanner.Plan("Sample", 6677, null, Extent, Floors(), new[] { building });

        Assert.Equal(3, project.Floors.Count);
        QgisFloorGroup basement = project.Floors[2];
        Assert.Equal("./Sample_building.gpkg|layername=unit|subset=\"level_id\" = 'lvl-b1'", basement.Layers[0].DataSource);
        Assert.Equal("./Sample_building.gpkg|layername=level|subset=\"id\" = 'lvl-b1'", basement.Layers[1].DataSource);
        Assert.Equal(new[] { "platform", "walkway" }, basement.Layers[0].ColorRules.Select(rule => rule.Label));
    }

    [Fact]
    public void Plan_MatchesLegacySpaceUnitsByIdAndFiltersOnFloorId()
    {
        QgisArtifactSource space = new(
            "Sample_B1_Space.shp",
            isShapefile: true,
            isLegacy: true,
            new long[] { 11, 12 },
            new[] { new QgisArtifactLayer("Space", QgisLayerKind.Unit) });

        QgisProject project = QgisProjectPlanner.Plan("Sample", 6677, null, Extent, Floors(), new[] { space });

        QgisLayer basementSpace = project.Floors.Single(floor => floor.Name == "B1 Plan - Platform").Layers.Single();
        Assert.Equal("./Sample_B1_Space.shp|subset=\"floor_id\" = 'lvl-b1'", basementSpace.DataSource);
        Assert.Equal(new[] { "\"id\" IN ('u-1')", "\"id\" IN ('u-2')" }, basementSpace.ColorRules.Select(rule => rule.Filter));
    }

    [Fact]
    public void Plan_PutsTwoViewsOfOneLevelInOneGroupAndNumbersTheirLayers()
    {
        List<QgisFloorSource> floors = new()
        {
            new QgisFloorSource(21, "GF Plan - East", "lvl-1", 0, new QgisUnitColor[0]),
            new QgisFloorSource(22, "GF Plan - West", "lvl-1", 0, new QgisUnitColor[0]),
        };

        QgisProject project = QgisProjectPlanner.Plan("Sample", 6677, null, Extent, floors, new[]
        {
            PerViewGeoPackage(21, "Sample_East.gpkg"),
            PerViewGeoPackage(22, "Sample_West.gpkg"),
        });

        QgisFloorGroup floor = Assert.Single(project.Floors);
        Assert.Equal("GF Plan - East", floor.Name);
        Assert.Equal(new[] { "opening 1", "opening 2", "unit 1", "unit 2", "level 1", "level 2" }, floor.Layers.Select(layer => layer.Name));
    }

    [Fact]
    public void WriteProject_WritesMutuallyExclusiveFloorsAndPreviewColours()
    {
        QgisProject project = QgisProjectPlanner.Plan("Sample", 6677, null, Extent, Floors(), new[]
        {
            PerViewGeoPackage(11, "Sample_B1.gpkg"),
            PerViewGeoPackage(12, "Sample_GF.gpkg"),
            PerViewGeoPackage(13, "Sample_2F.gpkg"),
        });

        XDocument document = XDocument.Parse(QgisProjectWriter.WriteProject(project));
        XElement root = document.Root!;
        Assert.Equal("qgis", root.Name.LocalName);
        Assert.Equal("EPSG:6677", root.Element("projectCrs")!.Element("spatialrefsys")!.Element("authid")!.Value);

        XElement floorsGroup = root.Element("layer-tree-group")!.Element("layer-tree-group")!;
        Assert.Equal("Floors", (string)floorsGroup.Attribute("name")!);
        Assert.Equal("1", (string)floorsGroup.Attribute("mutually-exclusive")!);
        Assert.Equal("1", (string)floorsGroup.Attribute("mutually-exclusive-child")!);
        List<XElement> floorGroups = floorsGroup.Elements("layer-tree-group").ToList();
        Assert.Equal(new[] { "Qt::Unchecked", "Qt::Checked", "Qt::Unchecked" }, floorGroups.Select(group => (string)group.Attribute("checked")!));

        List<XElement> mapLayers = root.Element("projectlayers")!.Elements("maplayer").ToList();
        Assert.Equal(9, mapLayers.Count);
        HashSet<string> treeIds = new(floorGroups.SelectMany(group => group.Elements("layer-tree-layer")).Select(layer => (string)layer.Attribute("id")!));
        Assert.True(treeIds.SetEquals(mapLayers.Select(layer => layer.Element("id")!.Value)));

        XElement groundUnit = mapLayers.Single(layer => layer.Element("datasource")!.Value == "./Sample_GF.gpkg|layername=unit");
        XElement renderer = groundUnit.Element("renderer-v2")!;
        Assert.Equal("RuleRenderer", (string)renderer.Attribute("type")!);
        List<XElement> rules = renderer.Element("rules")!.Elements("rule").ToList();
        Assert.Equal(new[] { "\"preview_fill_color\" = '#FEFEF2'", "\"preview_fill_color\" = '#F3FCFF'", "ELSE" }, rules.Select(rule => (string)rule.Attribute("filter")!));
        string walkwayFill = renderer.Element("symbols")!.Elements("symbol")
            .Single(symbol => (string)symbol.Attribute("name")! == (string)rules[0].Attribute("symbol")!)
            .Descendants("Option").Single(option => (string)option.Attribute("name")! == "color")
            .Attribute("value")!.Value;
        Assert.Equal("254,254,242,255", walkwayFill);

        XElement extent = root.Element("mapcanvas")!.Element("extent")!;
        Assert.Equal(90d, double.Parse(extent.Element("xmin")!.Value, System.Globalization.CultureInfo.InvariantCulture), 6);
    }

    [Fact]
    public void WriteProject_PadsADegreeExtentInProportion()
    {
        Bounds2D degrees = new(139.700, 35.680, 139.701, 35.6805);
        QgisProject project = QgisProjectPlanner.Plan("Sample", 4326, null, degrees, Floors(), new[] { PerViewGeoPackage(12, "Sample_GF.gpkg") });

        XElement extent = XDocument.Parse(QgisProjectWriter.WriteProject(project)).Root!.Element("mapcanvas")!.Element("extent")!;

        double xmin = double.Parse(extent.Element("xmin")!.Value, System.Globalization.CultureInfo.InvariantCulture);
        double xmax = double.Parse(extent.Element("xmax")!.Value, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(0.0011, xmax - xmin, 9);
    }

    [Fact]
    public void WriteLayerStyle_WritesTheRendererAlone()
    {
        QgisLayer level = new("level_0_0", "level", "level", "./a.gpkg|layername=level", QgisLayerKind.Level, new QgisColorRule[0]);

        XDocument style = XDocument.Parse(QgisProjectWriter.WriteLayerStyle(level));

        XElement renderer = style.Root!.Element("renderer-v2")!;
        Assert.Equal("singleSymbol", (string)renderer.Attribute("type")!);
        Assert.Contains(renderer.Descendants("Option"), option => (string)option.Attribute("value")! == "221,231,240,255");
    }

    [Theory]
    [InlineData("#FEFEF2", "254,254,242,255")]
    [InlineData("979797", "151,151,151,255")]
    [InlineData("not a colour", "204,204,204,255")]
    public void ToQgisColor_ConvertsHexToRgba(string hex, string expected)
    {
        Assert.Equal(expected, QgisProjectWriter.ToQgisColor(hex));
    }
}
