using System;
using System.Collections.Generic;
using RevitGeoSuite.FloorPlanExport.Core.Preview;

namespace RevitGeoSuite.FloorPlanExport.Core.Qgis;

/// <summary>The kind of an exported layer, which sets how the QGIS project draws it.</summary>
public enum QgisLayerKind
{
    Unit,
    Detail,
    Opening,
    Level,
    Fixture,
}

/// <summary>One exported unit and the fill the preview gave it.</summary>
public sealed class QgisUnitColor
{
    public QgisUnitColor(string id, string category, string fillHex)
    {
        Id = id ?? string.Empty;
        Category = category ?? string.Empty;
        FillHex = fillHex ?? string.Empty;
    }

    public string Id { get; }

    public string Category { get; }

    /// <summary>The <c>preview_fill_color</c> value exactly as the export wrote it.</summary>
    public string FillHex { get; }
}

/// <summary>One exported plan view: the floor it shows and the colours of its units.</summary>
public sealed class QgisFloorSource
{
    public QgisFloorSource(long viewId, string viewName, string levelId, int ordinal, IReadOnlyList<QgisUnitColor> unitColors)
    {
        ViewId = viewId;
        ViewName = viewName ?? string.Empty;
        LevelId = levelId ?? string.Empty;
        Ordinal = ordinal;
        UnitColors = unitColors ?? throw new ArgumentNullException(nameof(unitColors));
    }

    public long ViewId { get; }

    public string ViewName { get; }

    public string LevelId { get; }

    public int Ordinal { get; }

    public IReadOnlyList<QgisUnitColor> UnitColors { get; }
}

/// <summary>One layer inside an exported file.</summary>
public sealed class QgisArtifactLayer
{
    public QgisArtifactLayer(string outputName, QgisLayerKind kind, string? colorField = null)
    {
        OutputName = outputName ?? throw new ArgumentNullException(nameof(outputName));
        Kind = kind;
        ColorField = string.IsNullOrWhiteSpace(colorField) ? null : colorField;
    }

    /// <summary>The layer's name in the file: <c>unit</c>, or <c>Space</c> for a legacy shapefile.</summary>
    public string OutputName { get; }

    public QgisLayerKind Kind { get; }

    /// <summary>The column holding the unit fill colour in this file, or null when the file has none.</summary>
    public string? ColorField { get; }
}

/// <summary>One exported file (a GeoPackage or a shapefile) and the views it holds.</summary>
public sealed class QgisArtifactSource
{
    public QgisArtifactSource(
        string relativePath,
        bool isShapefile,
        bool isLegacy,
        IReadOnlyList<long> viewIds,
        IReadOnlyList<QgisArtifactLayer> layers)
    {
        RelativePath = relativePath ?? throw new ArgumentNullException(nameof(relativePath));
        IsShapefile = isShapefile;
        IsLegacy = isLegacy;
        ViewIds = viewIds ?? throw new ArgumentNullException(nameof(viewIds));
        Layers = layers ?? throw new ArgumentNullException(nameof(layers));
    }

    /// <summary>The file's path relative to the folder the project is written to.</summary>
    public string RelativePath { get; }

    public bool IsShapefile { get; }

    /// <summary>A legacy Space/Floor shapefile, whose floor column is <c>floor_id</c>.</summary>
    public bool IsLegacy { get; }

    public IReadOnlyList<long> ViewIds { get; }

    public IReadOnlyList<QgisArtifactLayer> Layers { get; }
}

/// <summary>A rule of a unit layer's renderer: the units it matches and their fill.</summary>
public sealed class QgisColorRule
{
    public QgisColorRule(string label, string fillHex, string filter)
    {
        Label = label;
        FillHex = fillHex;
        Filter = filter;
    }

    public string Label { get; }

    public string FillHex { get; }

    /// <summary>A QGIS expression.</summary>
    public string Filter { get; }
}

public sealed class QgisLayer
{
    public QgisLayer(string id, string name, string fileLayerName, string dataSource, QgisLayerKind kind, IReadOnlyList<QgisColorRule> colorRules)
    {
        Id = id;
        Name = name;
        FileLayerName = fileLayerName;
        DataSource = dataSource;
        Kind = kind;
        ColorRules = colorRules;
    }

    public string Id { get; }

    /// <summary>The name in the layer tree: the file's layer name, numbered when a floor has two.</summary>
    public string Name { get; }

    /// <summary>The layer's name in its file, such as <c>unit</c> or <c>Space</c>.</summary>
    public string FileLayerName { get; }

    /// <summary>An OGR source: a relative path, then <c>|layername=</c> and <c>|subset=</c> when needed.</summary>
    public string DataSource { get; }

    public QgisLayerKind Kind { get; }

    /// <summary>The unit fills, one rule per colour. Empty for every other kind.</summary>
    public IReadOnlyList<QgisColorRule> ColorRules { get; }
}

/// <summary>A floor's group in the layer tree, named after the Revit view.</summary>
public sealed class QgisFloorGroup
{
    public QgisFloorGroup(string name, int ordinal, IReadOnlyList<QgisLayer> layers)
    {
        Name = name;
        Ordinal = ordinal;
        Layers = layers;
    }

    public string Name { get; }

    public int Ordinal { get; }

    public IReadOnlyList<QgisLayer> Layers { get; }
}

public sealed class QgisProject
{
    public QgisProject(
        string title,
        int epsg,
        string? crsWkt,
        Bounds2D extent,
        IReadOnlyList<QgisFloorGroup> floors,
        int visibleFloorIndex)
    {
        Title = title;
        Epsg = epsg;
        CrsWkt = crsWkt;
        Extent = extent;
        Floors = floors;
        VisibleFloorIndex = visibleFloorIndex;
    }

    public string Title { get; }

    /// <summary>The output EPSG code, or 0 when the export has none.</summary>
    public int Epsg { get; }

    /// <summary>The CRS as WKT. QGIS needs it: an EPSG code alone does not give it a valid CRS.</summary>
    public string? CrsWkt { get; }

    public Bounds2D Extent { get; }

    /// <summary>Top floor first, as in a building section.</summary>
    public IReadOnlyList<QgisFloorGroup> Floors { get; }

    /// <summary>The floor shown when the project opens. Floors are mutually exclusive, so it is the only one.</summary>
    public int VisibleFloorIndex { get; }
}
