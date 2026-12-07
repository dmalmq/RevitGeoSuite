using System;
using System.Collections.Generic;
using RevitGeoSuite.Verticals.Escalators;
using RevitGeoSuite.Verticals.Projection;
using RevitGeoSuite.Verticals.Specs;
using RevitGeoSuite.Verticals.Topology;

namespace RevitGeoSuite.Verticals.Attributes;

/// <summary>
/// Canonical export-only Shapefile-safe (&lt;= 10-character DBF field names) <c>vc_*</c> attributes
/// matching Kanizu's <c>VERTICAL_FIELDS</c> contract 1:1 across GeoPackage, GeoJSON, and Shapefile outputs.
/// </summary>
public sealed class VerticalCirculationExportAttributes
{
    public const string RoleStairRun = "stair_run";
    public const string RoleStairLanding = "stair_landing";
    public const string RoleEscalator = "escalator";
    public const string RoleMovingWalkway = "moving_walkway";
    public const string RoleMouthEntry = "mouth_entry";
    public const string RoleMouthExit = "mouth_exit";
    public const string RoleBreakLine = "break_line";

    public const string ShapeStraight = "Straight";
    public const string ShapeL = "L";
    public const string ShapeU = "U";
    public const string ShapeT = "T";
    public const string ShapeAssembly = "Assembly";
    public const string ShapeIrregular = "Irregular";
    public const string ShapeLinear = "Linear";

    public const string SideLower = "lower";
    public const string SideUpper = "upper";
    public const string SideBoth = "both";
    public const string SideLevel = "level";

    public static readonly IReadOnlyList<string> FieldNames = VerticalCirculationAttributes.CanonicalFieldNames;

    public VerticalCirculationExportAttributes(
        string groupId,
        string role,
        string shape,
        string side,
        double azimuthDegrees,
        double baseElevationMeters,
        double topElevationMeters,
        int? riserCount,
        double widthMeters)
    {
        GroupId = string.IsNullOrWhiteSpace(groupId)
            ? throw new ArgumentException("GroupId is required.", nameof(groupId))
            : groupId.Trim();
        Role = string.IsNullOrWhiteSpace(role)
            ? throw new ArgumentException("Role is required.", nameof(role))
            : role.Trim();
        Shape = string.IsNullOrWhiteSpace(shape)
            ? throw new ArgumentException("Shape is required.", nameof(shape))
            : shape.Trim();
        Side = string.IsNullOrWhiteSpace(side)
            ? throw new ArgumentException("Side is required.", nameof(side))
            : side.Trim();
        AzimuthDegrees = VerticalCirculationAttributes.NormalizeAzimuth(azimuthDegrees);
        BaseElevationMeters = CleanMeters(baseElevationMeters);
        TopElevationMeters = CleanMeters(topElevationMeters);
        RiserCount = riserCount.HasValue ? Math.Max(0, riserCount.Value) : (int?)null;
        WidthMeters = CleanMeters(Math.Max(0d, widthMeters));
    }

    /// <summary>Stable vertical group/assembly key shared across lower and upper projections (<c>vc_group</c>).</summary>
    public string GroupId { get; }

    /// <summary>Lowercase snake_case element role (<c>vc_role</c>).</summary>
    public string Role { get; }

    /// <summary>1:1 <see cref="StairKind"/> name or <c>"Linear"</c> for moving circulation (<c>vc_shape</c>).</summary>
    public string Shape { get; }

    /// <summary>Projected floor side: <c>"lower"</c>, <c>"upper"</c>, <c>"both"</c>, or <c>"level"</c> (<c>vc_side</c>).</summary>
    public string Side { get; }

    /// <summary>Climb/travel azimuth in degrees <c>[0, 360)</c> clockwise from projected grid north (<c>vc_azimuth</c>).</summary>
    public double AzimuthDegrees { get; }

    /// <summary>Lower landing elevation in metres (<c>vc_z0_m</c>).</summary>
    public double BaseElevationMeters { get; }

    /// <summary>Upper landing elevation in metres (<c>vc_z1_m</c>).</summary>
    public double TopElevationMeters { get; }

    /// <summary>Integer riser count for stairs; <c>null</c> for escalators and moving walkways (<c>vc_risers</c>).</summary>
    public int? RiserCount { get; }

    /// <summary>Clear tread/step width in metres (<c>vc_width_m</c>).</summary>
    public double WidthMeters { get; }

    public VerticalCirculationExportAttributes WithRole(string role, double? widthMeters = null)
    {
        return new VerticalCirculationExportAttributes(
            GroupId,
            role,
            Shape,
            Side,
            AzimuthDegrees,
            BaseElevationMeters,
            TopElevationMeters,
            RiserCount,
            widthMeters ?? WidthMeters);
    }

    public VerticalCirculationExportAttributes WithGroupId(string groupId)
    {
        return new VerticalCirculationExportAttributes(
            groupId,
            Role,
            Shape,
            Side,
            AzimuthDegrees,
            BaseElevationMeters,
            TopElevationMeters,
            RiserCount,
            WidthMeters);
    }

    /// <summary>
    /// Converts this attribute set into a dictionary keyed by the 9 Shapefile-safe <c>vc_*</c> field names.
    /// When <paramref name="includeNullFields"/> is <c>false</c>, null fields (such as <c>vc_risers</c> on
    /// escalators and moving walkways) are omitted from the dictionary.
    /// </summary>
    public IReadOnlyDictionary<string, object?> ToAttributeDictionary(bool includeNullFields = false)
    {
        Dictionary<string, object?> dict = new Dictionary<string, object?>(9, StringComparer.Ordinal)
        {
            [VerticalCirculationAttributes.GroupField] = GroupId,
            [VerticalCirculationAttributes.RoleField] = Role,
            [VerticalCirculationAttributes.ShapeField] = Shape,
            [VerticalCirculationAttributes.SideField] = Side,
            [VerticalCirculationAttributes.AzimuthField] = AzimuthDegrees,
            [VerticalCirculationAttributes.BaseElevationField] = BaseElevationMeters,
            [VerticalCirculationAttributes.TopElevationField] = TopElevationMeters,
            [VerticalCirculationAttributes.WidthField] = WidthMeters,
        };

        if (RiserCount.HasValue || includeNullFields)
        {
            dict[VerticalCirculationAttributes.RisersField] = RiserCount;
        }

        return dict;
    }

    /// <summary>
    /// Writes all 9 <c>vc_*</c> fields onto <paramref name="target"/>, storing <c>null</c> for
    /// <c>vc_risers</c> on escalators and moving walkways so GeoPackage writes SQL NULL cleanly.
    /// </summary>
    public void ApplyTo(IDictionary<string, object?> target)
    {
        if (target is null)
        {
            throw new ArgumentNullException(nameof(target));
        }

        target[VerticalCirculationAttributes.GroupField] = GroupId;
        target[VerticalCirculationAttributes.RoleField] = Role;
        target[VerticalCirculationAttributes.ShapeField] = Shape;
        target[VerticalCirculationAttributes.SideField] = Side;
        target[VerticalCirculationAttributes.AzimuthField] = AzimuthDegrees;
        target[VerticalCirculationAttributes.BaseElevationField] = BaseElevationMeters;
        target[VerticalCirculationAttributes.TopElevationField] = TopElevationMeters;
        target[VerticalCirculationAttributes.RisersField] = RiserCount;
        target[VerticalCirculationAttributes.WidthField] = WidthMeters;
    }

    public static string FormatStairKind(StairKind kind)
    {
        switch (kind)
        {
            case StairKind.Straight:
                return ShapeStraight;
            case StairKind.L:
                return ShapeL;
            case StairKind.U:
                return ShapeU;
            case StairKind.T:
                return ShapeT;
            case StairKind.Assembly:
                return ShapeAssembly;
            case StairKind.Irregular:
            default:
                return ShapeIrregular;
        }
    }

    public static string FormatStairRole(VerticalUnitRole role)
    {
        switch (role)
        {
            case VerticalUnitRole.Landing:
                return RoleStairLanding;
            case VerticalUnitRole.Flight:
            case VerticalUnitRole.Combined:
            default:
                return RoleStairRun;
        }
    }

    public static string FormatStairSide(VerticalFloorSide side)
    {
        switch (side)
        {
            case VerticalFloorSide.Lower:
                return SideLower;
            case VerticalFloorSide.Upper:
                return SideUpper;
            case VerticalFloorSide.Middle:
                return SideBoth;
            default:
                return SideLower;
        }
    }

    public static string FormatMouthRole(MouthRole role)
    {
        return role == MouthRole.Exit ? RoleMouthExit : RoleMouthEntry;
    }

    public static VerticalCirculationExportAttributes FromStairAttributes(
        VerticalCirculationAttributes attributes,
        string? groupIdOverride = null,
        string? sideOverride = null)
    {
        if (attributes is null)
        {
            throw new ArgumentNullException(nameof(attributes));
        }

        return new VerticalCirculationExportAttributes(
            groupId: string.IsNullOrWhiteSpace(groupIdOverride) ? attributes.GroupId : groupIdOverride!,
            role: FormatStairRole(attributes.Role),
            shape: FormatStairKind(attributes.Shape),
            side: string.IsNullOrWhiteSpace(sideOverride) ? FormatStairSide(attributes.Side) : sideOverride!,
            azimuthDegrees: attributes.AzimuthDegrees,
            baseElevationMeters: attributes.BaseElevationMeters,
            topElevationMeters: attributes.TopElevationMeters,
            riserCount: attributes.RiserCount,
            widthMeters: attributes.WidthMeters);
    }

    public static VerticalCirculationExportAttributes? FromStairProjection(
        StairFloorProjection projection,
        string? groupIdOverride = null,
        string? sideOverride = null)
    {
        if (projection is null || projection.Units.Count == 0)
        {
            return null;
        }

        // Prefer combined or flight unit attributes so riser count and azimuth reflect the full flight.
        ProjectedStairUnit primary = projection.Units[0];
        for (int i = 0; i < projection.Units.Count; i++)
        {
            ProjectedStairUnit candidate = projection.Units[i];
            if (candidate.Role == VerticalUnitRole.Combined)
            {
                primary = candidate;
                break;
            }

            if (candidate.Role == VerticalUnitRole.Flight && primary.Role == VerticalUnitRole.Landing)
            {
                primary = candidate;
            }
        }

        bool hasLower = false;
        bool hasUpper = false;
        for (int i = 0; i < projection.Units.Count; i++)
        {
            if (projection.Units[i].Side == VerticalFloorSide.Lower)
            {
                hasLower = true;
            }
            else if (projection.Units[i].Side == VerticalFloorSide.Upper)
            {
                hasUpper = true;
            }
            else if (projection.Units[i].Side == VerticalFloorSide.Middle)
            {
                hasLower = true;
                hasUpper = true;
            }
        }

        string effectiveSide = !string.IsNullOrWhiteSpace(sideOverride)
            ? sideOverride!
            : (hasLower && hasUpper ? SideBoth : FormatStairSide(primary.Side));

        return FromStairAttributes(primary.Attributes, groupIdOverride, effectiveSide);
    }

    public static VerticalCirculationExportAttributes FromEscalatorProjection(
        EscalatorEnvelopeResult envelope,
        EscalatorFloorProjection projection,
        string? groupIdOverride = null)
    {
        if (envelope is null)
        {
            throw new ArgumentNullException(nameof(envelope));
        }

        if (projection is null)
        {
            throw new ArgumentNullException(nameof(projection));
        }

        string groupId = string.IsNullOrWhiteSpace(groupIdOverride) ? envelope.ElementKey : groupIdOverride!;
        string role = envelope.Kind == MovingCirculationKind.MovingWalkway || projection.IsSingleFloorMovingWalkway
            ? RoleMovingWalkway
            : RoleEscalator;

        string side;
        if (projection.IsSingleFloorMovingWalkway)
        {
            side = SideLevel;
        }
        else if (projection.IsLowerFloor && projection.IsUpperFloor)
        {
            side = SideBoth;
        }
        else if (projection.IsUpperFloor)
        {
            side = SideUpper;
        }
        else
        {
            side = SideLower;
        }

        double azimuth = 0d;
        double widthMeters = 0d;
        if (envelope.Obb != null)
        {
            // Longitudinal axis points from bottom comb to top comb (climb direction).
            // For an explicit "down" running escalator, keep climb azimuth consistent with physical rise
            // unless it is a flat moving walkway whose travel direction is along LongitudinalAxis.
            double dx = envelope.Obb.LongitudinalAxis.X;
            double dy = envelope.Obb.LongitudinalAxis.Y;
            if (projection.IsSingleFloorMovingWalkway &&
                string.Equals(projection.Direction ?? envelope.Direction, "down", StringComparison.OrdinalIgnoreCase))
            {
                dx = -dx;
                dy = -dy;
            }

            azimuth = VerticalCirculationAttributes.ComputeAzimuthDegrees(dx, dy);
            widthMeters = envelope.Obb.WidthMeters;
        }

        return new VerticalCirculationExportAttributes(
            groupId: groupId,
            role: role,
            shape: ShapeLinear,
            side: side,
            azimuthDegrees: azimuth,
            baseElevationMeters: envelope.BaseElevationMeters,
            topElevationMeters: envelope.TopElevationMeters,
            riserCount: null,
            widthMeters: widthMeters);
    }

    public static VerticalCirculationExportAttributes ForMouthOpening(
        VerticalCirculationExportAttributes parentAttributes,
        MouthRole mouthRole,
        double? mouthWidthMeters = null)
    {
        if (parentAttributes is null)
        {
            throw new ArgumentNullException(nameof(parentAttributes));
        }

        return parentAttributes.WithRole(FormatMouthRole(mouthRole), mouthWidthMeters);
    }

    public static VerticalCirculationExportAttributes ForBreakLine(
        VerticalCirculationExportAttributes parentAttributes)
    {
        if (parentAttributes is null)
        {
            throw new ArgumentNullException(nameof(parentAttributes));
        }

        return parentAttributes.WithRole(RoleBreakLine);
    }

    private static double CleanMeters(double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            return 0d;
        }

        double rounded = Math.Round(value, 3, MidpointRounding.AwayFromZero);
        return rounded == 0d ? 0d : rounded;
    }
}
