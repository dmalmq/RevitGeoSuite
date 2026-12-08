using System;
using System.Collections.Generic;
using System.Linq;
using RevitGeoSuite.FloorPlanExport.Core.Bootstrap;
using Xunit;

namespace RevitGeoSuite.FloorPlanExport.Core.Tests.Bootstrap;

public sealed class KanizuBootstrapDxfPlannerTests
{
    [Fact]
    public void ResolveLayerColor_KnownSiteAndGdbLayers_HaveDistinctReadableAciColors()
    {
        string[] siteLayers =
        {
            "KNZ_SITE_ROAD",
            "KNZ_SITE_SIDEWALK",
            "KNZ_SITE_CROSSWALK",
            "KNZ_SITE_GREEN",
            "KNZ_SITE_WATER",
            "KNZ_SITE_RAIL",
            "KNZ_SITE_BUILDING",
            "KNZ_SITE_PLAZA",
        };

        HashSet<int> siteAcis = new();
        foreach (string layer in siteLayers)
        {
            BootstrapDxfColor color = KanizuBootstrapDxfPlanner.ResolveLayerColor(layer, BootstrapDxfKind.SiteMap);
            Assert.InRange(color.Aci, 1, 255);
            siteAcis.Add(color.Aci);
        }

        Assert.Equal(siteLayers.Length, siteAcis.Count);

        string[] gdbLayers =
        {
            "KNZ_GDB_SPACE",
            "KNZ_GDB_FLOOR",
            "KNZ_GDB_OPENING",
            "KNZ_GDB_FIXTURE",
            "KNZ_GDB_DRAWING",
            "KNZ_GDB_POI",
            "KNZ_GDB_NETWORK",
        };

        HashSet<int> gdbAcis = new();
        foreach (string layer in gdbLayers)
        {
            BootstrapDxfColor color = KanizuBootstrapDxfPlanner.ResolveLayerColor(layer, BootstrapDxfKind.FloorGdb2d);
            Assert.InRange(color.Aci, 1, 255);
            gdbAcis.Add(color.Aci);
        }

        Assert.Equal(gdbLayers.Length, gdbAcis.Count);
    }

    [Fact]
    public void PlanFromGeoJson_SiteMapPolygonWithHoleLineAndPoint_PreservesProjectedMetersWithoutReprojection()
    {
        const string geoJson = @"{
  ""type"": ""FeatureCollection"",
  ""features"": [
    {
      ""type"": ""Feature"",
      ""properties"": { ""layer"": ""KNZ_SITE_BUILDING"", ""name"": ""Tower A"", ""heightM"": 35.0 },
      ""geometry"": {
        ""type"": ""Polygon"",
        ""coordinates"": [
          [[-11900.0, -37920.0], [-11880.0, -37920.0], [-11880.0, -37900.0], [-11900.0, -37900.0], [-11900.0, -37920.0]],
          [[-11895.0, -37915.0], [-11885.0, -37915.0], [-11885.0, -37905.0], [-11895.0, -37905.0], [-11895.0, -37915.0]]
        ]
      }
    },
    {
      ""type"": ""Feature"",
      ""properties"": { ""layer"": ""KNZ_SITE_RAIL"", ""name"": ""Yamanote"" },
      ""geometry"": {
        ""type"": ""LineString"",
        ""coordinates"": [[-11950.0, -37930.0], [-11850.0, -37930.0]]
      }
    },
    {
      ""type"": ""Feature"",
      ""properties"": { ""layer"": ""KNZ_SITE_GREEN"" },
      ""geometry"": {
        ""type"": ""Point"",
        ""coordinates"": [-11912.345, -37930.123]
      }
    }
  ]
}";

        BootstrapDxfPlanResult result = KanizuBootstrapDxfPlanner.PlanFromGeoJson(geoJson, BootstrapDxfKind.SiteMap);

        Assert.False(result.IsEmpty);
        Assert.Equal(1, result.PolygonCount);
        Assert.Equal(1, result.HoleCount);
        Assert.Equal(1, result.LineCount);
        Assert.Equal(1, result.PointCount);
        Assert.Equal(0, result.SkippedFeatureCount);
        Assert.Empty(result.Warnings);

        // Exterior + hole = 2 outlines, each with 4 unique vertices (duplicate closing vertex stripped).
        Assert.Equal(2, result.Outlines.Count);
        BootstrapDxfOutline exterior = result.Outlines[0];
        Assert.Equal("KNZ_SITE_BUILDING", exterior.Layer);
        Assert.False(exterior.IsHole);
        Assert.Equal(4, exterior.VerticesMetres.Count);
        Assert.Equal((-11900.0d, -37920.0d), exterior.VerticesMetres[0]);

        BootstrapDxfOutline hole = result.Outlines[1];
        Assert.Equal("KNZ_SITE_BUILDING", hole.Layer);
        Assert.True(hole.IsHole);
        Assert.Equal(4, hole.VerticesMetres.Count);

        // 1 rail line + 2 crosshair segments for the point = 3 lines.
        Assert.Equal(3, result.Lines.Count);
        Assert.Equal("KNZ_SITE_RAIL", result.Lines[0].Layer);
        Assert.False(result.Lines[0].IsPointCrosshair);

        BootstrapDxfLine crossH = result.Lines[1];
        BootstrapDxfLine crossV = result.Lines[2];
        Assert.Equal("KNZ_SITE_GREEN", crossH.Layer);
        Assert.True(crossH.IsPointCrosshair);
        Assert.True(crossV.IsPointCrosshair);
        Assert.Equal(-11912.845d, crossH.VerticesMetres[0].X, 6);
        Assert.Equal(-11911.845d, crossH.VerticesMetres[1].X, 6);
        Assert.Equal(-37930.623d, crossV.VerticesMetres[0].Y, 6);
        Assert.Equal(-37929.623d, crossV.VerticesMetres[1].Y, 6);
    }

    [Fact]
    public void PlanFromGeoJson_FloorGdbMultiGeometryAndMissingLayerWarning_GroupsByLayer()
    {
        const string geoJson = @"{
  ""type"": ""FeatureCollection"",
  ""features"": [
    {
      ""type"": ""Feature"",
      ""properties"": { ""layer"": ""KNZ_GDB_SPACE"", ""floor"": ""1F"", ""featureId"": ""unit-1"" },
      ""geometry"": {
        ""type"": ""MultiPolygon"",
        ""coordinates"": [
          [[[0, 0], [10, 0], [10, 5], [0, 5], [0, 0]]],
          [[[12, 0], [20, 0], [20, 5], [12, 5], [12, 0]]]
        ]
      }
    },
    {
      ""type"": ""Feature"",
      ""properties"": { ""layer"": ""KNZ_GDB_OPENING"", ""floor"": ""1F"", ""featureId"": ""open-1"" },
      ""geometry"": {
        ""type"": ""LineString"",
        ""coordinates"": [[10, 1], [10, 4]]
      }
    },
    {
      ""type"": ""Feature"",
      ""properties"": { ""layer"": ""KNZ_GDB_POI"", ""floor"": ""1F"", ""featureId"": ""poi-1"" },
      ""geometry"": {
        ""type"": ""Point"",
        ""coordinates"": [5, 2.5]
      }
    },
    {
      ""type"": ""Feature"",
      ""properties"": { ""floor"": ""1F"", ""featureId"": ""no-layer-1"" },
      ""geometry"": {
        ""type"": ""LineString"",
        ""coordinates"": [[0, 0], [1, 1]]
      }
    }
  ]
}";

        BootstrapDxfPlanResult result = KanizuBootstrapDxfPlanner.PlanFromGeoJson(geoJson, BootstrapDxfKind.FloorGdb2d);

        Assert.Equal(2, result.PolygonCount);
        Assert.Equal(2, result.LineCount);
        Assert.Equal(1, result.PointCount);
        Assert.True(result.LayerColors.ContainsKey("KNZ_GDB_SPACE"));
        Assert.True(result.LayerColors.ContainsKey("KNZ_GDB_OPENING"));
        Assert.True(result.LayerColors.ContainsKey("KNZ_GDB_POI"));
        Assert.True(result.LayerColors.ContainsKey("KNZ_GDB_OTHER"));
        Assert.Single(result.Warnings);
        Assert.Contains("no-layer-1", result.Warnings[0], StringComparison.Ordinal);

        Assert.Equal(1, result.LayerColors["KNZ_GDB_OPENING"].Aci); // Red
        Assert.Equal(2, result.LayerColors["KNZ_GDB_POI"].Aci);     // Yellow/Amber
    }
}
