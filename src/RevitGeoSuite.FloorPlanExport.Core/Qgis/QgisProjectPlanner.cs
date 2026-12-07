using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using RevitGeoSuite.FloorPlanExport.Core.Preview;

namespace RevitGeoSuite.FloorPlanExport.Core.Qgis;

/// <summary>
/// Lays out the QGIS project of an export: one group per floor, named after its Revit view and
/// ordered top floor first, holding every exported layer of that floor. A file that holds more
/// than one floor (a per-building GeoPackage) is added to each floor's group with a subset
/// filter on its level column. Unit layers get one rule per preview fill colour.
/// </summary>
public static class QgisProjectPlanner
{
    // Draw order inside a floor: QGIS draws the first layer of a group on top.
    private static readonly QgisLayerKind[] DrawOrder =
    {
        QgisLayerKind.Fixture,
        QgisLayerKind.Opening,
        QgisLayerKind.Detail,
        QgisLayerKind.Unit,
        QgisLayerKind.Level,
    };

    public static QgisProject Plan(
        string title,
        int epsg,
        string? crsWkt,
        Bounds2D extent,
        IReadOnlyList<QgisFloorSource> floors,
        IReadOnlyList<QgisArtifactSource> artifacts)
    {
        if (floors is null)
        {
            throw new ArgumentNullException(nameof(floors));
        }

        if (artifacts is null)
        {
            throw new ArgumentNullException(nameof(artifacts));
        }

        Dictionary<long, QgisFloorSource> viewsById = new();
        foreach (QgisFloorSource floor in floors)
        {
            viewsById[floor.ViewId] = floor;
        }

        // Views of one level share a floor group: they draw the same storey.
        List<List<QgisFloorSource>> levels = floors
            .GroupBy(floor => floor.LevelId, StringComparer.Ordinal)
            .Select(group => group.ToList())
            .OrderByDescending(group => group.Max(view => view.Ordinal))
            .ToList();

        List<QgisFloorGroup> groups = new();
        foreach (List<QgisFloorSource> levelViews in levels)
        {
            string levelId = levelViews[0].LevelId;
            HashSet<long> levelViewIds = new(levelViews.Select(view => view.ViewId));
            List<QgisLayer> layers = new();
            foreach (QgisArtifactSource artifact in artifacts)
            {
                List<QgisFloorSource> viewsHere = artifact.ViewIds
                    .Where(levelViewIds.Contains)
                    .Select(id => viewsById[id])
                    .ToList();
                if (viewsHere.Count == 0)
                {
                    continue;
                }

                bool spansLevels = artifact.ViewIds
                    .Where(viewsById.ContainsKey)
                    .Select(id => viewsById[id].LevelId)
                    .Distinct(StringComparer.Ordinal)
                    .Skip(1)
                    .Any();
                foreach (QgisArtifactLayer layer in artifact.Layers)
                {
                    string dataSource = BuildDataSource(artifact, layer, spansLevels ? levelId : null);
                    IReadOnlyList<QgisColorRule> rules = layer.Kind == QgisLayerKind.Unit
                        ? BuildColorRules(layer.ColorField, viewsHere.SelectMany(view => view.UnitColors))
                        : Array.Empty<QgisColorRule>();
                    layers.Add(new QgisLayer(
                        string.Empty,
                        layer.OutputName,
                        layer.OutputName,
                        dataSource,
                        layer.Kind,
                        rules));
                }
            }

            if (layers.Count == 0)
            {
                continue;
            }

            groups.Add(new QgisFloorGroup(
                levelViews[0].ViewName,
                levelViews.Max(view => view.Ordinal),
                OrderAndIdentify(layers, groups.Count)));
        }

        return new QgisProject(title, epsg, crsWkt, extent, groups, ChooseVisibleFloor(groups));
    }

    /// <summary>One rule per distinct fill, labelled with the categories that use it.</summary>
    public static IReadOnlyList<QgisColorRule> BuildColorRules(string? colorField, IEnumerable<QgisUnitColor> units)
    {
        return units
            .Where(unit => !string.IsNullOrWhiteSpace(unit.FillHex))
            .GroupBy(unit => unit.FillHex.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(group =>
            {
                string label = string.Join(
                    ", ",
                    group.Select(unit => unit.Category.Trim())
                        .Where(category => category.Length > 0)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .OrderBy(category => category, StringComparer.OrdinalIgnoreCase));
                string filter = colorField != null
                    ? $"{QuoteField(colorField)} = {QuoteValue(group.Key)}"
                    : $"\"id\" IN ({string.Join(", ", group.Select(unit => unit.Id).Distinct(StringComparer.Ordinal).OrderBy(id => id, StringComparer.Ordinal).Select(QuoteValue))})";
                return new QgisColorRule(label.Length > 0 ? label : group.Key, group.Key, filter);
            })
            .OrderBy(rule => rule.Label, StringComparer.OrdinalIgnoreCase)
            .ThenBy(rule => rule.FillHex, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static string BuildDataSource(QgisArtifactSource artifact, QgisArtifactLayer layer, string? levelFilterId)
    {
        string source = "./" + artifact.RelativePath.Replace('\\', '/');
        if (!artifact.IsShapefile)
        {
            source += "|layername=" + layer.OutputName;
        }

        if (levelFilterId != null)
        {
            source += "|subset=" + $"{QuoteField(LevelField(artifact, layer))} = {QuoteValue(levelFilterId)}";
        }

        return source;
    }

    /// <summary>The column that names a feature's level: a level's own id, else its level link.</summary>
    private static string LevelField(QgisArtifactSource artifact, QgisArtifactLayer layer)
    {
        if (layer.Kind == QgisLayerKind.Level)
        {
            return "id";
        }

        return artifact.IsLegacy ? "floor_id" : "level_id";
    }

    private static List<QgisLayer> OrderAndIdentify(List<QgisLayer> layers, int groupIndex)
    {
        List<QgisLayer> ordered = layers
            .Select((layer, index) => (layer, index))
            .OrderBy(entry => Array.IndexOf(DrawOrder, entry.layer.Kind))
            .ThenBy(entry => entry.index)
            .Select(entry => entry.layer)
            .ToList();

        // Two files of one floor can hold a layer of the same name; number them apart.
        Dictionary<string, int> nameCounts = ordered
            .GroupBy(layer => layer.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.OrdinalIgnoreCase);
        Dictionary<string, int> seen = new(StringComparer.OrdinalIgnoreCase);
        List<QgisLayer> result = new(ordered.Count);
        for (int i = 0; i < ordered.Count; i++)
        {
            QgisLayer layer = ordered[i];
            string name = layer.Name;
            if (nameCounts[name] > 1)
            {
                seen[name] = seen.TryGetValue(name, out int count) ? count + 1 : 1;
                name = $"{name} {seen[name].ToString(CultureInfo.InvariantCulture)}";
            }

            // QGIS 3.34 discards a layer id shorter than about eleven characters and makes up a
            // new one, which leaves the layer tree pointing at nothing; these are longer.
            string id = $"{layer.Kind.ToString().ToLowerInvariant()}_floor{groupIndex.ToString("00", CultureInfo.InvariantCulture)}_layer{i.ToString("00", CultureInfo.InvariantCulture)}";
            result.Add(new QgisLayer(id, name, layer.FileLayerName, layer.DataSource, layer.Kind, layer.ColorRules));
        }

        return result;
    }

    /// <summary>The ground floor (ordinal 0) when there is one, else the floor nearest it, above ground first.</summary>
    private static int ChooseVisibleFloor(IReadOnlyList<QgisFloorGroup> groups)
    {
        int best = 0;
        for (int i = 1; i < groups.Count; i++)
        {
            if (Rank(groups[i].Ordinal) < Rank(groups[best].Ordinal))
            {
                best = i;
            }
        }

        return best;

        static int Rank(int ordinal) => ordinal >= 0 ? ordinal * 2 : (-ordinal * 2) + 1;
    }

    private static string QuoteField(string field) => "\"" + field.Replace("\"", "\"\"") + "\"";

    private static string QuoteValue(string value) => "'" + value.Replace("'", "''") + "'";
}
