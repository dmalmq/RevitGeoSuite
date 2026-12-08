using System;
using RevitGeoSuite.Core.Coordinates;
using RevitGeoSuite.Core.Versioning;
using RevitGeoSuite.RevitInterop.GeoPlacement;
using Xunit;

namespace RevitGeoSuite.Georeference.Tests;

public sealed class JapanGridScaleCalculatorTests
{
    private const int ZoneIxEpsg = 6677;

    [Fact]
    public void Tokyo_shinjuku_and_takasaki_csf_and_convergence_match_zone_ix_reference()
    {
        JapanGridScaleResult tokyo = JapanGridScaleCalculator.Evaluate(
            ZoneIxEpsg,
            latitudeDegrees: 35.6812d,
            longitudeDegrees: 139.7671d,
            eastingYMeters: -5995.185d,
            heightTpMeters: 3.5d,
            geoidHeightMeters: 36.7d);

        Assert.InRange(tokyo.ScaleDriftMmPer400m, -42.6d, -42.1d);
        Assert.InRange(tokyo.MeridianConvergenceArcMinutes, -2.35d, -2.29d);
        Assert.InRange(tokyo.ConvergenceDriftMmPer400m, 268.0d, 272.0d);

        JapanGridScaleResult shinjuku = JapanGridScaleCalculator.Evaluate(
            ZoneIxEpsg,
            latitudeDegrees: 35.6896d,
            longitudeDegrees: 139.7006d,
            eastingYMeters: -12015.0d,
            heightTpMeters: 37.0d,
            geoidHeightMeters: 36.7d);

        Assert.InRange(shinjuku.ScaleDriftMmPer400m, -44.1d, -43.7d);

        JapanGridScaleResult takasaki = JapanGridScaleCalculator.Evaluate(
            ZoneIxEpsg,
            latitudeDegrees: 36.3224d,
            longitudeDegrees: 139.0128d,
            eastingYMeters: -73680.0d,
            heightTpMeters: 95.0d,
            geoidHeightMeters: 40.0d);

        Assert.InRange(takasaki.ScaleDriftMmPer400m, -22.2d, -21.4d);
        Assert.InRange(takasaki.ConvergenceDriftMmPer400m, 3370.0d, 3420.0d);
    }

    [Fact]
    public void GroundFeetToGrid_uses_exact_0_3048_and_japan_north_east_axis_order()
    {
        double ctrlEastFeet = JapanGridScaleCalculator.MetersToFeet(-5995.185d);
        double ctrlNorthFeet = JapanGridScaleCalculator.MetersToFeet(-35367.230d);
        double pointEastFeet = JapanGridScaleCalculator.MetersToFeet(-5595.185d); // +400 m East
        double pointNorthFeet = JapanGridScaleCalculator.MetersToFeet(-35167.230d); // +200 m North
        double elevFeet = JapanGridScaleCalculator.MetersToFeet(10.0d);

        double csf = JapanGridScaleCalculator.ComputeCombinedScaleFactor(35.6812d, -5995.185d, 3.5d, 36.7d);
        JgdPlanePoint point = JapanGridScaleCalculator.GroundFeetToGrid(
            pointEastFeet,
            pointNorthFeet,
            elevFeet,
            ctrlEastFeet,
            ctrlNorthFeet,
            csf,
            convergenceCorrectionRadians: 0.0d);

        Assert.Equal(-35367.230d + (200.0d * csf), point.XNorthMeters, 9);
        Assert.Equal(-5995.185d + (400.0d * csf), point.YEastMeters, 9);
        Assert.Equal(10.0d, point.ElevationTpMeters, 9);
    }

    [Theory]
    [InlineData(0.0d)]
    [InlineData(25.0d)]
    [InlineData(-25.0d)]
    [InlineData(90.0d)]
    [InlineData(-90.0d)]
    public void Inverse_transform_basis_x_angle_extraction_matches_project_position_angle_round_trip(double angleDegrees)
    {
        // ActiveProjectLocation.GetTotalTransform().Inverse rotates internal vectors CCW by +ProjectPosition.Angle,
        // so BasisX = (+cos(angle), +sin(angle), 0) and Atan2(BasisX.Y, BasisX.X) recovers +angle with no sign flip.
        double angleRad = angleDegrees * (Math.PI / 180.0d);
        double basisXEast = Math.Cos(angleRad);
        double basisXNorth = Math.Sin(angleRad);

        double extracted = ProjectLocationTransformHelper.ExtractTrueNorthAngleRadians(basisXEast, basisXNorth);
        Assert.Equal(angleRad, extracted, 12);
    }

    [Theory]
    [InlineData("24.1.0", false)]
    [InlineData("24.1.1", true)]
    [InlineData("2025.5", true)]
    public void RevitVersionGuard_is_consistent_for_georeference_persistence_paths(string version, bool expectedAllowed)
    {
        Assert.Equal(expectedAllowed, RevitVersionGuard.IsExtensibleStorageWriteSupported(version));
    }
}
