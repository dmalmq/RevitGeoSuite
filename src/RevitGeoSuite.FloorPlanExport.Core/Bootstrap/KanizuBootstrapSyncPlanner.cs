using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using RevitGeoSuite.Core.Coordinates;
using RevitGeoSuite.FloorPlanExport.Core.StarterKit;

namespace RevitGeoSuite.FloorPlanExport.Core.Bootstrap;

/// <summary>
/// Pure-C# planner that computes a deterministic, idempotent <see cref="KanizuBootstrapSyncPlan"/>
/// from a validated <see cref="LoadedKanizuBootstrap"/> manifest, user options, and optional
/// existing Revit document snapshot.
/// </summary>
public static class KanizuBootstrapSyncPlanner
{
    public const string StepTemplate = "1.template";
    public const string StepCoordinates = "2.coordinates";
    public const string StepLevels = "3.levels";
    public const string StepSiteMapDxf = "4.site-map-dxf";
    public const string StepFloorGdbDxfs = "5.floor-gdb-dxfs";
    public const string StepContextBuildings3D = "6.context-buildings-3d";
    public const string StepShellImport = "7.shell-import";
    public const string StepVerticalImport = "8.vertical-import";

    private const double LevelElevationMatchToleranceMeters = 0.01d; // 10 mm

    private static readonly string[] CanonicalStepOrder =
    {
        StepTemplate,
        StepCoordinates,
        StepLevels,
        StepSiteMapDxf,
        StepFloorGdbDxfs,
        StepContextBuildings3D,
        StepShellImport,
        StepVerticalImport,
    };

    /// <summary>
    /// Computes the ordered bootstrap sync execution plan.
    /// Optionally pass <paramref name="siteMapGeoJsonContentOverride"/> for pure in-memory testing
    /// without reading <c>site-map.geojson</c> from disk.
    /// </summary>
    public static KanizuBootstrapSyncPlan Plan(
        LoadedKanizuBootstrap loaded,
        KanizuBootstrapSyncOptions? options = null,
        KanizuBootstrapExistingDocumentState? existingDocument = null,
        string? siteMapGeoJsonContentOverride = null)
    {
        if (loaded is null)
        {
            throw new ArgumentNullException(nameof(loaded));
        }

        KanizuBootstrapSyncOptions effectiveOptions = options ?? new KanizuBootstrapSyncOptions();
        KanizuBootstrapManifest manifest = loaded.Manifest;
        KanizuBootstrapResolvedPaths paths = loaded.Paths;
        List<string> warnings = new(loaded.Warnings);

        string dxfOutputDir = ResolveDxfOutputDirectory(paths.BootstrapDirectory, effectiveOptions.DxfOutputDirectory);

        // Step 1: Template resolution
        BootstrapTemplatePlan templatePlan = PlanTemplate(effectiveOptions, warnings);

        // Step 2: Shared coordinate setup
        BootstrapCoordinateSetupPlan coordinatePlan = PlanCoordinates(manifest, existingDocument, warnings);

        // Step 3: Levels sorted ascending by elevationTpM, then ordinal, then name
        List<BootstrapLevelSyncItem> levelPlans = PlanLevels(manifest, existingDocument);

        // Step 4: Site Map DXF plan (ImportPlacement.Shared, ThisViewOnly = false)
        BootstrapLevelSyncItem? siteTargetLevel = SelectSiteTargetLevel(levelPlans, manifest);
        BootstrapDxfLinkPlan siteMapDxfPlan = PlanSiteMapDxf(
            paths,
            dxfOutputDir,
            siteTargetLevel,
            effectiveOptions,
            existingDocument);

        // Step 5: Per-floor 2D GDB Reference DXFs (ImportPlacement.Shared, ThisViewOnly = true)
        List<BootstrapDxfLinkPlan> floorGdbDxfPlans = PlanFloorGdbDxfs(
            levelPlans,
            paths,
            dxfOutputDir,
            effectiveOptions,
            existingDocument);

        // Step 6: Lightweight toggleable 3D surrounding PLATEAU buildings (KNZ_Ref_ContextBuildings_3D)
        BootstrapContextBuildingsPlan contextBuildingsPlan = PlanContextBuildings(
            manifest,
            paths,
            effectiveOptions,
            existingDocument,
            siteMapGeoJsonContentOverride);
        warnings.AddRange(contextBuildingsPlan.Warnings);

        // Step 7 & 8: Native 3D ShellImport & VerticalImport handover delegation
        BootstrapHandoverStepPlan shellPlan = PlanHandoverStep(
            "station-shell",
            paths.StationShell,
            effectiveOptions.IncludeShellImport,
            warnings);

        BootstrapHandoverStepPlan verticalPlan = PlanHandoverStep(
            "vertical-circulation",
            paths.VerticalCirculation,
            effectiveOptions.IncludeVerticalImport,
            warnings);

        return new KanizuBootstrapSyncPlan(
            manifest,
            paths,
            effectiveOptions.Mode,
            templatePlan,
            coordinatePlan,
            Array.AsReadOnly(levelPlans.ToArray()),
            siteMapDxfPlan,
            Array.AsReadOnly(floorGdbDxfPlans.ToArray()),
            contextBuildingsPlan,
            shellPlan,
            verticalPlan,
            Array.AsReadOnly(CanonicalStepOrder),
            Array.AsReadOnly(warnings.ToArray()));
    }

    /// <summary>Lightweight pure-C# descriptor of a candidate FloorPlan view for one Revit level.</summary>
    public sealed class FloorPlanViewCandidate
    {
        public FloorPlanViewCandidate(long elementId, string name, bool hasViewTemplate)
        {
            ElementId = elementId;
            Name = name ?? string.Empty;
            HasViewTemplate = hasViewTemplate;
        }

        public long ElementId { get; }

        public string Name { get; }

        public bool HasViewTemplate { get; }
    }

    /// <summary>
    /// Selects the preferred non-export/working FloorPlan view on a level for per-floor
    /// <c>ThisViewOnly</c> GDB overlays: prefers an exact match to <paramref name="levelName"/>,
    /// then <c>GIS_Working_*</c>, then an untemplated non-export view, then any non-export view.
    /// Never selects <c>GIS_Export_*</c> views (returns <c>null</c> so a clean FloorPlan is created).
    /// </summary>
    public static FloorPlanViewCandidate? SelectPreferredFloorPlanView(
        string levelName,
        IReadOnlyList<FloorPlanViewCandidate>? candidates)
    {
        if (candidates is null || candidates.Count == 0)
        {
            return null;
        }

        string targetName = (levelName ?? string.Empty).Trim();
        FloorPlanViewCandidate? best = null;
        int bestRank = int.MaxValue;

        foreach (FloorPlanViewCandidate candidate in candidates)
        {
            if (candidate is null)
            {
                continue;
            }

            string viewName = candidate.Name.Trim();
            if (viewName.StartsWith("GIS_Export_", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            int rank;
            if (!string.IsNullOrEmpty(targetName)
                && string.Equals(viewName, targetName, StringComparison.OrdinalIgnoreCase))
            {
                rank = 0;
            }
            else if (viewName.StartsWith("GIS_Working_", StringComparison.OrdinalIgnoreCase))
            {
                rank = 1;
            }
            else if (!candidate.HasViewTemplate)
            {
                rank = 2;
            }
            else
            {
                rank = 3;
            }

            if (best is null
                || rank < bestRank
                || (rank == bestRank && string.Compare(viewName, best.Name, StringComparison.OrdinalIgnoreCase) < 0))
            {
                best = candidate;
                bestRank = rank;
            }
        }

        return best;
    }

    /// <summary>Sanitizes a station/file stem (e.g. for SaveFileDialog defaults) to filesystem-safe characters.</summary>
    public static string SanitizeFileNameStem(string? raw, string fallback = "station")
    {
        string source = string.IsNullOrWhiteSpace(raw) ? fallback : raw!.Trim();
        char[] invalid = Path.GetInvalidFileNameChars();
        StringBuilder sb = new(source.Length);
        foreach (char ch in source)
        {
            bool disallowed = ch == '/' || ch == '\\' || ch == ':' || ch == '*' || ch == '?'
                || ch == '"' || ch == '<' || ch == '>' || ch == '|'
                || Array.IndexOf(invalid, ch) >= 0;
            sb.Append(disallowed ? '_' : ch);
        }

        string cleaned = sb.ToString().Trim(' ', '.', '_');
        return string.IsNullOrEmpty(cleaned) ? fallback : cleaned;
    }

    /// <summary>Builds the canonical per-floor 2D GDB reference DXF filename: <c>KNZ_Ref_GDB_&lt;Floor&gt;.dxf</c>.</summary>
    public static string BuildFloorGdbDxfFileName(string levelName)
    {
        return KanizuBootstrapContract.FloorGdbDxfFileNamePrefix + SanitizeFloorToken(levelName) + ".dxf";
    }

    /// <summary>
    /// Builds a unique per-floor 2D GDB reference DXF filename, appending deterministic numeric
    /// suffixes (<c>_2</c>, <c>_3</c>, ...) if another level sanitized to the same token.
    /// </summary>
    public static string ReserveUniqueFloorGdbDxfFileName(string levelName, ISet<string> usedFileNames)
    {
        string token = SanitizeFloorToken(levelName);
        string candidate = KanizuBootstrapContract.FloorGdbDxfFileNamePrefix + token + ".dxf";
        if (usedFileNames.Add(candidate))
        {
            return candidate;
        }

        for (int suffix = 2; suffix < 10000; suffix++)
        {
            candidate = KanizuBootstrapContract.FloorGdbDxfFileNamePrefix + token + "_" + suffix + ".dxf";
            if (usedFileNames.Add(candidate))
            {
                return candidate;
            }
        }

        throw new InvalidOperationException($"Unable to allocate a unique floor GDB DXF filename for level '{levelName}'.");
    }

    private static string SanitizeFloorToken(string? levelName)
    {
        string raw = string.IsNullOrWhiteSpace(levelName) ? "FLOOR" : levelName!.Trim();
        StringBuilder sb = new(raw.Length);
        foreach (char ch in raw)
        {
            bool safe = char.IsLetterOrDigit(ch) || ch == '_' || ch == '-';
            sb.Append(safe ? ch : '_');
        }

        string token = sb.ToString().Trim('_');
        return token.Length == 0 ? "FLOOR" : token;
    }

    private static BootstrapTemplatePlan PlanTemplate(
        KanizuBootstrapSyncOptions options,
        List<string> warnings)
    {
        if (options.Mode == KanizuBootstrapSyncMode.SyncIntoOpenDocument)
        {
            return new BootstrapTemplatePlan
            {
                Action = BootstrapTemplateAction.UseExistingDocument,
                ResolvedTemplatePath = null,
                SaveAsRvtPath = options.SaveAsRvtPath,
            };
        }

        string? resolvedPath = null;
        if (!string.IsNullOrWhiteSpace(options.ExplicitTemplatePath)
            || !string.IsNullOrWhiteSpace(options.ProjectTemplatesDirectory))
        {
            resolvedPath = StarterKitProjectTemplateResolver.ResolveProjectTemplatePath(
                options.ProjectTemplatesDirectory,
                options.ExplicitTemplatePath,
                options.PreferJapaneseTemplates);
        }
        else
        {
            warnings.Add("No explicit .rte template path or templates directory was supplied; Revit runtime will resolve the StarterKit template.");
        }

        return new BootstrapTemplatePlan
        {
            Action = BootstrapTemplateAction.CreateFromTemplate,
            ResolvedTemplatePath = resolvedPath,
            SaveAsRvtPath = options.SaveAsRvtPath,
        };
    }

    private static BootstrapCoordinateSetupPlan PlanCoordinates(
        KanizuBootstrapManifest manifest,
        KanizuBootstrapExistingDocumentState? existingDocument,
        List<string> warnings)
    {
        KanizuBootstrapCrs crs = manifest.Crs!;
        KanizuBootstrapAnchor anchor = manifest.Anchor!;

        NorthReference? parsedNorth = null;
        if (!string.IsNullOrWhiteSpace(crs.NorthReference)
            && NorthReferenceExtensions.TryParse(crs.NorthReference, out NorthReference nr))
        {
            parsedNorth = nr;
        }

        BootstrapCoordinateAction action = existingDocument is not null && existingDocument.IsGeoreferenced
            ? BootstrapCoordinateAction.UpdateSharedCoordinates
            : BootstrapCoordinateAction.ApplySharedCoordinates;

        if (existingDocument is not null
            && existingDocument.IsGeoreferenced
            && existingDocument.ExistingProjectEpsg.HasValue
            && existingDocument.ExistingProjectEpsg.Value > 0
            && existingDocument.ExistingProjectEpsg.Value != crs.ProjectEpsg)
        {
            warnings.Add(
                $"Existing document CRS EPSG:{existingDocument.ExistingProjectEpsg.Value} differs from bootstrap manifest EPSG:{crs.ProjectEpsg}; shared coordinates will be updated to EPSG:{crs.ProjectEpsg}.");
        }

        return new BootstrapCoordinateSetupPlan
        {
            Action = action,
            ProjectEpsg = crs.ProjectEpsg,
            VerticalDatumEpsg = crs.VerticalDatumEpsg,
            NorthReference = parsedNorth,
            CombinedScaleFactor = crs.CombinedScaleFactor,
            MeridianConvergenceRad = crs.MeridianConvergenceRad,
            Latitude = anchor.Latitude,
            Longitude = anchor.Longitude,
            EastingMeters = anchor.EastingM,
            NorthingMeters = anchor.NorthingM,
            ElevationTpMeters = anchor.ElevationTpM,
            TrueNorthAngleDeg = anchor.TrueNorthAngleDeg,
        };
    }

    private static List<BootstrapLevelSyncItem> PlanLevels(
        KanizuBootstrapManifest manifest,
        KanizuBootstrapExistingDocumentState? existingDocument)
    {
        double anchorElevationTp = manifest.Anchor!.ElevationTpM;
        IReadOnlyList<ExistingBootstrapLevelSnapshot> existingLevels =
            existingDocument?.ExistingLevels ?? new List<ExistingBootstrapLevelSnapshot>();
        HashSet<long> claimedExistingIds = new();

        List<KanizuBootstrapLevel> sortedLevels = manifest.Levels
            .OrderBy(l => l.ElevationTpM)
            .ThenBy(l => l.Ordinal)
            .ThenBy(l => l.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        List<BootstrapLevelSyncItem> items = new(sortedLevels.Count);
        foreach (KanizuBootstrapLevel level in sortedLevels)
        {
            string levelId = level.Id.Trim();
            string levelName = level.Name.Trim();
            double internalElevationMeters = level.ElevationTpM - anchorElevationTp;

            ExistingBootstrapLevelSnapshot? matched = MatchExistingLevel(
                existingLevels,
                claimedExistingIds,
                levelId,
                levelName,
                internalElevationMeters);

            if (matched is not null)
            {
                claimedExistingIds.Add(matched.ElementId);
            }

            bool hasFloorPlan = matched is not null && matched.FloorPlanViewId.HasValue && matched.FloorPlanViewId.Value > 0;
            string targetViewName = hasFloorPlan && !string.IsNullOrWhiteSpace(matched!.FloorPlanViewName)
                ? matched.FloorPlanViewName!
                : levelName;

            items.Add(new BootstrapLevelSyncItem
            {
                LevelId = levelId,
                Name = levelName,
                Ordinal = level.Ordinal,
                ElevationTpMeters = level.ElevationTpM,
                InternalElevationMeters = internalElevationMeters,
                FloorHeightMeters = level.FloorHeightM,
                Action = matched is not null ? BootstrapLevelAction.ReuseExistingLevel : BootstrapLevelAction.CreateLevel,
                MatchedLevelElementId = matched?.ElementId,
                NeedsFloorPlanView = !hasFloorPlan,
                MatchedFloorPlanViewId = hasFloorPlan ? matched!.FloorPlanViewId : null,
                TargetFloorPlanViewName = targetViewName,
            });
        }

        return items;
    }

    private static ExistingBootstrapLevelSnapshot? MatchExistingLevel(
        IReadOnlyList<ExistingBootstrapLevelSnapshot> existingLevels,
        HashSet<long> claimedIds,
        string levelId,
        string levelName,
        double internalElevationMeters)
    {
        // Priority 1: exact GIS level_id match
        ExistingBootstrapLevelSnapshot? byId = existingLevels.FirstOrDefault(e =>
            !claimedIds.Contains(e.ElementId)
            && !string.IsNullOrWhiteSpace(e.GisLevelId)
            && string.Equals(e.GisLevelId!.Trim(), levelId, StringComparison.OrdinalIgnoreCase));
        if (byId is not null)
        {
            return byId;
        }

        // Priority 2: exact Revit level name match
        ExistingBootstrapLevelSnapshot? byName = existingLevels.FirstOrDefault(e =>
            !claimedIds.Contains(e.ElementId)
            && string.Equals(e.Name?.Trim(), levelName, StringComparison.OrdinalIgnoreCase));
        if (byName is not null)
        {
            return byName;
        }

        // Priority 3: close elevation match (within 10 mm)
        return existingLevels
            .Where(e => !claimedIds.Contains(e.ElementId)
                && Math.Abs(e.InternalElevationMeters - internalElevationMeters) <= LevelElevationMatchToleranceMeters)
            .OrderBy(e => Math.Abs(e.InternalElevationMeters - internalElevationMeters))
            .FirstOrDefault();
    }

    private static BootstrapLevelSyncItem? SelectSiteTargetLevel(
        IReadOnlyList<BootstrapLevelSyncItem> levels,
        KanizuBootstrapManifest manifest)
    {
        if (levels.Count == 0)
        {
            return null;
        }

        // Prefer ground floor (ordinal == 0), else closest to siteMap.elevationTpM / anchor.elevationTpM.
        BootstrapLevelSyncItem? ground = levels.FirstOrDefault(l => l.Ordinal == 0);
        if (ground is not null)
        {
            return ground;
        }

        double referenceTp = manifest.SiteMap?.ElevationTpM ?? manifest.Anchor!.ElevationTpM;
        return levels
            .OrderBy(l => Math.Abs(l.ElevationTpMeters - referenceTp))
            .ThenBy(l => l.ElevationTpMeters)
            .First();
    }

    private static BootstrapDxfLinkPlan PlanSiteMapDxf(
        KanizuBootstrapResolvedPaths paths,
        string dxfOutputDir,
        BootstrapLevelSyncItem? siteTargetLevel,
        KanizuBootstrapSyncOptions options,
        KanizuBootstrapExistingDocumentState? existingDocument)
    {
        string dxfFileName = paths.SiteMapDxfFileName;
        string outputPath = Path.Combine(dxfOutputDir, dxfFileName);

        if (!options.IncludeSiteMapDxf)
        {
            return new BootstrapDxfLinkPlan
            {
                Kind = BootstrapDxfKind.SiteMap,
                Action = BootstrapDxfLinkAction.SkipDisabled,
                SourceGeoJsonPath = paths.SiteMapGeoJson?.FullPath ?? string.Empty,
                OutputDxfFileName = dxfFileName,
                OutputDxfPath = outputPath,
                ThisViewOnly = false,
                UseSharedPlacement = true,
                TargetLevelId = siteTargetLevel?.LevelId,
                TargetLevelName = siteTargetLevel?.Name,
                TargetViewName = siteTargetLevel?.TargetFloorPlanViewName,
            };
        }

        if (paths.SiteMapGeoJson is null || !paths.SiteMapGeoJson.Exists)
        {
            return new BootstrapDxfLinkPlan
            {
                Kind = BootstrapDxfKind.SiteMap,
                Action = BootstrapDxfLinkAction.SkipMissingSource,
                SourceGeoJsonPath = paths.SiteMapGeoJson?.FullPath ?? string.Empty,
                OutputDxfFileName = dxfFileName,
                OutputDxfPath = outputPath,
                ThisViewOnly = false,
                UseSharedPlacement = true,
                TargetLevelId = siteTargetLevel?.LevelId,
                TargetLevelName = siteTargetLevel?.Name,
                TargetViewName = siteTargetLevel?.TargetFloorPlanViewName,
            };
        }

        ExistingCadLinkSnapshot? existingLink = MatchExistingCadLink(
            existingDocument?.ExistingCadLinks,
            dxfFileName,
            outputPath,
            preferredOwnerViewId: null);

        return new BootstrapDxfLinkPlan
        {
            Kind = BootstrapDxfKind.SiteMap,
            Action = existingLink is not null
                ? BootstrapDxfLinkAction.ReloadExistingLink
                : BootstrapDxfLinkAction.CreateNewLink,
            SourceGeoJsonPath = paths.SiteMapGeoJson.FullPath,
            OutputDxfFileName = dxfFileName,
            OutputDxfPath = outputPath,
            ThisViewOnly = false,
            UseSharedPlacement = true,
            TargetLevelId = siteTargetLevel?.LevelId,
            TargetLevelName = siteTargetLevel?.Name,
            TargetViewName = siteTargetLevel?.TargetFloorPlanViewName,
            ExistingCadLinkTypeId = existingLink?.CadLinkTypeId,
        };
    }

    private static List<BootstrapDxfLinkPlan> PlanFloorGdbDxfs(
        IReadOnlyList<BootstrapLevelSyncItem> levels,
        KanizuBootstrapResolvedPaths paths,
        string dxfOutputDir,
        KanizuBootstrapSyncOptions options,
        KanizuBootstrapExistingDocumentState? existingDocument)
    {
        List<BootstrapDxfLinkPlan> plans = new();
        HashSet<string> usedFileNames = new(StringComparer.OrdinalIgnoreCase)
        {
            paths.SiteMapDxfFileName,
        };

        foreach (BootstrapLevelSyncItem level in levels)
        {
            if (!paths.LevelGdb2dGeoJsonsByLevelId.TryGetValue(level.LevelId, out ResolvedBootstrapFile? sourceFile))
            {
                continue;
            }

            string dxfFileName = ReserveUniqueFloorGdbDxfFileName(level.Name, usedFileNames);
            string outputPath = Path.Combine(dxfOutputDir, dxfFileName);

            BootstrapDxfLinkAction action;
            ExistingCadLinkSnapshot? existingLink = null;
            if (!options.IncludeFloorGdbDxfs)
            {
                action = BootstrapDxfLinkAction.SkipDisabled;
            }
            else if (!sourceFile.Exists)
            {
                action = BootstrapDxfLinkAction.SkipMissingSource;
            }
            else
            {
                existingLink = MatchExistingCadLink(
                    existingDocument?.ExistingCadLinks,
                    dxfFileName,
                    outputPath,
                    preferredOwnerViewId: level.MatchedFloorPlanViewId);
                action = existingLink is not null
                    ? BootstrapDxfLinkAction.ReloadExistingLink
                    : BootstrapDxfLinkAction.CreateNewLink;
            }

            plans.Add(new BootstrapDxfLinkPlan
            {
                Kind = BootstrapDxfKind.FloorGdb2d,
                Action = action,
                SourceGeoJsonPath = sourceFile.FullPath,
                OutputDxfFileName = dxfFileName,
                OutputDxfPath = outputPath,
                ThisViewOnly = true,
                UseSharedPlacement = true,
                TargetLevelId = level.LevelId,
                TargetLevelName = level.Name,
                TargetViewName = level.TargetFloorPlanViewName,
                ExistingCadLinkTypeId = existingLink?.CadLinkTypeId,
            });
        }

        return plans;
    }

    private static BootstrapContextBuildingsPlan PlanContextBuildings(
        KanizuBootstrapManifest manifest,
        KanizuBootstrapResolvedPaths paths,
        KanizuBootstrapSyncOptions options,
        KanizuBootstrapExistingDocumentState? existingDocument,
        string? siteMapGeoJsonContentOverride)
    {
        ContextBuildingsPlanOptions ctxOptions = options.ContextBuildingsOptions ?? new ContextBuildingsPlanOptions();
        ContextBuildingsPlanOptions effective = new()
        {
            Enabled = options.IncludeContextBuildings3D && ctxOptions.Enabled,
            MaxRadiusMeters = ctxOptions.MaxRadiusMeters,
            MinFootprintAreaSqMeters = ctxOptions.MinFootprintAreaSqMeters,
            MinHeightMeters = ctxOptions.MinHeightMeters,
            MaxBuildings = ctxOptions.MaxBuildings,
        };

        double fallbackBaseZ = manifest.SiteMap?.ElevationTpM ?? manifest.Anchor!.ElevationTpM;

        if (siteMapGeoJsonContentOverride is not null)
        {
            return KanizuBootstrapContextBuildingsPlanner.PlanFromGeoJson(
                siteMapGeoJsonContentOverride,
                manifest.Anchor!.EastingM,
                manifest.Anchor!.NorthingM,
                fallbackBaseZ,
                effective,
                existingDocument?.ExistingContextBuildingsElementId);
        }

        if (paths.SiteMapGeoJson is null || !paths.SiteMapGeoJson.Exists)
        {
            return KanizuBootstrapContextBuildingsPlanner.PlanFromGeoJson(
                siteMapGeoJsonContent: null,
                manifest.Anchor!.EastingM,
                manifest.Anchor!.NorthingM,
                fallbackBaseZ,
                effective,
                existingDocument?.ExistingContextBuildingsElementId);
        }

        return KanizuBootstrapContextBuildingsPlanner.PlanFromGeoJsonFile(
            paths.SiteMapGeoJson.FullPath,
            manifest.Anchor!.EastingM,
            manifest.Anchor!.NorthingM,
            fallbackBaseZ,
            effective,
            existingDocument?.ExistingContextBuildingsElementId);
    }

    private static BootstrapHandoverStepPlan PlanHandoverStep(
        string kind,
        ResolvedBootstrapFile? resolvedFile,
        bool enabled,
        List<string> warnings)
    {
        if (!enabled)
        {
            return new BootstrapHandoverStepPlan
            {
                HandoverKind = kind,
                Action = BootstrapHandoverAction.SkipDisabled,
                FilePath = resolvedFile?.FullPath,
                UpdateExistingOnChange = true,
            };
        }

        if (resolvedFile is null || !resolvedFile.Exists)
        {
            if (resolvedFile is null)
            {
                warnings.Add($"Optional handover '{kind}' is not specified in kanizu-bootstrap.json; skipping.");
            }

            return new BootstrapHandoverStepPlan
            {
                HandoverKind = kind,
                Action = BootstrapHandoverAction.SkipMissingFile,
                FilePath = resolvedFile?.FullPath,
                UpdateExistingOnChange = true,
            };
        }

        return new BootstrapHandoverStepPlan
        {
            HandoverKind = kind,
            Action = BootstrapHandoverAction.ExecuteImport,
            FilePath = resolvedFile.FullPath,
            UpdateExistingOnChange = true,
        };
    }

    private static ExistingCadLinkSnapshot? MatchExistingCadLink(
        IReadOnlyList<ExistingCadLinkSnapshot>? existingLinks,
        string dxfFileName,
        string expectedOutputPath,
        long? preferredOwnerViewId)
    {
        if (existingLinks is null || existingLinks.Count == 0)
        {
            return null;
        }

        List<ExistingCadLinkSnapshot> matches = existingLinks
            .Where(link =>
                string.Equals(link.FileName?.Trim(), dxfFileName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(Path.GetFileName(link.FullPath ?? string.Empty), dxfFileName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(link.FullPath?.Trim(), expectedOutputPath, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (matches.Count == 0)
        {
            return null;
        }

        if (preferredOwnerViewId.HasValue)
        {
            ExistingCadLinkSnapshot? viewMatch = matches.FirstOrDefault(m =>
                m.IsViewSpecific && m.OwnerViewId == preferredOwnerViewId.Value);
            if (viewMatch is not null)
            {
                return viewMatch;
            }
        }

        return matches[0];
    }

    private static string ResolveDxfOutputDirectory(string bootstrapDirectory, string? explicitDir)
    {
        if (!string.IsNullOrWhiteSpace(explicitDir))
        {
            return Path.GetFullPath(explicitDir!.Trim());
        }

        return Path.Combine(bootstrapDirectory, "dxf-ref");
    }
}
