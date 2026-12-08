using System;
using System.Collections.Generic;
using Autodesk.Revit.DB;
using RevitGeoSuite.Core.Coordinates;
using RevitGeoSuite.Core.ProjectMetadata;
using RevitGeoSuite.Core.Validation;
using RevitGeoSuite.RevitInterop.GeoPlacement;

namespace RevitGeoSuite.Validation;

/// <summary>
/// Pre-flight coordinate auditor inspecting Revit <see cref="BasePoint"/> clipping/monument
/// alignment, linked-model <see cref="SiteLocation.IsCompatibleWith"/> compatibility, Revit's
/// 20-mile (~32 km) internal-origin proximity limit, and explicit vertical datum
/// (<c>EPSG:6695</c> vs <c>EPSG:11317</c>) and <c>north_reference</c> (<c>GridNorth</c> vs
/// <c>TrueNorth</c>) metadata.
/// </summary>
public sealed class GeoreferencePreflightAuditor
{
    /// <summary>
    /// Evaluates pre-flight coordinate audit rules against an immutable, Revit-free snapshot.
    /// </summary>
    public GeoreferencePreflightReport Audit(GeoreferencePreflightSnapshot snapshot)
    {
        return GeoreferencePreflightRules.Evaluate(snapshot);
    }

    /// <summary>
    /// Extracts a live coordinate snapshot from <paramref name="document"/> using
    /// <c>ActiveProjectLocation.GetTotalTransform().Inverse</c> and runs the pre-flight audit.
    /// </summary>
    public GeoreferencePreflightReport AuditDocument(
        Document document,
        GeoProjectInfo? geoProjectInfo = null,
        double? expectedMonumentEastMeters = null,
        double? expectedMonumentNorthMeters = null,
        int? targetVerticalDatumEpsg = null,
        double monumentToleranceMeters = 0.01d)
    {
        if (document is null)
        {
            throw new ArgumentNullException(nameof(document));
        }

        GeoreferencePreflightSnapshot snapshot = CaptureSnapshot(
            document,
            geoProjectInfo,
            expectedMonumentEastMeters,
            expectedMonumentNorthMeters,
            targetVerticalDatumEpsg,
            monumentToleranceMeters);

        return Audit(snapshot);
    }

    public static GeoreferencePreflightSnapshot CaptureSnapshot(
        Document document,
        GeoProjectInfo? geoProjectInfo = null,
        double? expectedMonumentEastMeters = null,
        double? expectedMonumentNorthMeters = null,
        int? targetVerticalDatumEpsg = null,
        double monumentToleranceMeters = 0.01d)
    {
        if (document is null)
        {
            throw new ArgumentNullException(nameof(document));
        }

        if (document.IsFamilyDocument)
        {
            throw new InvalidOperationException("Georeference pre-flight audit is not supported for family documents.");
        }

        BasePoint surveyPoint = BasePoint.GetSurveyPoint(document)
            ?? throw new InvalidOperationException("The active Revit document does not expose a Survey Point.");
        BasePoint projectBasePoint = BasePoint.GetProjectBasePoint(document)
            ?? throw new InvalidOperationException("The active Revit document does not expose a Project Base Point.");
        SiteLocation? siteLocation = document.SiteLocation;
        ProjectLocation? activeLocation = document.ActiveProjectLocation;

        Transform? internalToShared = activeLocation is null
            ? null
            : ProjectLocationTransformHelper.GetInternalToSharedTransform(activeLocation);

        XYZ surveyInternal = surveyPoint.Position;
        XYZ surveyShared = internalToShared is not null
            ? internalToShared.OfPoint(surveyInternal)
            : surveyPoint.SharedPosition;

        XYZ pbpInternal = projectBasePoint.Position;
        XYZ pbpShared = internalToShared is not null
            ? internalToShared.OfPoint(pbpInternal)
            : projectBasePoint.SharedPosition;

        double trueNorthAngleRad = internalToShared is not null
            ? ProjectLocationTransformHelper.GetTrueNorthAngleRadians(internalToShared)
            : 0.0d;

        var links = new List<LinkedModelSiteAuditEntry>();
        FilteredElementCollector linkCollector = new FilteredElementCollector(document).OfClass(typeof(RevitLinkInstance));
        foreach (Element element in linkCollector)
        {
            if (element is not RevitLinkInstance link)
            {
                continue;
            }

            Document? linkDoc = link.GetLinkDocument();
            if (linkDoc is null)
            {
                links.Add(new LinkedModelSiteAuditEntry
                {
                    LinkName = link.Name ?? string.Empty,
                    IsLoaded = false,
                    SiteLocationCompatible = false,
                    LinkGeoCoordinateSystemId = string.Empty
                });
                continue;
            }

            SiteLocation? linkSite = linkDoc.SiteLocation;
            bool compatible = siteLocation is not null
                && linkSite is not null
                && siteLocation.IsCompatibleWith(linkSite);

            links.Add(new LinkedModelSiteAuditEntry
            {
                LinkName = link.Name ?? string.Empty,
                IsLoaded = true,
                SiteLocationCompatible = compatible,
                LinkGeoCoordinateSystemId = linkSite?.GeoCoordinateSystemId ?? string.Empty
            });
        }

        return new GeoreferencePreflightSnapshot
        {
            DocumentTitle = document.Title ?? string.Empty,
            GeoCoordinateSystemId = siteLocation?.GeoCoordinateSystemId ?? string.Empty,
            GeoCoordinateSystemDefinition = siteLocation?.GeoCoordinateSystemDefinition ?? string.Empty,
            SurveyPointClipped = surveyPoint.Clipped,
            SurveyPointInternalXFeet = surveyInternal.X,
            SurveyPointInternalYFeet = surveyInternal.Y,
            SurveyPointInternalZFeet = surveyInternal.Z,
            SurveyPointSharedEastFeet = surveyShared.X,
            SurveyPointSharedNorthFeet = surveyShared.Y,
            SurveyPointSharedElevationFeet = surveyShared.Z,
            ProjectBasePointInternalXFeet = pbpInternal.X,
            ProjectBasePointInternalYFeet = pbpInternal.Y,
            ProjectBasePointInternalZFeet = pbpInternal.Z,
            ProjectBasePointSharedEastFeet = pbpShared.X,
            ProjectBasePointSharedNorthFeet = pbpShared.Y,
            ProjectBasePointSharedElevationFeet = pbpShared.Z,
            ExpectedMonumentEastMeters = expectedMonumentEastMeters,
            ExpectedMonumentNorthMeters = expectedMonumentNorthMeters,
            MonumentToleranceMeters = monumentToleranceMeters,
            TrueNorthAngleRadians = trueNorthAngleRad,
            VerticalDatumEpsg = geoProjectInfo?.VerticalDatumEpsg,
            TargetVerticalDatumEpsg = targetVerticalDatumEpsg,
            NorthReference = geoProjectInfo?.NorthReference,
            LinkedModels = links
        };
    }
}
