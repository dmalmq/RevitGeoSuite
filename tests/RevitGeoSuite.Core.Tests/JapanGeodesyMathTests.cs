using System;
using Newtonsoft.Json;
using RevitGeoSuite.Core.Coordinates;
using RevitGeoSuite.Core.ProjectMetadata;
using Xunit;

namespace RevitGeoSuite.Core.Tests;

public sealed class JapanGeodesyMathTests
{
    private const int ZoneIxEpsg = 6677;

    [Fact]
    public void Tokyo_station_zone_ix_csf_and_convergence_match_geodetic_reference()
    {
        // Tokyo Station: lat ~35.6812 N, lon ~139.7671 E, Y ~ -5995 m, H_TP ~ 3.5 m, N_geoid ~ 36.7 m.
        JapanGridScaleResult result = JapanGeodesyMath.Evaluate(
            zoneEpsg: ZoneIxEpsg,
            latitudeDegrees: 35.6812d,
            longitudeDegrees: 139.7671d,
            eastingYMeters: -5995.185d,
            heightTpMeters: 3.5d,
            geoidHeightMeters: 36.7d);

        Assert.InRange(result.ScaleDriftPpm, -106.5d, -105.0d);
        Assert.InRange(result.ScaleDriftMmPer400m, -42.6d, -42.1d); // ~ -42.4 mm over 400 m
        Assert.InRange(result.MeridianConvergenceArcMinutes, -2.35d, -2.29d); // ~ -2.32 arcmin
        Assert.InRange(result.ConvergenceDriftMmPer400m, 268.0d, 272.0d); // ~ 269.7 mm over 400 m
    }

    [Fact]
    public void Shinjuku_station_zone_ix_csf_matches_geodetic_reference()
    {
        // Shinjuku Station: lat ~35.6896 N, lon ~139.7006 E, Y ~ -12015 m, H_TP ~ 37.0 m, N_geoid ~ 36.7 m.
        JapanGridScaleResult result = JapanGeodesyMath.Evaluate(
            zoneEpsg: ZoneIxEpsg,
            latitudeDegrees: 35.6896d,
            longitudeDegrees: 139.7006d,
            eastingYMeters: -12015.0d,
            heightTpMeters: 37.0d,
            geoidHeightMeters: 36.7d);

        Assert.InRange(result.ScaleDriftPpm, -110.2d, -109.2d); // ~ -109.8 ppm
        Assert.InRange(result.ScaleDriftMmPer400m, -44.1d, -43.7d); // ~ -43.9 mm over 400 m
    }

    [Fact]
    public void Takasaki_station_zone_ix_csf_and_convergence_match_geodetic_reference()
    {
        // Takasaki Station: lat ~36.3224 N, lon ~139.0128 E, Y ~ -73680 m, H_TP ~ 95.0 m, N_geoid ~ 40.0 m.
        JapanGridScaleResult result = JapanGeodesyMath.Evaluate(
            zoneEpsg: ZoneIxEpsg,
            latitudeDegrees: 36.3224d,
            longitudeDegrees: 139.0128d,
            eastingYMeters: -73680.0d,
            heightTpMeters: 95.0d,
            geoidHeightMeters: 40.0d);

        Assert.InRange(result.ScaleDriftMmPer400m, -22.2d, -21.4d); // ~ -21.8 mm over 400 m
        Assert.InRange(result.ConvergenceDriftMmPer400m, 3370.0d, 3420.0d); // ~ 3.39 m over 400 m
    }

    [Fact]
    public void All_nineteen_japan_plane_rectangular_zones_resolve_central_meridians()
    {
        for (int epsg = 6669; epsg <= 6687; epsg++)
        {
            Assert.True(JapanGeodesyMath.IsJapanPlaneRectangularEpsg(epsg));
            Assert.True(JapanGeodesyMath.TryGetZoneCentralMeridianDegrees(epsg, out double lon0));
            Assert.InRange(lon0, 124.0d, 154.0d);
        }

        Assert.False(JapanGeodesyMath.IsJapanPlaneRectangularEpsg(4326));
        Assert.Throws<ArgumentOutOfRangeException>(() => JapanGeodesyMath.GetZoneCentralMeridianDegrees(3857));
    }

    [Fact]
    public void International_foot_conversion_is_exact_0_3048_not_us_survey_foot()
    {
        Assert.Equal(0.3048d, JapanGeodesyMath.InternationalFeetToMeters);

        // At 50 km offset, US Survey Foot (1200/3937) diverges by exactly 100.00 mm (0.1 m).
        double feetAt50Km = JapanGeodesyMath.MetersToFeet(50_000.0d);
        double intlMeters = JapanGeodesyMath.FeetToMeters(feetAt50Km);
        double usSurveyMeters = feetAt50Km * (1200.0d / 3937.0d);

        Assert.Equal(50_000.0d, intlMeters, 9);
        Assert.InRange(Math.Abs(usSurveyMeters - intlMeters), 0.0999d, 0.1001d);
    }

    [Fact]
    public void GroundToGrid_anchors_at_control_point_applies_csf_convergence_and_swaps_japan_axes()
    {
        const double ctrlE = -5995.185d;
        const double ctrlN = -35367.230d;
        const double csf = 0.99989413d;

        // Point exactly at control benchmark must not move under CSF or convergence.
        JgdPlanePoint atControl = JapanGeodesyMath.GroundToGrid(
            groundEastingMeters: ctrlE,
            groundNorthingMeters: ctrlN,
            elevationTpMeters: 3.5d,
            controlEastingMeters: ctrlE,
            controlNorthingMeters: ctrlN,
            combinedScaleFactor: csf,
            convergenceCorrectionRadians: -0.000674d);

        Assert.Equal(ctrlN, atControl.XNorthMeters, 12);
        Assert.Equal(ctrlE, atControl.YEastMeters, 12);
        Assert.Equal(3.5d, atControl.ElevationTpMeters, 12);

        // 400 m East of control with GridNorth (deltaGamma = 0): shrinks by ~42.35 mm.
        JgdPlanePoint east400 = JapanGeodesyMath.GroundToGrid(
            groundEastingMeters: ctrlE + 400.0d,
            groundNorthingMeters: ctrlN,
            elevationTpMeters: 12.0d,
            controlEastingMeters: ctrlE,
            controlNorthingMeters: ctrlN,
            combinedScaleFactor: csf,
            convergenceCorrectionRadians: JapanGeodesyMath.ResolveConvergenceCorrectionRadians(NorthReference.GridNorth, -0.000674d));

        Assert.Equal(ctrlE + (400.0d * csf), east400.YEastMeters, 9);
        Assert.Equal(ctrlN, east400.XNorthMeters, 9);
        Assert.Equal(12.0d, east400.ElevationTpMeters, 9);

        // 400 m North of control with TrueNorth convergence rotation applied.
        double gamma = JapanGeodesyMath.ComputeMeridianConvergenceRadians(35.6812d, 139.7671d, ZoneIxEpsg);
        JgdPlanePoint north400 = JapanGeodesyMath.GroundToGrid(
            groundEastingMeters: ctrlE,
            groundNorthingMeters: ctrlN + 400.0d,
            elevationTpMeters: 12.0d,
            controlEastingMeters: ctrlE,
            controlNorthingMeters: ctrlN,
            combinedScaleFactor: csf,
            convergenceCorrectionRadians: JapanGeodesyMath.ResolveConvergenceCorrectionRadians(NorthReference.TrueNorth, gamma));

        Assert.Equal(ctrlE + (csf * (-Math.Sin(gamma) * 400.0d)), north400.YEastMeters, 9);
        Assert.Equal(ctrlN + (csf * (Math.Cos(gamma) * 400.0d)), north400.XNorthMeters, 9);
    }

    [Fact]
    public void GeoProjectInfo_geodetic_metadata_omits_when_null_and_carries_forward()
    {
        GeoProjectInfo legacy = new GeoProjectInfo { ModelId = "m-1" };
        string legacyJson = JsonConvert.SerializeObject(legacy);
        Assert.DoesNotContain("VerticalDatumEpsg", legacyJson);
        Assert.DoesNotContain("NorthReference", legacyJson);

        GeoProjectInfo previous = new GeoProjectInfo
        {
            ModelId = "m-1",
            VerticalDatumEpsg = JapanVerticalDatums.Jgd2024Epsg,
            NorthReference = NorthReference.GridNorth
        };
        GeoProjectInfo fresh = new GeoProjectInfo();
        fresh.CarryForwardIdentity(previous);

        Assert.Equal(11317, fresh.VerticalDatumEpsg);
        Assert.Equal(NorthReference.GridNorth, fresh.NorthReference);
    }

    [Theory]
    [InlineData(-90.1d)]
    [InlineData(90.1d)]
    public void ComputeMeridianConvergenceRadiansForMeridian_rejects_out_of_range_latitude(double latitudeDegrees)
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => JapanGeodesyMath.ComputeMeridianConvergenceRadiansForMeridian(latitudeDegrees, 139.7671d, 139.83333333333334d));
    }
}
