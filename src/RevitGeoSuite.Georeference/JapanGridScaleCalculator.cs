using System;
using Autodesk.Revit.DB;
using RevitGeoSuite.Core.Coordinates;

namespace RevitGeoSuite.Georeference;

/// <summary>
/// Control-anchored sub-centimeter geodesy helper for Japan Plane Rectangular CS Zones I-XIX
/// (<c>EPSG:6669..=6687</c>): Combined Scale Factor (<c>CSF = k_grid * k_elev</c> on GRS80),
/// meridian convergence (<c>gamma</c>), exact international feet-to-metres conversion (<c>0.3048</c>),
/// and <c>GroundToGrid</c> transformation with Japan axis transposition (<c>X = North, Y = East</c>).
/// </summary>
public static class JapanGridScaleCalculator
{
    /// <summary>Exact international foot in metres (<c>0.3048</c>).</summary>
    public const double InternationalFeetToMeters = JapanGeodesyMath.InternationalFeetToMeters;

    public static double FeetToMeters(double feet) => JapanGeodesyMath.FeetToMeters(feet);

    public static double MetersToFeet(double meters) => JapanGeodesyMath.MetersToFeet(meters);

    public static bool IsJapanPlaneZone(int epsgCode) => JapanGeodesyMath.IsJapanPlaneRectangularEpsg(epsgCode);

    public static double ComputeGaussianRadiusMeters(double latitudeDegrees) =>
        JapanGeodesyMath.ComputeGaussianRadiusMeters(latitudeDegrees);

    public static double ComputeGridScaleFactor(double latitudeDegrees, double eastingYMeters) =>
        JapanGeodesyMath.ComputeGridScaleFactor(latitudeDegrees, eastingYMeters);

    public static double ComputeElevationScaleFactor(double latitudeDegrees, double heightTpMeters, double geoidHeightMeters) =>
        JapanGeodesyMath.ComputeElevationScaleFactor(latitudeDegrees, heightTpMeters, geoidHeightMeters);

    public static double ComputeCombinedScaleFactor(
        double latitudeDegrees,
        double eastingYMeters,
        double heightTpMeters,
        double geoidHeightMeters) =>
        JapanGeodesyMath.ComputeCombinedScaleFactor(latitudeDegrees, eastingYMeters, heightTpMeters, geoidHeightMeters);

    public static double ComputeMeridianConvergenceRadians(
        double latitudeDegrees,
        double longitudeDegrees,
        int zoneEpsg) =>
        JapanGeodesyMath.ComputeMeridianConvergenceRadians(latitudeDegrees, longitudeDegrees, zoneEpsg);

    public static JapanGridScaleResult Evaluate(
        int zoneEpsg,
        double latitudeDegrees,
        double longitudeDegrees,
        double eastingYMeters,
        double heightTpMeters,
        double geoidHeightMeters) =>
        JapanGeodesyMath.Evaluate(zoneEpsg, latitudeDegrees, longitudeDegrees, eastingYMeters, heightTpMeters, geoidHeightMeters);

    public static JgdPlanePoint GroundToGrid(
        double groundEastingMeters,
        double groundNorthingMeters,
        double elevationTpMeters,
        double controlEastingMeters,
        double controlNorthingMeters,
        double combinedScaleFactor,
        double convergenceCorrectionRadians = 0.0d) =>
        JapanGeodesyMath.GroundToGrid(
            groundEastingMeters,
            groundNorthingMeters,
            elevationTpMeters,
            controlEastingMeters,
            controlNorthingMeters,
            combinedScaleFactor,
            convergenceCorrectionRadians);

    public static JgdPlanePoint GroundFeetToGrid(
        double sharedGroundEastFeet,
        double sharedGroundNorthFeet,
        double sharedElevationFeet,
        double controlEastFeet,
        double controlNorthFeet,
        double combinedScaleFactor,
        double convergenceCorrectionRadians = 0.0d) =>
        JapanGeodesyMath.GroundFeetToGrid(
            sharedGroundEastFeet,
            sharedGroundNorthFeet,
            sharedElevationFeet,
            controlEastFeet,
            controlNorthFeet,
            combinedScaleFactor,
            convergenceCorrectionRadians);

    /// <summary>
    /// Transforms an internal-origin <see cref="XYZ"/> point (from the host document or a
    /// <see cref="RevitLinkInstance"/>) into JGD2011/JGD2024 Plane Rectangular (<c>X = North</c>,
    /// <c>Y = East</c>) and T.P. elevation in metres using
    /// <c>hostDoc.ActiveProjectLocation.GetTotalTransform().Inverse</c> and control-anchored CSF scaling.
    /// </summary>
    public static JgdPlanePoint TransformInternalPointToJapanPlaneRectangular(
        Document hostDocument,
        XYZ pointInternalFeet,
        RevitLinkInstance? sourceLink,
        double combinedScaleFactor,
        double convergenceCorrectionRadians = 0.0d)
    {
        if (hostDocument is null)
        {
            throw new ArgumentNullException(nameof(hostDocument));
        }

        if (pointInternalFeet is null)
        {
            throw new ArgumentNullException(nameof(pointInternalFeet));
        }

        ProjectLocation activeLocation = hostDocument.ActiveProjectLocation
            ?? throw new InvalidOperationException("The active Revit document does not expose an ActiveProjectLocation.");

        // 1. Bring linked element point into Host Internal Coordinates (feet).
        XYZ hostInternalFeet = sourceLink is not null
            ? sourceLink.GetTotalTransform().OfPoint(pointInternalFeet)
            : pointInternalFeet;

        // 2. Invert ActiveProjectLocation transform: Host Internal (ft) -> Shared Ground (ft).
        //    Avoids ProjectPosition.Angle sign-convention divergence after Rotate Project North.
        Transform internalToShared = activeLocation.GetTotalTransform().Inverse;
        XYZ sharedGroundFeet = internalToShared.OfPoint(hostInternalFeet);

        // 3. Anchor CSF scaling at the surveyed control benchmark (Project Base Point shared coords).
        BasePoint projectBasePoint = BasePoint.GetProjectBasePoint(hostDocument);
        XYZ controlSharedFeet = internalToShared.OfPoint(projectBasePoint.Position);

        // 4. Control-anchored CSF + optional convergence rotation + Japan (X=North, Y=East) axis swap.
        return JapanGeodesyMath.GroundFeetToGrid(
            sharedGroundEastFeet: sharedGroundFeet.X,
            sharedGroundNorthFeet: sharedGroundFeet.Y,
            sharedElevationFeet: sharedGroundFeet.Z,
            controlEastFeet: controlSharedFeet.X,
            controlNorthFeet: controlSharedFeet.Y,
            combinedScaleFactor: combinedScaleFactor,
            convergenceCorrectionRadians: convergenceCorrectionRadians);
    }
}
