using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;

namespace RevitGeoSuite.FloorPlanExport.Core.Qgis;

/// <summary>
/// Writes a <see cref="QgisProject"/> as a QGIS 3 project (<c>.qgs</c>) and a layer as a style
/// (<c>.qml</c>). Every layer is drawn in the colours of the export preview: units by their
/// preview fill, the rest with the preview's stroke and fill for their kind.
/// </summary>
public static class QgisProjectWriter
{
    public const string QgisVersion = "3.34.0-Prizren";

    // The preview's colours (ExportPreviewService and ZoneCatalog), so QGIS matches it.
    private const string UnitStrokeHex = "#4A5568";
    private const string UnmatchedUnitFillHex = "#CCCCCC";
    private const string LevelFillHex = "#DDE7F0";
    private const string LevelStrokeHex = "#607D8B";
    private const string FixtureFillHex = "#D4C5A9";
    private const string FixtureStrokeHex = "#8D6E63";
    private const string DetailStrokeHex = "#666666";
    private const string OpeningStrokeHex = "#C45100";
    private const int GeographicEpsg = 4326;

    public static string WriteProject(QgisProject project)
    {
        if (project is null)
        {
            throw new ArgumentNullException(nameof(project));
        }

        XElement floorsGroup = new(
            "layer-tree-group",
            new XAttribute("name", "Floors"),
            new XAttribute("checked", "Qt::Checked"),
            new XAttribute("expanded", "1"),
            new XAttribute("mutually-exclusive", "1"),
            new XAttribute("mutually-exclusive-child", project.Floors.Count == 0 ? -1 : project.VisibleFloorIndex),
            new XElement("customproperties"));
        for (int i = 0; i < project.Floors.Count; i++)
        {
            QgisFloorGroup floor = project.Floors[i];
            bool visible = i == project.VisibleFloorIndex;
            floorsGroup.Add(new XElement(
                "layer-tree-group",
                new XAttribute("name", floor.Name),
                new XAttribute("checked", visible ? "Qt::Checked" : "Qt::Unchecked"),
                new XAttribute("expanded", visible ? "1" : "0"),
                new XElement("customproperties"),
                floor.Layers.Select(layer => new XElement(
                    "layer-tree-layer",
                    new XAttribute("id", layer.Id),
                    new XAttribute("name", layer.Name),
                    new XAttribute("source", layer.DataSource),
                    new XAttribute("providerKey", "ogr"),
                    new XAttribute("checked", "Qt::Checked"),
                    new XAttribute("expanded", layer.Kind == QgisLayerKind.Unit ? "1" : "0"),
                    new XElement("customproperties")))));
        }

        XElement root = new(
            "qgis",
            new XAttribute("projectname", project.Title),
            new XAttribute("version", QgisVersion),
            new XElement("homePath", new XAttribute("path", string.Empty)),
            new XElement("title", project.Title),
            new XElement("projectCrs", SpatialRefSys(project)),
            new XElement(
                "layer-tree-group",
                new XElement("customproperties"),
                floorsGroup),
            MapCanvas(project),
            new XElement(
                "projectlayers",
                project.Floors.SelectMany(floor => floor.Layers).Select(layer => MapLayer(project, layer))),
            ViewSettings(project),
            new XElement(
                "properties",
                new XElement("Paths", new XElement("Absolute", new XAttribute("type", "bool"), "false")),
                // Without this flag QGIS ignores projectCrs and the project opens with no CRS.
                new XElement("SpatialRefSys", new XElement("ProjectionsEnabled", new XAttribute("type", "int"), "1"))));

        XDocument document = new(
            new XDocumentType("qgis", "http://mrcc.com/qgis.dtd", "SYSTEM", null),
            root);
        return document.ToString();
    }

    /// <summary>A style file for <paramref name="layer"/> that QGIS can load onto any copy of the layer.</summary>
    public static string WriteLayerStyle(QgisLayer layer)
    {
        if (layer is null)
        {
            throw new ArgumentNullException(nameof(layer));
        }

        XDocument document = new(
            new XDocumentType("qgis", "http://mrcc.com/qgis.dtd", "SYSTEM", null),
            new XElement(
                "qgis",
                new XAttribute("version", QgisVersion),
                new XAttribute("styleCategories", "Symbology"),
                Renderer(layer)));
        return document.ToString();
    }

    private static XElement MapLayer(QgisProject project, QgisLayer layer)
    {
        bool isLine = layer.Kind is QgisLayerKind.Detail or QgisLayerKind.Opening;
        return new XElement(
            "maplayer",
            new XAttribute("type", "vector"),
            new XAttribute("geometry", isLine ? "Line" : "Polygon"),
            new XAttribute("wkbType", isLine ? "LineString" : "MultiPolygon"),
            new XElement("id", layer.Id),
            new XElement("datasource", layer.DataSource),
            new XElement("layername", layer.Name),
            new XElement("srs", SpatialRefSys(project)),
            new XElement("provider", new XAttribute("encoding", "UTF-8"), "ogr"),
            Renderer(layer));
    }

    private static XElement Renderer(QgisLayer layer)
    {
        switch (layer.Kind)
        {
            case QgisLayerKind.Unit:
                return UnitRenderer(layer.ColorRules);
            case QgisLayerKind.Level:
                return SingleSymbol(FillSymbol("0", LevelFillHex, LevelStrokeHex, 0.4));
            case QgisLayerKind.Fixture:
                return SingleSymbol(FillSymbol("0", FixtureFillHex, FixtureStrokeHex, 0.26));
            case QgisLayerKind.Opening:
                return SingleSymbol(LineSymbol("0", OpeningStrokeHex, 0.5));
            default:
                return SingleSymbol(LineSymbol("0", DetailStrokeHex, 0.26));
        }
    }

    private static XElement UnitRenderer(IReadOnlyList<QgisColorRule> rules)
    {
        XElement ruleRoot = new("rules", new XAttribute("key", "unit_rules"));
        XElement symbols = new("symbols");
        for (int i = 0; i < rules.Count; i++)
        {
            string symbolName = i.ToString(CultureInfo.InvariantCulture);
            ruleRoot.Add(new XElement(
                "rule",
                new XAttribute("key", "unit_rule_" + symbolName),
                new XAttribute("symbol", symbolName),
                new XAttribute("label", rules[i].Label),
                new XAttribute("filter", rules[i].Filter)));
            symbols.Add(FillSymbol(symbolName, rules[i].FillHex, UnitStrokeHex, 0.26));
        }

        // Units whose fill no rule names draw like the preview draws an unknown zone.
        string otherName = rules.Count.ToString(CultureInfo.InvariantCulture);
        ruleRoot.Add(new XElement(
            "rule",
            new XAttribute("key", "unit_rule_other"),
            new XAttribute("symbol", otherName),
            new XAttribute("label", "Other"),
            new XAttribute("filter", "ELSE")));
        symbols.Add(FillSymbol(otherName, UnmatchedUnitFillHex, UnitStrokeHex, 0.26));

        return new XElement(
            "renderer-v2",
            new XAttribute("type", "RuleRenderer"),
            new XAttribute("symbollevels", "0"),
            new XAttribute("enableorderby", "0"),
            new XAttribute("forceraster", "0"),
            new XAttribute("referencescale", "-1"),
            ruleRoot,
            symbols);
    }

    private static XElement SingleSymbol(XElement symbol)
    {
        return new XElement(
            "renderer-v2",
            new XAttribute("type", "singleSymbol"),
            new XAttribute("symbollevels", "0"),
            new XAttribute("enableorderby", "0"),
            new XAttribute("forceraster", "0"),
            new XAttribute("referencescale", "-1"),
            new XElement("symbols", symbol));
    }

    private static XElement FillSymbol(string name, string fillHex, string strokeHex, double strokeWidthMm)
    {
        return Symbol(
            name,
            "fill",
            "SimpleFill",
            Option("color", ToQgisColor(fillHex)),
            Option("style", "solid"),
            Option("outline_color", ToQgisColor(strokeHex)),
            Option("outline_style", "solid"),
            Option("outline_width", strokeWidthMm.ToString("0.###", CultureInfo.InvariantCulture)),
            Option("outline_width_unit", "MM"),
            Option("joinstyle", "miter"));
    }

    private static XElement LineSymbol(string name, string strokeHex, double widthMm)
    {
        return Symbol(
            name,
            "line",
            "SimpleLine",
            Option("line_color", ToQgisColor(strokeHex)),
            Option("line_style", "solid"),
            Option("line_width", widthMm.ToString("0.###", CultureInfo.InvariantCulture)),
            Option("line_width_unit", "MM"),
            Option("joinstyle", "miter"),
            Option("capstyle", "flat"));
    }

    private static XElement Symbol(string name, string type, string layerClass, params XElement[] options)
    {
        return new XElement(
            "symbol",
            new XAttribute("name", name),
            new XAttribute("type", type),
            new XAttribute("alpha", "1"),
            new XAttribute("clip_to_extent", "1"),
            new XAttribute("force_rhr", "0"),
            new XElement(
                "layer",
                new XAttribute("class", layerClass),
                new XAttribute("enabled", "1"),
                new XAttribute("locked", "0"),
                new XAttribute("pass", "0"),
                new XElement("Option", new XAttribute("type", "Map"), options)));
    }

    private static XElement Option(string name, string value)
    {
        return new XElement(
            "Option",
            new XAttribute("name", name),
            new XAttribute("type", "QString"),
            new XAttribute("value", value));
    }

    private static XElement SpatialRefSys(QgisProject project)
    {
        XElement srs = new("spatialrefsys", new XAttribute("nativeFormat", "Wkt"));
        if (!string.IsNullOrWhiteSpace(project.CrsWkt))
        {
            srs.Add(new XElement("wkt", project.CrsWkt));
        }

        if (project.Epsg > 0)
        {
            srs.Add(new XElement("authid", "EPSG:" + project.Epsg.ToString(CultureInfo.InvariantCulture)));
        }

        return srs;
    }

    /// <summary>The extent the project opens at, so it opens on the building rather than an empty map.</summary>
    private static XElement ViewSettings(QgisProject project)
    {
        XElement settings = new(
            "ProjectViewSettings",
            new XAttribute("rotation", "0"),
            new XAttribute("UseProjectScales", "0"),
            new XElement("Scales"));
        if (TryPaddedExtent(project, out double xmin, out double ymin, out double xmax, out double ymax))
        {
            settings.Add(new XElement(
                "DefaultViewExtent",
                new XAttribute("xmin", Number(xmin)),
                new XAttribute("ymin", Number(ymin)),
                new XAttribute("xmax", Number(xmax)),
                new XAttribute("ymax", Number(ymax)),
                SpatialRefSys(project)));
        }

        return settings;
    }

    private static bool TryPaddedExtent(QgisProject project, out double xmin, out double ymin, out double xmax, out double ymax)
    {
        xmin = ymin = xmax = ymax = 0d;
        if (project.Extent.IsEmpty)
        {
            return false;
        }

        // A margin of a twentieth of the larger side, so the outline does not touch the window's
        // edge. It is proportional, so it holds in degrees as well as metres; only an extent with
        // no size falls back to a fixed span, about a metre in either unit.
        double span = Math.Max(project.Extent.Width, project.Extent.Height);
        if (span <= 0d)
        {
            span = project.Epsg == GeographicEpsg ? 1e-5d : 1d;
        }

        double margin = span / 20d;
        xmin = project.Extent.MinX - margin;
        ymin = project.Extent.MinY - margin;
        xmax = project.Extent.MaxX + margin;
        ymax = project.Extent.MaxY + margin;
        return true;
    }

    private static XElement MapCanvas(QgisProject project)
    {
        XElement canvas = new(
            "mapcanvas",
            new XAttribute("name", "theMapCanvas"),
            new XAttribute("annotationsVisible", "1"),
            new XElement("units", "meters"));
        if (TryPaddedExtent(project, out double xmin, out double ymin, out double xmax, out double ymax))
        {
            canvas.Add(new XElement(
                "extent",
                new XElement("xmin", Number(xmin)),
                new XElement("ymin", Number(ymin)),
                new XElement("xmax", Number(xmax)),
                new XElement("ymax", Number(ymax))));
        }

        canvas.Add(
            new XElement("rotation", "0"),
            new XElement("destinationsrs", SpatialRefSys(project)),
            new XElement("rendermaptile", "0"));
        return canvas;
    }

    private static string Number(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    /// <summary><c>#RRGGBB</c> (or <c>RRGGBB</c>) as QGIS's <c>r,g,b,a</c>; anything else is the unmatched grey.</summary>
    public static string ToQgisColor(string hex)
    {
        string value = (hex ?? string.Empty).Trim().TrimStart('#');
        if (value.Length != 6 || !int.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int rgb))
        {
            return ToQgisColor(UnmatchedUnitFillHex);
        }

        return string.Join(
            ",",
            ((rgb >> 16) & 0xFF).ToString(CultureInfo.InvariantCulture),
            ((rgb >> 8) & 0xFF).ToString(CultureInfo.InvariantCulture),
            (rgb & 0xFF).ToString(CultureInfo.InvariantCulture),
            "255");
    }
}
