using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using RevitGeoSuite.FloorPlanExport.Core.Models;

namespace RevitGeoSuite.FloorPlanExport.Core.Shapefile;

/// <summary>
/// Converts standard IMDF-schema export layers (<c>unit</c>, <c>level</c>, <c>fixture</c>,
/// <c>opening</c>, <c>detail</c>) into the legacy MLIT / GSI indoor-station shapefile schema
/// (<c>Space</c>, <c>Floor</c>, <c>Fixture</c>, <c>Opening</c>, <c>Drawing</c>) with B/C
/// category codes and classic <c>color2</c> labels so new buildings can be appended straight
/// into older station File Geodatabases.
/// </summary>
public static class LegacyShapefileLayerConverter
{
    private const string DefaultSourceCode = "2";
    private const string DefaultSpaceCode = "B019";
    private const string DefaultFixtureCode = "C999";

    private static readonly Regex SpaceCodePattern = new(@"^[Bb]\d{3}$", RegexOptions.Compiled);
    private static readonly Regex FixtureCodePattern = new(@"^[Cc]\d{3}$", RegexOptions.Compiled);
    private static readonly Regex FloorCodePattern = new(
        @"(?<![A-Za-z0-9])([BbMm]?)0*(\d{1,2})\s*(?:FL|F|階)(?![A-Za-z0-9])",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex BasementJapanesePattern = new(
        @"地下\s*0*(\d{1,2})\s*階",
        RegexOptions.Compiled);
    private static readonly Regex GroundFloorPattern = new(
        @"(?<![A-Za-z0-9])GF(?![A-Za-z0-9])",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex BareBasementMezzaninePattern = new(
        @"(?<![A-Za-z0-9])([BbMm])0*(\d{1,2})(?![A-Za-z0-9])",
        RegexOptions.Compiled);

    private static readonly IReadOnlyDictionary<string, string> UnitCategoryToBCode =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["retail"] = "B001",
            ["store"] = "B001",
            ["store_sta"] = "B001",
            ["shop"] = "B001",
            ["foodservice"] = "B001",
            ["pharmacy"] = "B001",
            ["office"] = "B002",
            ["station office"] = "B002",
            ["publicfacility"] = "B003",
            ["waitingroom"] = "B004",
            ["lounge"] = "B004",
            ["tickets"] = "B005",
            ["ticketing"] = "B005",
            ["ticket office"] = "B005",
            ["information"] = "B006",
            ["information desk"] = "B006",
            ["restroom.male"] = "B007",
            ["restroom.female"] = "B008",
            ["restroom.unisex"] = "B009",
            ["restroom"] = "B010",
            ["restroom.wheelchair"] = "B011",
            ["restroom.male.wheelchair"] = "B011",
            ["restroom.female.wheelchair"] = "B011",
            ["restroom.unisex.wheelchair"] = "B011",
            ["restroom.family"] = "B011",
            ["restroom.transgender"] = "B009",
            ["restroom.transgender.wheelchair"] = "B011",
            ["accessible restroom"] = "B011",
            ["multipurpose restroom"] = "B011",
            ["smokingarea"] = "B015",
            ["mothersroom"] = "B016",
            ["firstaid"] = "B017",
            ["clinic"] = "B017",
            ["room"] = "B019",
            ["storage"] = "B019",
            ["serverroom"] = "B019",
            ["auditorium"] = "B019",
            ["classroom"] = "B019",
            ["conferenceroom"] = "B019",
            ["theater"] = "B019",
            ["shower"] = "B019",
            ["private"] = "B019",
            ["unspecified"] = "B019",
            ["opentobelow"] = "B020",
            ["stairs"] = "B021",
            ["steps"] = "B021",
            ["elevator"] = "B022",
            ["escalator"] = "B023",
            ["movingwalkway"] = "B024",
            ["ramp"] = "B025",
            ["slope"] = "B025",
            ["ramp_sta"] = "B025",
            ["nonpublic"] = "B026",
            ["structure"] = "B026",
            ["parking"] = "B027",
            ["road"] = "B027",
            ["platform"] = "B028",
            ["walkway"] = "B029",
            ["walkway_sta"] = "B029",
            ["concourse"] = "B029",
            ["lobby"] = "B029",
            ["terrace"] = "B029",
            ["footbridge"] = "B030",
            ["unenclosedarea"] = "B999",
            ["outdoors"] = "B999",
        };

    private static readonly IReadOnlyDictionary<string, string> FixtureCategoryToCCode =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["column"] = "C001",
            ["bench"] = "C002",
            ["reception"] = "C003",
            ["cubicle"] = "C004",
            ["rubbishbin"] = "C005",
            ["trashcan"] = "C005",
            ["furniture"] = "C006",
            ["kiosk"] = "C007",
            ["obstruction"] = "C008",
            ["vegetation"] = "C009",
            ["planting"] = "C009",
            ["wall"] = "C010",
            ["water"] = "C011",
            ["locker"] = "C012",
            ["vendingmachine"] = "C013",
            ["atm"] = "C014",
            ["stage"] = "C015",
            ["fence"] = "C016",
            ["twsi.hazard"] = "C017",
            ["twsi.guidance"] = "C018",
            ["twsi.crossing"] = "C019",
            ["platform.screen"] = "C101",
            ["platform.gate"] = "C101",
            ["platformdoor"] = "C101",
            ["ticket.vending"] = "C102",
            ["ticketmachine"] = "C102",
            ["ticket.machine"] = "C102",
            ["twsi.platform"] = "C103",
            ["ticketgate"] = "C104",
            ["baggage.carousel"] = "C201",
            ["checkin.kiosk"] = "C202",
            ["unspecified"] = "C999",
        };

    private static readonly AttributeDefinition[] SpaceAttributes =
    {
        new("id", ExportAttributeType.Text),
        new("category", ExportAttributeType.Text),
        new("floor_id", ExportAttributeType.Text),
        new("name", ExportAttributeType.Text),
        new("restricted", ExportAttributeType.Text),
        new("suite", ExportAttributeType.Text),
        new("nonpublic", ExportAttributeType.Text),
        new("toll", ExportAttributeType.Text),
        new("source", ExportAttributeType.Text),
        new("color2", ExportAttributeType.Text),
    };

    private static readonly AttributeDefinition[] FloorAttributes =
    {
        new("id", ExportAttributeType.Text),
        new("category", ExportAttributeType.Text),
        new("name", ExportAttributeType.Text),
        new("ordinal", ExportAttributeType.Integer),
        new("short_name", ExportAttributeType.Text),
        new("source", ExportAttributeType.Text),
    };

    private static readonly AttributeDefinition[] FixtureAttributes =
    {
        new("id", ExportAttributeType.Text),
        new("category", ExportAttributeType.Text),
        new("floor_id", ExportAttributeType.Text),
        new("source", ExportAttributeType.Text),
    };

    private static readonly AttributeDefinition[] OpeningAttributes =
    {
        new("id", ExportAttributeType.Text),
        new("floor_id", ExportAttributeType.Text),
        new("name", ExportAttributeType.Text),
        new("source", ExportAttributeType.Text),
    };

    private static readonly AttributeDefinition[] DrawingAttributes =
    {
        new("id", ExportAttributeType.Text),
        new("floor_id", ExportAttributeType.Text),
        new("source", ExportAttributeType.Text),
    };

    /// <summary>
    /// Maps an IMDF layer key (<c>unit</c>, <c>level</c>, <c>detail</c>, <c>opening</c>,
    /// <c>fixture</c>) to its legacy Japanese indoor-station shapefile layer name
    /// (<c>Space</c>, <c>Floor</c>, <c>Drawing</c>, <c>Opening</c>, <c>Fixture</c>).
    /// </summary>
    public static string LegacyLayerName(string layerName)
    {
        if (string.IsNullOrWhiteSpace(layerName))
        {
            return layerName;
        }

        return layerName.Trim().ToLowerInvariant() switch
        {
            "unit" or "space" => "Space",
            "level" or "floor" => "Floor",
            "detail" or "drawing" => "Drawing",
            "opening" => "Opening",
            "fixture" => "Fixture",
            _ => layerName.Trim(),
        };
    }

    /// <summary>
    /// Resolves the legacy MLIT/GSI floor file token (<c>1</c>, <c>5</c>, <c>B1</c>, <c>M2</c>)
    /// so output filenames follow <c>&lt;prefix&gt;_&lt;floor&gt;_Space.shp</c>. The Revit view
    /// name leads, because exports are named after the views they come from; the level name
    /// and then the level ordinal only fill in when the view name carries no floor token.
    /// </summary>
    public static string ResolveFloorToken(string? viewName, string? levelName, int? ordinal = null)
    {
        if (TryExtractFloorToken(viewName, out string token))
        {
            return token;
        }

        if (TryExtractFloorToken(levelName, out token))
        {
            return token;
        }

        if (ordinal.HasValue)
        {
            return ordinal.Value < 0
                ? $"B{Math.Abs(ordinal.Value).ToString(CultureInfo.InvariantCulture)}"
                : (ordinal.Value + 1).ToString(CultureInfo.InvariantCulture);
        }

        string fallback = !string.IsNullOrWhiteSpace(viewName)
            ? viewName!.Trim()
            : (levelName ?? string.Empty).Trim();
        return fallback.Length > 0 ? fallback : "1";
    }

    private static bool TryExtractFloorToken(string? text, out string token)
    {
        token = string.Empty;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        string value = text!.Trim();
        Match basementMatch = BasementJapanesePattern.Match(value);
        if (basementMatch.Success)
        {
            token = $"B{basementMatch.Groups[1].Value}";
            return true;
        }

        Match floorMatch = FloorCodePattern.Match(value);
        if (floorMatch.Success)
        {
            string prefix = floorMatch.Groups[1].Value.ToUpperInvariant();
            string digits = floorMatch.Groups[2].Value;
            token = $"{prefix}{digits}";
            return true;
        }

        if (GroundFloorPattern.IsMatch(value))
        {
            token = "1";
            return true;
        }

        Match bareMatch = BareBasementMezzaninePattern.Match(value);
        if (bareMatch.Success)
        {
            token = $"{bareMatch.Groups[1].Value.ToUpperInvariant()}{bareMatch.Groups[2].Value}";
            return true;
        }

        return false;
    }

    public static ExportLayer Convert(ExportLayer layer)
    {
        if (layer is null)
        {
            throw new ArgumentNullException(nameof(layer));
        }

        return LegacyLayerName(layer.Name) switch
        {
            "Space" => ConvertSpaceLayer(layer),
            "Floor" => ConvertFloorLayer(layer),
            "Fixture" => ConvertFixtureLayer(layer),
            "Opening" => ConvertOpeningLayer(layer),
            "Drawing" => ConvertDrawingLayer(layer),
            _ => layer,
        };
    }

    public static string ToSpaceCategoryCode(string? category)
    {
        string trimmed = (category ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return DefaultSpaceCode;
        }

        if (SpaceCodePattern.IsMatch(trimmed))
        {
            return trimmed.ToUpperInvariant();
        }

        return UnitCategoryToBCode.TryGetValue(trimmed, out string? code)
            ? code
            : DefaultSpaceCode;
    }

    public static string ToFixtureCategoryCode(string? category)
    {
        string trimmed = (category ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return DefaultFixtureCode;
        }

        if (FixtureCodePattern.IsMatch(trimmed))
        {
            return trimmed.ToUpperInvariant();
        }

        return FixtureCategoryToCCode.TryGetValue(trimmed, out string? code)
            ? code
            : DefaultFixtureCode;
    }

    /// <summary>
    /// Maps an IMDF unit category + B-code + paid-area flag to the classic Japanese
    /// <c>color2</c> label recognized by older station GDB symbologies (and by Kanizu's
    /// station recolor theme).
    /// </summary>
    public static string ToClassicColor2(string? category, string spaceCode, bool isPaidArea)
    {
        string normalized = (category ?? string.Empty).Trim().ToLowerInvariant();
        if (normalized == "road" || spaceCode == "B027")
        {
            return "濃鼠";
        }

        return spaceCode switch
        {
            "B007" or "B008" or "B009" or "B010" or "B011" or "B012" or "B013" or "B014" => "トイレ",
            "B001" or "B003" or "B005" or "B006" => isPaidArea ? "濃空" : "薄空",
            "B020" or "B021" or "B023" or "B024" => "白",
            "B028" => "薄紅",
            "B029" or "B025" or "B030" or "B031" => isPaidArea ? "黄" : "ラチ外白",
            _ => "薄鼠",
        };
    }

    private static ExportLayer ConvertSpaceLayer(ExportLayer source)
    {
        ExportLayer result = new("Space", source.GeometryType, SpaceAttributes);
        foreach (IExportFeature feature in source.Features)
        {
            string rawCategory = ReadText(feature.Attributes, "category");
            string spaceCode = ToSpaceCategoryCode(rawCategory);
            string restrict = ReadText(feature.Attributes, "restrict");
            string floorType = ReadText(feature.Attributes, "floor_type");
            bool isPaidArea = IsPaidArea(rawCategory, floorType);
            bool isRestricted = IsRestricted(restrict);
            bool isNonPublic = string.Equals(rawCategory, "nonpublic", StringComparison.OrdinalIgnoreCase)
                || string.Equals(spaceCode, "B026", StringComparison.OrdinalIgnoreCase);

            Dictionary<string, object?> attrs = new(StringComparer.Ordinal)
            {
                ["id"] = ReadText(feature.Attributes, "id"),
                ["category"] = spaceCode,
                ["floor_id"] = ReadText(feature.Attributes, "level_id"),
                ["name"] = ReadText(feature.Attributes, "name"),
                ["restricted"] = isRestricted ? "1" : "2",
                ["suite"] = string.Empty,
                ["nonpublic"] = isNonPublic ? "1" : "2",
                ["toll"] = isPaidArea ? "1" : "3",
                ["source"] = DefaultSourceCode,
                ["color2"] = ToClassicColor2(rawCategory, spaceCode, isPaidArea),
            };
            result.AddFeature(WithAttributes(feature, attrs));
        }

        return result;
    }

    private static ExportLayer ConvertFloorLayer(ExportLayer source)
    {
        ExportLayer result = new("Floor", source.GeometryType, FloorAttributes);
        foreach (IExportFeature feature in source.Features)
        {
            string name = FirstNonEmpty(
                ReadText(feature.Attributes, "level_name"),
                ReadText(feature.Attributes, "name"));
            string shortName = FirstNonEmpty(
                ReadText(feature.Attributes, "short_name"),
                ReadText(feature.Attributes, "gis_short_name"));
            int ordinal = ReadInt(feature.Attributes, "ordinal");

            Dictionary<string, object?> attrs = new(StringComparer.Ordinal)
            {
                ["id"] = ReadText(feature.Attributes, "id"),
                ["category"] = "1",
                ["name"] = name,
                ["ordinal"] = ordinal,
                ["short_name"] = shortName,
                ["source"] = DefaultSourceCode,
            };
            result.AddFeature(WithAttributes(feature, attrs));
        }

        return result;
    }

    private static ExportLayer ConvertFixtureLayer(ExportLayer source)
    {
        ExportLayer result = new("Fixture", source.GeometryType, FixtureAttributes);
        foreach (IExportFeature feature in source.Features)
        {
            string rawCategory = FirstNonEmpty(
                ReadText(feature.Attributes, "type"),
                ReadText(feature.Attributes, "category"));

            Dictionary<string, object?> attrs = new(StringComparer.Ordinal)
            {
                ["id"] = ReadText(feature.Attributes, "id"),
                ["category"] = ToFixtureCategoryCode(rawCategory),
                ["floor_id"] = ReadText(feature.Attributes, "level_id"),
                ["source"] = DefaultSourceCode,
            };
            result.AddFeature(WithAttributes(feature, attrs));
        }

        return result;
    }

    private static ExportLayer ConvertOpeningLayer(ExportLayer source)
    {
        ExportLayer result = new("Opening", source.GeometryType, OpeningAttributes);
        foreach (IExportFeature feature in source.Features)
        {
            Dictionary<string, object?> attrs = new(StringComparer.Ordinal)
            {
                ["id"] = ReadText(feature.Attributes, "id"),
                ["floor_id"] = ReadText(feature.Attributes, "level_id"),
                ["name"] = ReadText(feature.Attributes, "name"),
                ["source"] = DefaultSourceCode,
            };
            result.AddFeature(WithAttributes(feature, attrs));
        }

        return result;
    }

    private static ExportLayer ConvertDrawingLayer(ExportLayer source)
    {
        ExportLayer result = new("Drawing", source.GeometryType, DrawingAttributes);
        foreach (IExportFeature feature in source.Features)
        {
            Dictionary<string, object?> attrs = new(StringComparer.Ordinal)
            {
                ["id"] = ReadText(feature.Attributes, "id"),
                ["floor_id"] = ReadText(feature.Attributes, "level_id"),
                ["source"] = DefaultSourceCode,
            };
            result.AddFeature(WithAttributes(feature, attrs));
        }

        return result;
    }

    private static bool IsRestricted(string restrict)
    {
        return !string.IsNullOrWhiteSpace(restrict)
            && !string.Equals(restrict, "none", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(restrict, "false", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(restrict, "2", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsPaidArea(string rawCategory, string floorType)
    {
        string cat = rawCategory.Trim().ToLowerInvariant();
        string ft = floorType.Trim().ToLowerInvariant();
        return cat == "platform"
            || cat.EndsWith("_sta", StringComparison.Ordinal)
            || ft.Contains("paid")
            || ft.Contains("改札内")
            || ft.Contains("ラチ内");
    }

    private static IExportFeature WithAttributes(IExportFeature feature, IReadOnlyDictionary<string, object?> attributes)
    {
        return feature switch
        {
            ExportPolygon polygon => new ExportPolygon(polygon.Polygons, attributes),
            ExportLineString lineString => new ExportLineString(lineString.LineString, attributes),
            _ => throw new NotSupportedException($"Unsupported export feature type: {feature.GetType().Name}"),
        };
    }

    private static string ReadText(IReadOnlyDictionary<string, object?> attributes, string key)
    {
        if (attributes.TryGetValue(key, out object? value) && value != null)
        {
            return value.ToString()?.Trim() ?? string.Empty;
        }

        return string.Empty;
    }

    private static int ReadInt(IReadOnlyDictionary<string, object?> attributes, string key)
    {
        if (!attributes.TryGetValue(key, out object? value) || value == null)
        {
            return 0;
        }

        return value switch
        {
            int i => i,
            long l => (int)l,
            double d => (int)Math.Round(d),
            string s when int.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) => parsed,
            _ => 0,
        };
    }

    private static string FirstNonEmpty(string first, string second)
    {
        return !string.IsNullOrWhiteSpace(first) ? first : second;
    }
}
