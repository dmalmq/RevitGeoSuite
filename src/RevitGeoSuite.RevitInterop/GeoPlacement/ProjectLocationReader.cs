using System;
using Autodesk.Revit.DB;
using RevitGeoSuite.Core.Coordinates;
using RevitGeoSuite.Core.ProjectMetadata;
using RevitGeoSuite.Core.Storage;
using RevitGeoSuite.Core.Workflow;
using RevitGeoSuite.RevitInterop;
using RevitGeoSuite.RevitInterop.Storage;

namespace RevitGeoSuite.RevitInterop.GeoPlacement;

public sealed class ProjectLocationReader : IProjectLocationReader
{
    private const double FeetToMeters = 0.3048d;
    private static readonly SharedCoordinateLocator Locator = new SharedCoordinateLocator(new CrsRegistry());
    private readonly ExistingSetupDetector existingSetupDetector;
    private readonly IGeoProjectInfoStore geoProjectInfoStore;
    private readonly IModuleStateStore moduleStateStore;
    private readonly CrsReference? crsOverride;

    public ProjectLocationReader(
        IGeoProjectInfoStore geoProjectInfoStore,
        ExistingSetupDetector? existingSetupDetector = null,
        IModuleStateStore? moduleStateStore = null,
        CrsReference? crsOverride = null)
    {
        this.geoProjectInfoStore = geoProjectInfoStore ?? throw new ArgumentNullException(nameof(geoProjectInfoStore));
        this.existingSetupDetector = existingSetupDetector ?? new ExistingSetupDetector();
        this.moduleStateStore = moduleStateStore ?? new ModuleStateStorage();
        this.crsOverride = crsOverride;
    }

    public CurrentProjectStateSummary Read(Document? document)
    {
        if (document is null)
        {
            return new CurrentProjectStateSummary
            {
                IsSupportedDocument = false,
                StatusMessage = "No active Revit document is available."
            };
        }

        if (document.IsFamilyDocument)
        {
            return new CurrentProjectStateSummary
            {
                DocumentTitle = document.Title,
                IsSupportedDocument = false,
                StatusMessage = "Family documents are not supported by the georeference workflow."
            };
        }

        try
        {
            BasePoint surveyPoint = BasePoint.GetSurveyPoint(document);
            BasePoint projectBasePoint = BasePoint.GetProjectBasePoint(document);
            ProjectLocation projectLocation = document.ActiveProjectLocation;
            Transform internalToShared = ProjectLocationTransformHelper.GetInternalToSharedTransform(projectLocation);
            XYZ sharedOriginFeet = internalToShared.OfPoint(XYZ.Zero);
            double trueNorthAngleRadians = ProjectLocationTransformHelper.GetTrueNorthAngleRadians(internalToShared);
            SiteLocation? siteLocation = document.SiteLocation;

            RevitDocumentHandle documentHandle = new RevitDocumentHandle(document);
            bool hasStoredGeoInfo = geoProjectInfoStore.HasData(documentHandle);
            GeoProjectInfo? storedGeoInfo = hasStoredGeoInfo ? geoProjectInfoStore.Load(documentHandle) : null;
            GeoreferenceModuleState? moduleState = moduleStateStore.Load<GeoreferenceModuleState>(documentHandle, ModuleStateIds.Georeference);

            ProjectPositionSnapshot positionSnapshot = new ProjectPositionSnapshot
            {
                EastWestFeet = sharedOriginFeet.X,
                NorthSouthFeet = sharedOriginFeet.Y,
                ElevationFeet = sharedOriginFeet.Z,
                AngleRadians = trueNorthAngleRadians
            };

            ExistingSetupDetectionResult detection = existingSetupDetector.Detect(positionSnapshot, hasStoredGeoInfo);
            GeographicCoordinate? rawSiteCoordinate = siteLocation is null
                ? null
                : new GeographicCoordinate(
                    siteLocation.Latitude * (180.0 / Math.PI),
                    siteLocation.Longitude * (180.0 / Math.PI));
            CrsReference? sharedCoordinateCrs = crsOverride ?? storedGeoInfo?.ProjectCrs;

            return new CurrentProjectStateSummary
            {
                DocumentTitle = document.Title,
                IsSupportedDocument = true,
                IsReadOnly = document.IsReadOnly,
                StatusMessage = document.IsReadOnly
                    ? "This project is read-only. Preview is still available, but apply requires an editable model."
                    : string.Empty,
                ExistingSetupDetected = detection.Detected,
                ExistingSetupMessage = detection.Message,
                HasStoredGeoInfo = hasStoredGeoInfo,
                StoredCrs = storedGeoInfo?.ProjectCrs,
                StoredOrigin = storedGeoInfo?.Origin,
                StoredTrueNorthAngle = storedGeoInfo?.TrueNorthAngle,
                StoredConfidence = storedGeoInfo?.Confidence,
                SetupSource = storedGeoInfo?.SetupSource ?? string.Empty,
                StoredWorkingProjectBasePoint = moduleState?.WorkingProjectBasePoint,
                SiteLatitudeDegrees = rawSiteCoordinate?.Latitude,
                SiteLongitudeDegrees = rawSiteCoordinate?.Longitude,
                SiteTimeZoneHours = siteLocation?.TimeZone,
                SiteGeoCoordinateSystemId = siteLocation?.GeoCoordinateSystemId ?? string.Empty,
                ProjectPosition = positionSnapshot,
                SurveyPoint = CreateBasePointSnapshot("Survey Point", surveyPoint, internalToShared, sharedCoordinateCrs),
                ProjectBasePoint = CreateBasePointSnapshot("Project Base Point", projectBasePoint, internalToShared, sharedCoordinateCrs)
            };
        }
        catch (Exception ex)
        {
            return new CurrentProjectStateSummary
            {
                DocumentTitle = document.Title,
                IsSupportedDocument = false,
                StatusMessage = "Current project location could not be read safely: " + ex.Message
            };
        }
    }

    private static BasePointSnapshot CreateBasePointSnapshot(
        string name,
        BasePoint basePoint,
        Transform internalToShared,
        CrsReference? sharedCoordinateCrs)
    {
        XYZ position = basePoint.Position;
        BasePointSnapshot snapshot = new BasePointSnapshot
        {
            Name = name,
            XFeet = position.X,
            YFeet = position.Y,
            ZFeet = position.Z,
            IsClipped = basePoint.Clipped
        };

        XYZ sharedPosition = internalToShared.OfPoint(position);
        snapshot.SharedEastWestFeet = sharedPosition.X;
        snapshot.SharedNorthSouthFeet = sharedPosition.Y;
        snapshot.SharedElevationFeet = sharedPosition.Z;

        GeographicCoordinate? located = Locator.Locate(
            sharedCoordinateCrs,
            sharedPosition.X * FeetToMeters,
            sharedPosition.Y * FeetToMeters);
        if (!located.HasValue)
        {
            return snapshot;
        }

        snapshot.EstimatedLatitudeDegrees = located.Value.Latitude;
        snapshot.EstimatedLongitudeDegrees = located.Value.Longitude;
        return snapshot;
    }
}


