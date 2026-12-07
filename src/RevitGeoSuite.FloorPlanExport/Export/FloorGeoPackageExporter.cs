using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Autodesk.Revit.DB;
using RevitGeoSuite.FloorPlanExport.Core.GisTools;
using RevitGeoSuite.FloorPlanExport.GisTools;
using RevitGeoSuite.FloorPlanExport.Core;
using RevitGeoSuite.FloorPlanExport.Core.Assignments;
using RevitGeoSuite.FloorPlanExport.Core.Coordinates;
using RevitGeoSuite.FloorPlanExport.Core.Diagnostics;
using RevitGeoSuite.FloorPlanExport.Core.GeoPackage;
using RevitGeoSuite.FloorPlanExport.Core.Geometry;
using RevitGeoSuite.FloorPlanExport.Core.Models;
using RevitGeoSuite.FloorPlanExport.Core.Standards;
using RevitGeoSuite.FloorPlanExport.Core.Utilities;
using RevitGeoSuite.FloorPlanExport.Core.Schema;
using RevitGeoSuite.FloorPlanExport.Core.Shapefile;
using RevitGeoSuite.FloorPlanExport.Core.Validation;
using RevitGeoSuite.Verticals.Geometry;
using RevitGeoSuite.Verticals.Handover;
using ProjNet.CoordinateSystems;

namespace RevitGeoSuite.FloorPlanExport.Export;

public sealed class FloorGeoPackageExporter
{
    private readonly Document _document;

    public FloorGeoPackageExporter(Document document)
    {
        _document = document ?? throw new ArgumentNullException(nameof(document));
    }

    public FloorGeoPackageExportResult ExportSelectedViews(
        string outputDirectory,
        int targetEpsg,
        IReadOnlyList<ViewPlan> selectedViews,
        ExportFeatureType featureTypes = ExportFeatureType.All,
        GeometryRepairOptions? geometryRepairOptions = null,
        ExportPackageOptions? packageOptions = null,
        string? profileName = null,
        string? baselineKey = null,
        IncrementalExportMode incrementalExportMode = IncrementalExportMode.AllSelectedViews,
        CoordinateExportMode coordinateMode = CoordinateExportMode.SharedCoordinates,
        int? sourceEpsg = null,
        string? sourceCoordinateSystemId = null,
        string? sourceCoordinateSystemDefinition = null,
        UnitSource unitSource = UnitSource.Floors,
        UnitGeometrySource unitGeometrySource = UnitGeometrySource.Unset,
        UnitAttributeSource unitAttributeSource = UnitAttributeSource.Unset,
        string roomCategoryParameterName = "Name",
        LinkExportOptions? linkExportOptions = null,
        SchemaProfile? activeSchemaProfile = null,
        ValidationPolicyProfile? activeValidationPolicyProfile = null,
        bool simplifyStairUnits = false,
        Action<ExportProgressUpdate>? progressCallback = null,
        bool use3DSectionBoxExport = false,
        double sectionBoxAboveFloorMeters = Temp3DViewScope.DefaultAboveFloorMeters,
        double sectionBoxBelowFloorMeters = Temp3DViewScope.DefaultBelowFloorMeters,
        bool keep3DTempViewsForDebug = false,
        IReadOnlyList<string>? unitCategories = null,
        bool emitVerticalCirculationSidecar = true)
    {
        PreparedExportSession session = PrepareExport(
            outputDirectory,
            targetEpsg,
            selectedViews,
            featureTypes,
            geometryRepairOptions,
            packageOptions,
            profileName,
            baselineKey,
            incrementalExportMode,
            coordinateMode,
            sourceEpsg,
            sourceCoordinateSystemId,
            sourceCoordinateSystemDefinition,
            unitSource,
            unitGeometrySource,
            unitAttributeSource,
            roomCategoryParameterName,
            linkExportOptions,
            activeSchemaProfile,
            activeValidationPolicyProfile,
            simplifyStairUnits,
            use3DSectionBoxExport: use3DSectionBoxExport,
            sectionBoxAboveFloorMeters: sectionBoxAboveFloorMeters,
            sectionBoxBelowFloorMeters: sectionBoxBelowFloorMeters,
            keep3DTempViewsForDebug: keep3DTempViewsForDebug,
            unitCategories: unitCategories,
            emitVerticalCirculationSidecar: emitVerticalCirculationSidecar);
        return WritePreparedExport(session, progressCallback);
    }

    public PreparedExportSession PrepareExport(
        string outputDirectory,
        int targetEpsg,
        IReadOnlyList<ViewPlan> selectedViews,
        ExportFeatureType featureTypes = ExportFeatureType.All,
        GeometryRepairOptions? geometryRepairOptions = null,
        ExportPackageOptions? packageOptions = null,
        string? profileName = null,
        string? baselineKey = null,
        IncrementalExportMode incrementalExportMode = IncrementalExportMode.AllSelectedViews,
        CoordinateExportMode coordinateMode = CoordinateExportMode.SharedCoordinates,
        int? sourceEpsg = null,
        string? sourceCoordinateSystemId = null,
        string? sourceCoordinateSystemDefinition = null,
        UnitSource unitSource = UnitSource.Floors,
        UnitGeometrySource unitGeometrySource = UnitGeometrySource.Unset,
        UnitAttributeSource unitAttributeSource = UnitAttributeSource.Unset,
        string roomCategoryParameterName = "Name",
        LinkExportOptions? linkExportOptions = null,
        SchemaProfile? activeSchemaProfile = null,
        ValidationPolicyProfile? activeValidationPolicyProfile = null,
        bool simplifyStairUnits = false,
        bool simplifyEscalatorUnits = false,
        bool use3DSectionBoxExport = false,
        double sectionBoxAboveFloorMeters = Temp3DViewScope.DefaultAboveFloorMeters,
        double sectionBoxBelowFloorMeters = Temp3DViewScope.DefaultBelowFloorMeters,
        bool keep3DTempViewsForDebug = false,
        IReadOnlyList<string>? unitCategories = null,
        GisRulesSource? rulesSource = null,
        bool requireCompleteLinkCoverage = false,
        bool emitVerticalCirculationSidecar = true)
    {
        if (string.IsNullOrWhiteSpace(outputDirectory))
        {
            throw new ArgumentException("Output directory is required.", nameof(outputDirectory));
        }

        if (selectedViews is null)
        {
            throw new ArgumentNullException(nameof(selectedViews));
        }

        if (featureTypes == ExportFeatureType.None)
        {
            throw new ArgumentException("At least one feature type must be selected.", nameof(featureTypes));
        }

        ShowcaseExportGuard.ThrowIfAuthoringExportBlocked(
            GisStandardStateReader.ReadModelRoleText(_document),
            "2D GeoPackage");

        List<ViewPlan> exportViews = selectedViews
            .Where(view => view != null && view.GenLevel != null)
            .GroupBy(view => view.Id.Value)
            .Select(group => group.First())
            .ToList();
        if (exportViews.Count == 0)
        {
            throw new InvalidOperationException("No valid plan views were selected for export.");
        }

        ViewExportContextProvider contextProvider = new(_document);
        if (requireCompleteLinkCoverage)
        {
            LinkCoverage.ThrowIfIncomplete(contextProvider.FindLinkCoverageProblems(linkExportOptions));
        }

        Directory.CreateDirectory(outputDirectory);

        List<string> setupWarnings = new();
        // The standards check, before the export binds anything: a model whose output would be
        // wrong stops here, and every other model carries its state into the report.
        GisStandardStatus standardStatus = GisStandardStateReader.Check(_document);
        if (standardStatus.BlocksExport)
        {
            throw new InvalidOperationException(
                "The export is blocked by the Kanizu GIS standards check. " +
                string.Join(" ", standardStatus.Issues.Where(issue => issue.BlocksExport).Select(issue => issue.Message)));
        }

        setupWarnings.AddRange(GisStandardWarnings(standardStatus));
        setupWarnings.AddRange(GisAudit.ExportRecord(ModelSnapshotReader.AuditErrors(_document)));
        SharedParameterManager parameterManager = new(_document);
        ZoneCatalog zoneCatalog = ZoneCatalog.CreateDefault();
        string projectKey = DocumentProjectKeyBuilder.Create(_document);
        LoadResult<ProjectMappingRules> rulesLoad = (rulesSource ?? GisRulesSourceFactory.For(_document)).Load();
        setupWarnings.AddRange(rulesLoad.Warnings);
        ProjectMappingRules mappingRules = rulesLoad.Value;
        GisModelSettings gisModelSettings = GisModelSettings.Load(_document, setupWarnings);
        GisFieldList fieldList = gisModelSettings.LoadFieldList(setupWarnings);
        WriteFieldList(outputDirectory, fieldList, setupWarnings);
        GeometryRepairOptions effectiveGeometryRepairOptions =
            (geometryRepairOptions ?? new GeometryRepairOptions()).GetEffectiveOptions();
        ExportPackageOptions effectivePackageOptions = packageOptions ?? new ExportPackageOptions();
        LinkExportOptions effectiveLinkExportOptions = linkExportOptions?.Clone() ?? new LinkExportOptions();
        // The field list's parameter and derived rows become columns, beside the profile's own.
        SchemaProfile effectiveSchemaProfile = fieldList.ApplyTo(activeSchemaProfile);
        ValidationPolicyProfile effectiveValidationPolicyProfile = activeValidationPolicyProfile?.Clone() ?? ValidationPolicyProfile.CreateRecommendedProfile();

        using Temp3DViewScope? threeDViewScope = use3DSectionBoxExport
            ? new Temp3DViewScope(_document, exportViews, sectionBoxAboveFloorMeters, sectionBoxBelowFloorMeters, keep3DTempViewsForDebug)
            : null;
        if (threeDViewScope != null)
        {
            // Explicit 3D section-box opt-in: materialize 3D views upfront so section-box clip regions,
            // floor/family/column extraction, and Keep3DTempViewsForDebug apply consistently across the view.
            threeDViewScope.EnsureCreated();
        }

        // Standard 2D/parametric mode: keep a lazy fallback-only scope that creates ZERO temporary 3D views
        // unless a non-parametric stair or escalator cannot be resolved parametrically or via envelope/mesh fallback.
        using Temp3DViewScope? verticalFallbackScope = !use3DSectionBoxExport
            ? new Temp3DViewScope(_document, exportViews, sectionBoxAboveFloorMeters, sectionBoxBelowFloorMeters, keepViewsForInspection: false)
            : null;

        List<LinkCoverageProblem> linkReadFailures = new();
        IReadOnlyList<ViewExportContext> contexts = contextProvider.BuildContexts(
            exportViews,
            zoneCatalog,
            mappingRules.FamilyCategoryOverrides,
            mappingRules.AcceptedOpeningFamilies,
            effectiveLinkExportOptions,
            threeDViewScope,
            linkReadFailures,
            verticalFallbackThreeDViewScope: verticalFallbackScope);
        if (requireCompleteLinkCoverage)
        {
            LinkCoverage.ThrowIfIncomplete(linkReadFailures);
        }

        EnsureSharedParameters(parameterManager, setupWarnings, fieldList.ExtraParameters());
        EnsureStableIds(parameterManager, contexts, setupWarnings);
        // Before any extractor reads the model key, and only here: the preview never writes the model.
        RevitModelKeyResolver.EnsureHostModelId(_document, setupWarnings);

        PersistentExportMetadataProvider metadataProvider = new(parameterManager);
        FloorExportDataPreparer preparer = new(_document, zoneCatalog, contextProvider);
        FloorExportPreparationResult prepared = preparer.PrepareViews(
            exportViews,
            featureTypes,
            metadataProvider,
            new FloorExportPreparationOptions
            {
                FloorCategoryOverrides = mappingRules.FloorCategoryOverrides,
                RoomCategoryOverrides = mappingRules.RoomCategoryOverrides,
                FamilyCategoryOverrides = mappingRules.FamilyCategoryOverrides,
                AcceptedOpeningFamilies = mappingRules.AcceptedOpeningFamilies,
                GeometryRepairOptions = effectiveGeometryRepairOptions,
                UnitSource = unitSource,
                UnitGeometrySource = unitGeometrySource,
                UnitAttributeSource = unitAttributeSource,
                RoomCategoryParameterName = roomCategoryParameterName,
                LinkExportOptions = effectiveLinkExportOptions,
                ActiveSchemaProfile = effectiveSchemaProfile,
                ActiveValidationPolicyProfile = effectiveValidationPolicyProfile,
                SimplifyStairUnits = simplifyStairUnits,
                SimplifyEscalatorUnits = simplifyEscalatorUnits,
                StairDrawingSettings = gisModelSettings.StairDrawingSettings,
                EmitVerticalCirculationSidecar = emitVerticalCirculationSidecar,
                UnitCategories = unitCategories,
                ViewContexts = contexts,
            });

        WriteUnitMetadataBackToModel(parameterManager, prepared, setupWarnings);

        List<string> allWarnings = new(setupWarnings.Count + prepared.Warnings.Count);
        allWarnings.AddRange(setupWarnings);
        if (threeDViewScope != null && threeDViewScope.Warnings.Count > 0)
        {
            allWarnings.AddRange(threeDViewScope.Warnings);
        }

        if (verticalFallbackScope != null && verticalFallbackScope.Warnings.Count > 0)
        {
            allWarnings.AddRange(verticalFallbackScope.Warnings);
        }

        allWarnings.AddRange(prepared.Warnings);
        FloorExportPreparationResult resultWithSetupWarnings = new(
            prepared.Views,
            allWarnings,
            prepared.HandoverStairs,
            prepared.HandoverEscalators,
            prepared.HandoverShafts);
        string sourceModelName = GetSourceModelName(_document);
        string hostModelKey = RevitModelKeyResolver.Resolve(_document);
        string stableSourceModelId = RevitKey.IsDocumentModelKey(hostModelKey) ? string.Empty : hostModelKey;
        return new PreparedExportSession(
            outputDirectory,
            targetEpsg,
            featureTypes,
            exportViews,
            contexts,
            resultWithSetupWarnings,
            incrementalExportMode,
            mappingRules.FloorCategoryOverrides,
            mappingRules.RoomCategoryOverrides,
            mappingRules.FamilyCategoryOverrides,
            mappingRules.AcceptedOpeningFamilies,
            effectiveGeometryRepairOptions,
            effectivePackageOptions,
            profileName,
            string.IsNullOrWhiteSpace(baselineKey) ? projectKey : baselineKey!,
            projectKey,
            sourceModelName,
            coordinateMode,
            sourceEpsg,
            sourceCoordinateSystemId,
            sourceCoordinateSystemDefinition,
            unitSource,
            unitGeometrySource,
            unitAttributeSource,
            roomCategoryParameterName,
            effectiveLinkExportOptions,
            effectiveSchemaProfile,
            effectiveValidationPolicyProfile,
            BuildIncludedLinks(contexts),
            sourceModelId: stableSourceModelId,
            emitVerticalCirculationSidecar: emitVerticalCirculationSidecar);
    }

    /// <summary>
    /// The standards check's state line and issues, for a GIS model or one the check blocks. The
    /// preview shows a blocking issue so the reason is visible before the export stops on it.
    /// </summary>
    internal static IEnumerable<string> GisStandardWarnings(GisStandardStatus status)
    {
        if (!status.AppliesToModel && !status.BlocksExport)
        {
            yield break;
        }

        yield return status.Summary;
        foreach (GisStandardIssue issue in status.Issues)
        {
            if (issue.BlocksExport)
            {
                yield return "Blocks export: " + issue.Message;
            }
            else if (!string.Equals(issue.Message, status.Summary, StringComparison.Ordinal))
            {
                yield return issue.Message;
            }
        }
    }

    public FloorGeoPackageExportResult WritePreparedExport(
        PreparedExportSession session,
        Action<ExportProgressUpdate>? progressCallback = null,
        CancellationToken cancellationToken = default)
    {
        if (session is null)
        {
            throw new ArgumentNullException(nameof(session));
        }

        FloorGeoPackageExportResult result = new();
        result.AddWarnings(session.Prepared.Warnings);
        if (session.CoordinateMode == CoordinateExportMode.SharedCoordinates && session.SourceEpsg == null)
        {
            result.AddWarning("The model shared CRS could not be resolved to a numeric EPSG code. Output geometry remains in shared coordinates and uses the selected EPSG metadata value.");
        }

        CoordinateSystem? sourceCoordinateSystem = null;
        CoordinateSystem? targetCoordinateSystem = null;
        bool shouldTransform = session.CoordinateMode == CoordinateExportMode.ConvertToTargetCrs &&
                               session.SourceEpsg.GetValueOrDefault() != session.TargetEpsg;
        if (shouldTransform)
        {
            if (!CoordinateSystemCatalog.TryCreateSourceCoordinateSystem(
                session.SourceCoordinateSystemDefinition,
                session.SourceCoordinateSystemId,
                session.SourceEpsg,
                out sourceCoordinateSystem,
                out string sourceFailureReason))
            {
                throw new InvalidOperationException(sourceFailureReason);
            }

            if (!CoordinateSystemCatalog.TryCreateFromEpsg(session.TargetEpsg, out targetCoordinateSystem) || targetCoordinateSystem == null)
            {
                throw new InvalidOperationException($"Target EPSG:{session.TargetEpsg} is not supported for coordinate conversion.");
            }
        }

        ExportBaselineLoadResult baseline = new ExportBaselineStore().Load(session.BaselineKey);
        Dictionary<long, ViewChangeDecision> viewDecisions = BuildViewChangeDecisions(session, baseline.Snapshot);
        List<ArtifactPlan> artifactPlans = BuildArtifactPlans(session);
        ExportExecutionSummary executionSummary = BuildExecutionSummary(session, baseline.Snapshot, viewDecisions);
        int missingBaselineArtifactCount = 0;

        foreach (ArtifactPlan plan in artifactPlans)
        {
            bool hasChangedView = plan.ContributingViewIds.Any(viewId => viewDecisions.TryGetValue(viewId, out ViewChangeDecision? decision) && decision.HasChanges);
            string? reusableArtifactPath = FindReusableArtifactPath(baseline.Snapshot, plan);
            bool canReuse = session.IncrementalExportMode == IncrementalExportMode.ChangedViewsOnly &&
                            executionSummary.FullRewriteReason == null &&
                            !hasChangedView &&
                            reusableArtifactPath != null;
            if (!canReuse &&
                session.IncrementalExportMode == IncrementalExportMode.ChangedViewsOnly &&
                executionSummary.FullRewriteReason == null &&
                !hasChangedView)
            {
                missingBaselineArtifactCount++;
            }

            plan.ShouldWrite = !canReuse;
            plan.ReuseSourcePath = canReuse ? reusableArtifactPath : null;
        }

        executionSummary.MissingBaselineArtifactCount = missingBaselineArtifactCount;
        result.SetExecutionSummary(executionSummary);

        int totalSteps = Math.Max(1, artifactPlans.Count(plan => plan.ShouldWrite));
        int completedSteps = 0;
        progressCallback?.Invoke(new ExportProgressUpdate(0, totalSteps, "Preparing export..."));

        bool isShapefile = session.OutputFormat is ExportFormat.Shapefile or ExportFormat.LegacyShapefile;
        bool isLegacyShapefile = session.OutputFormat == ExportFormat.LegacyShapefile;
        GpkgWriter? gpkgWriter = session.OutputFormat == ExportFormat.GeoPackage ? new GpkgWriter() : null;
        ShapefileWriter? shpWriter = isShapefile ? new ShapefileWriter() : null;

        foreach (ArtifactPlan plan in artifactPlans)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!plan.ShouldWrite)
            {
                ExportArtifactReuse.CopyReusableArtifact(plan.ReuseSourcePath!, plan.OutputFilePath);
                result.AddArtifactResult(plan.ToResult(ArtifactDisposition.ReusedFromBaseline));
                continue;
            }

            progressCallback?.Invoke(new ExportProgressUpdate(completedSteps, totalSteps, $"Writing {plan.ArtifactName}..."));

            ExportLayer[] layers = plan.Layers
                .Select(layerPlan =>
                {
                    ExportLayer prepared = PrepareLayerForWrite(layerPlan.Layer, shouldTransform, sourceCoordinateSystem, targetCoordinateSystem);
                    return isLegacyShapefile ? LegacyShapefileLayerConverter.Convert(prepared) : prepared;
                })
                .ToArray();

            if (shpWriter != null)
            {
                shpWriter.Write(plan.OutputFilePath, session.OutputEpsg, layers, cancellationToken);
            }
            else
            {
                gpkgWriter!.Write(plan.OutputFilePath, session.OutputEpsg, layers, cancellationToken);
            }

            result.AddArtifactResult(plan.ToResult(ArtifactDisposition.Written));
            completedSteps++;
            progressCallback?.Invoke(new ExportProgressUpdate(completedSteps, totalSteps, $"Exported {plan.ArtifactName}"));
        }

        string sidecarPath = Path.Combine(
            session.OutputDirectory,
            VerticalCirculationHandoverV2Exporter.DefaultFileName);
        if (session.EmitVerticalCirculationSidecar && session.Prepared.HasVerticalHandoverElements)
        {
            TryWriteVerticalCirculationSidecar(
                session,
                sidecarPath,
                shouldTransform,
                sourceCoordinateSystem,
                targetCoordinateSystem,
                result);
        }
        else
        {
            TryDeleteStaleSidecar(sidecarPath, result);
        }

        result.SetPendingBaselineSnapshot(BuildBaselineSnapshot(session, viewDecisions, artifactPlans));
        return result;
    }

    private static void TryWriteVerticalCirculationSidecar(
        PreparedExportSession session,
        string sidecarPath,
        bool shouldTransform,
        CoordinateSystem? sourceCoordinateSystem,
        CoordinateSystem? targetCoordinateSystem,
        FloorGeoPackageExportResult result)
    {
        if (session.OutputEpsg <= 0)
        {
            result.AddWarning(
                $"Skipped writing {VerticalCirculationHandoverV2Exporter.DefaultFileName} sidecar because the output projected CRS EPSG code is unknown ({session.OutputEpsg}).");
            TryDeleteStaleSidecar(sidecarPath, result);
            return;
        }

        try
        {
            Func<VerticalPoint2D, VerticalPoint2D>? pointTransform = null;
            if (shouldTransform && sourceCoordinateSystem != null && targetCoordinateSystem != null)
            {
                pointTransform = pt =>
                {
                    Point2D projected = CoordinateSystemCatalog.ReprojectPoint(
                        new Point2D(pt.X, pt.Y),
                        sourceCoordinateSystem,
                        targetCoordinateSystem);
                    return new VerticalPoint2D(projected.X, projected.Y);
                };
            }

            VerticalHandoverV2Options options = new()
            {
                Epsg = (uint)session.OutputEpsg,
                StationName = session.SourceModelName,
                Model = session.SourceModelId,
                Seq = 1,
                Complete = true,
                PointTransform = pointTransform,
            };

            VerticalHandoverV2Document document = VerticalCirculationHandoverV2Exporter.Build(
                options,
                session.Prepared.HandoverStairs,
                session.Prepared.HandoverEscalators,
                session.Prepared.HandoverShafts);
            if (document.Elements.Count == 0)
            {
                TryDeleteStaleSidecar(sidecarPath, result);
                return;
            }

            VerticalCirculationHandoverV2Exporter.WriteToFile(sidecarPath, document);
            result.SetVerticalCirculationSidecarPath(sidecarPath);
        }
        catch (Exception ex)
        {
            result.AddWarning($"Could not write {VerticalCirculationHandoverV2Exporter.DefaultFileName} sidecar: {ex.Message}");
        }
    }

    private static void TryDeleteStaleSidecar(string sidecarPath, FloorGeoPackageExportResult result)
    {
        try
        {
            if (File.Exists(sidecarPath))
            {
                File.Delete(sidecarPath);
            }
        }
        catch (Exception ex)
        {
            result.AddWarning($"Could not remove stale {VerticalCirculationHandoverV2Exporter.DefaultFileName} sidecar: {ex.Message}");
        }
    }

    public ExportExecutionSummary PreviewExecutionSummary(PreparedExportSession session)
    {
        if (session is null)
        {
            throw new ArgumentNullException(nameof(session));
        }

        ExportBaselineLoadResult baseline = new ExportBaselineStore().Load(session.BaselineKey);
        Dictionary<long, ViewChangeDecision> viewDecisions = BuildViewChangeDecisions(session, baseline.Snapshot);
        List<ArtifactPlan> artifactPlans = BuildArtifactPlans(session);
        ExportExecutionSummary executionSummary = BuildExecutionSummary(session, baseline.Snapshot, viewDecisions);
        int missingBaselineArtifactCount = 0;

        foreach (ArtifactPlan plan in artifactPlans)
        {
            bool hasChangedView = plan.ContributingViewIds.Any(viewId => viewDecisions.TryGetValue(viewId, out ViewChangeDecision? decision) && decision.HasChanges);
            bool canReuse = session.IncrementalExportMode == IncrementalExportMode.ChangedViewsOnly &&
                            executionSummary.FullRewriteReason == null &&
                            !hasChangedView &&
                            CanReuseArtifact(baseline.Snapshot, plan);
            if (!canReuse &&
                session.IncrementalExportMode == IncrementalExportMode.ChangedViewsOnly &&
                executionSummary.FullRewriteReason == null &&
                !hasChangedView)
            {
                missingBaselineArtifactCount++;
            }
        }

        executionSummary.MissingBaselineArtifactCount = missingBaselineArtifactCount;
        return executionSummary;
    }

    private static ExportLayer PrepareLayerForWrite(
        ExportLayer layer,
        bool shouldTransform,
        CoordinateSystem? sourceCoordinateSystem,
        CoordinateSystem? targetCoordinateSystem)
    {
        if (!shouldTransform)
        {
            return layer;
        }

        if (sourceCoordinateSystem == null || targetCoordinateSystem == null)
        {
            throw new InvalidOperationException("Coordinate conversion was requested, but the required CRS definitions were not available.");
        }

        return CoordinateSystemCatalog.ReprojectLayer(layer, sourceCoordinateSystem, targetCoordinateSystem);
    }

    private static int CountSelectedFeatureTypes(ExportFeatureType featureTypes)
    {
        int count = 0;
        if (featureTypes.HasFlag(ExportFeatureType.Unit))
        {
            count++;
        }

        if (featureTypes.HasFlag(ExportFeatureType.Detail))
        {
            count++;
        }

        if (featureTypes.HasFlag(ExportFeatureType.Opening))
        {
            count++;
        }

        if (featureTypes.HasFlag(ExportFeatureType.Level))
        {
            count++;
        }

        if (featureTypes.HasFlag(ExportFeatureType.Fixture))
        {
            count++;
        }

        return count;
    }

    private static Dictionary<long, ViewChangeDecision> BuildViewChangeDecisions(
        PreparedExportSession session,
        ExportBaselineSnapshot? baselineSnapshot)
    {
        ExportFingerprintBuilder fingerprintBuilder = new();
        string configurationFingerprint = BuildConfigurationFingerprint(session, fingerprintBuilder);
        Dictionary<long, ExportBaselineViewSnapshot> baselineViews = baselineSnapshot?.Views
            .GroupBy(view => view.ViewId)
            .Select(group => group.First())
            .ToDictionary(view => view.ViewId) ?? new Dictionary<long, ExportBaselineViewSnapshot>();
        Dictionary<long, ViewChangeDecision> decisions = new();

        bool forceRewrite = session.IncrementalExportMode == IncrementalExportMode.AllSelectedViews ||
                            baselineSnapshot == null ||
                            !string.Equals(
                                baselineSnapshot.ConfigurationFingerprint,
                                configurationFingerprint,
                                StringComparison.Ordinal);

        foreach (PreparedViewExportData viewData in session.Prepared.Views)
        {
            string fingerprint = fingerprintBuilder.ComputeLayerFingerprint(GetSelectedLayers(session.FeatureTypes, viewData));
            bool hasChanges;
            string? reason = null;
            if (forceRewrite)
            {
                hasChanges = true;
            }
            else if (!baselineViews.TryGetValue(viewData.View.Id.Value, out ExportBaselineViewSnapshot? baselineView))
            {
                hasChanges = true;
                reason = "The view did not exist in the previous baseline.";
            }
            else
            {
                hasChanges = !string.Equals(baselineView.ContentFingerprint, fingerprint, StringComparison.Ordinal);
            }

            decisions[viewData.View.Id.Value] = new ViewChangeDecision(viewData, fingerprint, hasChanges, reason);
        }

        return decisions;
    }

    private static ExportExecutionSummary BuildExecutionSummary(
        PreparedExportSession session,
        ExportBaselineSnapshot? baselineSnapshot,
        IReadOnlyDictionary<long, ViewChangeDecision> viewDecisions)
    {
        string? fullRewriteReason = null;
        if (session.IncrementalExportMode == IncrementalExportMode.AllSelectedViews)
        {
            fullRewriteReason = "Incremental export mode is set to export all selected views.";
        }
        else if (baselineSnapshot == null)
        {
            fullRewriteReason = "No previous export baseline snapshot was found.";
        }
        else
        {
            ExportFingerprintBuilder fingerprintBuilder = new();
            string currentConfigurationFingerprint = BuildConfigurationFingerprint(session, fingerprintBuilder);
            if (!string.Equals(baselineSnapshot.ConfigurationFingerprint, currentConfigurationFingerprint, StringComparison.Ordinal))
            {
                fullRewriteReason = "Export-affecting settings changed since the previous baseline.";
            }
        }

        return new ExportExecutionSummary
        {
            IncrementalExportMode = session.IncrementalExportMode,
            ChangedViewCount = viewDecisions.Values.Count(decision => decision.HasChanges),
            ReusedViewCount = viewDecisions.Values.Count(decision => !decision.HasChanges),
            FullRewriteReason = fullRewriteReason,
        };
    }

    private static string BuildConfigurationFingerprint(PreparedExportSession session, ExportFingerprintBuilder fingerprintBuilder)
    {
        List<string> inputs = new()
        {
            $"featureTypes:{session.FeatureTypes}",
            ExportArtifactReuse.BuildOutputFormatFingerprintInput(session.OutputFormat),
            $"outputNamePrefix:{session.OutputNamePrefix}",
            $"coordinateMode:{session.CoordinateMode}",
            $"targetEpsg:{session.TargetEpsg}",
            $"outputEpsg:{session.OutputEpsg}",
            $"sourceEpsg:{session.SourceEpsg?.ToString() ?? "<none>"}",
            $"unitSource:{session.UnitSource}",
            $"unitGeometrySource:{session.UnitGeometrySource}",
            $"unitAttributeSource:{session.UnitAttributeSource}",
            $"roomCategoryParameter:{session.RoomCategoryParameterName}",
            $"schemaProfile:{SerializeSchemaProfile(session.ActiveSchemaProfile)}",
            $"linkOptions:{session.LinkExportOptions.IncludeLinkedModels}|{string.Join(",", session.LinkExportOptions.SelectedLinkInstanceIds.OrderBy(id => id))}",
        };

        inputs.AddRange(session.FloorCategoryOverrides.OrderBy(entry => entry.Key, StringComparer.Ordinal).Select(entry => $"floor:{entry.Key}={entry.Value}"));
        inputs.AddRange(session.RoomCategoryOverrides.OrderBy(entry => entry.Key, StringComparer.Ordinal).Select(entry => $"room:{entry.Key}={entry.Value}"));
        inputs.AddRange(session.FamilyCategoryOverrides.OrderBy(entry => entry.Key, StringComparer.Ordinal).Select(entry => $"family:{entry.Key}={entry.Value}"));
        inputs.AddRange(session.AcceptedOpeningFamilies.OrderBy(value => value, StringComparer.Ordinal).Select(value => $"opening:{value}"));

        return fingerprintBuilder.ComputeConfigurationFingerprint(inputs);
    }

    private static string SerializeSchemaProfile(SchemaProfile profile)
    {
        return string.Join(
            "|",
            profile.Mappings
                .OrderBy(mapping => mapping.Layer)
                .ThenBy(mapping => mapping.FieldName, StringComparer.Ordinal)
                .ThenBy(mapping => mapping.SourceKey, StringComparer.Ordinal)
                .Select(mapping => $"{mapping.Layer}:{mapping.FieldName}:{mapping.SourceKind}:{mapping.SourceKey}:{mapping.ConstantValue}:{mapping.TargetType}:{mapping.NullBehavior}:{mapping.DefaultValue}"));
    }

    private static List<ArtifactPlan> BuildArtifactPlans(PreparedExportSession session)
    {
        string rawModelPrefix = !string.IsNullOrWhiteSpace(session.OutputNamePrefix)
            ? session.OutputNamePrefix
            : session.SourceModelName;
        string safeModelName = SanitizeFileName(rawModelPrefix);
        bool isShapefile = session.OutputFormat is ExportFormat.Shapefile or ExportFormat.LegacyShapefile;
        bool isLegacyShapefile = session.OutputFormat == ExportFormat.LegacyShapefile;
        string ext = isShapefile ? ".shp" : ".gpkg";
        string FormatLayerName(string layerName) => isLegacyShapefile
            ? LegacyShapefileLayerConverter.LegacyLayerName(layerName)
            : layerName;
        // Files are named after the Revit view they come from, in every packaging mode. A
        // per-level file takes the name of its level's first view.
        string FormatViewFloorSegment(PreparedViewExportData viewData) => isLegacyShapefile
            ? SanitizeFileName(LegacyShapefileLayerConverter.ResolveFloorToken(
                viewData.View?.Name,
                viewData.Level?.Name,
                TryReadLevelOrdinal(viewData)))
            : SanitizeFileName(viewData.View.Name);
        HashSet<string> usedFileStems = new(StringComparer.OrdinalIgnoreCase);
        List<ArtifactPlan> plans = new();

        switch (session.PackageOptions.PackagingMode)
        {
            case PackagingMode.PerViewPerFeatureFiles:
                foreach (PreparedViewExportData viewData in session.Prepared.Views)
                {
                    string fileStem = BuildUniqueFileStem(
                        safeModelName,
                        FormatViewFloorSegment(viewData),
                        viewData.View.Id.Value,
                        usedFileStems);
                    foreach ((string layerName, ExportLayer layer) in GetLayerEntries(session.FeatureTypes, viewData))
                    {
                        if (isShapefile && layer.Features.Count == 0)
                        {
                            continue;
                        }

                        string outputLayerName = FormatLayerName(layerName);
                        string outputFilePath = Path.Combine(session.OutputDirectory, $"{fileStem}_{outputLayerName}{ext}");
                        plans.Add(new ArtifactPlan(
                            $"view:{viewData.View.Id.Value}|layer:{outputLayerName}",
                            Path.GetFileName(outputFilePath),
                            outputFilePath,
                            session.PackageOptions.PackagingMode,
                            new[] { viewData },
                            new[] { new ArtifactLayerPlan(outputLayerName, layer) }));
                    }
                }

                break;

            case PackagingMode.PerViewGeoPackage:
                foreach (PreparedViewExportData viewData in session.Prepared.Views)
                {
                    List<ArtifactLayerPlan> layers = GetLayerEntries(session.FeatureTypes, viewData)
                        .Select(entry => new ArtifactLayerPlan(entry.LayerName, entry.Layer))
                        .ToList();
                    if (layers.Count == 0)
                    {
                        continue;
                    }

                    string fileStem = BuildUniqueFileStem(
                        safeModelName,
                        FormatViewFloorSegment(viewData),
                        viewData.View.Id.Value,
                        usedFileStems);
                    if (isShapefile)
                    {
                        foreach (ArtifactLayerPlan layer in layers.Where(layer => layer.Layer.Features.Count > 0))
                        {
                            string outputLayerName = FormatLayerName(layer.LayerName);
                            string outputFilePath = Path.Combine(session.OutputDirectory, $"{fileStem}_{outputLayerName}{ext}");
                            plans.Add(new ArtifactPlan(
                                $"view:{viewData.View.Id.Value}|layer:{outputLayerName}",
                                Path.GetFileName(outputFilePath),
                                outputFilePath,
                                session.PackageOptions.PackagingMode,
                                new[] { viewData },
                                new[] { new ArtifactLayerPlan(outputLayerName, layer.Layer) }));
                        }
                    }
                    else
                    {
                        string outputFilePath = Path.Combine(session.OutputDirectory, $"{fileStem}{ext}");
                        plans.Add(new ArtifactPlan(
                            $"view:{viewData.View.Id.Value}",
                            Path.GetFileName(outputFilePath),
                            outputFilePath,
                            session.PackageOptions.PackagingMode,
                            new[] { viewData },
                            layers));
                    }
                }

                break;

            case PackagingMode.PerLevelGeoPackage:
                foreach (IGrouping<long, PreparedViewExportData> group in session.Prepared.Views.GroupBy(view => view.Level.Id.Value))
                {
                    List<PreparedViewExportData> viewGroup = group.ToList();
                    if (viewGroup.Count == 0)
                    {
                        continue;
                    }

                    List<ArtifactLayerPlan> layers = MergeLayerPlans(session.FeatureTypes, viewGroup);
                    if (layers.Count == 0)
                    {
                        continue;
                    }

                    PreparedViewExportData representative = viewGroup[0];
                    string stem = BuildUniqueFileStem(
                        safeModelName,
                        FormatViewFloorSegment(representative),
                        representative.Level.Id.Value,
                        usedFileStems);
                    if (isShapefile)
                    {
                        foreach (ArtifactLayerPlan layer in layers.Where(layer => layer.Layer.Features.Count > 0))
                        {
                            string outputLayerName = FormatLayerName(layer.LayerName);
                            string outputFilePath = Path.Combine(session.OutputDirectory, $"{stem}_{outputLayerName}{ext}");
                            plans.Add(new ArtifactPlan(
                                $"level:{representative.Level.Id.Value}|layer:{outputLayerName}",
                                Path.GetFileName(outputFilePath),
                                outputFilePath,
                                session.PackageOptions.PackagingMode,
                                viewGroup,
                                new[] { new ArtifactLayerPlan(outputLayerName, layer.Layer) }));
                        }
                    }
                    else
                    {
                        string outputFilePath = Path.Combine(session.OutputDirectory, $"{stem}{ext}");
                        plans.Add(new ArtifactPlan(
                            $"level:{representative.Level.Id.Value}",
                            Path.GetFileName(outputFilePath),
                            outputFilePath,
                            session.PackageOptions.PackagingMode,
                            viewGroup,
                            layers));
                    }
                }

                break;

            case PackagingMode.PerBuildingGeoPackage:
                List<ArtifactLayerPlan> buildingLayers = MergeLayerPlans(session.FeatureTypes, session.Prepared.Views);
                if (buildingLayers.Count > 0)
                {
                    if (isShapefile)
                    {
                        foreach (ArtifactLayerPlan layer in buildingLayers.Where(layer => layer.Layer.Features.Count > 0))
                        {
                            string outputLayerName = FormatLayerName(layer.LayerName);
                            string outputFilePath = Path.Combine(session.OutputDirectory, $"{safeModelName}_building_{outputLayerName}{ext}");
                            plans.Add(new ArtifactPlan(
                                $"building:{session.SourceDocumentKey}|layer:{outputLayerName}",
                                Path.GetFileName(outputFilePath),
                                outputFilePath,
                                session.PackageOptions.PackagingMode,
                                session.Prepared.Views,
                                new[] { new ArtifactLayerPlan(outputLayerName, layer.Layer) }));
                        }
                    }
                    else
                    {
                        string outputFilePath = Path.Combine(session.OutputDirectory, $"{safeModelName}_building{ext}");
                        plans.Add(new ArtifactPlan(
                            $"building:{session.SourceDocumentKey}",
                            Path.GetFileName(outputFilePath),
                            outputFilePath,
                            session.PackageOptions.PackagingMode,
                            session.Prepared.Views,
                            buildingLayers));
                    }
                }

                break;
        }

        return plans;
    }

    private static List<ArtifactLayerPlan> MergeLayerPlans(
        ExportFeatureType featureTypes,
        IReadOnlyList<PreparedViewExportData> views)
    {
        // Two views of one floor can both show an element, so keys are made unique again per
        // floor. View by view, unit before detail, so that a stair renamed in one view takes the
        // parent_key of that view's step lines with it.
        IReadOnlyList<string> layerNames = GetSelectedLayerNames(featureTypes);
        Dictionary<string, ExportLayer> merged = new(StringComparer.Ordinal);
        Dictionary<string, RevitKeyMerger> mergers = new(StringComparer.Ordinal);
        foreach (PreparedViewExportData view in views)
        {
            IReadOnlyDictionary<string, string>? unitRenames = null;
            foreach (string layerName in layerNames)
            {
                ExportLayer? layer = GetLayerByName(view, layerName);
                if (layer == null)
                {
                    continue;
                }

                if (!merged.TryGetValue(layerName, out ExportLayer? target))
                {
                    target = new ExportLayer(layer.Name, layer.GeometryType, layer.Attributes);
                    merged[layerName] = target;
                    mergers[layerName] = new RevitKeyMerger();
                }

                IReadOnlyDictionary<string, string> renames = mergers[layerName].Append(
                    target,
                    layer,
                    layerName == "detail" ? unitRenames : null);
                if (layerName == "unit")
                {
                    unitRenames = renames;
                }
            }
        }

        return layerNames
            .Where(merged.ContainsKey)
            .Select(layerName => new ArtifactLayerPlan(layerName, merged[layerName]))
            .ToList();
    }

    private static IEnumerable<(string LayerName, ExportLayer Layer)> GetLayerEntries(
        ExportFeatureType featureTypes,
        PreparedViewExportData viewData)
    {
        if (featureTypes.HasFlag(ExportFeatureType.Unit) && viewData.UnitLayer != null)
        {
            yield return ("unit", viewData.UnitLayer);
        }

        if (featureTypes.HasFlag(ExportFeatureType.Detail) && viewData.DetailLayer != null)
        {
            yield return ("detail", viewData.DetailLayer);
        }

        if (featureTypes.HasFlag(ExportFeatureType.Opening) && viewData.OpeningLayer != null)
        {
            yield return ("opening", viewData.OpeningLayer);
        }

        if (featureTypes.HasFlag(ExportFeatureType.Level) && viewData.LevelLayer != null)
        {
            yield return ("level", viewData.LevelLayer);
        }

        if (featureTypes.HasFlag(ExportFeatureType.Fixture) && viewData.FixtureLayer != null)
        {
            yield return ("fixture", viewData.FixtureLayer);
        }
    }

    private static IReadOnlyList<ExportLayer> GetSelectedLayers(ExportFeatureType featureTypes, PreparedViewExportData viewData)
    {
        return GetLayerEntries(featureTypes, viewData)
            .Select(entry => entry.Layer)
            .ToList();
    }

    private static IReadOnlyList<string> GetSelectedLayerNames(ExportFeatureType featureTypes)
    {
        List<string> names = new();
        if (featureTypes.HasFlag(ExportFeatureType.Unit))
        {
            names.Add("unit");
        }

        if (featureTypes.HasFlag(ExportFeatureType.Detail))
        {
            names.Add("detail");
        }

        if (featureTypes.HasFlag(ExportFeatureType.Opening))
        {
            names.Add("opening");
        }

        if (featureTypes.HasFlag(ExportFeatureType.Level))
        {
            names.Add("level");
        }

        if (featureTypes.HasFlag(ExportFeatureType.Fixture))
        {
            names.Add("fixture");
        }

        return names;
    }

    private static ExportLayer? GetLayerByName(PreparedViewExportData viewData, string layerName)
    {
        return layerName switch
        {
            "unit" => viewData.UnitLayer,
            "detail" => viewData.DetailLayer,
            "opening" => viewData.OpeningLayer,
            "level" => viewData.LevelLayer,
            "fixture" => viewData.FixtureLayer,
            _ => null,
        };
    }

    private static bool CanReuseArtifact(ExportBaselineSnapshot? baselineSnapshot, ArtifactPlan plan)
    {
        return FindReusableArtifactPath(baselineSnapshot, plan) != null;
    }

    private static string? FindReusableArtifactPath(ExportBaselineSnapshot? baselineSnapshot, ArtifactPlan plan)
    {
        return ExportArtifactReuse.FindReusableArtifactPath(
            baselineSnapshot,
            plan.ArtifactKey,
            plan.PackagingMode.ToString());
    }

    private static ExportBaselineSnapshot BuildBaselineSnapshot(
        PreparedExportSession session,
        IReadOnlyDictionary<long, ViewChangeDecision> viewDecisions,
        IReadOnlyList<ArtifactPlan> artifactPlans)
    {
        ExportFingerprintBuilder fingerprintBuilder = new();
        Dictionary<long, List<string>> artifactKeysByViewId = artifactPlans
            .SelectMany(plan => plan.ContributingViewIds.Select(viewId => new { viewId, plan.ArtifactKey }))
            .GroupBy(entry => entry.viewId)
            .ToDictionary(
                group => group.Key,
                group => group.Select(entry => entry.ArtifactKey).Distinct(StringComparer.Ordinal).OrderBy(value => value, StringComparer.Ordinal).ToList());

        return new ExportBaselineSnapshot
        {
            BaselineKey = session.BaselineKey,
            SourceDocumentKey = session.SourceDocumentKey,
            SourceModelName = session.SourceModelName,
            ProfileName = session.ProfileName,
            ConfigurationFingerprint = BuildConfigurationFingerprint(session, fingerprintBuilder),
            ExportedAtUtc = DateTimeOffset.UtcNow,
            Views = viewDecisions.Values
                .Select(decision => new ExportBaselineViewSnapshot
                {
                    ViewId = decision.ViewData.View.Id.Value,
                    ViewName = decision.ViewData.View.Name,
                    LevelName = decision.ViewData.Level.Name,
                    ContentFingerprint = decision.ContentFingerprint,
                    ArtifactKeys = artifactKeysByViewId.TryGetValue(decision.ViewData.View.Id.Value, out List<string>? artifactKeys)
                        ? artifactKeys
                        : new List<string>(),
                })
                .OrderBy(view => view.ViewName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(view => view.ViewId)
                .ToList(),
            Artifacts = artifactPlans
                .Select(plan => new ExportBaselineArtifactSnapshot
                {
                    ArtifactKey = plan.ArtifactKey,
                    OutputFilePath = plan.OutputFilePath,
                    PackagingMode = plan.PackagingMode.ToString(),
                    ContributingViewIds = plan.ContributingViewIds.OrderBy(id => id).ToList(),
                    LayerNames = plan.LayerNames.OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToList(),
                    FeatureCount = plan.FeatureCount,
                })
                .OrderBy(artifact => artifact.ArtifactKey, StringComparer.Ordinal)
                .ToList(),
        };
    }

    private static void EnsureSharedParameters(
        SharedParameterManager manager,
        ICollection<string> warnings,
        IReadOnlyList<GisParameterDefinition> extraParameters)
    {
        using Transaction transaction = new(manager.Document, "IMDF Export - Ensure Shared Parameters");
        TransactionFailures failures = TransactionFailures.Attach(transaction);
        transaction.Start();
        manager.EnsureParameters(warnings, extraParameters);
        failures.Commit(transaction);
        AddWarnings(warnings, failures);
    }

    /// <summary>
    /// <c>gis-fields.json</c> beside the GeoPackage: the field list this export used, so Kanizu
    /// creates each field with its alias and pick list.
    /// </summary>
    private static void WriteFieldList(string outputDirectory, GisFieldList fieldList, ICollection<string> warnings)
    {
        string path = Path.Combine(outputDirectory, ExportedFieldListFileName);
        try
        {
            File.WriteAllText(path, fieldList.ToJson(), new System.Text.UTF8Encoding(false));
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            warnings.Add($"The field list could not be written to {path} ({ex.Message}).");
        }
    }

    public const string ExportedFieldListFileName = "gis-fields.json";

    private static void EnsureStableIds(
        SharedParameterManager manager,
        IReadOnlyList<ViewExportContext> contexts,
        ICollection<string> warnings)
    {
        using Transaction transaction = new(manager.Document, "IMDF Export - Assign IDs");
        TransactionFailures failures = TransactionFailures.Attach(transaction);
        transaction.Start();

        IReadOnlyList<Level> levels = contexts
            .Select(context => context.Level)
            .Distinct(new LevelIdComparer())
            .ToList();
        manager.EnsureLevelIds(levels, warnings);

        Dictionary<long, Element> uniqueElements = new();
        foreach (ViewExportContext context in contexts)
        {
            AddUniqueElements(uniqueElements, context.Floors);
            AddUniqueElements(uniqueElements, context.Rooms);
            AddUniqueElements(uniqueElements, context.Stairs);
            AddUniqueElements(uniqueElements, context.NonParametricStairs);
            AddUniqueElements(uniqueElements, context.FamilyUnits);
            AddNestedFamilySubComponents(uniqueElements, manager.Document, context.FamilyUnits);
            AddUniqueElements(uniqueElements, context.Openings);
            AddUniqueElements(uniqueElements, context.Columns);
        }

        manager.EnsureElementIds(uniqueElements.Values.ToList(), warnings);
        manager.ReissueCopiedIds(uniqueElements.Values, warnings);
        failures.Commit(transaction, manager.AlignedPerGroup);
        AddWarnings(warnings, failures);
    }

    private static void AddNestedFamilySubComponents(
        IDictionary<long, Element> uniqueElements,
        Document document,
        IEnumerable<FamilyInstance> familyUnits)
    {
        if (document == null || familyUnits == null)
        {
            return;
        }

        foreach (FamilyInstance instance in familyUnits)
        {
            if (instance == null)
            {
                continue;
            }

            ICollection<ElementId>? subIds;
            try
            {
                subIds = instance.GetSubComponentIds();
            }
            catch (Exception)
            {
                continue;
            }

            if (subIds == null || subIds.Count == 0)
            {
                continue;
            }

            foreach (ElementId subId in subIds)
            {
                if (subId == null || subId == ElementId.InvalidElementId)
                {
                    continue;
                }

                if (document.GetElement(subId) is FamilyInstance subInstance &&
                    !uniqueElements.ContainsKey(subInstance.Id.Value))
                {
                    uniqueElements[subInstance.Id.Value] = subInstance;
                }
            }
        }
    }

    private static void AddWarnings(ICollection<string> warnings, TransactionFailures failures)
    {
        foreach (string line in failures.WarningLines())
        {
            warnings.Add(line);
        }
    }

    private static void WriteUnitMetadataBackToModel(
        SharedParameterManager manager,
        FloorExportPreparationResult prepared,
        ICollection<string> warnings)
    {
        Dictionary<long, (string? Category, int Ordinal, string LevelId)> pending = new();
        Dictionary<long, string> gisKeys = new();
        bool collectOpeningKeys = OpeningFamilyRules.IsStandardV3OrNewer(GisStandardStateReader.ReadStandardVersion(manager.Document));
        foreach (PreparedViewExportData view in prepared.Views)
        {
            // Families that resolve to fixtures leave the unit layer; they still get their gis_key.
            foreach (IExportFeature fixture in view.FixtureLayer?.Features ?? Enumerable.Empty<IExportFeature>())
            {
                if (!(TryGetBoolAttribute(fixture.Attributes, "is_linked_source", out bool isLinkedFixture) && isLinkedFixture) &&
                    TryGetLongAttribute(fixture.Attributes, "source_element_id", out long fixtureElementId))
                {
                    CollectGisKey(gisKeys, fixtureElementId, fixture.Attributes);
                }
            }

            // Doors and windows carry gis_key only in standard v3+ models; v1/v2 write-back stays unchanged.
            IEnumerable<IExportFeature> openings = collectOpeningKeys
                ? view.OpeningLayer?.Features ?? Enumerable.Empty<IExportFeature>()
                : Enumerable.Empty<IExportFeature>();
            foreach (IExportFeature opening in openings)
            {
                if (!(TryGetBoolAttribute(opening.Attributes, "is_linked_source", out bool isLinkedOpening) && isLinkedOpening) &&
                    TryGetLongAttribute(opening.Attributes, "element_id", out long openingElementId))
                {
                    CollectGisKey(gisKeys, openingElementId, opening.Attributes);
                }
            }

            ExportLayer? unitLayer = view.UnitLayer;
            if (unitLayer == null)
            {
                continue;
            }

            int viewOrdinal = view.LevelOrdinal;
            string viewLevelId = view.LevelId;
            foreach (IExportFeature feature in unitLayer.Features)
            {
                IReadOnlyDictionary<string, object?> attributes = feature.Attributes;

                if (TryGetBoolAttribute(attributes, "is_linked_source", out bool isLinked) && isLinked)
                {
                    continue;
                }

                if (!TryGetLongAttribute(attributes, "source_element_id", out long sourceElementId))
                {
                    continue;
                }

                CollectGisKey(gisKeys, sourceElementId, attributes);

                bool isFloorDerived = TryGetBoolAttribute(attributes, "is_floor_derived", out bool floorFlag) && floorFlag;
                bool isRoomDerived = TryGetBoolAttribute(attributes, "is_room_derived", out bool roomFlag) && roomFlag;
                if (!isFloorDerived && !isRoomDerived)
                {
                    continue;
                }

                if (!attributes.TryGetValue("category", out object? categoryValue) || categoryValue is not string category || string.IsNullOrWhiteSpace(category))
                {
                    continue;
                }

                if (!pending.ContainsKey(sourceElementId))
                {
                    // A floor's own `category` is an override the next export reads before its type's
                    // gis_category, so writing the resolved value back would freeze it. Rooms keep it.
                    pending[sourceElementId] = (isFloorDerived ? null : category, viewOrdinal, viewLevelId);
                }
            }
        }

        if (pending.Count == 0 && gisKeys.Count == 0)
        {
            return;
        }

        using Transaction transaction = new(manager.Document, "IMDF Export - Write Unit Metadata");
        TransactionFailures failures = TransactionFailures.Attach(transaction);
        transaction.Start();

        foreach (KeyValuePair<long, (string? Category, int Ordinal, string LevelId)> entry in pending)
        {
            Element? element = manager.Document.GetElement(new ElementId(entry.Key));
            if (element == null)
            {
                continue;
            }

            if (entry.Value.Category != null)
            {
                manager.WriteCategory(element, entry.Value.Category, warnings);
            }

            manager.WriteOrdinal(element, entry.Value.Ordinal, warnings);
            manager.WriteLevelId(element, entry.Value.LevelId, warnings);
        }

        foreach (KeyValuePair<long, string> entry in gisKeys)
        {
            Element? element = manager.Document.GetElement(new ElementId(entry.Key));
            if (element != null)
            {
                manager.WriteGisKey(element, entry.Value, warnings);
            }
        }

        failures.Commit(transaction, manager.AlignedPerGroup);
        AddWarnings(warnings, failures);
    }

    /// <summary>gis_key holds the element's first revit_key (part 0), for every unit, fixture, or opening the model makes.</summary>
    private static void CollectGisKey(Dictionary<long, string> gisKeys, long sourceElementId, IReadOnlyDictionary<string, object?> attributes)
    {
        if (attributes.TryGetValue(RevitKey.AttributeName, out object? keyValue) &&
            keyValue is string revitKey &&
            !string.IsNullOrWhiteSpace(revitKey) &&
            (!gisKeys.TryGetValue(sourceElementId, out string? knownKey) || IsFirstPartKey(revitKey) && !IsFirstPartKey(knownKey)))
        {
            gisKeys[sourceElementId] = revitKey;
        }
    }

    private static bool IsFirstPartKey(string revitKey)
    {
        return revitKey.EndsWith(RevitKey.Separator + "0", StringComparison.Ordinal);
    }

    private static bool TryGetBoolAttribute(IReadOnlyDictionary<string, object?> attributes, string key, out bool value)
    {
        if (attributes.TryGetValue(key, out object? raw) && raw is bool b)
        {
            value = b;
            return true;
        }

        value = false;
        return false;
    }

    private static bool TryGetLongAttribute(IReadOnlyDictionary<string, object?> attributes, string key, out long value)
    {
        if (attributes.TryGetValue(key, out object? raw))
        {
            switch (raw)
            {
                case long l:
                    value = l;
                    return true;
                case int i:
                    value = i;
                    return true;
            }
        }

        value = 0;
        return false;
    }

    private static IReadOnlyList<LinkedModelSummary> BuildIncludedLinks(IReadOnlyList<ViewExportContext> contexts)
    {
        return contexts
            .SelectMany(context => context.LinkedSources)
            .GroupBy(source => source.LinkInstance.Id.Value)
            .Select(group =>
            {
                LinkedViewSourceContext first = group.First();
                return new LinkedModelSummary(
                    first.LinkInstance.Id.Value,
                    first.LinkInstance.Name,
                    first.SourceDocumentKey,
                    first.SourceDocumentName);
            })
            .OrderBy(summary => summary.LinkInstanceName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(summary => summary.LinkInstanceId)
            .ToList();
    }

    private static void AddUniqueElements<TElement>(IDictionary<long, Element> target, IReadOnlyList<TElement> elements)
        where TElement : Element
    {
        for (int i = 0; i < elements.Count; i++)
        {
            TElement element = elements[i];
            target[element.Id.Value] = element;
        }
    }

    private static int? TryReadLevelOrdinal(PreparedViewExportData viewData)
    {
        IExportFeature? levelFeature = viewData.LevelLayer?.Features.FirstOrDefault();
        if (levelFeature == null || !levelFeature.Attributes.TryGetValue("ordinal", out object? raw) || raw == null)
        {
            return null;
        }

        return raw switch
        {
            int i => i,
            long l => (int)l,
            double d => (int)Math.Round(d),
            string s when int.TryParse(s.Trim(), out int parsed) => parsed,
            _ => null,
        };
    }

    private static string BuildUniqueFileStem(
        string safeModelName,
        string safeViewName,
        long viewElementId,
        ISet<string> usedFileStems)
    {
        string stem = $"{safeModelName}_{safeViewName}";
        if (usedFileStems.Add(stem))
        {
            return stem;
        }

        string uniqueStem = $"{stem}_{viewElementId}";
        usedFileStems.Add(uniqueStem);
        return uniqueStem;
    }

    private static string GetSourceModelName(Document document)
    {
        string title = document.Title ?? string.Empty;
        if (string.IsNullOrWhiteSpace(title))
        {
            return "Model";
        }

        string withoutExtension = Path.GetFileNameWithoutExtension(title);
        return string.IsNullOrWhiteSpace(withoutExtension) ? title.Trim() : withoutExtension.Trim();
    }

    private static string SanitizeFileName(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "Unnamed";
        }

        char[] invalid = Path.GetInvalidFileNameChars();
        string sanitized = value;
        for (int i = 0; i < invalid.Length; i++)
        {
            sanitized = sanitized.Replace(invalid[i], '_');
        }

        return sanitized.Trim();
    }

    private sealed class LevelIdComparer : IEqualityComparer<Level>
    {
        public bool Equals(Level? x, Level? y)
        {
            if (ReferenceEquals(x, y))
            {
                return true;
            }

            if (x is null || y is null)
            {
                return false;
            }

            return x.Id.Value == y.Id.Value;
        }

        public int GetHashCode(Level obj)
        {
            return obj.Id.Value.GetHashCode();
        }
    }

    private sealed class ViewChangeDecision
    {
        public ViewChangeDecision(PreparedViewExportData viewData, string contentFingerprint, bool hasChanges, string? reason)
        {
            ViewData = viewData;
            ContentFingerprint = contentFingerprint;
            HasChanges = hasChanges;
            Reason = reason;
        }

        public PreparedViewExportData ViewData { get; }

        public string ContentFingerprint { get; }

        public bool HasChanges { get; }

        public string? Reason { get; }
    }

    private sealed class ArtifactLayerPlan
    {
        public ArtifactLayerPlan(string layerName, ExportLayer layer)
        {
            LayerName = layerName;
            Layer = layer;
        }

        public string LayerName { get; }

        public ExportLayer Layer { get; }
    }

    private sealed class ArtifactPlan
    {
        public ArtifactPlan(
            string artifactKey,
            string artifactName,
            string outputFilePath,
            PackagingMode packagingMode,
            IReadOnlyList<PreparedViewExportData> views,
            IReadOnlyList<ArtifactLayerPlan> layers)
        {
            ArtifactKey = artifactKey;
            ArtifactName = artifactName;
            OutputFilePath = outputFilePath;
            PackagingMode = packagingMode;
            Views = views;
            Layers = layers;
        }

        public string ArtifactKey { get; }

        public string ArtifactName { get; }

        public string OutputFilePath { get; }

        public PackagingMode PackagingMode { get; }

        public IReadOnlyList<PreparedViewExportData> Views { get; }

        public IReadOnlyList<ArtifactLayerPlan> Layers { get; }

        public bool ShouldWrite { get; set; }

        public string? ReuseSourcePath { get; set; }

        public IReadOnlyList<long> ContributingViewIds => Views.Select(view => view.View.Id.Value).Distinct().OrderBy(id => id).ToList();

        public IReadOnlyList<string> ContributingViewNames => Views.Select(view => view.View.Name).Distinct(StringComparer.Ordinal).OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToList();

        public IReadOnlyList<string> ContributingLevelNames => Views.Select(view => view.Level.Name).Distinct(StringComparer.Ordinal).OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToList();

        public IReadOnlyList<string> LayerNames => Layers.Select(layer => layer.LayerName).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToList();

        public int FeatureCount => Layers.Sum(layer => layer.Layer.Features.Count);

        public ExportArtifactResult ToResult(ArtifactDisposition disposition)
        {
            return new ExportArtifactResult(
                ArtifactKey,
                ArtifactName,
                OutputFilePath,
                PackagingMode,
                disposition,
                ContributingViewIds,
                ContributingViewNames,
                ContributingLevelNames,
                LayerNames,
                FeatureCount);
        }
    }
}
