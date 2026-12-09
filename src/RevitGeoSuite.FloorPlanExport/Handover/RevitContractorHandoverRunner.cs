using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.ApplicationServices;
using Autodesk.Revit.DB;
using RevitGeoSuite.Core.Coordinates;
using RevitGeoSuite.Core.ProjectMetadata;
using RevitGeoSuite.FloorPlanExport.Core;
using RevitGeoSuite.FloorPlanExport.Core.GisTools;
using RevitGeoSuite.FloorPlanExport.Core.Handover;
using RevitGeoSuite.FloorPlanExport.Core.Standards;
using RevitGeoSuite.FloorPlanExport.Core.StarterKit;
using RevitGeoSuite.FloorPlanExport.Export;
using RevitGeoSuite.FloorPlanExport.Federation;
using RevitGeoSuite.FloorPlanExport.GisTools;
using RevitGeoSuite.RevitInterop;
using RevitGeoSuite.RevitInterop.Storage;

namespace RevitGeoSuite.FloorPlanExport.Handover;

/// <summary>
/// Revit API orchestrator for the T11 Contractor Handover Check.
/// Reads readiness, T10 federation, Top-10 heaviest families, and <c>Document.GetDocumentVersion()</c>;
/// strictly rejects unsaved in-memory edits (<see cref="Document.IsModified"/>) or unreadable
/// <see cref="BasicFileInfo"/>; creates a sibling scratch copy of the saved <c>.rvt</c> (preserving
/// relative Revit link paths and re-verifying its <c>DocumentVersion</c> after copy); runs BOTH
/// the actual 2D GeoPackage exporter (including loaded non-showcase links with complete link coverage
/// and per-view non-empty verification) and the actual 3D Tiles exporter; clamps budgets to policy
/// ceilings; and produces a privacy-clean, verifiable <see cref="HandoverReceipt"/>.
/// </summary>
public static class RevitContractorHandoverRunner
{
    public static ContractorHandoverCheckResult Run(
        Application application,
        Document document,
        ContractorHandoverCheckOptions? options = null,
        Func<Document, string, IReadOnlyCollection<string>, HandoverExportProbeResult>? tiles3DExportProbe = null)
    {
        if (application is null)
        {
            throw new ArgumentNullException(nameof(application));
        }

        if (document is null)
        {
            throw new ArgumentNullException(nameof(document));
        }

        if (document.IsFamilyDocument)
        {
            throw new InvalidOperationException("Contractor Handover Check requires a Revit project document (.rvt), not a family document (.rfa).");
        }

        ContractorHandoverCheckOptions effective = options ?? new ContractorHandoverCheckOptions();
        List<string> preconditionFailures = new();
        List<string> localDiagnostics = new();

        // 1. Bind strictly to Document.GetDocumentVersion() & BasicFileInfo on disk; reject unsaved edits.
        bool hasUnsavedChanges = document.IsModified;
        (Guid versionGuid, int numberOfSaves, string savedPath) = ResolveDocumentVersionStrict(
            document,
            hasUnsavedChanges,
            preconditionFailures);

        // 2. Read live readiness snapshot (includes T10 KZ-FED-001..009 in Project mode).
        ModelSnapshot modelSnapshot = ModelSnapshotReader.Read(document);
        ReadinessCheckSnapshot readinessSnapshot = GisStandardStateReader.ReadReadiness(
            document,
            modelSnapshot,
            ReadinessMode.Project);

        if (!string.IsNullOrWhiteSpace(effective.StationFolderOverride))
        {
            readinessSnapshot.Federation = RevitFederationSnapshotCollector.Collect(
                document,
                stationFolderOverride: effective.StationFolderOverride,
                includeStationFolder: true);
        }

        // 3. Record loaded non-showcase links from the host document so the scratch copy preserves & exports them.
        List<LoadedHostLinkDescriptor> loadedHostLinks = CollectLoadedNonShowcaseLinks(document);
        HashSet<string> loadedHostLinkUniqueIds = new(
            loadedHostLinks.Select(l => l.LinkInstanceUniqueId),
            StringComparer.Ordinal);

        // 4. Collect Top-10 heaviest host families 3D triangle samples at Fine LOD
        //    (matching Tiles3DGeometryExtractor's WholeModel ViewDetailLevel.Fine extraction).
        RevitHeavyFamilyCollectionResult heavyCollection = RevitHeavyFamilyCollector.CollectDetailed(
            document,
            ViewDetailLevel.Fine);
        localDiagnostics.AddRange(heavyCollection.FailureDiagnostics);

        // 5. Resolve optional maintainer waivers.json.
        string? waiversPath = ResolveWaiversFilePath(effective.WaiversFilePath, savedPath, readinessSnapshot.HostStationFolder);

        // 6. Create sibling scratch copy (preserving relative Revit link paths!) and re-verify its DocumentVersion.
        string? scratchRvtPath = null;
        string? fallbackScratchDir = null;
        Document? scratchDoc = null;
        bool openedScratchCopy = false;
        ContractorHandoverCheckResult result;

        try
        {
            if (!hasUnsavedChanges
                && preconditionFailures.Count == 0
                && versionGuid != Guid.Empty
                && !string.IsNullOrWhiteSpace(savedPath)
                && File.Exists(savedPath))
            {
                (scratchRvtPath, fallbackScratchDir) = CreateScratchCopyPreservingLinks(savedPath, localDiagnostics);

                // Re-verify the scratch copy's BasicFileInfo matches the exact (VersionGUID, NumberOfSaves)
                // captured from the saved host .rvt (guards against concurrent save races during File.Copy).
                // Keep scratchRvtPath non-null so finally ALWAYS deletes the copy even when verification fails!
                bool scratchVerified = VerifyScratchCopyVersion(scratchRvtPath, versionGuid, numberOfSaves, preconditionFailures);
                if (scratchVerified)
                {
                    OpenOptions openOptions = new()
                    {
                        Audit = false,
                        DetachFromCentralOption = document.IsWorkshared
                            ? DetachFromCentralOption.DetachAndPreserveWorksets
                            : DetachFromCentralOption.DoNotDetach,
                    };
                    ModelPath modelPath = ModelPathUtils.ConvertUserVisiblePathToModelPath(scratchRvtPath);
                    scratchDoc = application.OpenDocumentFile(modelPath, openOptions);
                    openedScratchCopy = scratchDoc != null;
                    if (scratchDoc != null && loadedHostLinks.Count > 0)
                    {
                        EnsureScratchLinksLoaded(scratchDoc, loadedHostLinks, preconditionFailures, localDiagnostics);
                    }
                }
            }
            else if (string.IsNullOrWhiteSpace(savedPath) || !File.Exists(savedPath))
            {
                preconditionFailures.Add("Active document has no saved .rvt file on disk; save before running Contractor Handover Check.");
            }

            Document? probeDoc = scratchDoc;
            bool usedScratch = openedScratchCopy;

            Func<string, HandoverExportProbeResult>? export2DProbe = probeDoc is null
                ? null
                : scratch2DDir => RunReal2DExportProbe(probeDoc, scratch2DDir, loadedHostLinkUniqueIds, usedScratch);

            Func<string, HandoverExportProbeResult>? export3DProbe = probeDoc is null || tiles3DExportProbe is null
                ? null
                : scratch3DDir => tiles3DExportProbe(probeDoc, scratch3DDir, loadedHostLinkUniqueIds);

            // 7. Compute privacy-safe numeric metrics.
            Dictionary<string, long> metrics = new(StringComparer.Ordinal)
            {
                ["levelCount"] = readinessSnapshot.Levels.Count,
                ["viewCount"] = new FilteredElementCollector(document)
                    .OfClass(typeof(ViewPlan))
                    .Cast<ViewPlan>()
                    .Count(v => !v.IsTemplate),
                ["linkCount"] = readinessSnapshot.LinkedModels.Count,
                ["elementCount"] = readinessSnapshot.Floors.Count + heavyCollection.Samples.Sum(s => s.InstanceCount),
            };

            string kitVersion = ReadKitVersion();
            string addinVersion = typeof(RevitContractorHandoverRunner).Assembly.GetName().Version?.ToString(3) ?? string.Empty;

            // Tighten-only triangle budget clamping against policy ceilings.
            HeavyFamilyBudgetOptions clampedBudgets = new HeavyFamilyBudgetOptions
            {
                ModelTriangleBudget = effective.ModelTriangleBudget,
                PerInstanceTriangleBudget = effective.PerInstanceTriangleBudget,
                FailOnBudgetExceeded = effective.FailOnBudgetExceeded,
            }.ClampToPolicyCeilings();

            ContractorHandoverCheckRequest request = new()
            {
                ReadinessSnapshot = readinessSnapshot,
                ReadinessModeOverride = ReadinessMode.Project,
                HeavyFamilySamples = heavyCollection.Samples,
                HeavyFamilyMeasurementFailureCount = heavyCollection.MeasurementFailureCount,
                HeavyFamilyOptions = clampedBudgets,
                HasUnsavedChanges = hasUnsavedChanges,
                PreconditionFailures = preconditionFailures,
                Export2DProbe = export2DProbe,
                Export3DProbe = export3DProbe,
                RequireExport2D = effective.RequireExport2D,
                RequireExport3D = effective.RequireExport3D,
                WaiversFilePath = waiversPath,
                Model = new HandoverReceiptModel(
                    effective.ModelAlias,
                    versionGuid,
                    numberOfSaves,
                    effective.ModelRole),
                KitVersion = kitVersion,
                KanizuRevitVersion = addinVersion,
                Profile = effective.Profile,
                GeneratedUtc = DateTime.UtcNow,
                Metrics = metrics,
            };

            result = ContractorHandoverCheckRunner.Run(request);
        }
        finally
        {
            if (scratchDoc != null)
            {
                try
                {
                    scratchDoc.Close(false);
                }
                catch (Exception ex)
                {
                    localDiagnostics.Add($"Warning: failed to close disposable scratch document: {ex.Message}");
                }
            }

            if (!string.IsNullOrWhiteSpace(scratchRvtPath))
            {
                TryDeleteFile(scratchRvtPath!, localDiagnostics);
            }

            if (!string.IsNullOrWhiteSpace(fallbackScratchDir))
            {
                TryDeleteDirectory(fallbackScratchDir!, localDiagnostics);
            }
        }

        if (localDiagnostics.Count == 0)
        {
            return result;
        }

        List<string> mergedDiagnostics = new(result.Diagnostics);
        mergedDiagnostics.AddRange(localDiagnostics);
        return new ContractorHandoverCheckResult(
            result.Receipt,
            result.ReceiptJson,
            result.ReceiptHtml,
            result.ReadinessReport,
            result.Export2DResult,
            result.Export3DResult,
            result.HeavyFamilies,
            result.WaiverEvaluation,
            mergedDiagnostics,
            result.HasRunMandatoryChecks);
    }

    private static HandoverExportProbeResult RunReal2DExportProbe(
        Document targetDocument,
        string scratchOutputDir,
        IReadOnlyCollection<string> loadedHostLinkUniqueIds,
        bool usedScratchCopy)
    {
        try
        {
            GeoProjectInfo? geoInfo = new GeoProjectInfoStorage().Load(new RevitDocumentHandle(targetDocument));
            int targetEpsg = 6677;
            if (geoInfo?.ProjectCrs is { EpsgCode: > 0 } rawCrs)
            {
                targetEpsg = JapanCrsPresets.MigrateLegacyReference(rawCrs).EpsgCode;
            }

            List<ViewPlan> exportableViews = new ViewCollector().GetExportablePlanViews(targetDocument).ToList();
            List<ViewPlan> selectedViews = GisModelFile.ChooseStationExportViews(
                exportableViews,
                view => view.UniqueId,
                view => view.Name ?? string.Empty,
                null).ToList();

            if (selectedViews.Count == 0)
            {
                return HandoverExportProbeResult.Fail(
                    HandoverExportProbeKind.Export2DGeoPackage,
                    "No GIS_* exportable floor plan views found for 2D GeoPackage scratch export.",
                    usedScratchCopy: usedScratchCopy);
            }

            // Include all loaded non-showcase links matching the host's loaded link set.
            List<long> selectedScratchLinkIds = new();
            if (loadedHostLinkUniqueIds.Count > 0)
            {
                HashSet<string> expected = new(loadedHostLinkUniqueIds, StringComparer.Ordinal);
                foreach (RevitLinkInstance link in new FilteredElementCollector(targetDocument)
                    .OfClass(typeof(RevitLinkInstance))
                    .WhereElementIsNotElementType()
                    .Cast<RevitLinkInstance>())
                {
                    if (!expected.Contains(link.UniqueId))
                    {
                        continue;
                    }

                    Document? linkedDoc = link.GetLinkDocument();
                    if (linkedDoc != null && !GisStandardStateReader.IsShowcaseDocument(linkedDoc))
                    {
                        selectedScratchLinkIds.Add(link.Id.Value);
                    }
                }

                if (selectedScratchLinkIds.Count < loadedHostLinkUniqueIds.Count)
                {
                    return HandoverExportProbeResult.Fail(
                        HandoverExportProbeKind.Export2DGeoPackage,
                        $"Scratch copy loaded only {selectedScratchLinkIds.Count} of {loadedHostLinkUniqueIds.Count} federated Revit link(s); cannot verify complete federated 2D export.",
                        errorCount: loadedHostLinkUniqueIds.Count - selectedScratchLinkIds.Count,
                        usedScratchCopy: usedScratchCopy);
                }
            }

            LinkExportOptions? linkOptions = selectedScratchLinkIds.Count > 0
                ? new LinkExportOptions
                {
                    IncludeLinkedModels = true,
                    SelectedLinkInstanceIds = selectedScratchLinkIds,
                }
                : null;

            FloorGeoPackageExporter exporter = new(targetDocument);
            PreparedExportSession session = exporter.PrepareExport(
                outputDirectory: scratchOutputDir,
                targetEpsg: targetEpsg,
                selectedViews: selectedViews,
                linkExportOptions: linkOptions,
                requireCompleteLinkCoverage: selectedScratchLinkIds.Count > 0);
            FloorGeoPackageExportResult exportResult = exporter.WritePreparedExport(session);

            List<ExportArtifactResult> nonEmptyArtifacts = exportResult.ArtifactResults
                .Where(a => !string.IsNullOrWhiteSpace(a.OutputFilePath)
                    && File.Exists(a.OutputFilePath)
                    && new FileInfo(a.OutputFilePath).Length > 0
                    && a.FeatureCount > 0)
                .ToList();

            // Require non-empty feature output covering EVERY selected GIS_* export view.
            HashSet<long> coveredViewIds = new(nonEmptyArtifacts.SelectMany(a => a.ContributingViewIds));
            List<ViewPlan> emptyViews = selectedViews
                .Where(v => !coveredViewIds.Contains(v.Id.Value))
                .ToList();

            long featureCount = nonEmptyArtifacts.Sum(a => (long)Math.Max(0, a.FeatureCount));
            if (nonEmptyArtifacts.Count == 0 || featureCount == 0 || emptyViews.Count > 0)
            {
                string detail = emptyViews.Count > 0
                    ? $"2D GeoPackage scratch export produced zero features for {emptyViews.Count} of {selectedViews.Count} selected GIS_* export view(s)."
                    : $"2D GeoPackage scratch export produced {nonEmptyArtifacts.Count} artifact(s) and {featureCount} feature(s).";
                return HandoverExportProbeResult.Fail(
                    HandoverExportProbeKind.Export2DGeoPackage,
                    detail,
                    errorCount: Math.Max(1, emptyViews.Count),
                    artifactCount: nonEmptyArtifacts.Count,
                    featureOrTriangleCount: featureCount,
                    usedScratchCopy: usedScratchCopy);
            }

            return HandoverExportProbeResult.Pass(
                HandoverExportProbeKind.Export2DGeoPackage,
                nonEmptyArtifacts.Count,
                featureCount,
                usedScratchCopy);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return HandoverExportProbeResult.NotRun(
                HandoverExportProbeKind.Export2DGeoPackage,
                $"2D GeoPackage scratch export failed: {ex.GetType().Name}: {ex.Message}",
                usedScratchCopy);
        }
    }

    private static (Guid VersionGuid, int NumberOfSaves, string SavedPath) ResolveDocumentVersionStrict(
        Document document,
        bool hasUnsavedChanges,
        List<string> failures)
    {
        string pathName = (document.PathName ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(pathName) || !File.Exists(pathName))
        {
            failures.Add("Model must be saved to a local .rvt file before generating a verifiable handover receipt.");
            return (Guid.Empty, 0, string.Empty);
        }

        if (hasUnsavedChanges)
        {
            failures.Add("Model has unsaved edits in memory; save the .rvt first so the receipt matches the file on disk.");
            return (Guid.Empty, 0, pathName);
        }

        Guid liveVersionGuid = Guid.Empty;
        int liveSaves = -1;
        try
        {
            DocumentVersion? docVer = Document.GetDocumentVersion(document);
            if (docVer != null && docVer.IsValidObject)
            {
                using (docVer)
                {
                    liveVersionGuid = docVer.VersionGUID;
                    liveSaves = docVer.NumberOfSaves;
                }
            }
        }
        catch (Exception ex)
        {
            failures.Add($"Could not read Document.GetDocumentVersion(): {ex.Message}");
            return (Guid.Empty, 0, pathName);
        }

        if (liveVersionGuid == Guid.Empty || liveSaves < 0)
        {
            failures.Add("Document.GetDocumentVersion() returned an uninitialized version GUID or save count.");
            return (Guid.Empty, 0, pathName);
        }

        // Strictly verify BasicFileInfo on disk matches live DocumentVersion (any failure stops handover).
        try
        {
            using BasicFileInfo? bfi = BasicFileInfo.Extract(pathName);
            if (bfi == null || !bfi.IsValidObject)
            {
                failures.Add("Could not read BasicFileInfo from the saved .rvt on disk.");
                return (Guid.Empty, 0, pathName);
            }

            using DocumentVersion? diskVer = bfi.GetDocumentVersion();
            if (diskVer == null || !diskVer.IsValidObject || diskVer.VersionGUID == Guid.Empty || diskVer.NumberOfSaves < 0)
            {
                failures.Add("Saved .rvt BasicFileInfo did not expose a valid DocumentVersion.");
                return (Guid.Empty, 0, pathName);
            }

            if (diskVer.VersionGUID != liveVersionGuid || diskVer.NumberOfSaves != liveSaves)
            {
                failures.Add("In-memory DocumentVersion differs from the saved .rvt on disk; save the project before handover.");
                return (Guid.Empty, 0, pathName);
            }

            return (diskVer.VersionGUID, diskVer.NumberOfSaves, pathName);
        }
        catch (Exception ex)
        {
            failures.Add($"Could not verify BasicFileInfo on the saved .rvt: {ex.Message}");
            return (Guid.Empty, 0, pathName);
        }
    }

    private static (string ScratchRvtPath, string? FallbackDir) CreateScratchCopyPreservingLinks(
        string savedRvtPath,
        List<string> diagnostics)
    {
        string uniqueName = ".kanizu-handover-scratch-" + Guid.NewGuid().ToString("N") + ".rvt";
        string? hostDir = Path.GetDirectoryName(savedRvtPath);
        if (!string.IsNullOrEmpty(hostDir) && Directory.Exists(hostDir))
        {
            string siblingPath = Path.Combine(hostDir, uniqueName);
            try
            {
                File.Copy(savedRvtPath, siblingPath, overwrite: true);
                ClearReadOnlyAttribute(siblingPath);
                return (siblingPath, null);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Clean up any partially written sibling copy before falling back to temp.
                TryDeleteFile(siblingPath, diagnostics);
            }
        }

        string tempDir = Path.Combine(Path.GetTempPath(), "kanizu-handover-rvt-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        string fallbackPath = Path.Combine(tempDir, "scratch-copy.rvt");
        try
        {
            File.Copy(savedRvtPath, fallbackPath, overwrite: true);
            ClearReadOnlyAttribute(fallbackPath);
            return (fallbackPath, tempDir);
        }
        catch
        {
            TryDeleteDirectory(tempDir, diagnostics);
            throw;
        }
    }

    private static bool VerifyScratchCopyVersion(
        string scratchRvtPath,
        Guid expectedGuid,
        int expectedSaves,
        List<string> failures)
    {
        try
        {
            using BasicFileInfo? copyInfo = BasicFileInfo.Extract(scratchRvtPath);
            using DocumentVersion? copyVer = copyInfo?.GetDocumentVersion();
            if (copyVer == null || !copyVer.IsValidObject)
            {
                failures.Add("Scratch copy BasicFileInfo could not be verified after copying.");
                return false;
            }

            if (copyVer.VersionGUID != expectedGuid || copyVer.NumberOfSaves != expectedSaves)
            {
                failures.Add("Saved .rvt changed while creating the scratch copy; re-run Contractor Handover Check after saving completes.");
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            failures.Add($"Could not verify scratch copy BasicFileInfo: {ex.Message}");
            return false;
        }
    }

    private static List<LoadedHostLinkDescriptor> CollectLoadedNonShowcaseLinks(Document hostDocument)
    {
        List<LoadedHostLinkDescriptor> links = new();
        foreach (RevitLinkInstance link in new FilteredElementCollector(hostDocument)
            .OfClass(typeof(RevitLinkInstance))
            .WhereElementIsNotElementType()
            .Cast<RevitLinkInstance>())
        {
            Document? linkedDoc = link.GetLinkDocument();
            if (linkedDoc == null || GisStandardStateReader.IsShowcaseDocument(linkedDoc))
            {
                continue;
            }

            string targetPath = (linkedDoc.PathName ?? string.Empty).Trim();
            if (targetPath.Length == 0 && hostDocument.GetElement(link.GetTypeId()) is RevitLinkType linkType)
            {
                try
                {
                    ExternalFileReference? extRef = linkType.GetExternalFileReference();
                    ModelPath? absPath = extRef?.GetAbsolutePath();
                    if (absPath != null)
                    {
                        targetPath = ModelPathUtils.ConvertModelPathToUserVisiblePath(absPath) ?? string.Empty;
                    }
                }
                catch (Exception)
                {
                    // Ignore cloud/workshared link path read errors.
                }
            }

            links.Add(new LoadedHostLinkDescriptor(link.UniqueId, link.GetTypeId().Value, targetPath));
        }

        return links;
    }

    private static void EnsureScratchLinksLoaded(
        Document scratchDocument,
        IReadOnlyList<LoadedHostLinkDescriptor> hostLinks,
        List<string> preconditionFailures,
        List<string> diagnostics)
    {
        try
        {
            Dictionary<string, LoadedHostLinkDescriptor> byUniqueId = hostLinks
                .GroupBy(l => l.LinkInstanceUniqueId, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

            // Materialize all unloaded link type IDs BEFORE calling LoadFrom so Revit's live
            // FilteredElementCollector iterator is never mutated during enumeration.
            List<(ElementId TypeId, string LinkName, string SourcePath)> toReload = new();
            HashSet<long> seenTypeIds = new();

            List<RevitLinkInstance> scratchLinks = new FilteredElementCollector(scratchDocument)
                .OfClass(typeof(RevitLinkInstance))
                .WhereElementIsNotElementType()
                .Cast<RevitLinkInstance>()
                .ToList();

            foreach (RevitLinkInstance scratchLink in scratchLinks)
            {
                if (!byUniqueId.TryGetValue(scratchLink.UniqueId, out LoadedHostLinkDescriptor? hostDesc))
                {
                    continue;
                }

                if (scratchLink.GetLinkDocument() != null)
                {
                    continue;
                }

                if (string.IsNullOrWhiteSpace(hostDesc.SourcePath) || !File.Exists(hostDesc.SourcePath))
                {
                    string missingMsg = $"Scratch copy could not reload link '{scratchLink.Name}': source path unavailable.";
                    diagnostics.Add(missingMsg);
                    preconditionFailures.Add(missingMsg);
                    continue;
                }

                ElementId typeId = scratchLink.GetTypeId();
                if (typeId == ElementId.InvalidElementId || !seenTypeIds.Add(typeId.Value))
                {
                    continue;
                }

                toReload.Add((typeId, scratchLink.Name ?? $"Link_{typeId.Value}", hostDesc.SourcePath));
            }

            foreach ((ElementId typeId, string linkName, string sourcePath) in toReload)
            {
                if (scratchDocument.GetElement(typeId) is RevitLinkType linkType)
                {
                    try
                    {
                        ModelPath targetModelPath = ModelPathUtils.ConvertUserVisiblePathToModelPath(sourcePath);
                        linkType.LoadFrom(targetModelPath, new WorksetConfiguration());
                    }
                    catch (Exception ex)
                    {
                        string reloadMsg = $"Scratch copy failed to reload link '{linkName}': {ex.Message}";
                        diagnostics.Add(reloadMsg);
                        preconditionFailures.Add(reloadMsg);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            string outerMsg = $"Scratch copy link reload aborted unexpectedly: {ex.GetType().Name}: {ex.Message}";
            diagnostics.Add(outerMsg);
            preconditionFailures.Add(outerMsg);
        }
    }

    private static string? ResolveWaiversFilePath(string? explicitPath, string savedRvtPath, string stationFolder)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            return explicitPath!.Trim();
        }

        if (!string.IsNullOrWhiteSpace(stationFolder))
        {
            string stationCandidate = Path.Combine(stationFolder.Trim(), "handover", "waivers.json");
            if (File.Exists(stationCandidate))
            {
                return stationCandidate;
            }
        }

        if (!string.IsNullOrWhiteSpace(savedRvtPath))
        {
            string? docDir = Path.GetDirectoryName(savedRvtPath);
            if (!string.IsNullOrEmpty(docDir))
            {
                string docCandidate = Path.Combine(docDir, "handover", "waivers.json");
                if (File.Exists(docCandidate))
                {
                    return docCandidate;
                }
            }
        }

        return null;
    }

    private static string ReadKitVersion()
    {
        try
        {
            return StarterKitSpecLoader.LoadEmbedded().Spec?.Header.KitVersion ?? "1.0.0";
        }
        catch (Exception)
        {
            return "1.0.0";
        }
    }

    private static void ClearReadOnlyAttribute(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                FileAttributes attrs = File.GetAttributes(path);
                if ((attrs & FileAttributes.ReadOnly) != 0)
                {
                    File.SetAttributes(path, attrs & ~FileAttributes.ReadOnly);
                }
            }
        }
        catch (Exception)
        {
            // Ignore attribute clear failures here; TryDeleteFile reports any delete failure.
        }
    }

    private static void TryDeleteFile(string path, List<string> diagnostics)
    {
        try
        {
            if (File.Exists(path))
            {
                ClearReadOnlyAttribute(path);
                File.Delete(path);
            }
        }
        catch (Exception ex)
        {
            diagnostics.Add($"Warning: could not delete temporary handover scratch file '{Path.GetFileName(path)}': {ex.Message}");
        }
    }

    private static void TryDeleteDirectory(string path, List<string> diagnostics)
    {
        try
        {
            if (Directory.Exists(path))
            {
                foreach (string file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
                {
                    ClearReadOnlyAttribute(file);
                }

                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception ex)
        {
            diagnostics.Add($"Warning: could not delete temporary handover scratch folder: {ex.Message}");
        }
    }

    private sealed class LoadedHostLinkDescriptor
    {
        public LoadedHostLinkDescriptor(string linkInstanceUniqueId, long linkTypeId, string sourcePath)
        {
            LinkInstanceUniqueId = linkInstanceUniqueId;
            LinkTypeId = linkTypeId;
            SourcePath = sourcePath;
        }

        public string LinkInstanceUniqueId { get; }

        public long LinkTypeId { get; }

        public string SourcePath { get; }
    }
}
