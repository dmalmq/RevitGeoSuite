using System;
using System.Collections.Generic;
using RevitGeoSuite.Verticals.Specs;

namespace RevitGeoSuite.Verticals.Attributes;

public enum VerticalUnitRole
{
    Flight = 0,
    Landing = 1,
    Combined = 2,
}

public enum VerticalFloorSide
{
    Lower = 0,
    Upper = 1,
    Middle = 2,
}

/// <summary>
/// Deterministic Shapefile-safe (&lt;= 10 character field names) attribute payload for vertical-circulation
/// unit features.
/// </summary>
public sealed class VerticalCirculationAttributes
{
    public const int MaxShapefileFieldNameLength = 10;

    public const string GroupField = "vc_group";
    public const string RoleField = "vc_role";
    public const string ShapeField = "vc_shape";
    public const string SideField = "vc_side";
    public const string AzimuthField = "vc_azimuth";
    public const string BaseElevationField = "vc_z0_m";
    public const string TopElevationField = "vc_z1_m";
    public const string RisersField = "vc_risers";
    public const string WidthField = "vc_width_m";

    public static readonly IReadOnlyList<string> CanonicalFieldNames = new[]
    {
        GroupField,
        RoleField,
        ShapeField,
        SideField,
        AzimuthField,
        BaseElevationField,
        TopElevationField,
        RisersField,
        WidthField,
    };

    public VerticalCirculationAttributes(
        string groupId,
        VerticalUnitRole role,
        StairKind shape,
        VerticalFloorSide side,
        double azimuthDegrees,
        double baseElevationMeters,
        double topElevationMeters,
        int riserCount,
        double widthMeters)
    {
        GroupId = groupId ?? throw new ArgumentNullException(nameof(groupId));
        Role = role;
        Shape = shape;
        Side = side;
        AzimuthDegrees = NormalizeAzimuth(azimuthDegrees);
        BaseElevationMeters = Math.Round(baseElevationMeters, 3, MidpointRounding.AwayFromZero);
        TopElevationMeters = Math.Round(topElevationMeters, 3, MidpointRounding.AwayFromZero);
        RiserCount = Math.Max(0, riserCount);
        WidthMeters = Math.Round(Math.Max(0d, widthMeters), 3, MidpointRounding.AwayFromZero);
    }

    public string GroupId { get; }

    public VerticalUnitRole Role { get; }

    public StairKind Shape { get; }

    public VerticalFloorSide Side { get; }

    /// <summary>Climb azimuth in degrees clockwise from +Y North in <c>[0, 360)</c>.</summary>
    public double AzimuthDegrees { get; }

    public double BaseElevationMeters { get; }

    public double TopElevationMeters { get; }

    public int RiserCount { get; }

    public double WidthMeters { get; }

    public string RoleCode => FormatRole(Role);

    public string ShapeCode => FormatShape(Shape);

    public string SideCode => FormatSide(Side);

    public VerticalCirculationAttributes WithOverrides(
        VerticalUnitRole? role = null,
        VerticalFloorSide? side = null,
        double? azimuthDegrees = null,
        double? baseElevationMeters = null,
        double? topElevationMeters = null,
        int? riserCount = null,
        double? widthMeters = null)
    {
        return new VerticalCirculationAttributes(
            GroupId,
            role ?? Role,
            Shape,
            side ?? Side,
            azimuthDegrees ?? AzimuthDegrees,
            baseElevationMeters ?? BaseElevationMeters,
            topElevationMeters ?? TopElevationMeters,
            riserCount ?? RiserCount,
            widthMeters ?? WidthMeters);
    }

    public IReadOnlyDictionary<string, object> ToFieldDictionary()
    {
        return new Dictionary<string, object>(9, StringComparer.Ordinal)
        {
            [GroupField] = GroupId,
            [RoleField] = RoleCode,
            [ShapeField] = ShapeCode,
            [SideField] = SideCode,
            [AzimuthField] = AzimuthDegrees,
            [BaseElevationField] = BaseElevationMeters,
            [TopElevationField] = TopElevationMeters,
            [RisersField] = RiserCount,
            [WidthField] = WidthMeters,
        };
    }

    public static string FormatRole(VerticalUnitRole role)
    {
        switch (role)
        {
            case VerticalUnitRole.Flight:
                return "flight";
            case VerticalUnitRole.Landing:
                return "landing";
            case VerticalUnitRole.Combined:
                return "combined";
            default:
                return "combined";
        }
    }

    public static string FormatShape(StairKind shape)
    {
        switch (shape)
        {
            case StairKind.Straight:
                return "straight";
            case StairKind.L:
                return "l";
            case StairKind.U:
                return "u";
            case StairKind.T:
                return "t";
            case StairKind.Assembly:
                return "assembly";
            case StairKind.Irregular:
            default:
                return "irregular";
        }
    }

    public static string FormatSide(VerticalFloorSide side)
    {
        switch (side)
        {
            case VerticalFloorSide.Lower:
                return "lower";
            case VerticalFloorSide.Upper:
                return "upper";
            case VerticalFloorSide.Middle:
                return "middle";
            default:
                return "lower";
        }
    }

    /// <summary>
    /// Computes GIS compass azimuth in degrees clockwise from +Y North (<c>0° = +Y</c>, <c>90° = +X</c>,
    /// <c>180° = -Y</c>, <c>270° = -X</c>) normalized into <c>[0, 360)</c>.
    /// </summary>
    public static double ComputeAzimuthDegrees(double dx, double dy)
    {
        if (Math.Abs(dx) <= 1e-12d && Math.Abs(dy) <= 1e-12d)
        {
            return 0d;
        }

        double raw = Math.Atan2(dx, dy) * (180d / Math.PI);
        return NormalizeAzimuth(raw);
    }

    public static double NormalizeAzimuth(double degrees)
    {
        if (double.IsNaN(degrees) || double.IsInfinity(degrees))
        {
            return 0d;
        }

        double mod = degrees % 360d;
        if (mod < 0d)
        {
            mod += 360d;
        }

        double rounded = Math.Round(mod, 2, MidpointRounding.AwayFromZero);
        return rounded >= 360d ? 0d : rounded;
    }
}
