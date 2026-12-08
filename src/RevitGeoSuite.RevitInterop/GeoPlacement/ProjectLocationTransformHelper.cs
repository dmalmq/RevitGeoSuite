using System;
using Autodesk.Revit.DB;

namespace RevitGeoSuite.RevitInterop.GeoPlacement;

/// <summary>
/// Reads Revit shared-coordinate transforms via <c>ActiveProjectLocation.GetTotalTransform().Inverse</c>
/// rather than <c>ProjectPosition.Angle</c>, avoiding sign-convention divergence after Rotate Project North.
/// </summary>
public static class ProjectLocationTransformHelper
{
    /// <summary>
    /// Returns the rigid transform mapping Host Internal Coordinates (feet) to Shared Ground Coordinates (feet).
    /// </summary>
    public static Transform GetInternalToSharedTransform(ProjectLocation projectLocation)
    {
        if (projectLocation is null)
        {
            throw new ArgumentNullException(nameof(projectLocation));
        }

        return projectLocation.GetTotalTransform().Inverse;
    }

    /// <summary>
    /// Extracts the shared-coordinate rotation angle (radians, matching Revit's
    /// <c>ProjectPosition.Angle</c> convention) directly from <c>GetTotalTransform().Inverse.BasisX</c>.
    /// </summary>
    public static double GetTrueNorthAngleRadians(ProjectLocation projectLocation)
    {
        return GetTrueNorthAngleRadians(GetInternalToSharedTransform(projectLocation));
    }

    /// <summary>
    /// Extracts the shared-coordinate rotation angle (radians, matching Revit's
    /// <c>ProjectPosition.Angle</c> convention) directly from <paramref name="internalToShared"/>.
    /// </summary>
    public static double GetTrueNorthAngleRadians(Transform internalToShared)
    {
        if (internalToShared is null)
        {
            throw new ArgumentNullException(nameof(internalToShared));
        }

        XYZ basisX = internalToShared.BasisX;
        return ExtractTrueNorthAngleRadians(basisX.X, basisX.Y);
    }

    /// <summary>
    /// Pure double-precision angle extraction from the shared-frame projection of the internal +X unit vector.
    /// <c>ActiveProjectLocation.GetTotalTransform().Inverse</c> rotates internal vectors CCW by
    /// <c>+ProjectPosition.Angle</c>, giving <c>BasisX = (+cos(angle), +sin(angle), 0)</c>, so
    /// <c>ProjectPosition.Angle = Math.Atan2(BasisX.Y, BasisX.X)</c>.
    /// </summary>
    public static double ExtractTrueNorthAngleRadians(double internalToSharedBasisXEast, double internalToSharedBasisXNorth)
    {
        return Math.Atan2(internalToSharedBasisXNorth, internalToSharedBasisXEast);
    }

    public static double GetTrueNorthAngleDegrees(ProjectLocation projectLocation)
    {
        return GetTrueNorthAngleRadians(projectLocation) * (180.0d / Math.PI);
    }
}
