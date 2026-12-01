using System;
using RevitGeoSuite.FloorPlanExport.Core.VerticalImport;
using Xunit;

namespace RevitGeoSuite.FloorPlanExport.Core.Tests.VerticalImport;

public sealed class VerticalImportCoordinateProjectorTests
{
    [Fact]
    public void EnuAndWgs84ProjectToSameEpsg6677PointWithinSubMillimeter()
    {
        VerticalCirculationOrigin origin = new(139.7671, 35.6812, 0.0);
        VerticalImportReferenceFrame frame = new()
        {
            ProjectEpsg = 6677, // JGD2011 Japan Plane Rectangular Zone IX
        };

        VerticalImportCoordinateProjector projector = new(origin, frame);
        Assert.Null(projector.ReprojectionWarning);

        Vec2D enuPoint = new(42.5, -18.75);
        Vec2D wgs84Point = projector.EnuToWgs84(enuPoint);

        VerticalImportPoint2D fromEnu = projector.ProjectEnu(enuPoint);
        VerticalImportPoint2D fromWgs84 = projector.ProjectWgs84(wgs84Point);

        Assert.True(fromEnu.DistanceMetersTo(fromWgs84) < 0.0005, "ENU and WGS84 projections must agree within 0.5 mm.");

        // Verify approximate scale (Zone IX scale factor is ~0.9999 near origin).
        VerticalImportPoint2D projectedOrigin = projector.ProjectEnu(new Vec2D(0.0, 0.0));
        double projectedDist = projectedOrigin.DistanceMetersTo(fromEnu);
        double enuDist = enuPoint.Length;
        Assert.InRange(projectedDist / enuDist, 0.9995, 1.0005);
    }

    [Fact]
    public void ReferenceFrameRotationAndOffsetConvertToRevitLocalFeetAccurately()
    {
        double angleRad = 30.0 * (Math.PI / 180.0);
        double cos = Math.Cos(angleRad);
        double sin = Math.Sin(angleRad);

        VerticalImportReferenceFrame frame = new()
        {
            ProjectEpsg = 0, // Local ENU metres
            AnchorEastingMeters = 100.0,
            AnchorNorthingMeters = 200.0,
            AnchorElevationMeters = 10.0,
            AnchorXFeet = 50.0,
            AnchorYFeet = -25.0,
            AnchorZFeet = 5.0,
            SharedEastToLocalX = cos,
            SharedEastToLocalY = sin,
            SharedNorthToLocalX = -sin,
            SharedNorthToLocalY = cos,
        };

        VerticalImportCoordinateProjector projector = new(new VerticalCirculationOrigin(139.7671, 35.6812, 0.0), frame);

        // 10 m East of anchor -> 10 / 0.3048 ft rotated by +30 deg.
        VerticalImportPoint2D pt = projector.ProjectEnu(new Vec2D(110.0, 200.0));
        double expectedDistFt = 10.0 * VerticalImportReferenceFrame.MetersToFeet;
        Assert.Equal(50.0 + (expectedDistFt * cos), pt.XFeet, 6);
        Assert.Equal(-25.0 + (expectedDistFt * sin), pt.YFeet, 6);

        // Elevation 13.048 m -> +10 ft above AnchorZFeet (5.0).
        Assert.Equal(15.0, projector.ToLocalElevationFeet(13.048), 6);

        // Unit East vector in ENU becomes (cos 30, sin 30) in Revit local frame.
        Vec2D localEast = projector.EnuDirectionToLocalUnit(new Vec2D(100.0, 200.0), new Vec2D(1.0, 0.0));
        Assert.Equal(cos, localEast.X, 6);
        Assert.Equal(sin, localEast.Y, 6);
    }

    [Theory]
    [InlineData(0.0, 1.0, 0.0)]
    [InlineData(1.0, 0.0, -Math.PI / 2.0)]
    [InlineData(-1.0, 0.0, Math.PI / 2.0)]
    [InlineData(0.0, -1.0, Math.PI)]
    public void FamilyRotationAlignsLocalYAxisToTargetDirection(double ux, double uy, double expectedRad)
    {
        double rot = VerticalImportCoordinateProjector.ComputeFamilyRotationRadiansForLocalY(new Vec2D(ux, uy));
        // Verify rotating local +Y = (0, 1) by rot yields (ux, uy).
        double mappedY_x = -Math.Sin(rot);
        double mappedY_y = Math.Cos(rot);
        Assert.Equal(ux, mappedY_x, 6);
        Assert.Equal(uy, mappedY_y, 6);
        Assert.Equal(expectedRad, rot, 6);
    }
}
