using System;
using Autodesk.Revit.DB;
using RevitGeoSuite.FloorPlanExport.Core.Coordinates;
using RevitGeoSuite.FloorPlanExport.Core.Models;

namespace RevitGeoSuite.FloorPlanExport.Core;

internal sealed class SharedCoordinateProjector
{
    private static readonly AffineTransform2D IdentityMetersTransform = new(
        new Point2D(0d, 0d),
        new Point2D(CrsTransformer.FeetToMetersFactor, 0d),
        new Point2D(0d, CrsTransformer.FeetToMetersFactor));

    private readonly AffineTransform2D _transform;

    /// <summary>Model feet to the project CRS in metres, as every exported position is projected.</summary>
    public AffineTransform2D Transform => _transform;

    public SharedCoordinateProjector(ProjectLocation? projectLocation)
    {
        _transform = projectLocation == null
            ? IdentityMetersTransform
            : CreateTransform(projectLocation);
    }

    public Point2D ProjectPoint(XYZ point)
    {
        if (point == null)
        {
            throw new ArgumentNullException(nameof(point));
        }

        return _transform.Transform(point.X, point.Y);
    }

    public Point2D ProjectVector(XYZ vector)
    {
        if (vector == null)
        {
            throw new ArgumentNullException(nameof(vector));
        }

        return _transform.TransformVector(vector.X, vector.Y);
    }

    private static AffineTransform2D CreateTransform(ProjectLocation projectLocation)
    {
        Transform internalToShared = projectLocation.GetTotalTransform().Inverse;
        XYZ origin = internalToShared.Origin;
        XYZ basisX = internalToShared.BasisX;
        XYZ basisY = internalToShared.BasisY;

        double feetToMeters = CrsTransformer.FeetToMetersFactor;
        Point2D originMeters = new(
            origin.X * feetToMeters,
            origin.Y * feetToMeters);
        Point2D xBasisMeters = new(
            basisX.X * feetToMeters,
            basisX.Y * feetToMeters);
        Point2D yBasisMeters = new(
            basisY.X * feetToMeters,
            basisY.Y * feetToMeters);

        return new AffineTransform2D(originMeters, xBasisMeters, yBasisMeters);
    }
}
