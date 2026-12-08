using RevitGeoSuite.Core.Coordinates;
using RevitGeoSuite.Core.Validation;
using Xunit;

namespace RevitGeoSuite.Validation.Tests;

public sealed class GeoreferencePreflightAuditorTests
{
    [Fact]
    public void Audit_flags_clipped_survey_point_link_mismatch_origin_distance_and_datum_drift()
    {
        GeoreferencePreflightAuditor auditor = new GeoreferencePreflightAuditor();
        GeoreferencePreflightSnapshot snapshot = new GeoreferencePreflightSnapshot
        {
            DocumentTitle = "ShinjukuHub.rvt",
            GeoCoordinateSystemId = "EPSG:6677",
            SurveyPointClipped = true,
            SurveyPointSharedEastFeet = JapanGeodesyMath.MetersToFeet(-12010.0d),
            SurveyPointSharedNorthFeet = JapanGeodesyMath.MetersToFeet(-34400.0d),
            ExpectedMonumentEastMeters = -12015.0d,
            ExpectedMonumentNorthMeters = -34400.0d,
            ProjectBasePointInternalXFeet = 60000.0d, // > 10 miles (half of 20-mile tolerance zone)
            VerticalDatumEpsg = JapanVerticalDatums.Jgd2011Epsg,
            TargetVerticalDatumEpsg = JapanVerticalDatums.Jgd2024Epsg,
            NorthReference = NorthReference.TrueNorth,
            LinkedModels = new[]
            {
                new LinkedModelSiteAuditEntry
                {
                    LinkName = "Concourse.rvt : 1",
                    IsLoaded = true,
                    SiteLocationCompatible = false,
                    LinkGeoCoordinateSystemId = "EPSG:6676"
                }
            }
        };

        GeoreferencePreflightReport report = auditor.Audit(snapshot);

        Assert.True(report.HasErrors);
        Assert.True(report.HasWarnings);
        Assert.Contains(report.Findings, f => f.Code == "clipped-survey-point-monument-shift" && f.Severity == ValidationSeverity.Warning);
        Assert.Contains(report.Findings, f => f.Code == "incompatible-link-site-location" && f.Severity == ValidationSeverity.Error);
        Assert.Contains(report.Findings, f => f.Code == "internal-origin-distance-warning" && f.Severity == ValidationSeverity.Warning);
        Assert.Contains(report.Findings, f => f.Code == "vertical-datum-mismatch" && f.Severity == ValidationSeverity.Warning);
        Assert.Contains(report.Findings, f => f.Code == "true-north-convergence-required" && f.Severity == ValidationSeverity.Info);
    }

    [Fact]
    public void Audit_succeeds_without_errors_or_warnings_for_verified_jgd2024_grid_north_model()
    {
        GeoreferencePreflightAuditor auditor = new GeoreferencePreflightAuditor();
        GeoreferencePreflightSnapshot snapshot = new GeoreferencePreflightSnapshot
        {
            DocumentTitle = "TokyoStation.rvt",
            GeoCoordinateSystemId = "EPSG:6677",
            SurveyPointClipped = false,
            SurveyPointSharedEastFeet = JapanGeodesyMath.MetersToFeet(-5995.185d),
            SurveyPointSharedNorthFeet = JapanGeodesyMath.MetersToFeet(-35367.230d),
            ExpectedMonumentEastMeters = -5995.185d,
            ExpectedMonumentNorthMeters = -35367.230d,
            ProjectBasePointInternalXFeet = 250.0d,
            ProjectBasePointInternalYFeet = -120.0d,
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

        GeoreferencePreflightReport report = auditor.Audit(snapshot);

        Assert.False(report.HasErrors);
        Assert.False(report.HasWarnings);
        Assert.Empty(report.Findings);
    }
}
