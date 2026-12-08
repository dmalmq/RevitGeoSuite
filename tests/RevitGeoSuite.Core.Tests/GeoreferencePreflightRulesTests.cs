using RevitGeoSuite.Core.Coordinates;
using RevitGeoSuite.Core.Validation;
using Xunit;

namespace RevitGeoSuite.Core.Tests;

public sealed class GeoreferencePreflightRulesTests
{
    private static GeoreferencePreflightSnapshot CreateCleanSnapshot() => new()
    {
        DocumentTitle = "TokyoStation.rvt",
        GeoCoordinateSystemId = "EPSG:6677",
        SurveyPointClipped = false,
        SurveyPointInternalXFeet = 0.0d,
        SurveyPointInternalYFeet = 0.0d,
        SurveyPointSharedEastFeet = JapanGeodesyMath.MetersToFeet(-5995.185d),
        SurveyPointSharedNorthFeet = JapanGeodesyMath.MetersToFeet(-35367.230d),
        ProjectBasePointInternalXFeet = 100.0d,
        ProjectBasePointInternalYFeet = 50.0d,
        ExpectedMonumentEastMeters = -5995.185d,
        ExpectedMonumentNorthMeters = -35367.230d,
        VerticalDatumEpsg = JapanVerticalDatums.Jgd2024Epsg,
        TargetVerticalDatumEpsg = JapanVerticalDatums.Jgd2024Epsg,
        NorthReference = NorthReference.GridNorth,
        LinkedModels = new[]
        {
            new LinkedModelSiteAuditEntry
            {
                LinkName = "Platform.rvt : 1",
                IsLoaded = true,
                SiteLocationCompatible = true,
                LinkGeoCoordinateSystemId = "EPSG:6677"
            }
        }
    };

    [Fact]
    public void Clean_model_passes_preflight_audit_with_zero_findings()
    {
        GeoreferencePreflightReport report = GeoreferencePreflightRules.Evaluate(CreateCleanSnapshot());

        Assert.False(report.HasErrors);
        Assert.False(report.HasWarnings);
        Assert.Empty(report.Findings);
        Assert.Equal(11317, report.VerticalDatumEpsg);
        Assert.Equal(NorthReference.GridNorth, report.NorthReference);
    }

    [Fact]
    public void Clipped_survey_point_shifted_from_monument_emits_warning()
    {
        GeoreferencePreflightSnapshot snapshot = new()
        {
            GeoCoordinateSystemId = "EPSG:6677",
            SurveyPointClipped = true,
            SurveyPointSharedEastFeet = JapanGeodesyMath.MetersToFeet(-5990.0d),
            SurveyPointSharedNorthFeet = JapanGeodesyMath.MetersToFeet(-35367.230d),
            ExpectedMonumentEastMeters = -5995.185d,
            ExpectedMonumentNorthMeters = -35367.230d,
            VerticalDatumEpsg = JapanVerticalDatums.Jgd2024Epsg,
            NorthReference = NorthReference.GridNorth
        };

        GeoreferencePreflightReport report = GeoreferencePreflightRules.Evaluate(snapshot);

        Assert.True(report.SurveyPointClipped);
        Assert.NotNull(report.SurveyPointMonumentShiftMeters);
        Assert.InRange(report.SurveyPointMonumentShiftMeters!.Value, 5.18d, 5.19d);
        Assert.Contains(report.Findings, f => f.Code == "clipped-survey-point-monument-shift" && f.Severity == ValidationSeverity.Warning);
    }

    [Fact]
    public void Incompatible_and_unloaded_links_are_detected()
    {
        GeoreferencePreflightSnapshot snapshot = new()
        {
            GeoCoordinateSystemId = "EPSG:6677",
            VerticalDatumEpsg = JapanVerticalDatums.Jgd2024Epsg,
            NorthReference = NorthReference.GridNorth,
            LinkedModels = new[]
            {
                new LinkedModelSiteAuditEntry
                {
                    LinkName = "Structural.rvt : 1",
                    IsLoaded = true,
                    SiteLocationCompatible = false,
                    LinkGeoCoordinateSystemId = "EPSG:6676"
                },
                new LinkedModelSiteAuditEntry
                {
                    LinkName = "MEP.rvt : 1",
                    IsLoaded = false
                }
            }
        };

        GeoreferencePreflightReport report = GeoreferencePreflightRules.Evaluate(snapshot);

        Assert.True(report.HasErrors);
        Assert.Contains(report.Findings, f => f.Code == "incompatible-link-site-location" && f.Severity == ValidationSeverity.Error);
        Assert.Contains(report.Findings, f => f.Code == "unloaded-revit-link" && f.Severity == ValidationSeverity.Warning);
    }

    [Fact]
    public void Internal_origin_distance_guards_flag_10_mile_warning_and_20_mile_error()
    {
        // 12 miles from Internal Origin -> warning (exceeds 10-mile radius of Revit's 20-mile zone).
        GeoreferencePreflightReport warningReport = GeoreferencePreflightRules.Evaluate(new GeoreferencePreflightSnapshot
        {
            GeoCoordinateSystemId = "EPSG:6677",
            ProjectBasePointInternalXFeet = 63360.0d, // 12 miles
            VerticalDatumEpsg = JapanVerticalDatums.Jgd2024Epsg,
            NorthReference = NorthReference.GridNorth
        });
        Assert.Contains(warningReport.Findings, f => f.Code == "internal-origin-distance-warning" && f.Severity == ValidationSeverity.Warning);
        Assert.False(warningReport.HasErrors);

        // 21 miles (~33.8 km) from Internal Origin -> error (exceeds 20-mile limit).
        GeoreferencePreflightReport errorReport = GeoreferencePreflightRules.Evaluate(new GeoreferencePreflightSnapshot
        {
            GeoCoordinateSystemId = "EPSG:6677",
            ProjectBasePointInternalXFeet = 110880.0d, // 21 miles
            VerticalDatumEpsg = JapanVerticalDatums.Jgd2024Epsg,
            NorthReference = NorthReference.GridNorth
        });
        Assert.Contains(errorReport.Findings, f => f.Code == "internal-origin-distance-exceeded" && f.Severity == ValidationSeverity.Error);
        Assert.True(errorReport.HasErrors);
    }

    [Fact]
    public void Vertical_datum_mismatch_and_true_north_reference_are_tracked()
    {
        GeoreferencePreflightReport report = GeoreferencePreflightRules.Evaluate(new GeoreferencePreflightSnapshot
        {
            GeoCoordinateSystemId = "EPSG:6677",
            VerticalDatumEpsg = JapanVerticalDatums.Jgd2011Epsg,
            TargetVerticalDatumEpsg = JapanVerticalDatums.Jgd2024Epsg,
            NorthReference = NorthReference.TrueNorth
        });

        Assert.Contains(report.Findings, f => f.Code == "vertical-datum-mismatch" && f.Severity == ValidationSeverity.Warning);
        Assert.Contains(report.Findings, f => f.Code == "true-north-convergence-required" && f.Severity == ValidationSeverity.Info);
    }

    [Fact]
    public void Missing_vertical_datum_and_north_reference_emit_warnings()
    {
        GeoreferencePreflightReport report = GeoreferencePreflightRules.Evaluate(new GeoreferencePreflightSnapshot
        {
            GeoCoordinateSystemId = "EPSG:6677"
        });

        Assert.Contains(report.Findings, f => f.Code == "missing-vertical-datum" && f.Severity == ValidationSeverity.Warning);
        Assert.Contains(report.Findings, f => f.Code == "missing-north-reference" && f.Severity == ValidationSeverity.Warning);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Non_positive_vertical_datum_epsg_is_treated_as_missing(int verticalDatumEpsg)
    {
        GeoreferencePreflightReport report = GeoreferencePreflightRules.Evaluate(new GeoreferencePreflightSnapshot
        {
            GeoCoordinateSystemId = "EPSG:6677",
            VerticalDatumEpsg = verticalDatumEpsg,
            NorthReference = NorthReference.GridNorth
        });

        Assert.Contains(report.Findings, f => f.Code == "missing-vertical-datum" && f.Severity == ValidationSeverity.Warning);
        Assert.DoesNotContain(report.Findings, f => f.Code == "unknown-vertical-datum");
    }

    [Fact]
    public void Unrecognized_positive_vertical_datum_epsg_emits_unknown_vertical_datum_warning()
    {
        GeoreferencePreflightReport report = GeoreferencePreflightRules.Evaluate(new GeoreferencePreflightSnapshot
        {
            GeoCoordinateSystemId = "EPSG:6677",
            VerticalDatumEpsg = 5773,
            NorthReference = NorthReference.GridNorth
        });

        Assert.Contains(report.Findings, f => f.Code == "unknown-vertical-datum" && f.Severity == ValidationSeverity.Warning);
    }

    [Fact]
    public void Clipped_survey_point_z_only_offset_and_invalid_monument_inputs_are_flagged()
    {
        GeoreferencePreflightReport zShiftReport = GeoreferencePreflightRules.Evaluate(new GeoreferencePreflightSnapshot
        {
            GeoCoordinateSystemId = "EPSG:6677",
            SurveyPointClipped = true,
            SurveyPointInternalXFeet = 0.0d,
            SurveyPointInternalYFeet = 0.0d,
            SurveyPointInternalZFeet = 5.0d,
            VerticalDatumEpsg = JapanVerticalDatums.Jgd2024Epsg,
            NorthReference = NorthReference.GridNorth
        });
        Assert.Contains(zShiftReport.Findings, f => f.Code == "clipped-survey-point-shifted" && f.Severity == ValidationSeverity.Warning);

        GeoreferencePreflightReport partialMonumentReport = GeoreferencePreflightRules.Evaluate(new GeoreferencePreflightSnapshot
        {
            GeoCoordinateSystemId = "EPSG:6677",
            ExpectedMonumentEastMeters = -5995.185d,
            ExpectedMonumentNorthMeters = null,
            MonumentToleranceMeters = -0.5d,
            VerticalDatumEpsg = JapanVerticalDatums.Jgd2024Epsg,
            NorthReference = NorthReference.GridNorth
        });
        Assert.Contains(partialMonumentReport.Findings, f => f.Code == "incomplete-monument-coordinates" && f.Severity == ValidationSeverity.Warning);
        Assert.Contains(partialMonumentReport.Findings, f => f.Code == "invalid-monument-tolerance" && f.Severity == ValidationSeverity.Warning);

        GeoreferencePreflightReport nanToleranceReport = GeoreferencePreflightRules.Evaluate(new GeoreferencePreflightSnapshot
        {
            GeoCoordinateSystemId = "EPSG:6677",
            ExpectedMonumentEastMeters = double.NaN,
            ExpectedMonumentNorthMeters = -35367.230d,
            MonumentToleranceMeters = double.NaN,
            VerticalDatumEpsg = JapanVerticalDatums.Jgd2024Epsg,
            NorthReference = NorthReference.GridNorth
        });
        Assert.Contains(nanToleranceReport.Findings, f => f.Code == "incomplete-monument-coordinates" && f.Severity == ValidationSeverity.Warning);
        Assert.Contains(nanToleranceReport.Findings, f => f.Code == "invalid-monument-tolerance" && f.Severity == ValidationSeverity.Warning);
    }
}
