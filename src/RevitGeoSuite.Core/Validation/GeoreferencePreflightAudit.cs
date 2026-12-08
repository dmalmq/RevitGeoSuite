using System;
using System.Collections.Generic;
using System.Linq;
using RevitGeoSuite.Core.Coordinates;

namespace RevitGeoSuite.Core.Validation;

/// <summary>
/// Site-location compatibility snapshot for one <c>RevitLinkInstance</c> encountered during pre-flight audit.
/// </summary>
public sealed class LinkedModelSiteAuditEntry
{
    public string LinkName { get; init; } = string.Empty;

    public bool IsLoaded { get; init; }

    public bool SiteLocationCompatible { get; init; }

    public string LinkGeoCoordinateSystemId { get; init; } = string.Empty;
}

/// <summary>
/// Revit-free snapshot of host and linked-model coordinate metadata consumed by
/// <see cref="GeoreferencePreflightRules"/> and <c>GeoreferencePreflightAuditor</c>.
/// </summary>
public sealed class GeoreferencePreflightSnapshot
{
    public string DocumentTitle { get; init; } = string.Empty;

    public string GeoCoordinateSystemId { get; init; } = string.Empty;

    public string GeoCoordinateSystemDefinition { get; init; } = string.Empty;

    public bool HasEmbeddedCrs => !string.IsNullOrWhiteSpace(GeoCoordinateSystemId);

    public bool SurveyPointClipped { get; init; }

    public double SurveyPointInternalXFeet { get; init; }

    public double SurveyPointInternalYFeet { get; init; }

    public double SurveyPointInternalZFeet { get; init; }

    public double SurveyPointSharedEastFeet { get; init; }

    public double SurveyPointSharedNorthFeet { get; init; }

    public double SurveyPointSharedElevationFeet { get; init; }

    public double ProjectBasePointInternalXFeet { get; init; }

    public double ProjectBasePointInternalYFeet { get; init; }

    public double ProjectBasePointInternalZFeet { get; init; }

    public double ProjectBasePointSharedEastFeet { get; init; }

    public double ProjectBasePointSharedNorthFeet { get; init; }

    public double ProjectBasePointSharedElevationFeet { get; init; }

    /// <summary>Optional surveyed station monument Easting in metres for Survey Point drift checks.</summary>
    public double? ExpectedMonumentEastMeters { get; init; }

    /// <summary>Optional surveyed station monument Northing in metres for Survey Point drift checks.</summary>
    public double? ExpectedMonumentNorthMeters { get; init; }

    /// <summary>Tolerance in metres before a monument discrepancy raises a warning (default 10 mm).</summary>
    public double MonumentToleranceMeters { get; init; } = 0.01d;

    /// <summary>True North angle in radians extracted from <c>ActiveProjectLocation.GetTotalTransform().Inverse</c>.</summary>
    public double TrueNorthAngleRadians { get; init; }

    /// <summary>Explicit model vertical datum EPSG (<c>6695</c> GSIGEO2011 vs <c>11317</c> JPGEO2024).</summary>
    public int? VerticalDatumEpsg { get; init; }

    /// <summary>Optional downstream target vertical datum EPSG to check for datum mismatch.</summary>
    public int? TargetVerticalDatumEpsg { get; init; }

    /// <summary>Explicit north reference (<see cref="Coordinates.NorthReference.GridNorth"/> vs <see cref="Coordinates.NorthReference.TrueNorth"/>).</summary>
    public NorthReference? NorthReference { get; init; }

    public IReadOnlyList<LinkedModelSiteAuditEntry> LinkedModels { get; init; } = Array.Empty<LinkedModelSiteAuditEntry>();
}

/// <summary>
/// Structured result returned by <see cref="GeoreferencePreflightRules.Evaluate"/> and
/// <c>GeoreferencePreflightAuditor</c>.
/// </summary>
public sealed class GeoreferencePreflightReport
{
    public GeoreferencePreflightSnapshot Snapshot { get; init; } = new();

    public bool SurveyPointClipped => Snapshot.SurveyPointClipped;

    public int? VerticalDatumEpsg => Snapshot.VerticalDatumEpsg;

    public NorthReference? NorthReference => Snapshot.NorthReference;

    public double ProjectBasePointDistanceFromInternalOriginMeters { get; init; }

    public double? SurveyPointMonumentShiftMeters { get; init; }

    public IReadOnlyList<ValidationResult> Findings { get; init; } = Array.Empty<ValidationResult>();

    public bool HasErrors => Findings.Any(finding => finding.Severity == ValidationSeverity.Error);

    public bool HasWarnings => Findings.Any(finding => finding.Severity == ValidationSeverity.Warning);
}

/// <summary>
/// Pure, unit-testable pre-flight coordinate audit rules covering Survey Point clipping/monument
/// shift, linked-model <c>SiteLocation.IsCompatibleWith()</c> compatibility, Revit's 20-mile
/// (~32 km) internal-origin proximity envelope, vertical datum (<c>EPSG:6695</c> vs <c>EPSG:11317</c>),
/// and <c>north_reference</c> (<c>GridNorth</c> vs <c>TrueNorth</c>) tracking.
/// </summary>
public static class GeoreferencePreflightRules
{
    /// <summary>10 miles in international feet — radius of Revit's 20-mile (~32 km) geometry tolerance zone.</summary>
    public const double InternalOriginWarningRadiusFeet = 52800.0d;

    /// <summary>20 miles in international feet (~32.19 km) — full Revit geometry tolerance diameter.</summary>
    public const double InternalOriginErrorRadiusFeet = 105600.0d;

    private const double SurveyPointInternalShiftThresholdFeet = 1e-3d;

    public static GeoreferencePreflightReport Evaluate(GeoreferencePreflightSnapshot snapshot)
    {
        if (snapshot is null)
        {
            throw new ArgumentNullException(nameof(snapshot));
        }

        var findings = new List<ValidationResult>();

        // 1. Embedded CRS check.
        if (!snapshot.HasEmbeddedCrs)
        {
            findings.Add(new ValidationResult(
                "missing-site-crs",
                ValidationSeverity.Warning,
                "SiteLocation.GeoCoordinateSystemId is empty; EPSG zone must be supplied externally (e.g., EPSG:6677)."));
        }

        // 2. 20-mile (~32 km) internal-origin proximity guard.
        double pbpDistFeet = Math.Sqrt(
            (snapshot.ProjectBasePointInternalXFeet * snapshot.ProjectBasePointInternalXFeet)
            + (snapshot.ProjectBasePointInternalYFeet * snapshot.ProjectBasePointInternalYFeet)
            + (snapshot.ProjectBasePointInternalZFeet * snapshot.ProjectBasePointInternalZFeet));
        double pbpDistMeters = JapanGeodesyMath.FeetToMeters(pbpDistFeet);

        if (pbpDistFeet > InternalOriginErrorRadiusFeet)
        {
            findings.Add(new ValidationResult(
                "internal-origin-distance-exceeded",
                ValidationSeverity.Error,
                $"Project Base Point is {pbpDistMeters:F1} m from the Revit Internal Origin, exceeding Revit's 20-mile (~32.2 km) geometry tolerance limit."));
        }
        else if (pbpDistFeet > InternalOriginWarningRadiusFeet)
        {
            findings.Add(new ValidationResult(
                "internal-origin-distance-warning",
                ValidationSeverity.Warning,
                $"Project Base Point is {pbpDistMeters:F1} m from the Revit Internal Origin (exceeds the 10-mile / 16.1 km radius of Revit's 20-mile geometry tolerance zone)."));
        }

        // 3. Clipped vs. unclipped Survey Point check & monument shift verification.
        double? monumentShiftMeters = null;
        if (snapshot.ExpectedMonumentEastMeters.HasValue && snapshot.ExpectedMonumentNorthMeters.HasValue)
        {
            double surveyEastM = JapanGeodesyMath.FeetToMeters(snapshot.SurveyPointSharedEastFeet);
            double surveyNorthM = JapanGeodesyMath.FeetToMeters(snapshot.SurveyPointSharedNorthFeet);
            double dE = surveyEastM - snapshot.ExpectedMonumentEastMeters.Value;
            double dN = surveyNorthM - snapshot.ExpectedMonumentNorthMeters.Value;
            monumentShiftMeters = Math.Sqrt((dE * dE) + (dN * dN));

            if (monumentShiftMeters.Value > snapshot.MonumentToleranceMeters)
            {
                if (snapshot.SurveyPointClipped)
                {
                    findings.Add(new ValidationResult(
                        "clipped-survey-point-monument-shift",
                        ValidationSeverity.Warning,
                        $"Survey Point is clipped and shifted {monumentShiftMeters.Value:F3} m from the surveyed station monument (tolerance {snapshot.MonumentToleranceMeters:F3} m). Moving a clipped Survey Point shifts the entire Shared Coordinate System."));
                }
                else
                {
                    findings.Add(new ValidationResult(
                        "unclipped-survey-point-monument-shift",
                        ValidationSeverity.Info,
                        $"Survey Point is unclipped and its marker sits {monumentShiftMeters.Value:F3} m from the surveyed station monument. Shared coordinates remain intact, but verify Spot Coordinates against the monument."));
                }
            }
        }
        else if (snapshot.SurveyPointClipped)
        {
            double surveyInternalOffsetFeet = Math.Sqrt(
                (snapshot.SurveyPointInternalXFeet * snapshot.SurveyPointInternalXFeet)
                + (snapshot.SurveyPointInternalYFeet * snapshot.SurveyPointInternalYFeet));
            if (surveyInternalOffsetFeet > SurveyPointInternalShiftThresholdFeet)
            {
                double surveyInternalOffsetMeters = JapanGeodesyMath.FeetToMeters(surveyInternalOffsetFeet);
                findings.Add(new ValidationResult(
                    "clipped-survey-point-shifted",
                    ValidationSeverity.Warning,
                    $"Survey Point is clipped and offset {surveyInternalOffsetMeters:F2} m from the Internal Origin. Cross-check Survey Point shared coordinates against the known station monument before export."));
            }
        }

        // 4. Linked-model SiteLocation.IsCompatibleWith() mismatch detection.
        if (snapshot.LinkedModels is not null)
        {
            foreach (LinkedModelSiteAuditEntry link in snapshot.LinkedModels)
            {
                string linkName = string.IsNullOrWhiteSpace(link.LinkName) ? "(unnamed link)" : link.LinkName;
                if (!link.IsLoaded)
                {
                    findings.Add(new ValidationResult(
                        "unloaded-revit-link",
                        ValidationSeverity.Warning,
                        $"Link '{linkName}' is unloaded; cannot verify SiteLocation CRS compatibility or extract geometry."));
                    continue;
                }

                if (!link.SiteLocationCompatible)
                {
                    findings.Add(new ValidationResult(
                        "incompatible-link-site-location",
                        ValidationSeverity.Error,
                        $"Link '{linkName}' has an incompatible SiteLocation CRS ('{link.LinkGeoCoordinateSystemId}' vs host '{snapshot.GeoCoordinateSystemId}')."));
                }
            }
        }

        // 5. Explicit vertical datum tracking (EPSG:6695 GSIGEO2011 vs EPSG:11317 JPGEO2024).
        if (!snapshot.VerticalDatumEpsg.HasValue)
        {
            findings.Add(new ValidationResult(
                "missing-vertical-datum",
                ValidationSeverity.Warning,
                "Vertical datum EPSG is not recorded. Record EPSG:6695 (GSIGEO2011 / JGD2011 vertical) or EPSG:11317 (JPGEO2024 / JGD2024 vertical) to avoid +23/-40 cm vertical datum mismatches after April 1, 2025."));
        }
        else if (snapshot.TargetVerticalDatumEpsg.HasValue
            && snapshot.VerticalDatumEpsg.Value != snapshot.TargetVerticalDatumEpsg.Value)
        {
            findings.Add(new ValidationResult(
                "vertical-datum-mismatch",
                ValidationSeverity.Warning,
                $"Model vertical datum {JapanVerticalDatums.Describe(snapshot.VerticalDatumEpsg)} differs from target vertical datum {JapanVerticalDatums.Describe(snapshot.TargetVerticalDatumEpsg)}. Reconcile GSIGEO2011 vs JPGEO2024 geoid offsets before publishing."));
        }

        // 6. Explicit north_reference tracking (GridNorth vs TrueNorth).
        if (!snapshot.NorthReference.HasValue)
        {
            findings.Add(new ValidationResult(
                "missing-north-reference",
                ValidationSeverity.Warning,
                "North reference is not recorded. Specify GridNorth (DeltaGamma = 0, acquired from JGD survey) or TrueNorth (DeltaGamma = gamma, geodetic/solar north) to prevent 0.27-3.39 m rotational drift across 400 m."));
        }
        else if (snapshot.NorthReference.Value == Coordinates.NorthReference.TrueNorth)
        {
            findings.Add(new ValidationResult(
                "true-north-convergence-required",
                ValidationSeverity.Info,
                "Model north reference is geodetic TrueNorth; apply meridian convergence rotation gamma = (lon - lon0) * sin(lat) when projecting onto the Japan Plane Rectangular grid."));
        }

        List<ValidationResult> ordered = findings
            .OrderByDescending(result => result.Severity)
            .ThenBy(result => result.Code, StringComparer.Ordinal)
            .ToList();

        return new GeoreferencePreflightReport
        {
            Snapshot = snapshot,
            ProjectBasePointDistanceFromInternalOriginMeters = pbpDistMeters,
            SurveyPointMonumentShiftMeters = monumentShiftMeters,
            Findings = ordered
        };
    }
}
