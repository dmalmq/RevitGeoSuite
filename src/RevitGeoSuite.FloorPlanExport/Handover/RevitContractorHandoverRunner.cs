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
/// Reads readiness, T10 federation, Top-10 heaviest families, and <c>Document.GetDocumentVersion()</c>,
/// creates an isolated scratch copy of the saved <c>.rvt</c> on disk so the actual 2D and 3D exporters
/// run without mutating the contractor's open authoring model, applies optional maintainer
/// <c>handover/waivers.json</c>, and produces a privacy-clean, verifiable <see cref="HandoverReceipt"/>.
/// </summary>
public static class RevitContractorHandoverRunner
{
    public static ContractorHandoverCheckResult Run(
        Application application,
        Document document,
        ContractorHandoverCheckOptions? options = null,
        Func<Document, string, HandoverExportProbeResult>? tiles3DExportProbe = null)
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
        List<string> localWarnings = new();

        // 1. Bind to Document.GetDocumentVersion() and cross-check saved .rvt on disk.
        (Guid versionGuid, int numberOfSaves, string savedPath) = ResolveDocumentVersion(document, localWarnings);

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

        // 3. Collect Top-10 heaviest families 3D triangle samples.
        IReadOnlyList<FamilyTriangleSample> heavySamples = RevitHeavyFamilyCollector.Collect(document);

        // 4. Resolve optional maintainer waivers.json.
        string? waiversPath = ResolveWaiversFilePath(effective.WaiversFilePath, savedPath, readinessSnapshot.HostStationFolder);

        // 5. Open an isolated scratch copy of the saved .rvt (when available) so actual 2D/3D exporters
        //    exercise a disposable copy without touching the authoring model or station folder.
        string scratchContainerDir = Path.Combine(
            Path.GetTempPath(),
            "kanizu-handover-rvt-" + Guid.NewGuid().ToString("N"));
        Document? scratchDoc = null;
        bool openedScratchCopy = false;

        try
        {
            if (!string.IsNullOrWhiteSpace(savedPath) && File.Exists(savedPath))
            {
                Directory.CreateDirectory(scratchContainerDir);
                string scratchRvtPath = Path.Combine(scratchContainerDir, "scratch-copy.rvt");
                File.Copy(savedPath, scratchRvtPath, overwrite: true);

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
            }
            else
            {
                localWarnings.Add("Active document has no saved .rvt file on disk; scratch-copy verification could not open a saved copy.");
            }

            Document? probeDoc = scratchDoc;
            bool usedScratch = openedScratchCopy;

            Func<string, HandoverExportProbeResult>? export2DProbe = probeDoc is null
                ? null
                : scratch2DDir => RunReal2DExportProbe(probeDoc, scratch2DDir, usedScratch);

            Func<string, HandoverExportProbeResult>? export3DProbe = probeDoc is null || tiles3DExportProbe is null
                ? null
                : scratch3DDir => tiles3DExportProbe(probeDoc, scratch3DDir);

            // 6. Compute privacy-safe numeric metrics.
            Dictionary<string, long> metrics = new(StringComparer.Ordinal)
            {
                ["levelCount"] = readinessSnapshot.Levels.Count,
                ["viewCount"] = new FilteredElementCollector(document)
                    .OfClass(typeof(ViewPlan))
                    .Cast<ViewPlan>()
                    .Count(v => !v.IsTemplate),
                ["linkCount"] = readinessSnapshot.LinkedModels.Count,
                ["elementCount"] = readinessSnapshot.Floors.Count + heavySamples.Sum(s => s.InstanceCount),
            };

            string kitVersion = ReadKitVersion();
            string addinVersion = typeof(RevitContractorHandoverRunner).Assembly.GetName().Version?.ToString(3) ?? "2.1.3";

            ContractorHandoverCheckRequest request = new()
            {
                ReadinessSnapshot = readinessSnapshot,
                ReadinessModeOverride = ReadinessMode.Project,
                HeavyFamilySamples = heavySamples,
                HeavyFamilyOptions = new HeavyFamilyBudgetOptions
                {
                    ModelTriangleBudget = effective.ModelTriangleBudget,
                    PerInstanceTriangleBudget = effective.PerInstanceTriangleBudget,
                    FailOnBudgetExceeded = effective.FailOnBudgetExceeded,
                },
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

            ContractorHandoverCheckResult result = ContractorHandoverCheckRunner.Run(request);
            if (localWarnings.Count == 0)
            {
                return result;
            }

            List<string> mergedDiagnostics = new(localWarnings);
            mergedDiagnostics.AddRange(result.Diagnostics);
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
        finally
        {
            if (scratchDoc != null)
            {
                try
                {
                    scratchDoc.Close(false);
                }
                catch (Exception)
                {
                    // Best-effort close of disposable scratch copy.
                }
            }

            TryDeleteDirectory(scratchContainerDir);
        }
    }

    private static HandoverExportProbeResult RunReal2DExportProbe(
        Document targetDocument,
        string scratchOutputDir,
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

            FloorGeoPackageExporter exporter = new(targetDocument);
            FloorGeoPackageExportResult exportResult = exporter.ExportSelectedViews(
                outputDirectory: scratchOutputDir,
                targetEpsg: targetEpsg,
                selectedViews: selectedViews);

            int writtenArtifacts = exportResult.ArtifactResults.Count(a =>
                !string.IsNullOrWhiteSpace(a.OutputFilePath)
                && File.Exists(a.OutputFilePath)
                && new FileInfo(a.OutputFilePath).Length > 0);
            long featureCount = exportResult.ArtifactResults.Sum(a => (long)Math.Max(0, a.FeatureCount));

            if (writtenArtifacts == 0 || featureCount == 0)
            {
                return HandoverExportProbeResult.Fail(
                    HandoverExportProbeKind.Export2DGeoPackage,
                    $"2D GeoPackage scratch export produced {writtenArtifacts} artifact(s) and {featureCount} feature(s).",
                    artifactCount: writtenArtifacts,
                    featureOrTriangleCount: featureCount,
                    usedScratchCopy: usedScratchCopy);
            }

            return HandoverExportProbeResult.Pass(
                HandoverExportProbeKind.Export2DGeoPackage,
                writtenArtifacts,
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

    private static (Guid VersionGuid, int NumberOfSaves, string SavedPath) ResolveDocumentVersion(
        Document document,
        List<string> warnings)
    {
        string pathName = (document.PathName ?? string.Empty).Trim();
        Guid versionGuid = Guid.Empty;
        int numberOfSaves = 0;

        try
        {
            DocumentVersion? docVer = Document.GetDocumentVersion(document);
            if (docVer != null && docVer.IsValidObject)
            {
                using (docVer)
                {
                    versionGuid = docVer.VersionGUID;
                    numberOfSaves = docVer.NumberOfSaves;
                }
            }
        }
        catch (Exception ex)
        {
            warnings.Add($"Could not read Document.GetDocumentVersion(): {ex.Message}");
        }

        if (string.IsNullOrWhiteSpace(pathName) || !File.Exists(pathName))
        {
            warnings.Add("Model must be saved to a local .rvt file before generating a verifiable handover receipt.");
            return (Guid.Empty, 0, string.Empty);
        }

        if (document.IsModified)
        {
            warnings.Add("Model has unsaved edits in memory; save the .rvt before delivering so BasicFileInfo matches the receipt.");
        }

        try
        {
            using BasicFileInfo? bfi = BasicFileInfo.Extract(pathName);
            using DocumentVersion? diskVer = bfi?.GetDocumentVersion();
            if (diskVer != null && diskVer.IsValidObject)
            {
                if (versionGuid != Guid.Empty && (diskVer.VersionGUID != versionGuid || diskVer.NumberOfSaves != numberOfSaves))
                {
                    warnings.Add("In-memory DocumentVersion differs from the saved .rvt on disk; save the project before handover.");
                    return (Guid.Empty, 0, pathName);
                }

                if (versionGuid == Guid.Empty)
                {
                    versionGuid = diskVer.VersionGUID;
                    numberOfSaves = diskVer.NumberOfSaves;
                }
            }
        }
        catch (Exception ex)
        {
            warnings.Add($"Could not verify saved BasicFileInfo on disk: {ex.Message}");
        }

        return (versionGuid, numberOfSaves, pathName);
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

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception)
        {
            // Best-effort cleanup of temp scratch folder.
        }
    }
}
