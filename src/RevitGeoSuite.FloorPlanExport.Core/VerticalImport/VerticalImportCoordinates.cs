using System;
using System.Collections.Generic;
using RevitGeoSuite.FloorPlanExport.Core.Coordinates;

namespace RevitGeoSuite.FloorPlanExport.Core.VerticalImport;

/// <summary>
/// A planned 2D coordinate stored simultaneously in Project CRS metres (<c>EastingMeters</c>,
/// <c>NorthingMeters</c>) and Revit internal model feet (<c>XFeet</c>, <c>YFeet</c>).
/// </summary>
public readonly struct VerticalImportPoint2D
{
    public VerticalImportPoint2D(double eastingMeters, double northingMeters, double xFeet, double yFeet)
    {
        EastingMeters = eastingMeters;
        NorthingMeters = northingMeters;
        XFeet = xFeet;
        YFeet = yFeet;
    }

    public double EastingMeters { get; }

    public double NorthingMeters { get; }

    public double XFeet { get; }

    public double YFeet { get; }

    public double DistanceMetersTo(VerticalImportPoint2D other)
    {
        double dx = EastingMeters - other.EastingMeters;
        double dy = NorthingMeters - other.NorthingMeters;
        return Math.Sqrt((dx * dx) + (dy * dy));
    }

    public double DistanceFeetTo(VerticalImportPoint2D other)
    {
        double dx = XFeet - other.XFeet;
        double dy = YFeet - other.YFeet;
        return Math.Sqrt((dx * dx) + (dy * dy));
    }
}

/// <summary>
/// Georeferencing anchor converting Project CRS coordinates (metres) to Revit internal coordinates (feet).
/// Mirrors <c>PlateauImportReferenceContext</c> / <c>PlateauReferenceFrame</c> without depending on
/// <c>RevitGeoSuite.PlateauImport</c> or <c>Autodesk.Revit.*</c>.
/// </summary>
public sealed class VerticalImportReferenceFrame
{
    public const double FeetToMeters = 0.3048d;
    public const double MetersToFeet = 1.0d / FeetToMeters;

    /// <summary>Target projected CRS EPSG code (e.g. 6677 for JGD2011 Zone IX). Use 0 for unprojected local ENU metres.</summary>
    public int ProjectEpsg { get; set; }

    public double AnchorEastingMeters { get; set; }

    public double AnchorNorthingMeters { get; set; }

    public double AnchorElevationMeters { get; set; }

    public double AnchorXFeet { get; set; }

    public double AnchorYFeet { get; set; }

    public double AnchorZFeet { get; set; }

    public double SharedEastToLocalX { get; set; } = 1.0d;

    public double SharedEastToLocalY { get; set; }

    public double SharedNorthToLocalX { get; set; }

    public double SharedNorthToLocalY { get; set; } = 1.0d;

    /// <summary>Creates a local unprojected identity frame (1 m = 1 / 0.3048 ft, no rotation or offset).</summary>
    public static VerticalImportReferenceFrame LocalIdentity() => new();

    public (double XFeet, double YFeet) ToLocalFeet(double eastingMeters, double northingMeters)
    {
        double deltaEastFeet = (eastingMeters - AnchorEastingMeters) * MetersToFeet;
        double deltaNorthFeet = (northingMeters - AnchorNorthingMeters) * MetersToFeet;
        return (
            XFeet: AnchorXFeet + (deltaEastFeet * SharedEastToLocalX) + (deltaNorthFeet * SharedNorthToLocalX),
            YFeet: AnchorYFeet + (deltaEastFeet * SharedEastToLocalY) + (deltaNorthFeet * SharedNorthToLocalY));
    }

    public double ToLocalElevationFeet(double elevationMeters) =>
        AnchorZFeet + ((elevationMeters - AnchorElevationMeters) * MetersToFeet);

    public Vec2D SharedDirectionToLocalUnit(Vec2D sharedDirection)
    {
        Vec2D local = new(
            (sharedDirection.X * SharedEastToLocalX) + (sharedDirection.Y * SharedNorthToLocalX),
            (sharedDirection.X * SharedEastToLocalY) + (sharedDirection.Y * SharedNorthToLocalY));
        return local.Normalized();
    }
}

/// <summary>
/// Projects Kanizu <c>kanizu.vertical-circulation</c> v1 WGS84 and local ENU coordinates into the Revit
/// project CRS (metres) and Revit internal local frame (feet) to sub-millimetre accuracy.
/// </summary>
public sealed class VerticalImportCoordinateProjector
{
    private const double Wgs84SemiMajorMeters = 6378137.0d;
    private const double Wgs84InvFlattening = 298.257223563d;
    private const double Wgs84Flattening = 1.0d / Wgs84InvFlattening;
    private const double Wgs84EccentricitySq = Wgs84Flattening * (2.0d - Wgs84Flattening);
    private const double DegToRad = Math.PI / 180.0d;
    private const double RadToDeg = 180.0d / Math.PI;

    private readonly VerticalImportReferenceFrame _frame;
    private readonly Func<double, double, (double X, double Y)>? _wgs84ToProject;
    private readonly double _originX;
    private readonly double _originY;
    private readonly double _originZ;
    private readonly double _sinLon;
    private readonly double _cosLon;
    private readonly double _sinLat;
    private readonly double _cosLat;

    public VerticalImportCoordinateProjector(
        VerticalCirculationOrigin originWgs84,
        VerticalImportReferenceFrame? referenceFrame = null,
        Func<double, double, (double X, double Y)>? customWgs84ToProject = null)
    {
        OriginWgs84 = originWgs84 ?? throw new ArgumentNullException(nameof(originWgs84));
        _frame = referenceFrame ?? VerticalImportReferenceFrame.LocalIdentity();

        double latRad = originWgs84.Lat * DegToRad;
        double lonRad = originWgs84.Lon * DegToRad;
        _sinLat = Math.Sin(latRad);
        _cosLat = Math.Cos(latRad);
        _sinLon = Math.Sin(lonRad);
        _cosLon = Math.Cos(lonRad);

        double n0 = Wgs84SemiMajorMeters / Math.Sqrt(1.0d - (Wgs84EccentricitySq * _sinLat * _sinLat));
        _originX = (n0 + originWgs84.HeightMeters) * _cosLat * _cosLon;
        _originY = (n0 + originWgs84.HeightMeters) * _cosLat * _sinLon;
        _originZ = ((n0 * (1.0d - Wgs84EccentricitySq)) + originWgs84.HeightMeters) * _sinLat;

        if (customWgs84ToProject != null)
        {
            _wgs84ToProject = customWgs84ToProject;
        }
        else if (_frame.ProjectEpsg > 0)
        {
            (Func<double, double, (double X, double Y)> project, string? warning) =
                CoordinateSystemCatalog.CreateReprojector(4326, null, _frame.ProjectEpsg);
            _wgs84ToProject = project;
            ReprojectionWarning = warning;
        }
    }

    public VerticalCirculationOrigin OriginWgs84 { get; }

    public VerticalImportReferenceFrame ReferenceFrame => _frame;

    public string? ReprojectionWarning { get; }

    /// <summary>Converts an ENU offset (metres) relative to <see cref="OriginWgs84"/> into WGS84 <c>(lon, lat)</c> degrees.</summary>
    public Vec2D EnuToWgs84(Vec2D enuMeters)
    {
        double e = enuMeters.X;
        double n = enuMeters.Y;

        double x = _originX + (-_sinLon * e) + (-_sinLat * _cosLon * n);
        double y = _originY + (_cosLon * e) + (-_sinLat * _sinLon * n);
        double z = _originZ + (_cosLat * n);

        double p = Math.Sqrt((x * x) + (y * y));
        double lon = Math.Atan2(y, x);
        double lat = Math.Atan2(z, p * (1.0d - Wgs84EccentricitySq));

        for (int i = 0; i < 6; i++)
        {
            double sinL = Math.Sin(lat);
            double rn = Wgs84SemiMajorMeters / Math.Sqrt(1.0d - (Wgs84EccentricitySq * sinL * sinL));
            double nextLat = Math.Atan2(z + (Wgs84EccentricitySq * rn * sinL), p);
            if (Math.Abs(nextLat - lat) < 1e-13)
            {
                lat = nextLat;
                break;
            }

            lat = nextLat;
        }

        return new Vec2D(lon * RadToDeg, lat * RadToDeg);
    }

    /// <summary>Projects a WGS84 <c>(lon, lat)</c> point into Project CRS metres and Revit local feet.</summary>
    public VerticalImportPoint2D ProjectWgs84(Vec2D wgs84LonLat)
    {
        if (_wgs84ToProject is null)
        {
            // No projected CRS configured: convert back to approximate ENU around OriginWgs84.
            Vec2D enu = Wgs84ToEnu(wgs84LonLat);
            return FromProjectMeters(enu.X, enu.Y);
        }

        (double easting, double northing) = _wgs84ToProject(wgs84LonLat.X, wgs84LonLat.Y);
        return FromProjectMeters(easting, northing);
    }

    /// <summary>Projects a local ENU point (metres) into Project CRS metres and Revit local feet.</summary>
    public VerticalImportPoint2D ProjectEnu(Vec2D enuMeters)
    {
        if (_wgs84ToProject is null)
        {
            return FromProjectMeters(enuMeters.X, enuMeters.Y);
        }

        Vec2D wgs84 = EnuToWgs84(enuMeters);
        (double easting, double northing) = _wgs84ToProject(wgs84.X, wgs84.Y);
        return FromProjectMeters(easting, northing);
    }

    /// <summary>
    /// Projects a point that may have both WGS84 and local ENU coordinates, preferring WGS84 when a
    /// target projected CRS is configured and falling back to ENU otherwise.
    /// </summary>
    public VerticalImportPoint2D ProjectPreferWgs84(Vec2D enuMeters, Vec2D? wgs84LonLat)
    {
        if (_wgs84ToProject != null && wgs84LonLat.HasValue)
        {
            return ProjectWgs84(wgs84LonLat.Value);
        }

        return ProjectEnu(enuMeters);
    }

    /// <summary>Projects a polygon ring, preferring <paramref name="ringWgs84"/> when a projected CRS is active.</summary>
    public IReadOnlyList<VerticalImportPoint2D> ProjectRing(
        IReadOnlyList<Vec2D> ringXy,
        IReadOnlyList<Vec2D> ringWgs84)
    {
        bool useWgs84 = _wgs84ToProject != null && ringWgs84 != null && ringWgs84.Count >= 3;
        IReadOnlyList<Vec2D> source = useWgs84 ? ringWgs84! : (ringXy ?? Array.Empty<Vec2D>());
        List<VerticalImportPoint2D> result = new(source.Count);
        for (int i = 0; i < source.Count; i++)
        {
            result.Add(useWgs84 ? ProjectWgs84(source[i]) : ProjectEnu(source[i]));
        }

        return result;
    }

    /// <summary>
    /// Transforms a local ENU unit direction vector at <paramref name="anchorEnu"/> into the Revit local
    /// coordinate frame, accounting for both CRS meridian convergence and Project North / True North rotation.
    /// </summary>
    public Vec2D EnuDirectionToLocalUnit(Vec2D anchorEnu, Vec2D enuDirection)
    {
        Vec2D unit = enuDirection.Normalized();
        VerticalImportPoint2D p0 = ProjectEnu(anchorEnu);
        VerticalImportPoint2D p1 = ProjectEnu(anchorEnu + unit);
        Vec2D deltaLocal = new(p1.XFeet - p0.XFeet, p1.YFeet - p0.YFeet);
        return deltaLocal.Normalized();
    }

    /// <summary>
    /// Computes the CCW rotation angle (radians around +Z) that aligns a Revit family's local <c>+Y</c>
    /// axis with <paramref name="targetLocalYAxis"/>.
    /// </summary>
    public static double ComputeFamilyRotationRadiansForLocalY(Vec2D targetLocalYAxis)
    {
        Vec2D unit = targetLocalYAxis.Normalized();
        // Rotation by theta maps (0, 1) -> (-sin(theta), cos(theta)), so theta = atan2(-ux, uy).
        return NormalizeAngleRadians(Math.Atan2(-unit.X, unit.Y));
    }

    /// <summary>Computes the standard CCW yaw angle (radians from +X) of <paramref name="direction"/>.</summary>
    public static double ComputeYawRadians(Vec2D direction)
    {
        Vec2D unit = direction.Normalized();
        return NormalizeAngleRadians(Math.Atan2(unit.Y, unit.X));
    }

    public double ToLocalElevationFeet(double elevationMeters) =>
        _frame.ToLocalElevationFeet(elevationMeters);

    public VerticalImportPoint2D FromProjectMeters(double eastingMeters, double northingMeters)
    {
        (double xFeet, double yFeet) = _frame.ToLocalFeet(eastingMeters, northingMeters);
        return new VerticalImportPoint2D(eastingMeters, northingMeters, xFeet, yFeet);
    }

    private Vec2D Wgs84ToEnu(Vec2D wgs84LonLat)
    {
        double latRad = wgs84LonLat.Y * DegToRad;
        double lonRad = wgs84LonLat.X * DegToRad;
        double sinL = Math.Sin(latRad);
        double cosL = Math.Cos(latRad);
        double n = Wgs84SemiMajorMeters / Math.Sqrt(1.0d - (Wgs84EccentricitySq * sinL * sinL));
        double x = (n + OriginWgs84.HeightMeters) * cosL * Math.Cos(lonRad);
        double y = (n + OriginWgs84.HeightMeters) * cosL * Math.Sin(lonRad);
        double z = ((n * (1.0d - Wgs84EccentricitySq)) + OriginWgs84.HeightMeters) * sinL;

        double dx = x - _originX;
        double dy = y - _originY;
        double dz = z - _originZ;

        double east = (-_sinLon * dx) + (_cosLon * dy);
        double north = (-_sinLat * _cosLon * dx) + (-_sinLat * _sinLon * dy) + (_cosLat * dz);
        return new Vec2D(east, north);
    }

    private static double NormalizeAngleRadians(double angle)
    {
        while (angle <= -Math.PI)
        {
            angle += 2.0d * Math.PI;
        }

        while (angle > Math.PI)
        {
            angle -= 2.0d * Math.PI;
        }

        return Math.Abs(angle) < 1e-12 ? 0.0d : angle;
    }
}
