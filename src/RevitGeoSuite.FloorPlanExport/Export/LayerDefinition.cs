using System.Collections.Generic;
using System.Linq;
using RevitGeoSuite.FloorPlanExport.Core.GeoPackage;
using RevitGeoSuite.FloorPlanExport.Core.Models;
using RevitGeoSuite.FloorPlanExport.Core.Schema;
using RevitGeoSuite.FloorPlanExport.Core.Standards;
using RevitGeoSuite.Verticals.Attributes;

namespace RevitGeoSuite.FloorPlanExport.Export;

public static class LayerDefinition
{
    public static ExportLayer CreateUnitLayer(SchemaProfile? schemaProfile = null, System.Collections.Generic.ICollection<string>? warnings = null)
    {
        return CreateLayer(
            "unit",
            GpkgGeometryType.MultiPolygon,
            SchemaLayerType.Unit,
            new[]
            {
                new AttributeDefinition("id", ExportAttributeType.Text),
                new AttributeDefinition(RevitKey.AttributeName, ExportAttributeType.Text),
                new AttributeDefinition("category", ExportAttributeType.Text),
                new AttributeDefinition("restrict", ExportAttributeType.Text),
                new AttributeDefinition(ImdfRestrictionNormalizer.FloorTypeAttributeName, ExportAttributeType.Text),
                new AttributeDefinition("name", ExportAttributeType.Text),
                new AttributeDefinition("alt_name", ExportAttributeType.Text),
                new AttributeDefinition("level_id", ExportAttributeType.Text),
                new AttributeDefinition(VerticalCirculation.DirectionAttributeName, ExportAttributeType.Text),
                new AttributeDefinition(VerticalCirculation.ToLevelAttributeName, ExportAttributeType.Text),
                new AttributeDefinition(VerticalCirculation.LevelsServedAttributeName, ExportAttributeType.Text),
                new AttributeDefinition("source", ExportAttributeType.Text),
                new AttributeDefinition("display_point", ExportAttributeType.Text),
                new AttributeDefinition("preview_fill_color", ExportAttributeType.Text),
                new AttributeDefinition(VerticalCirculationAttributes.GroupField, ExportAttributeType.Text),
                new AttributeDefinition(VerticalCirculationAttributes.RoleField, ExportAttributeType.Text),
                new AttributeDefinition(VerticalCirculationAttributes.ShapeField, ExportAttributeType.Text),
                new AttributeDefinition(VerticalCirculationAttributes.SideField, ExportAttributeType.Text),
                new AttributeDefinition(VerticalCirculationAttributes.AzimuthField, ExportAttributeType.Real),
                new AttributeDefinition(VerticalCirculationAttributes.BaseElevationField, ExportAttributeType.Real),
                new AttributeDefinition(VerticalCirculationAttributes.TopElevationField, ExportAttributeType.Real),
                new AttributeDefinition(VerticalCirculationAttributes.RisersField, ExportAttributeType.Integer),
                new AttributeDefinition(VerticalCirculationAttributes.WidthField, ExportAttributeType.Real),
            },
            schemaProfile,
            warnings);
    }

    public static ExportLayer CreateDetailLayer(SchemaProfile? schemaProfile = null, System.Collections.Generic.ICollection<string>? warnings = null)
    {
        return CreateLayer(
            "detail",
            GpkgGeometryType.LineString,
            SchemaLayerType.Detail,
            new[]
            {
                new AttributeDefinition("id", ExportAttributeType.Text),
                new AttributeDefinition(RevitKey.AttributeName, ExportAttributeType.Text),
                new AttributeDefinition(DetailCategory.AttributeName, ExportAttributeType.Text),
                new AttributeDefinition(RevitKey.ParentAttributeName, ExportAttributeType.Text),
                new AttributeDefinition("level_id", ExportAttributeType.Text),
                new AttributeDefinition("element_id", ExportAttributeType.Integer),
                new AttributeDefinition(VerticalCirculationAttributes.GroupField, ExportAttributeType.Text),
                new AttributeDefinition(VerticalCirculationAttributes.RoleField, ExportAttributeType.Text),
                new AttributeDefinition(VerticalCirculationAttributes.ShapeField, ExportAttributeType.Text),
                new AttributeDefinition(VerticalCirculationAttributes.SideField, ExportAttributeType.Text),
                new AttributeDefinition(VerticalCirculationAttributes.AzimuthField, ExportAttributeType.Real),
                new AttributeDefinition(VerticalCirculationAttributes.BaseElevationField, ExportAttributeType.Real),
                new AttributeDefinition(VerticalCirculationAttributes.TopElevationField, ExportAttributeType.Real),
                new AttributeDefinition(VerticalCirculationAttributes.RisersField, ExportAttributeType.Integer),
                new AttributeDefinition(VerticalCirculationAttributes.WidthField, ExportAttributeType.Real),
            },
            schemaProfile,
            warnings);
    }

    public static ExportLayer CreateOpeningLayer(SchemaProfile? schemaProfile = null, System.Collections.Generic.ICollection<string>? warnings = null)
    {
        return CreateLayer(
            "opening",
            GpkgGeometryType.LineString,
            SchemaLayerType.Opening,
            new[]
            {
                new AttributeDefinition("id", ExportAttributeType.Text),
                new AttributeDefinition(RevitKey.AttributeName, ExportAttributeType.Text),
                new AttributeDefinition("category", ExportAttributeType.Text),
                new AttributeDefinition("level_id", ExportAttributeType.Text),
                new AttributeDefinition("element_id", ExportAttributeType.Integer),
                new AttributeDefinition(VerticalCirculationAttributes.GroupField, ExportAttributeType.Text),
                new AttributeDefinition(VerticalCirculationAttributes.RoleField, ExportAttributeType.Text),
                new AttributeDefinition(VerticalCirculationAttributes.ShapeField, ExportAttributeType.Text),
                new AttributeDefinition(VerticalCirculationAttributes.SideField, ExportAttributeType.Text),
                new AttributeDefinition(VerticalCirculationAttributes.AzimuthField, ExportAttributeType.Real),
                new AttributeDefinition(VerticalCirculationAttributes.BaseElevationField, ExportAttributeType.Real),
                new AttributeDefinition(VerticalCirculationAttributes.TopElevationField, ExportAttributeType.Real),
                new AttributeDefinition(VerticalCirculationAttributes.RisersField, ExportAttributeType.Integer),
                new AttributeDefinition(VerticalCirculationAttributes.WidthField, ExportAttributeType.Real),
            },
            schemaProfile,
            warnings);
    }

    public static ExportLayer CreateFixtureLayer(SchemaProfile? schemaProfile = null, System.Collections.Generic.ICollection<string>? warnings = null)
    {
        return CreateLayer(
            "fixture",
            GpkgGeometryType.MultiPolygon,
            SchemaLayerType.Fixture,
            new[]
            {
                new AttributeDefinition("id", ExportAttributeType.Text),
                new AttributeDefinition(RevitKey.AttributeName, ExportAttributeType.Text),
                new AttributeDefinition("type", ExportAttributeType.Text),
                new AttributeDefinition("name", ExportAttributeType.Text),
                new AttributeDefinition("alt_name", ExportAttributeType.Text),
                new AttributeDefinition("level_id", ExportAttributeType.Text),
                new AttributeDefinition("source", ExportAttributeType.Text),
                new AttributeDefinition("display_point", ExportAttributeType.Text),
            },
            schemaProfile,
            warnings);
    }

    public static ExportLayer CreateLevelLayer(SchemaProfile? schemaProfile = null, System.Collections.Generic.ICollection<string>? warnings = null)
    {
        return CreateLayer(
            "level",
            GpkgGeometryType.MultiPolygon,
            SchemaLayerType.Level,
            new[]
            {
                new AttributeDefinition("id", ExportAttributeType.Text),
                new AttributeDefinition(RevitKey.AttributeName, ExportAttributeType.Text),
                new AttributeDefinition("level_name", ExportAttributeType.Text),
                new AttributeDefinition(GisSharedParameters.ShortName, ExportAttributeType.Text),
                new AttributeDefinition("ordinal", ExportAttributeType.Integer),
                new AttributeDefinition("elevation_m", ExportAttributeType.Real),
            },
            schemaProfile,
            warnings);
    }

    private static ExportLayer CreateLayer(
        string name,
        GpkgGeometryType geometryType,
        SchemaLayerType layerType,
        IReadOnlyList<AttributeDefinition> coreAttributes,
        SchemaProfile? schemaProfile,
        System.Collections.Generic.ICollection<string>? warnings)
    {
        System.Collections.Generic.List<AttributeDefinition> attributes = new(coreAttributes);
        attributes.AddRange(SchemaAttributeMapper.BuildAttributeDefinitions(
            schemaProfile,
            layerType,
            coreAttributes.Select(attribute => attribute.Name),
            warnings));
        return new ExportLayer(name, geometryType, attributes);
    }
}
