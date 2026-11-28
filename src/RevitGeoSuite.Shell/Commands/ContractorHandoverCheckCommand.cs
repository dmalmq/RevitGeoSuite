using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.Revit.ApplicationServices;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevitGeoSuite.FloorPlanExport.Core.Handover;
using RevitGeoSuite.FloorPlanExport.Core.Standards;
using RevitGeoSuite.FloorPlanExport.Handover;
using RevitGeoSuite.Shell.Handlers;
using RevitGeoSuite.Tiles3DExport;

namespace RevitGeoSuite.Shell.Commands;

/// <summary>
/// Revit <see cref="IExternalCommand"/> entry point for T11 ("Contractor Handover Check").
/// Exercises BOTH the real 2D GeoPackage exporter and the real 3D Tiles exporter (including loaded
/// federated links) against an isolated sibling scratch copy of the saved <c>.rvt</c>, runs full
/// readiness + T10 federation + Top-10 heaviest families + optional <c>handover/waivers.json</c>,
/// and writes per-model canonical JSON + bilingual EN/JA HTML handover receipts bound to
/// <c>Document.GetDocumentVersion()</c>.
/// Supports both interactive Revit UI and headless batch automation via
/// <see cref="ContractorHandoverCheckOptions.DefaultConfigEnvironmentVariable"/>.
/// </summary>
[Transaction(TransactionMode.Manual)]
[Regeneration(RegenerationOption.Manual)]
public sealed class ContractorHandoverCheckCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        if (commandData?.Application?.Application is null)
        {
            message = "Revit Application context is unavailable.";
            return Result.Failed;
        }

        UIApplication uiApp = commandData.Application;
        Application app = uiApp.Application;
        Document? activeDoc = uiApp.ActiveUIDocument?.Document;
        if (activeDoc is null || activeDoc.IsFamilyDocument)
        {
            message = "Open a saved Revit project (.rvt) before running Contractor Handover Check.";
            TaskDialog.Show("Kanizu Contractor Handover Check", message);
            return Result.Cancelled;
        }

        string? configPath = Environment.GetEnvironmentVariable(ContractorHandoverCheckOptions.DefaultConfigEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(configPath))
        {
            return ExecuteHeadless(app, activeDoc, configPath!, ref message);
        }

        return ExecuteInteractive(app, activeDoc, ref message);
    }

    public static ContractorHandoverCheckResult RunWithRealExporters(
        Application application,
        Document document,
        ContractorHandoverCheckOptions? options = null)
    {
        return RevitContractorHandoverRunner.Run(
            application,
            document,
            options,
            tiles3DExportProbe: RunReal3DTilesScratchProbe);
    }

    private static Result ExecuteHeadless(Application app, Document doc, string configPath, ref string message)
    {
        try
        {
            if (!File.Exists(configPath))
            {
                message = $"Contractor Handover Check config file not found at '{configPath}'.";
                return Result.Failed;
            }

            string json = File.ReadAllText(configPath, Encoding.UTF8);
            ContractorHandoverCheckOptions options = ContractorHandoverCheckOptions.FromJson(json);
            ContractorHandoverCheckResult result = RunWithRealExporters(app, doc, options);

            string outputDir = ResolveOutputDirectory(options.OutputDirectory, doc.PathName);
            string baseFileName = ContractorHandoverCheckOptions.BuildReceiptBaseFileName(
                options.BaseFileName,
                doc.PathName);
            result.WriteArtifacts(outputDir, baseFileName);

            if (!result.IsAccepted)
            {
                message = $"Contractor Handover Check finished with verdict {HandoverReceipt.VerdictText(result.Verdict)}.";
                return Result.Failed;
            }

            return Result.Succeeded;
        }
        catch (Exception ex)
        {
            message = $"Contractor Handover Check failed: {ex.Message}";
            return Result.Failed;
        }
    }

    private static Result ExecuteInteractive(Application app, Document doc, ref string message)
    {
        bool japanese = string.Equals(
            CultureInfo.CurrentUICulture.TwoLetterISOLanguageName,
            "ja",
            StringComparison.OrdinalIgnoreCase);
        try
        {
            ContractorHandoverCheckOptions options = new();
            ContractorHandoverCheckResult result = RunWithRealExporters(app, doc, options);

            string outputDir = ResolveOutputDirectory(options.OutputDirectory, doc.PathName);
            string baseFileName = ContractorHandoverCheckOptions.BuildReceiptBaseFileName(
                options.BaseFileName,
                doc.PathName);
            (string jsonPath, string htmlPath) = result.WriteArtifacts(outputDir, baseFileName);

            string body = ContractorHandoverStrings.FormatSummaryDialogBody(result, jsonPath, htmlPath, japanese);
            TaskDialog.Show(ContractorHandoverStrings.CommandTitle(japanese), body);
            return Result.Succeeded;
        }
        catch (Exception ex)
        {
            message = ex.Message;
            TaskDialog.Show(
                ContractorHandoverStrings.CommandTitle(japanese),
                japanese
                    ? $"引渡しチェックの実行に失敗しました:\n{ex.Message}"
                    : $"Contractor Handover Check failed:\n{ex.Message}");
            return Result.Failed;
        }
    }

    private static HandoverExportProbeResult RunReal3DTilesScratchProbe(
        Document scratchDocument,
        string scratchOutputDir,
        IReadOnlyCollection<string> loadedHostLinkUniqueIds)
    {
        try
        {
            var (handle, currentState, info) = ExportHandlerSupport.ReadContext(scratchDocument);
            var (coordinator, reference, scopeSelection) = Tiles3DExportSupport.Resolve(
                scratchDocument,
                handle,
                currentState,
                info,
                requestedScope: "whole",
                selectedViewUniqueId: null);

            // Include all loaded non-showcase links matching the host document's loaded federated links.
            if (loadedHostLinkUniqueIds != null && loadedHostLinkUniqueIds.Count > 0)
            {
                string[] linkIds = loadedHostLinkUniqueIds.ToArray();
                Tiles3DExportSupport.ApplySelectedLinks(scopeSelection, scratchDocument, linkIds);
                if (scopeSelection.SelectedLinkedModels.Count < linkIds.Length)
                {
                    return HandoverExportProbeResult.Fail(
                        HandoverExportProbeKind.Export3DTiles,
                        $"3D Tiles scratch copy resolved only {scopeSelection.SelectedLinkedModels.Count} of {linkIds.Length} loaded federated link(s).",
                        errorCount: linkIds.Length - scopeSelection.SelectedLinkedModels.Count,
                        usedScratchCopy: true);
                }
            }

            Tiles3DExportPreparationResult prep = coordinator.Prepare(
                handle,
                reference,
                scopeSelection,
                Tiles3DLevelOfDetail.Medium,
                usePreciseCrsProjection: true,
                geoidHeightOffsetMeters: null,
                materialPalette: Tiles3DMaterialPalette.Source);

            Tiles3DExportResult exportResult = coordinator.Export(
                handle,
                prep.Package,
                scratchOutputDir,
                Tiles3DExportSupport.ReferenceSource,
                scopeSelection,
                existingState: null);

            int artifactCount = 0;
            if (!string.IsNullOrWhiteSpace(exportResult.TilesetPath)
                && File.Exists(exportResult.TilesetPath)
                && new FileInfo(exportResult.TilesetPath).Length > 0)
            {
                artifactCount++;
            }

            artifactCount += Directory.Exists(scratchOutputDir)
                ? Directory.EnumerateFiles(scratchOutputDir, "*.glb", SearchOption.AllDirectories)
                    .Count(p => new FileInfo(p).Length > 0)
                : 0;

            long triangleCount = prep.Package.TriangleCount;
            if (artifactCount == 0 || triangleCount <= 0)
            {
                return HandoverExportProbeResult.Fail(
                    HandoverExportProbeKind.Export3DTiles,
                    $"3D Tiles scratch export produced {artifactCount} artifact(s) and {triangleCount} triangle(s).",
                    artifactCount: artifactCount,
                    featureOrTriangleCount: triangleCount,
                    usedScratchCopy: true);
            }

            return HandoverExportProbeResult.Pass(
                HandoverExportProbeKind.Export3DTiles,
                artifactCount,
                triangleCount,
                usedScratchCopy: true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return HandoverExportProbeResult.NotRun(
                HandoverExportProbeKind.Export3DTiles,
                $"3D Tiles scratch export failed: {ex.GetType().Name}: {ex.Message}",
                usedScratchCopy: true);
        }
    }

    private static string ResolveOutputDirectory(string configuredDir, string? docPath)
    {
        if (!string.IsNullOrWhiteSpace(configuredDir))
        {
            return Path.GetFullPath(configuredDir.Trim());
        }

        if (!string.IsNullOrWhiteSpace(docPath))
        {
            string? docDir = Path.GetDirectoryName(docPath);
            if (!string.IsNullOrEmpty(docDir))
            {
                return Path.Combine(docDir, "handover");
            }
        }

        return Path.Combine(Path.GetTempPath(), "kanizu-handover-receipts");
    }
}
