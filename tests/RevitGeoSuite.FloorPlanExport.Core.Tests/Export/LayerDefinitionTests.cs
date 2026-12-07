using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;
using RevitGeoSuite.FloorPlanExport.Core.GeoPackage;
using RevitGeoSuite.FloorPlanExport.Core.Models;
using RevitGeoSuite.FloorPlanExport.Core.Shapefile;
using RevitGeoSuite.FloorPlanExport.Export;
using RevitGeoSuite.Verticals.Attributes;
using Xunit;

namespace RevitGeoSuite.FloorPlanExport.Core.Tests.Export;

public sealed class LayerDefinitionTests
{
    [Fact]
    public void EveryLayer_HasARevitKeyColumn()
    {
        ExportLayer[] layers =
        {
            LayerDefinition.CreateUnitLayer(),
            LayerDefinition.CreateDetailLayer(),
            LayerDefinition.CreateOpeningLayer(),
            LayerDefinition.CreateFixtureLayer(),
            LayerDefinition.CreateLevelLayer(),
        };

        foreach (ExportLayer layer in layers)
        {
            AttributeDefinition key = Assert.Single(layer.Attributes, attribute => attribute.Name == RevitKey.AttributeName);
            Assert.Equal(ExportAttributeType.Text, key.Type);
        }
    }

    [Fact]
    public void UnitLayer_HasDirectionFields()
    {
        ExportLayer unit = LayerDefinition.CreateUnitLayer();

        Assert.Contains(unit.Attributes, attribute => attribute.Name == "direction");
        Assert.Contains(unit.Attributes, attribute => attribute.Name == "to_level");
    }

    [Fact]
    public void UnitLayer_CarriesTheFloorTypeRestrictionBesideRestrict()
    {
        List<string> names = LayerDefinition.CreateUnitLayer().Attributes.Select(attribute => attribute.Name).ToList();

        Assert.Equal(names.IndexOf("restrict") + 1, names.IndexOf(ImdfRestrictionNormalizer.FloorTypeAttributeName));
    }

    [Fact]
    public void DetailLayer_WritesCategoryAndParentKey()
    {
        ExportLayer detail = LayerDefinition.CreateDetailLayer();
        detail.AddFeature(
            new ExportLineString(
                new LineString2D(new[] { new Point2D(0, 0), new Point2D(2, 0) }),
                new Dictionary<string, object?>
                {
                    ["id"] = "step-1",
                    [RevitKey.AttributeName] = "model|run-uid|0",
                    [DetailCategory.AttributeName] = DetailCategory.Steps,
                    [RevitKey.ParentAttributeName] = "model|stair-uid|0",
                    ["level_id"] = "level-1",
                    ["element_id"] = 42L,
                    ["source_label"] = "stair-step",
                }));

        string path = Path.Combine(Path.GetTempPath(), $"detail-{Guid.NewGuid():N}.gpkg");
        try
        {
            new GpkgWriter().Write(path, srsId: 6677, layers: new[] { detail });

            using SqliteConnection connection = new($"Data Source={path};Pooling=False");
            connection.Open();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "SELECT revit_key, category, parent_key FROM detail;";
            using SqliteDataReader reader = command.ExecuteReader();
            Assert.True(reader.Read());
            Assert.Equal("model|run-uid|0", reader.GetString(0));
            Assert.Equal("steps", reader.GetString(1));
            Assert.Equal("model|stair-uid|0", reader.GetString(2));
            Assert.False(reader.Read());
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    [Fact]
    public void VerticalCirculationColumns_AreShapefileSafeAndNullOnNonVerticalUnits()
    {
        ExportLayer unit = LayerDefinition.CreateUnitLayer();
        ExportLayer opening = LayerDefinition.CreateOpeningLayer();
        ExportLayer detail = LayerDefinition.CreateDetailLayer();

        foreach (ExportLayer layer in new[] { unit, opening, detail })
        {
            Dictionary<string, string> dbfMap = ShapefileWriter.BuildColumnNameMap(layer.Attributes);
            foreach (string vcField in VerticalCirculationAttributes.CanonicalFieldNames)
            {
                Assert.Contains(layer.Attributes, a => a.Name == vcField);
                Assert.True(vcField.Length <= 10);
                Assert.Equal(vcField, dbfMap[vcField]);
            }
        }

        // Non-vertical corridor carries NULL for every vc_* column; escalator carries vc_* with NULL vc_risers.
        Polygon2D rect = new(new[] { new Point2D(0, 0), new Point2D(4, 0), new Point2D(4, 2), new Point2D(0, 2) });
        unit.AddFeature(new ExportPolygon(rect, new Dictionary<string, object?>
        {
            ["id"] = "room-1",
            ["revit_key"] = "m|room-1|0",
            ["category"] = "walkway",
            ["level_id"] = "1F",
        }));

        Dictionary<string, object?> escAttrs = new(StringComparer.Ordinal)
        {
            ["id"] = "esc-1",
            ["revit_key"] = "m|esc-1|0",
            ["category"] = "escalator",
            ["level_id"] = "1F",
        };
        new VerticalCirculationExportAttributes(
            groupId: "m|esc-1|0",
            role: VerticalCirculationExportAttributes.RoleEscalator,
            shape: VerticalCirculationExportAttributes.ShapeLinear,
            side: VerticalCirculationExportAttributes.SideLower,
            azimuthDegrees: 90.0d,
            baseElevationMeters: 0.0d,
            topElevationMeters: 4.5d,
            riserCount: null,
            widthMeters: 1.2d).ApplyTo(escAttrs);
        unit.AddFeature(new ExportPolygon(rect, escAttrs));

        string path = Path.Combine(Path.GetTempPath(), $"vc-attrs-{Guid.NewGuid():N}.gpkg");
        try
        {
            new GpkgWriter().Write(path, srsId: 6677, layers: new[] { unit });
            using SqliteConnection connection = new($"Data Source={path};Pooling=False");
            connection.Open();
            using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT id, vc_group, vc_role, vc_shape, vc_side, vc_azimuth, vc_z0_m, vc_z1_m, vc_risers, vc_width_m FROM unit ORDER BY fid;";
            using SqliteDataReader reader = cmd.ExecuteReader();

            Assert.True(reader.Read());
            Assert.Equal("room-1", reader.GetString(0));
            for (int col = 1; col <= 9; col++)
            {
                Assert.True(reader.IsDBNull(col), $"Non-vertical unit column {col} should be SQL NULL.");
            }

            Assert.True(reader.Read());
            Assert.Equal("esc-1", reader.GetString(0));
            Assert.Equal("m|esc-1|0", reader.GetString(1));
            Assert.Equal("escalator", reader.GetString(2));
            Assert.Equal("Linear", reader.GetString(3));
            Assert.Equal("lower", reader.GetString(4));
            Assert.Equal(90.0d, reader.GetDouble(5), 3);
            Assert.Equal(0.0d, reader.GetDouble(6), 3);
            Assert.Equal(4.5d, reader.GetDouble(7), 3);
            Assert.True(reader.IsDBNull(8), "Escalator vc_risers should be SQL NULL.");
            Assert.Equal(1.2d, reader.GetDouble(9), 3);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }
}
