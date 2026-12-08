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
    /// Creates a reusable transform context caching <c>ActiveProjectLocation.GetTotalTransform().Inverse</c>
    /// and the surveyed Project Base Point control benchmark so batch point conversions avoid repeated
    /// Revit API lookups.
    /// </summary>
    public static JapanPlaneTransformContext CreateTransformContext(
        Document hostDocument,
        double combinedScaleFactor,
        double convergenceCorrectionRadians = 0.0d)
    {
        if (hostDocument is null)
        {
            throw new ArgumentNullException(nameof(hostDocument));
        }

        if (hostDocument.IsFamilyDocument)
        {
            throw new InvalidOperationException("Japan Plane Rectangular coordinate transformation is not supported for family documents.");
        }

        ProjectLocation activeLocation = hostDocument.ActiveProjectLocation
            ?? throw new InvalidOperationException("The active Revit document does not expose an ActiveProjectLocation.");

        BasePoint projectBasePoint = BasePoint.GetProjectBasePoint(hostDocument)
            ?? throw new InvalidOperationException("The active Revit document does not expose a Project Base Point.");

        Transform internalToShared = activeLocation.GetTotalTransform().Inverse;
        XYZ controlSharedFeet = internalToShared.OfPoint(projectBasePoint.Position);

        return new JapanPlaneTransformContext(
            internalToShared,
            controlSharedFeet,
            combinedScaleFactor,
            convergenceCorrectionRadians);
    }

    /// <summary>
    /// Transforms an internal-origin <see cref="XYZ"/> point (from the host document or a
    /// <see cref="RevitLinkInstance"/>) into JGD2011/JGD2024 Plane Rectangular (<c>X = North</c>,
    /// <c>Y = East</c>) and T.P. elevation in metres using
    /// <c>hostDoc.ActiveProjectLocation.GetTotalTransform().Inverse</c> and control-anchored CSF scaling.
    /// For batch conversions, prefer <see cref="CreateTransformContext"/> to reuse the host transform.
    /// </summary>
    public static JgdPlanePoint TransformInternalPointToJapanPlaneRectangular(
        Document hostDocument,
        XYZ pointInternalFeet,
        RevitLinkInstance? sourceLink,
        double combinedScaleFactor,
        double convergenceCorrectionRadians = 0.0d)
    {
        JapanPlaneTransformContext context = CreateTransformContext(
            hostDocument,
            combinedScaleFactor,
            convergenceCorrectionRadians);
        return context.TransformInternalPoint(pointInternalFeet, sourceLink);
    }
}

/// <summary>
/// Cached host transform and control benchmark for transforming multiple internal-origin points
/// into Japan Plane Rectangular CS (<c>X = North, Y = East</c>) without per-point Revit lookups.
/// </summary>
public sealed class JapanPlaneTransformContext
{
    private readonly Transform internalToShared;
    private readonly XYZ controlSharedFeet;

    internal JapanPlaneTransformContext(
        Transform internalToShared,
        XYZ controlSharedFeet,
        double combinedScaleFactor,
        double convergenceCorrectionRadians)
    {
        this.internalToShared = internalToShared ?? throw new ArgumentNullException(nameof(internalToShared));
        this.controlSharedFeet = controlSharedFeet ?? throw new ArgumentNullException(nameof(controlSharedFeet));
        CombinedScaleFactor = combinedScaleFactor;
        ConvergenceCorrectionRadians = convergenceCorrectionRadians;
    }

    public double CombinedScaleFactor { get; }

    public double ConvergenceCorrectionRadians { get; }

    public double ControlEastMeters => JapanGeodesyMath.FeetToMeters(controlSharedFeet.X);

    public double ControlNorthMeters => JapanGeodesyMath.FeetToMeters(controlSharedFeet.Y);

    public JgdPlanePoint TransformInternalPoint(XYZ pointInternalFeet, RevitLinkInstance? sourceLink = null)
    {
        if (pointInternalFeet is null)
        {
            throw new ArgumentNullException(nameof(pointInternalFeet));
        }

        Transform? linkTransform = sourceLink?.GetTotalTransform();
        return TransformInternalPoint(pointInternalFeet, linkTransform);
    }

    public JgdPlanePoint TransformInternalPoint(XYZ pointInternalFeet, Transform? linkTotalTransform)
    {
        if (pointInternalFeet is null)
        {
            throw new ArgumentNullException(nameof(pointInternalFeet));
        }

        XYZ hostInternalFeet = linkTotalTransform is not null
            ? linkTotalTransform.OfPoint(pointInternalFeet)
            : pointInternalFeet;

        XYZ sharedGroundFeet = internalToShared.OfPoint(hostInternalFeet);

        return JapanGeodesyMath.GroundFeetToGrid(
            sharedGroundEastFeet: sharedGroundFeet.X,
            sharedGroundNorthFeet: sharedGroundFeet.Y,
            sharedElevationFeet: sharedGroundFeet.Z,
            controlEastFeet: controlSharedFeet.X,
            controlNorthFeet: controlSharedFeet.Y,
            combinedScaleFactor: CombinedScaleFactor,
            convergenceCorrectionRadians: ConvergenceCorrectionRadians);
    }
}
