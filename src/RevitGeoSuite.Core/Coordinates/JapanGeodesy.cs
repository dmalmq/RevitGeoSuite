using System;
using System.Collections.Generic;
using System.Linq;

namespace RevitGeoSuite.Core.Coordinates;

/// <summary>
/// Explicit Japanese vertical datum EPSG codes distinguishing pre-April 2025 leveling-based
/// JGD2011 (vertical) height from geoid-based JGD2024 (vertical) height.
/// </summary>
public static class JapanVerticalDatums
{
    /// <summary>JGD2011 (vertical) height — leveling-based Tokyo Peil / GSIGEO2011.</summary>
    public const int Jgd2011Epsg = 6695;

    /// <summary>JGD2024 (vertical) height — geoid-based Tokyo Peil / JPGEO2024 (effective April 1, 2025).</summary>
    public const int Jgd2024Epsg = 11317;

    public static bool IsKnownJapaneseVerticalDatum(int? epsgCode) =>
        epsgCode == Jgd2011Epsg || epsgCode == Jgd2024Epsg;

    public static string Describe(int? epsgCode) => epsgCode switch
    {
        Jgd2011Epsg => "EPSG:6695 (JGD2011 vertical / GSIGEO2011)",
        Jgd2024Epsg => "EPSG:11317 (JGD2024 vertical / JPGEO2024)",
        int other when other > 0 => $"EPSG:{other}",
        _ => "Unspecified"
    };
}

/// <summary>
/// Whether Revit's shared-coordinate "True North" aligns to projected Zone Grid North
/// (<c>DeltaGamma = 0</c>) or geodetic/astronomic True North (<c>DeltaGamma = gamma</c>).
/// </summary>
public enum NorthReference
{
    GridNorth = 0,
    TrueNorth = 1
}

public static class NorthReferenceExtensions
{
    public const string GridNorthContractValue = "gridNorth";
    public const string TrueNorthContractValue = "trueNorth";

    public static string ToContractString(this NorthReference reference) => reference switch
    {
        NorthReference.GridNorth => GridNorthContractValue,
        NorthReference.TrueNorth => TrueNorthContractValue,
        _ => throw new ArgumentOutOfRangeException(nameof(reference), reference, "Unsupported north reference.")
    };

    public static bool TryParse(string? value, out NorthReference reference)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            string normalized = value!.Trim();
            if (string.Equals(normalized, "gridNorth", StringComparison.OrdinalIgnoreCase)
                || string.Equals(normalized, "grid_north", StringComparison.OrdinalIgnoreCase))
            {
                reference = NorthReference.GridNorth;
                return true;
            }

            if (string.Equals(normalized, "trueNorth", StringComparison.OrdinalIgnoreCase)
                || string.Equals(normalized, "true_north", StringComparison.OrdinalIgnoreCase))
            {
                reference = NorthReference.TrueNorth;
                return true;
            }
        }

        reference = default;
        return false;
    }
}

/// <summary>
/// A point in Japan Plane Rectangular CS (JGD2011 / JGD2024) following GSI's axis convention
/// (<c>X = North</c>, <c>Y = East</c>) paired with Tokyo Peil (T.P.) orthometric elevation in metres.
/// </summary>
public readonly struct JgdPlanePoint : IEquatable<JgdPlanePoint>
{
    public JgdPlanePoint(double xNorthMeters, double yEastMeters, double elevationTpMeters)
    {
        XNorthMeters = xNorthMeters;
        YEastMeters = yEastMeters;
        ElevationTpMeters = elevationTpMeters;
    }

    /// <summary>Northing in metres (GSI X axis).</summary>
    public double XNorthMeters { get; }

    /// <summary>Easting in metres (GSI Y axis).</summary>
    public double YEastMeters { get; }

    /// <summary>Orthometric elevation above Tokyo Peil (T.P.) in metres.</summary>
    public double ElevationTpMeters { get; }

    /// <summary>GIS-order alias for <see cref="YEastMeters"/>.</summary>
    public double EastingMeters => YEastMeters;

    /// <summary>GIS-order alias for <see cref="XNorthMeters"/>.</summary>
    public double NorthingMeters => XNorthMeters;

    public bool Equals(JgdPlanePoint other) =>
        XNorthMeters.Equals(other.XNorthMeters)
        && YEastMeters.Equals(other.YEastMeters)
        && ElevationTpMeters.Equals(other.ElevationTpMeters);

    public override bool Equals(object? obj) => obj is JgdPlanePoint other && Equals(other);

    public override int GetHashCode()
    {
        unchecked
        {
            int hash = XNorthMeters.GetHashCode();
            hash = (hash * 397) ^ YEastMeters.GetHashCode();
            hash = (hash * 397) ^ ElevationTpMeters.GetHashCode();
            return hash;
        }
    }

    public override string ToString() =>
        $"X(N)={XNorthMeters:F4} m, Y(E)={YEastMeters:F4} m, Z(T.P.)={ElevationTpMeters:F4} m";
}

/// <summary>
/// Computed Combined Scale Factor (CSF) and meridian convergence summary for a Japan Plane
/// Rectangular zone control point.
/// </summary>
public sealed class JapanGridScaleResult
{
    public int ZoneEpsg { get; set; }

    public double CentralMeridianDegrees { get; set; }

    public double GaussianRadiusMeters { get; set; }

    public double GridScaleFactor { get; set; }

    public double ElevationScaleFactor { get; set; }

    public double CombinedScaleFactor { get; set; }

    /// <summary>Meridian convergence <c>gamma = (lon - lon0) * sin(lat)</c> in radians.</summary>
    public double MeridianConvergenceRadians { get; set; }

    /// <summary>Meridian convergence in arcminutes.</summary>
    public double MeridianConvergenceArcMinutes => MeridianConvergenceRadians * (180.0d / Math.PI) * 60.0d;

    /// <summary>Scale deviation from unity in parts per million: <c>(CSF - 1) * 1e6</c>.</summary>
    public double ScaleDriftPpm => (CombinedScaleFactor - 1.0d) * 1_000_000.0d;

    /// <summary>Signed horizontal scale drift across a 400 m station span in millimetres.</summary>
    public double ScaleDriftMmPer400m => (CombinedScaleFactor - 1.0d) * 400_000.0d;

    /// <summary>Lateral rotational drift across a 400 m span in millimetres if True North is mistaken for Grid North.</summary>
    public double ConvergenceDriftMmPer400m => Math.Abs(Math.Sin(MeridianConvergenceRadians)) * 400_000.0d;
}

/// <summary>
/// Pure double-precision GRS80 geodesy math for Japan Plane Rectangular CS Zones I-XIX
/// (<c>EPSG:6669..=6687</c>): Combined Scale Factor (<c>CSF = k_grid * k_elev</c>), meridian
/// convergence (<c>gamma</c>), control-anchored <c>GroundToGrid</c> transformation with Japan
/// (<c>X = North, Y = East</c>) axis transposition, and exact international feet-to-metres conversion.
/// </summary>
public static class JapanGeodesyMath
{
    /// <summary>Exact international foot in metres (DO NOT use US Survey Foot 1200/3937).</summary>
    public const double InternationalFeetToMeters = 0.3048d;

    /// <summary>GRS80 semi-major axis <c>a</c> in metres (shared by JGD2011 and JGD2024).</summary>
    public const double Grs80SemiMajorAxisMeters = 6378137.0d;

    /// <summary>GRS80 flattening <c>f</c>.</summary>
    public const double Grs80Flattening = 1.0d / 298.257222101d;

    /// <summary>GRS80 first eccentricity squared <c>e^2 = 2f - f^2</c>.</summary>
    public const double Grs80FirstEccentricitySquared = (2.0d * Grs80Flattening) - (Grs80Flattening * Grs80Flattening);

    /// <summary>Japan Plane Rectangular CS central meridian scale factor <c>m_0</c>.</summary>
    public const double JapanPlaneCentralScaleFactor = 0.9999d;

    public const int FirstJapanPlaneZoneEpsg = 6669;
    public const int LastJapanPlaneZoneEpsg = 6687;

    private static readonly IReadOnlyDictionary<int, double> CentralMeridianByEpsg =
        JapanCrsPresets.CreateDefinitions().ToDictionary(def => def.EpsgCode, def => def.CentralMeridian);

    public static double FeetToMeters(double feet) => feet * InternationalFeetToMeters;

    public static double MetersToFeet(double meters) => meters / InternationalFeetToMeters;

    public static bool IsJapanPlaneRectangularEpsg(int epsgCode) =>
        epsgCode >= FirstJapanPlaneZoneEpsg && epsgCode <= LastJapanPlaneZoneEpsg;

    public static bool TryGetZoneCentralMeridianDegrees(int epsgCode, out double centralMeridianDegrees) =>
        CentralMeridianByEpsg.TryGetValue(epsgCode, out centralMeridianDegrees);

    public static double GetZoneCentralMeridianDegrees(int epsgCode)
    {
        if (!TryGetZoneCentralMeridianDegrees(epsgCode, out double centralMeridianDegrees))
        {
            throw new ArgumentOutOfRangeException(
                nameof(epsgCode),
                epsgCode,
                $"EPSG:{epsgCode} is not a Japan Plane Rectangular zone (expected EPSG:{FirstJapanPlaneZoneEpsg}-{LastJapanPlaneZoneEpsg}).");
        }

        return centralMeridianDegrees;
    }

    /// <summary>
    /// Computes the Gaussian mean radius of curvature <c>R(phi) = a * sqrt(1 - e^2) / (1 - e^2 * sin^2(phi))</c>
    /// on the GRS80 ellipsoid in metres.
    /// </summary>
    public static double ComputeGaussianRadiusMeters(double latitudeDegrees)
    {
        RequireFinite(latitudeDegrees, nameof(latitudeDegrees));
        if (latitudeDegrees < -90.0d || latitudeDegrees > 90.0d)
        {
            throw new ArgumentOutOfRangeException(nameof(latitudeDegrees), latitudeDegrees, "Latitude must be between -90 and +90 degrees.");
        }

        double latRad = latitudeDegrees * (Math.PI / 180.0d);
        double sinLat = Math.Sin(latRad);
        double denom = 1.0d - (Grs80FirstEccentricitySquared * sinLat * sinLat);
        return Grs80SemiMajorAxisMeters * Math.Sqrt(1.0d - Grs80FirstEccentricitySquared) / denom;
    }

    /// <summary>
    /// Computes the Transverse Mercator grid scale factor <c>k_grid</c> for Japan Plane Rectangular CS
    /// (<c>m_0 = 0.9999</c>) at the given latitude and projected Easting <c>Y</c> (metres from central meridian).
    /// </summary>
    public static double ComputeGridScaleFactor(double latitudeDegrees, double eastingYMeters)
    {
        RequireFinite(eastingYMeters, nameof(eastingYMeters));
        double gaussianR = ComputeGaussianRadiusMeters(latitudeDegrees);
        double ratio = eastingYMeters / (gaussianR * JapanPlaneCentralScaleFactor);
        double ratioSq = ratio * ratio;
        return JapanPlaneCentralScaleFactor * (1.0d + (ratioSq * 0.5d) + ((ratioSq * ratioSq) / 24.0d));
    }

    /// <summary>
    /// Computes the elevation reduction factor <c>k_elev = R / (R + H_TP + N_geoid)</c> on GRS80.
    /// </summary>
    public static double ComputeElevationScaleFactor(double latitudeDegrees, double heightTpMeters, double geoidHeightMeters)
    {
        RequireFinite(heightTpMeters, nameof(heightTpMeters));
        RequireFinite(geoidHeightMeters, nameof(geoidHeightMeters));
        double gaussianR = ComputeGaussianRadiusMeters(latitudeDegrees);
        double ellipsoidalHeight = heightTpMeters + geoidHeightMeters;
        double denominator = gaussianR + ellipsoidalHeight;
        if (denominator <= 0.0d)
        {
            throw new ArgumentOutOfRangeException(nameof(heightTpMeters), "Ellipsoidal radius R + H_TP + N_geoid must be positive.");
        }

        return gaussianR / denominator;
    }

    /// <summary>
    /// Computes the Combined Scale Factor <c>CSF = k_grid * k_elev</c> on GRS80 for Japan Plane Rectangular CS.
    /// </summary>
    public static double ComputeCombinedScaleFactor(
        double latitudeDegrees,
        double eastingYMeters,
        double heightTpMeters,
        double geoidHeightMeters)
    {
        double kGrid = ComputeGridScaleFactor(latitudeDegrees, eastingYMeters);
        double kElev = ComputeElevationScaleFactor(latitudeDegrees, heightTpMeters, geoidHeightMeters);
        return kGrid * kElev;
    }

    /// <summary>
    /// Computes meridian convergence <c>gamma = (lon - lon0) * sin(lat)</c> in radians for a Japan
    /// Plane Rectangular zone (<c>EPSG:6669..=6687</c>).
    /// </summary>
    public static double ComputeMeridianConvergenceRadians(
        double latitudeDegrees,
        double longitudeDegrees,
        int zoneEpsg)
    {
        double centralMeridianDegrees = GetZoneCentralMeridianDegrees(zoneEpsg);
        return ComputeMeridianConvergenceRadiansForMeridian(latitudeDegrees, longitudeDegrees, centralMeridianDegrees);
    }

    /// <summary>
    /// Computes meridian convergence <c>gamma = (lon - lon0) * sin(lat)</c> in radians relative to
    /// an explicit central meridian <paramref name="centralMeridianDegrees"/>.
    /// </summary>
    public static double ComputeMeridianConvergenceRadiansForMeridian(
        double latitudeDegrees,
        double longitudeDegrees,
        double centralMeridianDegrees)
    {
        RequireFinite(latitudeDegrees, nameof(latitudeDegrees));
        if (latitudeDegrees < -90.0d || latitudeDegrees > 90.0d)
        {
            throw new ArgumentOutOfRangeException(nameof(latitudeDegrees), latitudeDegrees, "Latitude must be between -90 and +90 degrees.");
        }

        RequireFinite(longitudeDegrees, nameof(longitudeDegrees));
        RequireFinite(centralMeridianDegrees, nameof(centralMeridianDegrees));

        double latRad = latitudeDegrees * (Math.PI / 180.0d);
        double deltaLonRad = (longitudeDegrees - centralMeridianDegrees) * (Math.PI / 180.0d);
        return deltaLonRad * Math.Sin(latRad);
    }

    /// <summary>
    /// Evaluates the full CSF and meridian convergence diagnostics for a station control point
    /// in one of the 19 Japan Plane Rectangular zones (<c>EPSG:6669..=6687</c>).
    /// </summary>
    public static JapanGridScaleResult Evaluate(
        int zoneEpsg,
        double latitudeDegrees,
        double longitudeDegrees,
        double eastingYMeters,
        double heightTpMeters,
        double geoidHeightMeters)
    {
        double centralMeridianDegrees = GetZoneCentralMeridianDegrees(zoneEpsg);
        double gaussianR = ComputeGaussianRadiusMeters(latitudeDegrees);
        double kGrid = ComputeGridScaleFactor(latitudeDegrees, eastingYMeters);
        double kElev = ComputeElevationScaleFactor(latitudeDegrees, heightTpMeters, geoidHeightMeters);
        double csf = kGrid * kElev;
        double gamma = ComputeMeridianConvergenceRadiansForMeridian(latitudeDegrees, longitudeDegrees, centralMeridianDegrees);

        return new JapanGridScaleResult
        {
            ZoneEpsg = zoneEpsg,
            CentralMeridianDegrees = centralMeridianDegrees,
            GaussianRadiusMeters = gaussianR,
            GridScaleFactor = kGrid,
            ElevationScaleFactor = kElev,
            CombinedScaleFactor = csf,
            MeridianConvergenceRadians = gamma
        };
    }

    /// <summary>
    /// Applies control-point-anchored Combined Scale Factor and optional meridian convergence
    /// rotation (<c>deltaGamma = 0</c> for Grid North, <c>deltaGamma = gamma</c> for True North)
    /// to convert rigid shared ground coordinates (metres) into Japan Plane Rectangular CS
    /// (<c>X = North</c>, <c>Y = East</c>) and T.P. elevation in metres.
    /// </summary>
    public static JgdPlanePoint GroundToGrid(
        double groundEastingMeters,
        double groundNorthingMeters,
        double elevationTpMeters,
        double controlEastingMeters,
        double controlNorthingMeters,
        double combinedScaleFactor,
        double convergenceCorrectionRadians = 0.0d)
    {
        RequireFinite(groundEastingMeters, nameof(groundEastingMeters));
        RequireFinite(groundNorthingMeters, nameof(groundNorthingMeters));
        RequireFinite(elevationTpMeters, nameof(elevationTpMeters));
        RequireFinite(controlEastingMeters, nameof(controlEastingMeters));
        RequireFinite(controlNorthingMeters, nameof(controlNorthingMeters));
        RequireFinite(combinedScaleFactor, nameof(combinedScaleFactor));
        RequireFinite(convergenceCorrectionRadians, nameof(convergenceCorrectionRadians));

        if (combinedScaleFactor <= 0.0d)
        {
            throw new ArgumentOutOfRangeException(nameof(combinedScaleFactor), combinedScaleFactor, "Combined Scale Factor must be positive.");
        }

        double dEastGroundM = groundEastingMeters - controlEastingMeters;
        double dNorthGroundM = groundNorthingMeters - controlNorthingMeters;

        double cosG = Math.Cos(convergenceCorrectionRadians);
        double sinG = Math.Sin(convergenceCorrectionRadians);

        double dEastGridM = combinedScaleFactor * ((cosG * dEastGroundM) - (sinG * dNorthGroundM));
        double dNorthGridM = combinedScaleFactor * ((sinG * dEastGroundM) + (cosG * dNorthGroundM));

        double eastGridM = controlEastingMeters + dEastGridM;
        double northGridM = controlNorthingMeters + dNorthGridM;

        // Japan Plane Rectangular axis convention: X = North, Y = East.
        return new JgdPlanePoint(
            xNorthMeters: northGridM,
            yEastMeters: eastGridM,
            elevationTpMeters: elevationTpMeters);
    }

    /// <summary>
    /// Convenience overload accepting Revit shared ground coordinates and control benchmark
    /// coordinates in exact international feet (<c>0.3048 m/ft</c>).
    /// </summary>
    public static JgdPlanePoint GroundFeetToGrid(
        double sharedGroundEastFeet,
        double sharedGroundNorthFeet,
        double sharedElevationFeet,
        double controlEastFeet,
        double controlNorthFeet,
        double combinedScaleFactor,
        double convergenceCorrectionRadians = 0.0d)
    {
        return GroundToGrid(
            groundEastingMeters: FeetToMeters(sharedGroundEastFeet),
            groundNorthingMeters: FeetToMeters(sharedGroundNorthFeet),
            elevationTpMeters: FeetToMeters(sharedElevationFeet),
            controlEastingMeters: FeetToMeters(controlEastFeet),
            controlNorthingMeters: FeetToMeters(controlNorthFeet),
            combinedScaleFactor: combinedScaleFactor,
            convergenceCorrectionRadians: convergenceCorrectionRadians);
    }

    /// <summary>
    /// Resolves the convergence rotation angle <c>DeltaGamma</c> to apply in <see cref="GroundToGrid"/>:
    /// <c>0</c> when Revit's shared north already aligns with Zone Grid North, or <paramref name="meridianConvergenceRadians"/>
    /// when Revit's shared north was rotated to geodetic/astronomic True North.
    /// </summary>
    public static double ResolveConvergenceCorrectionRadians(NorthReference northReference, double meridianConvergenceRadians) =>
        northReference == NorthReference.TrueNorth ? meridianConvergenceRadians : 0.0d;

    private static void RequireFinite(double value, string paramName)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            throw new ArgumentOutOfRangeException(paramName, value, $"Value for '{paramName}' must be finite.");
        }
    }
}
