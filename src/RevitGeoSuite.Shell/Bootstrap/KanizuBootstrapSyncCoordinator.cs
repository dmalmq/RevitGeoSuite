using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.Revit.ApplicationServices;
using Autodesk.Revit.DB;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RevitGeoSuite.Core.Coordinates;
using RevitGeoSuite.Core.Plateau.Tiles3D;
using RevitGeoSuite.Core.ProjectMetadata;
using RevitGeoSuite.Core.Workflow;
using RevitGeoSuite.FloorPlanExport.Core.Bootstrap;
using RevitGeoSuite.FloorPlanExport.Core.ShellImport;
using RevitGeoSuite.FloorPlanExport.Core.Standards;
using RevitGeoSuite.FloorPlanExport.Core.StarterKit;
using RevitGeoSuite.FloorPlanExport.Core.VerticalImport;
using RevitGeoSuite.FloorPlanExport.StarterKit;
using RevitGeoSuite.PlateauImport;
using RevitGeoSuite.RevitInterop;
using RevitGeoSuite.RevitInterop.GeoPlacement;
using RevitGeoSuite.RevitInterop.Storage;
using RevitGeoSuite.SharedUI.Web.Contracts;
using RevitGeoSuite.Shell.Handlers;
using RevitTransaction = Autodesk.Revit.DB.Transaction;

namespace RevitGeoSuite.Shell.Bootstrap;

/// <summary>One step's execution summary inside <see cref="KanizuBootstrapSyncResult"/>.</summary>
public sealed class KanizuBootstrapStepSummary
{
    public KanizuBootstrapStepSummary(string stepId, string title, string status, string detail)
    {
        StepId = stepId ?? string.Empty;
        Title = title ?? string.Empty;
        Status = status ?? string.Empty;
        Detail = detail ?? string.Empty;
    }

    public string StepId { get; }

    public string Title { get; }

    public string Status { get; }

    public string Detail { get; }
}

/// <summary>Structured execution result returned by <see cref="KanizuBootstrapSyncCoordinator"/>.</summary>
public sealed class KanizuBootstrapSyncResult
{
    public bool Succeeded { get; set; }

    public string StationId { get; set; } = string.Empty;

    public string StationName { get; set; } = string.Empty;

    public string DocumentTitle { get; set; } = string.Empty;

    public string? SavedRvtPath { get; set; }

    public int ProjectEpsg { get; set; }

    public int LevelsCreated { get; set; }

    public int LevelsReused { get; set; }

    public int FloorPlanViewsCreated { get; set; }

    public int DxfLinksCreated { get; set; }

    public int DxfLinksReloaded { get; set; }

    public int ContextBuildingsExtruded { get; set; }

    public bool ContextBuildingsReplaced { get; set; }

    public int ShellElementsCreated { get; set; }

    public int ShellElementsUpdated { get; set; }

    public int VerticalElementsCreated { get; set; }

    public int VerticalElementsUpdated { get; set; }

    public List<KanizuBootstrapStepSummary> Steps { get; set; } = new();

    public List<string> Warnings { get; set; } = new();

    public string FormatHumanSummary()
    {
        StringBuilder sb = new();
        sb.AppendLine($"Kanizu Bootstrap Sync — {StationName} ({StationId})");
        sb.AppendLine($"Document: {DocumentTitle} | CRS: EPSG:{ProjectEpsg}");
        sb.AppendLine($"Levels: {LevelsCreated} created, {LevelsReused} reused ({FloorPlanViewsCreated} floor plan views created)");
        sb.AppendLine($"Reference DXFs: {DxfLinksCreated} linked, {DxfLinksReloaded} reloaded in place");
        sb.AppendLine($"3D Context Buildings ({KanizuBootstrapContract.ContextBuildingsElementName}): {ContextBuildingsExtruded} prism(s)"
            + (ContextBuildingsReplaced ? " (replaced in place)" : string.Empty));
        sb.AppendLine($"Native 3D Shell: {ShellElementsCreated} created, {ShellElementsUpdated} updated");
        sb.AppendLine($"Native 3D Verticals: {VerticalElementsCreated} created, {VerticalElementsUpdated} updated");

        if (Steps.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Steps:");
            foreach (KanizuBootstrapStepSummary step in Steps)
            {
                sb.AppendLine($"  [{step.Status}] {step.StepId} {step.Title}: {step.Detail}");
            }
        }

        if (Warnings.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine($"Warnings ({Warnings.Count}):");
            foreach (string warning in Warnings)
            {
                sb.AppendLine($"  - {warning}");
            }
        }

        return sb.ToString();
    }

    public string ToJson(bool indented = true)
    {
        return JsonConvert.SerializeObject(
            this,
            indented ? Formatting.Indented : Formatting.None)
            .Replace("\r\n", "\n") + (indented ? "\n" : string.Empty);
    }
}

/// <summary>
/// Orchestrates full from-scratch creation and idempotent re-sync of a Revit station project
/// from a Kanizu <c>kanizu-bootstrap.json</c> bundle inside cleanly scoped Revit transactions.
/// </summary>
public static class KanizuBootstrapSyncCoordinator
{
    private const double MetersToFeet = 1.0d / 0.3048d;
    private const double FeetToMeters = 0.3048d;
    private const double LevelMoveToleranceFeet = 1e-4d;

    /// <summary>
    /// Reads the current Revit <see cref="Document"/> state so <see cref="KanizuBootstrapSyncPlanner"/>
    /// can compute an idempotent re-sync plan (matching levels, views, CAD links, and context DirectShape).
    /// </summary>
    public static KanizuBootstrapExistingDocumentState ReadExistingDocumentState(Document doc)
    {
        if (doc is null)
        {
            throw new ArgumentNullException(nameof(doc));
        }

        KanizuBootstrapExistingDocumentState state = new();

        GeoProjectInfoStorage geoStore = new();
        GeoProjectInfo? geo = geoStore.Load(new RevitDocumentHandle(doc));
        if (geo?.ProjectCrs is not null && geo.ProjectCrs.EpsgCode > 0)
        {
            state.IsGeoreferenced = true;
            state.ExistingProjectEpsg = geo.ProjectCrs.EpsgCode;
        }

        // Group non-template FloorPlan views by GenLevel ID and pick the preferred working/non-export view.
        Dictionary<long, List<ViewPlan>> floorPlanGroups = GroupFloorPlansByLevelId(doc);

        foreach (Level level in new FilteredElementCollector(doc)
            .OfClass(typeof(Level))
            .Cast<Level>()
            .OrderBy(l => l.ProjectElevation))
        {
            string? gisLevelId = ReadSharedString(level, GisSharedParameters.LevelId);
            ViewPlan? floorPlan = SelectPreferredFloorPlan(level.Name ?? string.Empty, level.Id.Value, floorPlanGroups);

            state.ExistingLevels.Add(new ExistingBootstrapLevelSnapshot
            {
                ElementId = level.Id.Value,
                Name = level.Name ?? string.Empty,
                InternalElevationMeters = level.ProjectElevation * FeetToMeters,
                GisLevelId = gisLevelId,
                FloorPlanViewId = floorPlan?.Id.Value,
                FloorPlanViewName = floorPlan?.Name,
            });
        }

        // Map existing CADLinkType instances and their view specificity.
        // Require BOTH IsExternalFileReference() AND an active linked ImportInstance so orphaned/non-external types are never treated as reloadable links.
        Dictionary<long, ImportInstance> instanceByTypeId = new();
        foreach (ImportInstance inst in new FilteredElementCollector(doc)
            .OfClass(typeof(ImportInstance))
            .Cast<ImportInstance>()
            .Where(i => i.IsLinked))
        {
            long typeId = inst.GetTypeId().Value;
            if (typeId > 0 && !instanceByTypeId.ContainsKey(typeId))
            {
                instanceByTypeId[typeId] = inst;
            }
        }

        foreach (CADLinkType cadLink in new FilteredElementCollector(doc)
            .OfClass(typeof(CADLinkType))
            .Cast<CADLinkType>())
        {
            if (!cadLink.IsExternalFileReference()
                || !instanceByTypeId.TryGetValue(cadLink.Id.Value, out ImportInstance? inst))
            {
                continue;
            }

            string fullPath = TryGetCadLinkFilePath(cadLink) ?? string.Empty;
            string fileName = !string.IsNullOrWhiteSpace(fullPath)
                ? Path.GetFileName(fullPath)
                : (cadLink.Name ?? string.Empty);

            bool viewSpecific = inst.ViewSpecific;
            long? ownerViewId = viewSpecific && inst.OwnerViewId != ElementId.InvalidElementId
                ? inst.OwnerViewId.Value
                : null;

            state.ExistingCadLinks.Add(new ExistingCadLinkSnapshot
            {
                CadLinkTypeId = cadLink.Id.Value,
                FileName = fileName,
                FullPath = fullPath,
                IsViewSpecific = viewSpecific,
                OwnerViewId = ownerViewId,
            });
        }

        DirectShape? existingContextBuildings = FindExistingContextBuildingsDirectShape(doc);
        if (existingContextBuildings is not null)
        {
            state.ExistingContextBuildingsElementId = existingContextBuildings.Id.Value;
        }

        return state;
    }

    /// <summary>
    /// Executes the full Kanizu bootstrap sync: either creates a brand-new project from the Kanizu
    /// StarterKit template or re-syncs in place on <paramref name="openDocument"/>.
    /// </summary>
    public static (Document? Document, KanizuBootstrapSyncResult Result) Execute(
        Application application,
        string manifestPath,
        KanizuBootstrapSyncOptions? options = null,
        Document? openDocument = null,
        bool closeCreatedDocumentAfterSave = false)
    {
        if (application is null)
        {
            throw new ArgumentNullException(nameof(application));
        }

        LoadedKanizuBootstrap loaded = KanizuBootstrapManifestLoader.Load(manifestPath);
        KanizuBootstrapSyncOptions effectiveOptions = options ?? new KanizuBootstrapSyncOptions();

        if (effectiveOptions.Mode == KanizuBootstrapSyncMode.SyncIntoOpenDocument)
        {
            if (openDocument is null)
            {
                throw new InvalidOperationException(
                    "SyncIntoOpenDocument mode requires an active editable Revit project document.");
            }

            EnsureEditableProjectDocument(openDocument);
            KanizuBootstrapSyncResult inPlaceResult = ExecuteOnDocument(openDocument, loaded, effectiveOptions, createdFromTemplate: false);
            return (openDocument, inPlaceResult);
        }

        // CreateNewProject mode: Step 1 resolves StarterKit template and opens a fresh project document.
        (Document createdDoc, string resolvedTemplatePath, bool usedStarterKitBootstrapper, HashSet<long> step1CreatedLevelIds, List<string> templateWarnings) =
            CreateNewProjectDocument(application, loaded, effectiveOptions);

        try
        {
            KanizuBootstrapSyncResult result = ExecuteOnDocument(
                createdDoc,
                loaded,
                effectiveOptions,
                createdFromTemplate: true,
                resolvedTemplatePath: resolvedTemplatePath,
                usedStarterKitBootstrapper: usedStarterKitBootstrapper,
                step1CreatedLevelIds: step1CreatedLevelIds,
                initialWarnings: templateWarnings);

            if (!string.IsNullOrWhiteSpace(effectiveOptions.SaveAsRvtPath))
            {
                string fullSavePath = Path.GetFullPath(effectiveOptions.SaveAsRvtPath!.Trim());
                string? saveDir = Path.GetDirectoryName(fullSavePath);
                if (!string.IsNullOrEmpty(saveDir))
                {
                    Directory.CreateDirectory(saveDir);
                }

                SaveAsOptions saveOptions = new()
                {
                    OverwriteExistingFile = true,
                    Compact = true,
                };
                createdDoc.SaveAs(fullSavePath, saveOptions);
                result.SavedRvtPath = fullSavePath;
                result.DocumentTitle = createdDoc.Title ?? Path.GetFileNameWithoutExtension(fullSavePath);
            }

            if (closeCreatedDocumentAfterSave)
            {
                createdDoc.Close(false);
                return (null, result);
            }

            return (createdDoc, result);
        }
        catch
        {
            if (createdDoc.IsValidObject)
            {
                try
                {
                    createdDoc.Close(false);
                }
                catch (Exception)
                {
                    // Best-effort cleanup of failed new document.
                }
            }

            throw;
        }
    }

    private static KanizuBootstrapSyncResult ExecuteOnDocument(
        Document doc,
        LoadedKanizuBootstrap loaded,
        KanizuBootstrapSyncOptions options,
        bool createdFromTemplate,
        string? resolvedTemplatePath = null,
        bool usedStarterKitBootstrapper = false,
        HashSet<long>? step1CreatedLevelIds = null,
        IReadOnlyList<string>? initialWarnings = null)
    {
        EnsureEditableProjectDocument(doc);

        KanizuBootstrapExistingDocumentState existingState = ReadExistingDocumentState(doc);
        KanizuBootstrapSyncOptions planOptions = new()
        {
            Mode = createdFromTemplate ? KanizuBootstrapSyncMode.CreateNewProject : KanizuBootstrapSyncMode.SyncIntoOpenDocument,
            ExplicitTemplatePath = resolvedTemplatePath ?? options.ExplicitTemplatePath,
            ProjectTemplatesDirectory = options.ProjectTemplatesDirectory,
            PreferJapaneseTemplates = options.PreferJapaneseTemplates,
            DxfOutputDirectory = options.DxfOutputDirectory,
            SaveAsRvtPath = options.SaveAsRvtPath,
            IncludeSiteMapDxf = options.IncludeSiteMapDxf,
            IncludeFloorGdbDxfs = options.IncludeFloorGdbDxfs,
            IncludeContextBuildings3D = options.IncludeContextBuildings3D,
            IncludeShellImport = options.IncludeShellImport,
            IncludeVerticalImport = options.IncludeVerticalImport,
            ContextBuildingsOptions = options.ContextBuildingsOptions ?? new ContextBuildingsPlanOptions(),
        };

        KanizuBootstrapSyncPlan plan = KanizuBootstrapSyncPlanner.Plan(loaded, planOptions, existingState);

        KanizuBootstrapSyncResult result = new()
        {
            Succeeded = true,
            StationId = loaded.Manifest.StationId,
            StationName = loaded.Manifest.StationName,
            DocumentTitle = doc.Title ?? string.Empty,
            ProjectEpsg = plan.CoordinatePlan.ProjectEpsg,
        };

        if (initialWarnings is not null)
        {
            result.Warnings.AddRange(initialWarnings);
        }

        result.Warnings.AddRange(plan.Warnings);

        // Step 1 summary
        result.Steps.Add(new KanizuBootstrapStepSummary(
            KanizuBootstrapSyncPlanner.StepTemplate,
            "Template",
            "ok",
            createdFromTemplate
                ? $"Created from '{Path.GetFileName(resolvedTemplatePath ?? "template.rte")}'"
                    + (usedStarterKitBootstrapper ? " via Kanizu StarterKit bootstrapper." : ".")
                : $"Re-syncing open document '{doc.Title}'."));

        // Step 2: Shared coordinates & geodetic metadata
        ApplySharedCoordinates(doc, loaded, plan.CoordinatePlan, result);

        // Step 3: Create / match levels and FloorPlan views
        Dictionary<string, (Level Level, ViewPlan FloorPlan)> levelsByKey =
            SyncLevelsAndFloorPlans(doc, plan.Levels, step1CreatedLevelIds, result);

        // Step 4: Site Map DXF (ImportPlacement.Shared, ThisViewOnly = false)
        ExecuteDxfLinkStep(
            doc,
            KanizuBootstrapSyncPlanner.StepSiteMapDxf,
            "Site Map DXF",
            plan.SiteMapDxfPlan,
            plan.CoordinatePlan,
            levelsByKey,
            result);

        // Step 5: Per-floor 2D GDB Reference DXFs (ImportPlacement.Shared, ThisViewOnly = true)
        ExecuteFloorGdbDxfSteps(doc, plan.FloorGdbDxfPlans, plan.CoordinatePlan, levelsByKey, result);

        // Step 6: Lightweight 3D Surrounding PLATEAU Buildings (KNZ_Ref_ContextBuildings_3D)
        ExecuteContextBuildingsStep(doc, plan.ContextBuildingsPlan, plan.CoordinatePlan, result);

        // Step 7: Native 3D ShellImport (station-shell.v2.json)
        ExecuteShellImportStep(doc, plan.ShellImportPlan, result);

        // Step 8: Native 3D VerticalImport (vertical-circulation.v2.json)
        ExecuteVerticalImportStep(doc, plan.VerticalImportPlan, result);

        return result;
    }

    private static (Document Document, string TemplatePath, bool UsedStarterKitBootstrapper, HashSet<long> Step1CreatedLevelIds, List<string> Warnings) CreateNewProjectDocument(
        Application app,
        LoadedKanizuBootstrap loaded,
        KanizuBootstrapSyncOptions options)
    {
        List<string> warnings = new();
        HashSet<long> step1CreatedLevelIds = new();
        string templatePath = ResolveRuntimeTemplatePath(app, options);

        // Build NewKanizuLevelSpec list in internal elevation (relative to anchor.elevationTpM).
        double anchorTp = loaded.Manifest.Anchor!.ElevationTpM;
        List<NewKanizuLevelSpec> starterLevels = loaded.Manifest.Levels
            .OrderBy(l => l.ElevationTpM)
            .ThenBy(l => l.Ordinal)
            .Select(l => new NewKanizuLevelSpec(
                l.Name.Trim(),
                l.Ordinal,
                l.ElevationTpM - anchorTp,
                l.Name.Trim()))
            .ToList();

        // Try full Kanizu StarterKit bootstrap first (mints ModelId, stamps authoring role & standard v3, levels, GIS views).
        try
        {
            NewKanizuProjectOptions starterOptions = new()
            {
                StationName = loaded.Manifest.StationName.Trim(),
                StationCode = loaded.Manifest.StationId.Trim(),
                InitializationMode = NewKanizuProjectInitializationMode.CreateFromTemplate,
                TemplatePath = templatePath,
                Levels = starterLevels,
                CreateExportPlanViews = true,
                CreateWorkingPlanViews = true,
                CreateAreaPlanViews = false,
            };

            (Document? doc, NewKanizuProjectResult starterResult) = NewKanizuProjectBootstrapper.CreateNewProject(
                app,
                starterOptions,
                kitSpec: null,
                saveAsRvtPath: null,
                closeAfterSave: false);

            if (doc is not null)
            {
                warnings.AddRange(starterResult.Warnings);
                foreach (InitializedKanizuLevelResult lvl in starterResult.Levels)
                {
                    if (lvl.WasCreated && lvl.LevelElementId > 0)
                    {
                        step1CreatedLevelIds.Add(lvl.LevelElementId);
                    }
                }

                return (doc, templatePath, true, step1CreatedLevelIds, warnings);
            }
        }
        catch (Exception ex)
        {
            warnings.Add(
                $"StarterKit template bootstrapper fell back to plain NewProjectDocument('{Path.GetFileName(templatePath)}'): {ex.Message}");
        }

        Document fallbackDoc = app.NewProjectDocument(templatePath)
            ?? throw new InvalidOperationException($"Revit failed to create a new project document from '{templatePath}'.");
        return (fallbackDoc, templatePath, false, step1CreatedLevelIds, warnings);
    }

    private static string ResolveRuntimeTemplatePath(Application app, KanizuBootstrapSyncOptions options)
    {
        if (!string.IsNullOrWhiteSpace(options.ExplicitTemplatePath))
        {
            return StarterKitProjectTemplateResolver.ResolveProjectTemplatePath(
                projectTemplatesDirectory: null,
                explicitSeedTemplatePath: options.ExplicitTemplatePath,
                preferJapanese: options.PreferJapaneseTemplates);
        }

        // Check remembered Kanizu StarterKit template first.
        string revitYear = ResolveRevitYear(app);
        StarterKitSettingsStore settingsStore = new();
        string? remembered = settingsStore.ResolveExistingTemplatePath(
            revitYear,
            kitVersion: "1.0.0",
            templateFileName: StarterKitSettingsStore.DefaultTemplateFileName);
        if (!string.IsNullOrWhiteSpace(remembered) && File.Exists(remembered))
        {
            return remembered!;
        }

        // Fall back to StarterKitProjectTemplateResolver on configured or Revit default template directory.
        string? templatesDir = options.ProjectTemplatesDirectory;
        if (string.IsNullOrWhiteSpace(templatesDir))
        {
            string? defaultProjectTemplate = SafeRead(() => app.DefaultProjectTemplate);
            if (!string.IsNullOrWhiteSpace(defaultProjectTemplate))
            {
                if (File.Exists(defaultProjectTemplate)
                    && defaultProjectTemplate!.EndsWith(".rte", StringComparison.OrdinalIgnoreCase))
                {
                    return Path.GetFullPath(defaultProjectTemplate);
                }

                templatesDir = Path.GetDirectoryName(defaultProjectTemplate);
            }
        }

        if (string.IsNullOrWhiteSpace(templatesDir))
        {
            string programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            templatesDir = Path.Combine(programData, "Autodesk", $"RVT {revitYear}", "Templates");
        }

        return StarterKitProjectTemplateResolver.ResolveProjectTemplatePath(
            templatesDir,
            explicitSeedTemplatePath: null,
            preferJapanese: options.PreferJapaneseTemplates || SafeIsJapanese(app));
    }

    private static void ApplySharedCoordinates(
        Document doc,
        LoadedKanizuBootstrap loaded,
        BootstrapCoordinateSetupPlan coordPlan,
        KanizuBootstrapSyncResult result)
    {
        CrsRegistry registry = new();
        CrsReference crsRef = registry.TryGetByEpsgCode(coordPlan.ProjectEpsg, out CrsDefinition? definition) && definition is not null
            ? definition.ToReference()
            : new CrsReference
            {
                EpsgCode = coordPlan.ProjectEpsg,
                NameSnapshot = $"EPSG:{coordPlan.ProjectEpsg}",
            };

        PlacementIntent intent = new()
        {
            SelectedCrs = crsRef,
            SelectedOrigin = new ProjectOrigin
            {
                Latitude = coordPlan.Latitude,
                Longitude = coordPlan.Longitude,
                ElevationMeters = coordPlan.ElevationTpMeters,
            },
            SelectedProjectedCoordinate = new ProjectedCoordinate(coordPlan.EastingMeters, coordPlan.NorthingMeters),
            TrueNorthAngle = coordPlan.TrueNorthAngleDeg,
            Confidence = GeoConfidenceLevel.Verified,
            SetupSource = $"kanizu.revit-bootstrap:{loaded.Manifest.StationId}",
            ApplyMode = PlacementApplyMode.ProjectLocationAndAngle,
            AnchorTarget = PlacementAnchorTarget.SurveyPoint,
        };

        // Preserve existing ModelId / FederationMode / GisStationFolder when updating georeference.
        GeoProjectInfoStorage geoStore = new();
        RevitDocumentHandle handle = new(doc);
        GeoProjectInfo? previousInfo = geoStore.Load(handle);

        RevitGeoPlacementService placementService = new(geoProjectInfoStore: geoStore);
        PlacementApplyResult applyResult = placementService.ApplyPlacement(handle, intent);

        // Enrich GeoProjectInfo with verticalDatumEpsg, northReference, and preserved station/model metadata.
        GeoProjectInfo updatedInfo = applyResult.SavedGeoProjectInfo;
        updatedInfo.VerticalDatumEpsg = coordPlan.VerticalDatumEpsg;
        updatedInfo.NorthReference = coordPlan.NorthReference;
        if (!string.IsNullOrWhiteSpace(previousInfo?.ModelId))
        {
            updatedInfo.ModelId = previousInfo!.ModelId;
        }

        if (!string.IsNullOrWhiteSpace(previousInfo?.FederationMode))
        {
            updatedInfo.FederationMode = previousInfo!.FederationMode;
            updatedInfo.FederationHubModelId = previousInfo.FederationHubModelId;
        }

        string? stationFolder = TryInferStationFolder(loaded.Paths.BootstrapDirectory);
        if (!string.IsNullOrWhiteSpace(stationFolder))
        {
            updatedInfo.GisStationFolder = stationFolder;
        }
        else if (!string.IsNullOrWhiteSpace(previousInfo?.GisStationFolder))
        {
            updatedInfo.GisStationFolder = previousInfo!.GisStationFolder;
        }

        using (RevitTransaction tx = new(doc, "Kanizu Bootstrap: Save Geodetic Metadata"))
        {
            tx.Start();
            geoStore.Save(handle, updatedInfo);
            tx.Commit();
        }

        string vDatum = coordPlan.VerticalDatumEpsg.HasValue
            ? $" / VDatum EPSG:{coordPlan.VerticalDatumEpsg.Value}"
            : string.Empty;
        string northText = coordPlan.NorthReference.HasValue
            ? $" / {coordPlan.NorthReference.Value.ToContractString()}"
            : string.Empty;

        result.Steps.Add(new KanizuBootstrapStepSummary(
            KanizuBootstrapSyncPlanner.StepCoordinates,
            "Shared Coordinates",
            "ok",
            $"Applied EPSG:{coordPlan.ProjectEpsg}{vDatum}{northText} at E={coordPlan.EastingMeters:F3} m, N={coordPlan.NorthingMeters:F3} m, Z={coordPlan.ElevationTpMeters:F2} m T.P., TrueNorth={coordPlan.TrueNorthAngleDeg:F3}°."));
    }

    private static Dictionary<string, (Level Level, ViewPlan FloorPlan)> SyncLevelsAndFloorPlans(
        Document doc,
        IReadOnlyList<BootstrapLevelSyncItem> levelPlans,
        HashSet<long>? step1CreatedLevelIds,
        KanizuBootstrapSyncResult result)
    {
        Dictionary<string, (Level Level, ViewPlan FloorPlan)> map = new(StringComparer.OrdinalIgnoreCase);

        ViewFamilyType? floorPlanType = new FilteredElementCollector(doc)
            .OfClass(typeof(ViewFamilyType))
            .Cast<ViewFamilyType>()
            .FirstOrDefault(vft => vft.ViewFamily == ViewFamily.FloorPlan);

        using (RevitTransaction tx = new(doc, "Kanizu Bootstrap: Sync Levels & Floor Plans"))
        {
            tx.Start();

            Dictionary<long, List<ViewPlan>> existingPlanGroups = GroupFloorPlansByLevelId(doc);

            foreach (BootstrapLevelSyncItem item in levelPlans)
            {
                double targetFeet = item.InternalElevationMeters * MetersToFeet;
                Level? level = null;

                if (item.MatchedLevelElementId.HasValue)
                {
                    level = doc.GetElement(new ElementId(item.MatchedLevelElementId.Value)) as Level;
                }

                if (level is null)
                {
                    level = Level.Create(doc, targetFeet);
                    TryRenameElement(level, item.Name);
                    result.LevelsCreated++;
                }
                else
                {
                    double deltaFeet = targetFeet - level.ProjectElevation;
                    if (Math.Abs(deltaFeet) > LevelMoveToleranceFeet)
                    {
                        try
                        {
                            ElementTransformUtils.MoveElement(doc, level.Id, new XYZ(0.0d, 0.0d, deltaFeet));
                        }
                        catch (Exception ex)
                        {
                            result.Warnings.Add($"Could not adjust level '{level.Name}' elevation: {ex.Message}");
                        }
                    }

                    if (step1CreatedLevelIds is not null && step1CreatedLevelIds.Contains(level.Id.Value))
                    {
                        result.LevelsCreated++;
                    }
                    else
                    {
                        result.LevelsReused++;
                    }
                }

                TrySetSharedString(level, GisSharedParameters.LevelId, item.LevelId);
                TrySetSharedString(level, GisSharedParameters.ShortName, item.Name);
                TrySetSharedInt(level, GisSharedParameters.Ordinal, item.Ordinal);

                ViewPlan? floorPlan = null;
                if (item.MatchedFloorPlanViewId.HasValue)
                {
                    ViewPlan? matched = doc.GetElement(new ElementId(item.MatchedFloorPlanViewId.Value)) as ViewPlan;
                    if (matched is not null
                        && !matched.Name.StartsWith("GIS_Export_", StringComparison.OrdinalIgnoreCase))
                    {
                        floorPlan = matched;
                    }
                }

                if (floorPlan is null)
                {
                    floorPlan = SelectPreferredFloorPlan(item.Name, level.Id.Value, existingPlanGroups);
                }

                if (floorPlan is null && floorPlanType is not null)
                {
                    floorPlan = ViewPlan.Create(doc, floorPlanType.Id, level.Id);
                    TryRenameElement(floorPlan, item.TargetFloorPlanViewName);
                    if (!existingPlanGroups.TryGetValue(level.Id.Value, out List<ViewPlan>? group))
                    {
                        group = new List<ViewPlan>();
                        existingPlanGroups[level.Id.Value] = group;
                    }

                    group.Add(floorPlan);
                    result.FloorPlanViewsCreated++;
                }

                if (floorPlan is not null)
                {
                    map[item.LevelId] = (level, floorPlan);
                    map[item.Name] = (level, floorPlan);
                }
                else
                {
                    result.Warnings.Add($"No FloorPlan ViewFamilyType found; level '{item.Name}' has no floor plan view for 2D GDB linking.");
                }
            }

            tx.Commit();
        }

        result.Steps.Add(new KanizuBootstrapStepSummary(
            KanizuBootstrapSyncPlanner.StepLevels,
            "Levels & Floor Plans",
            "ok",
            $"{result.LevelsCreated} created, {result.LevelsReused} matched, {result.FloorPlanViewsCreated} floor plan view(s) created."));

        return map;
    }

    private static void ExecuteDxfLinkStep(
        Document doc,
        string stepId,
        string stepTitle,
        BootstrapDxfLinkPlan linkPlan,
        BootstrapCoordinateSetupPlan coordPlan,
        Dictionary<string, (Level Level, ViewPlan FloorPlan)> levelsByKey,
        KanizuBootstrapSyncResult result)
    {
        if (linkPlan.Action == BootstrapDxfLinkAction.SkipDisabled
            || linkPlan.Action == BootstrapDxfLinkAction.SkipMissingSource)
        {
            result.Steps.Add(new KanizuBootstrapStepSummary(
                stepId,
                stepTitle,
                "skipped",
                linkPlan.Action == BootstrapDxfLinkAction.SkipDisabled
                    ? "Disabled by options."
                    : "Source GeoJSON not present."));
            return;
        }

        string detail = WriteAndLinkOrReloadDxf(doc, linkPlan, coordPlan, levelsByKey, result);
        result.Steps.Add(new KanizuBootstrapStepSummary(stepId, stepTitle, "ok", detail));
    }

    private static void ExecuteFloorGdbDxfSteps(
        Document doc,
        IReadOnlyList<BootstrapDxfLinkPlan> floorPlans,
        BootstrapCoordinateSetupPlan coordPlan,
        Dictionary<string, (Level Level, ViewPlan FloorPlan)> levelsByKey,
        KanizuBootstrapSyncResult result)
    {
        int linked = 0;
        int reloaded = 0;
        int skipped = 0;

        foreach (BootstrapDxfLinkPlan linkPlan in floorPlans)
        {
            if (linkPlan.Action == BootstrapDxfLinkAction.SkipDisabled
                || linkPlan.Action == BootstrapDxfLinkAction.SkipMissingSource)
            {
                skipped++;
                continue;
            }

            int beforeCreated = result.DxfLinksCreated;
            int beforeReloaded = result.DxfLinksReloaded;
            WriteAndLinkOrReloadDxf(doc, linkPlan, coordPlan, levelsByKey, result);
            linked += result.DxfLinksCreated - beforeCreated;
            reloaded += result.DxfLinksReloaded - beforeReloaded;
        }

        result.Steps.Add(new KanizuBootstrapStepSummary(
            KanizuBootstrapSyncPlanner.StepFloorGdbDxfs,
            "Per-Floor 2D GDB DXFs",
            floorPlans.Count == 0 ? "skipped" : "ok",
            $"{linked} linked (ThisViewOnly), {reloaded} reloaded in place, {skipped} skipped."));
    }

    private static string WriteAndLinkOrReloadDxf(
        Document doc,
        BootstrapDxfLinkPlan linkPlan,
        BootstrapCoordinateSetupPlan coordPlan,
        Dictionary<string, (Level Level, ViewPlan FloorPlan)> levelsByKey,
        KanizuBootstrapSyncResult result)
    {
        BootstrapDxfPlanResult dxfPlan = KanizuBootstrapDxfPlanner.PlanFromGeoJsonFile(
            linkPlan.SourceGeoJsonPath,
            linkPlan.Kind);
        result.Warnings.AddRange(dxfPlan.Warnings);

        if (dxfPlan.IsEmpty)
        {
            string msg = $"{linkPlan.OutputDxfFileName}: source GeoJSON produced no 2D geometry; skipped.";
            result.Warnings.Add(msg);
            return msg;
        }

        List<PlateauContextOutlinesDxfWriter.OutlineFeature> outlines = dxfPlan.Outlines
            .Select(o => new PlateauContextOutlinesDxfWriter.OutlineFeature(
                o.Layer,
                o.VerticesMetres,
                sourceId: o.SourceId,
                layerColor: new DxfLayerColor(o.Color.TrueColor, o.Color.Aci)))
            .ToList();

        List<PlateauContextOutlinesDxfWriter.LineFeature> lines = dxfPlan.Lines
            .Select(l => new PlateauContextOutlinesDxfWriter.LineFeature(
                l.Layer,
                l.VerticesMetres,
                sourceId: l.SourceId,
                layerColor: new DxfLayerColor(l.Color.TrueColor, l.Color.Aci)))
            .ToList();

        string? outDir = Path.GetDirectoryName(linkPlan.OutputDxfPath);
        if (!string.IsNullOrEmpty(outDir))
        {
            Directory.CreateDirectory(outDir);
        }

        Vector3d crsMarker = new(
            coordPlan.EastingMeters,
            coordPlan.NorthingMeters,
            coordPlan.ElevationTpMeters);

        using (StreamWriter writer = new(linkPlan.OutputDxfPath, append: false, encoding: Encoding.ASCII))
        {
            PlateauContextOutlinesDxfWriter.WriteResult writeResult = PlateauContextOutlinesDxfWriter.Write(
                writer,
                outlines,
                Array.Empty<PlateauContextOutlinesDxfWriter.AreaFeature>(),
                lines,
                crsMarker,
                Vector3d.Zero,
                PlateauDxfRoadFillMode.R12SolidTriangles);
            result.Warnings.AddRange(writeResult.Warnings);
        }

        // Idempotent reload in place if an existing reloadable CADLinkType was matched.
        if (linkPlan.Action == BootstrapDxfLinkAction.ReloadExistingLink
            && linkPlan.ExistingCadLinkTypeId.HasValue)
        {
            CADLinkType? existingLink = doc.GetElement(new ElementId(linkPlan.ExistingCadLinkTypeId.Value)) as CADLinkType;
            if (existingLink is not null && existingLink.IsExternalFileReference())
            {
                using RevitTransaction tx = new(doc, $"Kanizu Bootstrap: Reload {linkPlan.OutputDxfFileName}");
                try
                {
                    tx.Start();
                    LinkLoadResult? reloadResult = existingLink.LoadFrom(linkPlan.OutputDxfPath);
                    if (reloadResult is not null && LinkLoadResult.IsCodeSuccess(reloadResult.LoadResult))
                    {
                        tx.Commit();
                        result.DxfLinksReloaded++;
                        return $"Reloaded existing link '{linkPlan.OutputDxfFileName}' ({dxfPlan.PolygonCount} poly, {dxfPlan.LineCount} line, {dxfPlan.PointCount} pt).";
                    }

                    if (tx.GetStatus() == TransactionStatus.Started)
                    {
                        tx.RollBack();
                    }

                    result.Warnings.Add(
                        $"Reloading existing CADLinkType for '{linkPlan.OutputDxfFileName}' returned {reloadResult?.LoadResult}; linking fresh copy.");
                }
                catch (Exception ex)
                {
                    if (tx.GetStatus() == TransactionStatus.Started)
                    {
                        tx.RollBack();
                    }

                    result.Warnings.Add(
                        $"Reloading existing CADLinkType for '{linkPlan.OutputDxfFileName}' failed ({ex.Message}); linking fresh copy.");
                }
            }
        }

        View? targetView = ResolveTargetView(doc, linkPlan, levelsByKey);
        if (linkPlan.ThisViewOnly && targetView is null)
        {
            string skipMsg =
                $"Skipped view-specific link '{linkPlan.OutputDxfFileName}': matching FloorPlan view for level '{linkPlan.TargetLevelName ?? linkPlan.TargetLevelId}' was not found.";
            result.Warnings.Add(skipMsg);
            return skipMsg;
        }

        PlateauContextDxfImporter importer = new();
        importer.LinkDxf(
            doc,
            linkPlan.OutputDxfPath,
            targetView,
            linkPlan.UseSharedPlacement ? ImportPlacement.Shared : ImportPlacement.Origin,
            linkPlan.ThisViewOnly);

        result.DxfLinksCreated++;
        string viewInfo = targetView is not null ? $" on view '{targetView.Name}'" : string.Empty;
        string viewOnlyTag = linkPlan.ThisViewOnly ? " [ThisViewOnly]" : " [Shared]";
        return $"Linked '{linkPlan.OutputDxfFileName}'{viewInfo}{viewOnlyTag} ({dxfPlan.PolygonCount} poly, {dxfPlan.LineCount} line, {dxfPlan.PointCount} pt).";
    }

    private static void ExecuteContextBuildingsStep(
        Document doc,
        BootstrapContextBuildingsPlan ctxPlan,
        BootstrapCoordinateSetupPlan coordPlan,
        KanizuBootstrapSyncResult result)
    {
        if (ctxPlan.Action == BootstrapContextBuildingsAction.SkipDisabled)
        {
            result.Steps.Add(new KanizuBootstrapStepSummary(
                KanizuBootstrapSyncPlanner.StepContextBuildings3D,
                "3D Context Buildings",
                "skipped",
                "Disabled by options."));
            return;
        }

        if (ctxPlan.Action == BootstrapContextBuildingsAction.SkipEmpty)
        {
            bool removedStale = TryDeleteExistingContextBuildings(doc, ctxPlan.ExistingElementId, result);
            string detail = $"No qualifying KNZ_SITE_BUILDING features with heightM > 0.5 m (seen: {ctxPlan.TotalBuildingFeaturesSeen})"
                + (removedStale ? "; removed stale KNZ_Ref_ContextBuildings_3D." : ".");
            result.Steps.Add(new KanizuBootstrapStepSummary(
                KanizuBootstrapSyncPlanner.StepContextBuildings3D,
                "3D Context Buildings",
                "skipped",
                detail));
            return;
        }

        VerticalImportReferenceFrame? frame = ResolveContextBuildingsReferenceFrame(doc, coordPlan);
        if (frame is null)
        {
            string warn = "Skipping 3D context buildings: could not resolve shared-coordinate reference frame.";
            result.Warnings.Add(warn);
            result.Steps.Add(new KanizuBootstrapStepSummary(
                KanizuBootstrapSyncPlanner.StepContextBuildings3D,
                "3D Context Buildings",
                "skipped",
                warn));
            return;
        }

        double shortCurveTol = doc.Application.ShortCurveTolerance;

        using RevitTransaction tx = new(doc, "Kanizu Bootstrap: Sync 3D Context Buildings");
        try
        {
            tx.Start();

            ElementId materialId = GetOrCreateContextBuildingMaterial(doc, ctxPlan.MaterialName);
            SolidOptions solidOptions = new(materialId, ElementId.InvalidElementId);

            List<GeometryObject> solids = new(ctxPlan.Buildings.Count);
            int failedPrisms = 0;

            foreach (BootstrapContextBuildingPrism prism in ctxPlan.Buildings)
            {
                Solid? solid = TryExtrudeBuildingPrism(prism, frame, shortCurveTol, solidOptions);
                if (solid is not null && solid.Volume > 1e-6d)
                {
                    solids.Add(solid);
                }
                else
                {
                    failedPrisms++;
                }
            }

            if (solids.Count == 0)
            {
                tx.RollBack();
                string warn = $"No valid 3D context building extrusions could be built ({failedPrisms} skipped).";
                result.Warnings.Add(warn);
                result.Steps.Add(new KanizuBootstrapStepSummary(
                    KanizuBootstrapSyncPlanner.StepContextBuildings3D,
                    "3D Context Buildings",
                    "skipped",
                    warn));
                return;
            }

            DirectShape? existingDs = ctxPlan.ExistingElementId.HasValue
                ? doc.GetElement(new ElementId(ctxPlan.ExistingElementId.Value)) as DirectShape
                : FindExistingContextBuildingsDirectShape(doc);

            bool replaced = false;
            ElementId massCatId = new(BuiltInCategory.OST_Mass);
            DirectShape targetDs;

            if (existingDs is not null
                && existingDs.Category is not null
                && existingDs.Category.Id == massCatId)
            {
                targetDs = existingDs;
                replaced = true;
            }
            else
            {
                if (existingDs is not null)
                {
                    doc.Delete(existingDs.Id);
                    replaced = true;
                }

                targetDs = DirectShape.CreateElement(doc, massCatId);
            }

            targetDs.ApplicationId = ctxPlan.ApplicationId;
            targetDs.ApplicationDataId = ctxPlan.ElementName;
            targetDs.Name = ctxPlan.ElementName;
            targetDs.SetShape(solids);

            tx.Commit();

            result.ContextBuildingsExtruded = solids.Count;
            result.ContextBuildingsReplaced = replaced;
            if (failedPrisms > 0)
            {
                result.Warnings.Add($"Skipped {failedPrisms} malformed surrounding building polygon(s) during 3D prism extrusion.");
            }

            result.Steps.Add(new KanizuBootstrapStepSummary(
                KanizuBootstrapSyncPlanner.StepContextBuildings3D,
                "3D Context Buildings",
                "ok",
                $"{(replaced ? "Replaced" : "Created")} '{ctxPlan.ElementName}' (OST_Mass) with {solids.Count} LOD1 prism(s)"
                + (ctxPlan.SkippedByCapCount > 0 ? $" (capped +{ctxPlan.SkippedByCapCount} farther buildings)." : ".")));
        }
        catch (Exception ex)
        {
            if (tx.GetStatus() == TransactionStatus.Started)
            {
                tx.RollBack();
            }

            string warn = $"3D context buildings sync failed (non-fatal): {ex.Message}";
            result.Warnings.Add(warn);
            result.Steps.Add(new KanizuBootstrapStepSummary(
                KanizuBootstrapSyncPlanner.StepContextBuildings3D,
                "3D Context Buildings",
                "warning",
                warn));
        }
    }

    private static void ExecuteShellImportStep(
        Document doc,
        BootstrapHandoverStepPlan shellPlan,
        KanizuBootstrapSyncResult result)
    {
        if (shellPlan.Action != BootstrapHandoverAction.ExecuteImport || string.IsNullOrWhiteSpace(shellPlan.FilePath))
        {
            result.Steps.Add(new KanizuBootstrapStepSummary(
                KanizuBootstrapSyncPlanner.StepShellImport,
                "3D Station Shell Import",
                "skipped",
                shellPlan.Action == BootstrapHandoverAction.SkipDisabled
                    ? "Disabled by options."
                    : "station-shell.v2.json not present."));
            return;
        }

        try
        {
            StationShellDocument sourceDoc = StationShellParser.Load(shellPlan.FilePath!);
            ShellImportPlanRequest request = new()
            {
                Path = shellPlan.FilePath!,
                UpdateExistingOnChange = shellPlan.UpdateExistingOnChange,
            };

            ShellImportWork.Prepared prepared = ShellImportWork.Prepare(doc, request, sourceDoc);
            ShellImportApplyResponse apply = ShellImportWork.Apply(doc, prepared, request);

            result.ShellElementsCreated = apply.Created;
            result.ShellElementsUpdated = apply.Updated;
            if (apply.Warnings is not null)
            {
                foreach (var w in apply.Warnings)
                {
                    if (!string.IsNullOrWhiteSpace(w?.Message))
                    {
                        result.Warnings.Add($"[ShellImport:{w!.Code}] {w.Message}");
                    }
                }
            }

            result.Steps.Add(new KanizuBootstrapStepSummary(
                KanizuBootstrapSyncPlanner.StepShellImport,
                "3D Station Shell Import",
                "ok",
                $"Created {apply.Created}, updated {apply.Updated}, skipped {apply.Skipped}."));
        }
        catch (Exception ex)
        {
            string warn = $"ShellImport failed (non-fatal): {ex.Message}";
            result.Warnings.Add(warn);
            result.Steps.Add(new KanizuBootstrapStepSummary(
                KanizuBootstrapSyncPlanner.StepShellImport,
                "3D Station Shell Import",
                "warning",
                warn));
        }
    }

    private static void ExecuteVerticalImportStep(
        Document doc,
        BootstrapHandoverStepPlan verticalPlan,
        KanizuBootstrapSyncResult result)
    {
        if (verticalPlan.Action != BootstrapHandoverAction.ExecuteImport || string.IsNullOrWhiteSpace(verticalPlan.FilePath))
        {
            result.Steps.Add(new KanizuBootstrapStepSummary(
                KanizuBootstrapSyncPlanner.StepVerticalImport,
                "3D Vertical Circulation Import",
                "skipped",
                verticalPlan.Action == BootstrapHandoverAction.SkipDisabled
                    ? "Disabled by options."
                    : "vertical-circulation.v2.json not present."));
            return;
        }

        try
        {
            VerticalCirculationDocument sourceDoc = VerticalCirculationParser.Load(verticalPlan.FilePath!);
            VerticalImportPlanRequest request = new()
            {
                Path = verticalPlan.FilePath!,
                UpdateExistingOnChange = verticalPlan.UpdateExistingOnChange,
            };

            VerticalImportWork.Prepared prepared = VerticalImportWork.Prepare(doc, request, sourceDoc);
            VerticalImportApplyResponse apply = VerticalImportWork.Apply(doc, prepared, request);

            result.VerticalElementsCreated = apply.Created;
            result.VerticalElementsUpdated = apply.Updated;
            if (apply.Warnings is not null)
            {
                foreach (var w in apply.Warnings)
                {
                    if (!string.IsNullOrWhiteSpace(w?.Message))
                    {
                        result.Warnings.Add($"[VerticalImport:{w!.Code}] {w.Message}");
                    }
                }
            }

            result.Steps.Add(new KanizuBootstrapStepSummary(
                KanizuBootstrapSyncPlanner.StepVerticalImport,
                "3D Vertical Circulation Import",
                "ok",
                $"Created {apply.Created}, updated {apply.Updated}, skipped {apply.Skipped}."));
        }
        catch (Exception ex)
        {
            string warn = $"VerticalImport failed (non-fatal): {ex.Message}";
            result.Warnings.Add(warn);
            result.Steps.Add(new KanizuBootstrapStepSummary(
                KanizuBootstrapSyncPlanner.StepVerticalImport,
                "3D Vertical Circulation Import",
                "warning",
                warn));
        }
    }

    private static Solid? TryExtrudeBuildingPrism(
        BootstrapContextBuildingPrism prism,
        VerticalImportReferenceFrame frame,
        double shortCurveTol,
        SolidOptions solidOptions)
    {
        double baseZFeet = frame.ToLocalElevationFeet(prism.BaseElevationTpMeters);
        double heightFeet = prism.HeightMeters * MetersToFeet;
        if (heightFeet <= shortCurveTol)
        {
            return null;
        }

        CurveLoop? outerLoop = TryBuildCurveLoop(prism.ExteriorRingMetres, frame, baseZFeet, shortCurveTol);
        if (outerLoop is null)
        {
            return null;
        }

        List<CurveLoop> loops = new() { outerLoop };
        foreach (IReadOnlyList<(double X, double Y)> hole in prism.InteriorRingsMetres)
        {
            CurveLoop? holeLoop = TryBuildCurveLoop(hole, frame, baseZFeet, shortCurveTol);
            if (holeLoop is not null)
            {
                loops.Add(holeLoop);
            }
        }

        try
        {
            return GeometryCreationUtilities.CreateExtrusionGeometry(loops, XYZ.BasisZ, heightFeet, solidOptions);
        }
        catch (Exception)
        {
            // Fall back to outer shell only if an interior courtyard ring caused a Revit loop validation error.
            if (loops.Count > 1)
            {
                try
                {
                    return GeometryCreationUtilities.CreateExtrusionGeometry(
                        new List<CurveLoop> { outerLoop },
                        XYZ.BasisZ,
                        heightFeet,
                        solidOptions);
                }
                catch (Exception)
                {
                    return null;
                }
            }

            return null;
        }
    }

    private static CurveLoop? TryBuildCurveLoop(
        IReadOnlyList<(double X, double Y)> ringMetres,
        VerticalImportReferenceFrame frame,
        double zFeet,
        double shortCurveTol)
    {
        if (ringMetres.Count < 3)
        {
            return null;
        }

        List<XYZ> points = new(ringMetres.Count);
        foreach ((double easting, double northing) in ringMetres)
        {
            (double xFeet, double yFeet) = frame.ToLocalFeet(easting, northing);
            XYZ pt = new(xFeet, yFeet, zFeet);
            if (points.Count == 0 || points[points.Count - 1].DistanceTo(pt) > shortCurveTol)
            {
                points.Add(pt);
            }
        }

        while (points.Count > 1 && points[0].DistanceTo(points[points.Count - 1]) <= shortCurveTol)
        {
            points.RemoveAt(points.Count - 1);
        }

        if (points.Count < 3)
        {
            return null;
        }

        try
        {
            CurveLoop loop = new();
            for (int i = 0; i < points.Count; i++)
            {
                XYZ a = points[i];
                XYZ b = points[(i + 1) % points.Count];
                if (a.DistanceTo(b) <= shortCurveTol)
                {
                    return null;
                }

                loop.Append(Line.CreateBound(a, b));
            }

            return loop;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static ElementId GetOrCreateContextBuildingMaterial(Document doc, string materialName)
    {
        Material? existing = new FilteredElementCollector(doc)
            .OfClass(typeof(Material))
            .Cast<Material>()
            .FirstOrDefault(m => string.Equals(m.Name, materialName, StringComparison.OrdinalIgnoreCase));

        if (existing is not null)
        {
            return existing.Id;
        }

        try
        {
            ElementId createdId = Material.Create(doc, materialName);
            if (doc.GetElement(createdId) is Material mat)
            {
                mat.Color = new Color(200, 206, 212);
                mat.Transparency = 45;
                mat.Smoothness = 20;
                mat.Shininess = 10;
            }

            return createdId;
        }
        catch (Exception)
        {
            return ElementId.InvalidElementId;
        }
    }

    private static DirectShape? FindExistingContextBuildingsDirectShape(Document doc)
    {
        return new FilteredElementCollector(doc)
            .OfClass(typeof(DirectShape))
            .Cast<DirectShape>()
            .FirstOrDefault(ds =>
                string.Equals(ds.Name, KanizuBootstrapContract.ContextBuildingsElementName, StringComparison.OrdinalIgnoreCase)
                || (string.Equals(ds.ApplicationId, KanizuBootstrapContract.ContextBuildingsApplicationId, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(ds.ApplicationDataId, KanizuBootstrapContract.ContextBuildingsElementName, StringComparison.OrdinalIgnoreCase)));
    }

    private static bool TryDeleteExistingContextBuildings(
        Document doc,
        long? existingElementId,
        KanizuBootstrapSyncResult result)
    {
        DirectShape? existingDs = existingElementId.HasValue
            ? doc.GetElement(new ElementId(existingElementId.Value)) as DirectShape
            : FindExistingContextBuildingsDirectShape(doc);

        if (existingDs is null)
        {
            return false;
        }

        using RevitTransaction tx = new(doc, "Kanizu Bootstrap: Remove Stale 3D Context Buildings");
        try
        {
            tx.Start();
            doc.Delete(existingDs.Id);
            tx.Commit();
            return true;
        }
        catch (Exception ex)
        {
            if (tx.GetStatus() == TransactionStatus.Started)
            {
                tx.RollBack();
            }

            result.Warnings.Add($"Could not remove stale '{KanizuBootstrapContract.ContextBuildingsElementName}': {ex.Message}");
            return false;
        }
    }

    private static Dictionary<long, List<ViewPlan>> GroupFloorPlansByLevelId(Document doc)
    {
        Dictionary<long, List<ViewPlan>> groups = new();
        foreach (ViewPlan vp in new FilteredElementCollector(doc)
            .OfClass(typeof(ViewPlan))
            .Cast<ViewPlan>()
            .Where(v => !v.IsTemplate && v.ViewType == ViewType.FloorPlan && v.GenLevel is not null))
        {
            long levelId = vp.GenLevel!.Id.Value;
            if (!groups.TryGetValue(levelId, out List<ViewPlan>? list))
            {
                list = new List<ViewPlan>();
                groups[levelId] = list;
            }

            list.Add(vp);
        }

        return groups;
    }

    private static ViewPlan? SelectPreferredFloorPlan(
        string levelName,
        long levelId,
        Dictionary<long, List<ViewPlan>> floorPlanGroups)
    {
        if (!floorPlanGroups.TryGetValue(levelId, out List<ViewPlan>? views) || views.Count == 0)
        {
            return null;
        }

        List<KanizuBootstrapSyncPlanner.FloorPlanViewCandidate> candidates = views
            .Select(v => new KanizuBootstrapSyncPlanner.FloorPlanViewCandidate(
                v.Id.Value,
                v.Name ?? string.Empty,
                v.ViewTemplateId != ElementId.InvalidElementId))
            .ToList();

        KanizuBootstrapSyncPlanner.FloorPlanViewCandidate? selected =
            KanizuBootstrapSyncPlanner.SelectPreferredFloorPlanView(levelName, candidates);
        if (selected is null)
        {
            return null;
        }

        return views.FirstOrDefault(v => v.Id.Value == selected.ElementId);
    }

    private static View? ResolveTargetView(
        Document doc,
        BootstrapDxfLinkPlan linkPlan,
        Dictionary<string, (Level Level, ViewPlan FloorPlan)> levelsByKey)
    {
        if (!string.IsNullOrWhiteSpace(linkPlan.TargetLevelId)
            && levelsByKey.TryGetValue(linkPlan.TargetLevelId!, out (Level, ViewPlan) byId))
        {
            return byId.Item2;
        }

        if (!string.IsNullOrWhiteSpace(linkPlan.TargetLevelName)
            && levelsByKey.TryGetValue(linkPlan.TargetLevelName!, out (Level, ViewPlan) byName))
        {
            return byName.Item2;
        }

        // For view-specific per-floor overlays (ThisViewOnly == true), NEVER fall back to a different floor's ViewPlan.
        if (linkPlan.ThisViewOnly)
        {
            return null;
        }

        return new FilteredElementCollector(doc)
            .OfClass(typeof(ViewPlan))
            .Cast<ViewPlan>()
            .FirstOrDefault(v => !v.IsTemplate
                && v.ViewType == ViewType.FloorPlan
                && !v.Name.StartsWith("GIS_Export_", StringComparison.OrdinalIgnoreCase))
            ?? new FilteredElementCollector(doc)
                .OfClass(typeof(ViewPlan))
                .Cast<ViewPlan>()
                .FirstOrDefault(v => !v.IsTemplate && v.ViewType == ViewType.FloorPlan);
    }

    private static VerticalImportReferenceFrame? ResolveContextBuildingsReferenceFrame(
        Document doc,
        BootstrapCoordinateSetupPlan coordPlan)
    {
        try
        {
            PlateauImportReferenceContext? reference = ResolveReference(doc);
            if (reference is not null)
            {
                return new VerticalImportReferenceFrame
                {
                    ProjectEpsg = reference.ProjectCrs.EpsgCode > 0 ? reference.ProjectCrs.EpsgCode : coordPlan.ProjectEpsg,
                    AnchorEastingMeters = reference.AnchorProjectedCoordinate.Easting,
                    AnchorNorthingMeters = reference.AnchorProjectedCoordinate.Northing,
                    AnchorElevationMeters = reference.AnchorElevationMeters,
                    AnchorXFeet = reference.AnchorXFeet,
                    AnchorYFeet = reference.AnchorYFeet,
                    AnchorZFeet = reference.AnchorZFeet,
                    SharedEastToLocalX = reference.SharedEastToLocalX,
                    SharedEastToLocalY = reference.SharedEastToLocalY,
                    SharedNorthToLocalX = reference.SharedNorthToLocalX,
                    SharedNorthToLocalY = reference.SharedNorthToLocalY,
                };
            }
        }
        catch (Exception)
        {
            // Fall through to direct ActiveProjectLocation Jacobian fallback (works for EPSGs outside CrsRegistry).
        }

        return TryBuildReferenceFrameFromActiveProjectLocation(doc, coordPlan);
    }

    private static VerticalImportReferenceFrame? TryBuildReferenceFrameFromActiveProjectLocation(
        Document doc,
        BootstrapCoordinateSetupPlan coordPlan)
    {
        try
        {
            ProjectLocation? projectLocation = doc.ActiveProjectLocation;
            if (projectLocation is null)
            {
                return null;
            }

            XYZ anchorPoint = BasePoint.GetProjectBasePoint(doc)?.Position ?? XYZ.Zero;
            ProjectPosition anchor = projectLocation.GetProjectPosition(anchorPoint);
            ProjectPosition plusX = projectLocation.GetProjectPosition(new XYZ(anchorPoint.X + 1.0d, anchorPoint.Y, anchorPoint.Z));
            ProjectPosition plusY = projectLocation.GetProjectPosition(new XYZ(anchorPoint.X, anchorPoint.Y + 1.0d, anchorPoint.Z));

            double localXToSharedEast = plusX.EastWest - anchor.EastWest;
            double localXToSharedNorth = plusX.NorthSouth - anchor.NorthSouth;
            double localYToSharedEast = plusY.EastWest - anchor.EastWest;
            double localYToSharedNorth = plusY.NorthSouth - anchor.NorthSouth;
            double determinant = (localXToSharedEast * localYToSharedNorth) - (localYToSharedEast * localXToSharedNorth);
            if (Math.Abs(determinant) < 1e-9d)
            {
                return null;
            }

            return new VerticalImportReferenceFrame
            {
                ProjectEpsg = coordPlan.ProjectEpsg,
                AnchorEastingMeters = anchor.EastWest * FeetToMeters,
                AnchorNorthingMeters = anchor.NorthSouth * FeetToMeters,
                AnchorElevationMeters = anchor.Elevation * FeetToMeters,
                AnchorXFeet = anchorPoint.X,
                AnchorYFeet = anchorPoint.Y,
                AnchorZFeet = anchorPoint.Z,
                SharedEastToLocalX = localYToSharedNorth / determinant,
                SharedEastToLocalY = -localXToSharedNorth / determinant,
                SharedNorthToLocalX = -localYToSharedEast / determinant,
                SharedNorthToLocalY = localXToSharedEast / determinant,
            };
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static PlateauImportReferenceContext? ResolveReference(Document doc)
    {
        GeoProjectInfoStorage geoStore = new();
        ModuleStateStorage moduleStateStore = new();
        ProjectLocationReader reader = new(geoStore, moduleStateStore: moduleStateStore);
        CurrentProjectStateSummary currentState = reader.Read(doc);
        GeoProjectInfo? info = geoStore.Load(new RevitDocumentHandle(doc));
        CoordinateTransformer transformer = new(new CrsRegistry());
        PlateauImportReferenceResolver resolver = new(transformer, new RevitPlateauImportLocalBasisProvider(doc));
        return resolver.Resolve(currentState, info, PlateauImportReferenceSource.WorkingProjectBasePoint);
    }

    private static string? TryGetCadLinkFilePath(CADLinkType cadLink)
    {
        try
        {
            ExternalFileReference? extRef = cadLink.GetExternalFileReference();
            if (extRef is null)
            {
                return null;
            }

            ModelPath? modelPath = extRef.GetAbsolutePath() ?? extRef.GetPath();
            return modelPath is not null
                ? ModelPathUtils.ConvertModelPathToUserVisiblePath(modelPath)
                : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string? TryInferStationFolder(string bootstrapDirectory)
    {
        try
        {
            DirectoryInfo dir = new(bootstrapDirectory);
            if (string.Equals(dir.Name, "revit-bootstrap", StringComparison.OrdinalIgnoreCase)
                && dir.Parent is not null)
            {
                return dir.Parent.FullName;
            }
        }
        catch (Exception)
        {
            // Ignore filesystem lookup failure.
        }

        return null;
    }

    private static void EnsureEditableProjectDocument(Document doc)
    {
        if (doc.IsFamilyDocument)
        {
            throw new InvalidOperationException("Kanizu Bootstrap Sync cannot run on a family document.");
        }

        if (doc.IsReadOnly)
        {
            throw new InvalidOperationException("Kanizu Bootstrap Sync requires an editable Revit project document.");
        }

        if (doc.IsModifiable)
        {
            throw new InvalidOperationException("Close any active Revit transaction before running Kanizu Bootstrap Sync.");
        }
    }

    private static void TryRenameElement(Element element, string desiredName)
    {
        if (string.IsNullOrWhiteSpace(desiredName))
        {
            return;
        }

        try
        {
            element.Name = desiredName.Trim();
        }
        catch (Exception)
        {
            // Keep Revit's auto-assigned name if a collision occurs.
        }
    }

    private static string? ReadSharedString(Element element, string parameterName)
    {
        Parameter? param = GisSharedParameters.TryGet(parameterName, out GisParameterDefinition def)
            ? element.get_Parameter(def.Guid)
            : null;
        param ??= element.LookupParameter(parameterName);
        if (param is null || param.StorageType != StorageType.String)
        {
            return null;
        }

        string? value = param.AsString();
        return string.IsNullOrWhiteSpace(value) ? null : value!.Trim();
    }

    private static void TrySetSharedString(Element element, string parameterName, string value)
    {
        Parameter? param = GisSharedParameters.TryGet(parameterName, out GisParameterDefinition def)
            ? element.get_Parameter(def.Guid)
            : null;
        param ??= element.LookupParameter(parameterName);
        if (param is not null && !param.IsReadOnly && param.StorageType == StorageType.String)
        {
            param.Set(value ?? string.Empty);
        }
    }

    private static void TrySetSharedInt(Element element, string parameterName, int value)
    {
        Parameter? param = GisSharedParameters.TryGet(parameterName, out GisParameterDefinition def)
            ? element.get_Parameter(def.Guid)
            : null;
        param ??= element.LookupParameter(parameterName);
        if (param is not null && !param.IsReadOnly && param.StorageType == StorageType.Integer)
        {
            param.Set(value);
        }
    }

    private static string ResolveRevitYear(Application app)
    {
#if REVIT2027
        const string fallbackYear = "2027";
#elif REVIT2026
        const string fallbackYear = "2026";
#elif REVIT2025
        const string fallbackYear = "2025";
#else
        const string fallbackYear = "2024";
#endif
        return StarterKitInAppBuildConfigResolver.NormalizeRevitYear(
            SafeRead(() => app.VersionNumber),
            fallbackYear);
    }

    private static string? SafeRead(Func<string?> getter)
    {
        try
        {
            string? value = getter();
            return string.IsNullOrWhiteSpace(value) ? null : value!.Trim();
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static bool SafeIsJapanese(Application app)
    {
        try
        {
            return app.Language == LanguageType.Japanese;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
