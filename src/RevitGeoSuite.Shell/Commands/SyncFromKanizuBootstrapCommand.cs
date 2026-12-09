using System;
using System.IO;
using System.Text;
using Autodesk.Revit.ApplicationServices;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Microsoft.Win32;
using Newtonsoft.Json;
using RevitGeoSuite.FloorPlanExport.Core.Bootstrap;
using RevitGeoSuite.Shell.Bootstrap;

namespace RevitGeoSuite.Shell.Commands;

/// <summary>Headless automation configuration JSON loaded when <see cref="KanizuBootstrapContract.DefaultConfigEnvironmentVariable"/> is set.</summary>
public sealed class KanizuBootstrapHeadlessConfig
{
    public string ManifestPath { get; set; } = string.Empty;

    public KanizuBootstrapSyncMode Mode { get; set; } = KanizuBootstrapSyncMode.CreateNewProject;

    public string? ExplicitTemplatePath { get; set; }

    public string? ProjectTemplatesDirectory { get; set; }

    public string? DxfOutputDirectory { get; set; }

    public string? SaveAsRvtPath { get; set; }

    public string? ResultOutputPath { get; set; }

    public bool IncludeSiteMapDxf { get; set; } = true;

    public bool IncludeFloorGdbDxfs { get; set; } = true;

    public bool IncludeContextBuildings3D { get; set; } = true;

    public bool IncludeShellImport { get; set; } = true;

    public bool IncludeVerticalImport { get; set; } = true;

    public double? ContextBuildingsMaxRadiusMeters { get; set; }

    public double? ContextBuildingsMinAreaSqMeters { get; set; }

    public int? ContextBuildingsMaxCount { get; set; }
}

/// <summary>
/// Revit <see cref="IExternalCommand"/> entry point for "Sync from Kanizu" (<c>PR-RVT-FromScratchSync</c>).
/// Works both from Revit's zero-document Home screen (creating a brand-new station project from
/// <c>kanizu-bootstrap.json</c>) and on an already-open project (choosing between in-place idempotent
/// re-sync or creating a new project).
/// </summary>
[Transaction(TransactionMode.Manual)]
[Regeneration(RegenerationOption.Manual)]
public sealed class SyncFromKanizuBootstrapCommand : IExternalCommand
{
    private const string DialogTitle = "Sync Station from Kanizu";

    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        if (commandData?.Application?.Application is null)
        {
            message = "Revit Application context is unavailable.";
            return Result.Failed;
        }

        UIApplication uiApp = commandData.Application;
        Application app = uiApp.Application;

        // Headless automation support when KANIZU_BOOTSTRAP_SYNC_CONFIG is set.
        string? headlessConfigPath = Environment.GetEnvironmentVariable(KanizuBootstrapContract.DefaultConfigEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(headlessConfigPath))
        {
            return ExecuteHeadless(uiApp, app, headlessConfigPath!, ref message);
        }

        return ExecuteInteractive(uiApp, app, ref message);
    }

    private static Result ExecuteInteractive(UIApplication uiApp, Application app, ref string message)
    {
        try
        {
            OpenFileDialog openDialog = new()
            {
                Title = "Select Kanizu Bootstrap Manifest (kanizu-bootstrap.json)",
                Filter = "Kanizu Bootstrap Manifest (kanizu-bootstrap.json)|kanizu-bootstrap.json|JSON Files (*.json)|*.json",
                CheckFileExists = true,
            };

            if (openDialog.ShowDialog() != true || string.IsNullOrWhiteSpace(openDialog.FileName))
            {
                return Result.Cancelled;
            }

            string manifestPath = openDialog.FileName;
            LoadedKanizuBootstrap loaded = KanizuBootstrapManifestLoader.Load(manifestPath);

            Document? activeDoc = uiApp.ActiveUIDocument?.Document;
            bool hasEditableDoc = activeDoc is not null && !activeDoc.IsFamilyDocument && !activeDoc.IsReadOnly;

            KanizuBootstrapSyncMode mode = KanizuBootstrapSyncMode.CreateNewProject;
            if (hasEditableDoc)
            {
                TaskDialog modeDialog = new(DialogTitle)
                {
                    MainInstruction = $"Sync '{loaded.Manifest.StationName}' from Kanizu",
                    MainContent =
                        $"An editable project ('{activeDoc!.Title}') is currently open.\n"
                        + "Choose whether to re-sync in place (reloading linked DXFs & updating 3D elements) "
                        + "or create a brand-new station project from the Kanizu StarterKit template.",
                    CommonButtons = TaskDialogCommonButtons.Cancel,
                };
                modeDialog.AddCommandLink(
                    TaskDialogCommandLinkId.CommandLink1,
                    $"Re-sync into open project ('{activeDoc.Title}')",
                    "Reloads KNZ_Ref_SiteMap.dxf & per-floor KNZ_Ref_GDB_*.dxf in place, refreshes 3D context buildings, and updates native 3D elements.");
                modeDialog.AddCommandLink(
                    TaskDialogCommandLinkId.CommandLink2,
                    "Create brand-new station project from template",
                    "Starts from Kanizu StarterKit .rte, configures shared coordinates, creates levels & views, links reference DXFs, and builds 3D elements.");

                TaskDialogResult choice = modeDialog.Show();
                if (choice == TaskDialogResult.CommandLink1)
                {
                    mode = KanizuBootstrapSyncMode.SyncIntoOpenDocument;
                }
                else if (choice == TaskDialogResult.CommandLink2)
                {
                    mode = KanizuBootstrapSyncMode.CreateNewProject;
                }
                else
                {
                    return Result.Cancelled;
                }
            }

            string? saveAsPath = null;
            if (mode == KanizuBootstrapSyncMode.CreateNewProject)
            {
                SaveFileDialog saveDialog = new()
                {
                    Title = "Save New Kanizu Station Project (.rvt)",
                    Filter = "Revit Project (*.rvt)|*.rvt",
                    DefaultExt = ".rvt",
                    FileName = KanizuBootstrapSyncPlanner.SanitizeFileNameStem(loaded.Manifest.StationId, "station") + ".rvt",
                };
                if (saveDialog.ShowDialog() != true || string.IsNullOrWhiteSpace(saveDialog.FileName))
                {
                    return Result.Cancelled;
                }

                saveAsPath = saveDialog.FileName;
            }

            KanizuBootstrapSyncOptions options = new()
            {
                Mode = mode,
                SaveAsRvtPath = saveAsPath,
            };

            (_, KanizuBootstrapSyncResult syncResult) = KanizuBootstrapSyncCoordinator.Execute(
                app,
                manifestPath,
                options,
                openDocument: mode == KanizuBootstrapSyncMode.SyncIntoOpenDocument ? activeDoc : null,
                closeCreatedDocumentAfterSave: mode == KanizuBootstrapSyncMode.CreateNewProject);

            if (mode == KanizuBootstrapSyncMode.CreateNewProject
                && !string.IsNullOrWhiteSpace(syncResult.SavedRvtPath)
                && File.Exists(syncResult.SavedRvtPath))
            {
                uiApp.OpenAndActivateDocument(syncResult.SavedRvtPath!);
            }

            TaskDialog.Show(DialogTitle, syncResult.FormatHumanSummary());
            return Result.Succeeded;
        }
        catch (Exception ex)
        {
            message = ex.Message;
            TaskDialog.Show(DialogTitle, $"Kanizu Bootstrap Sync failed:\n{ex.Message}");
            return Result.Failed;
        }
    }

    private static Result ExecuteHeadless(UIApplication uiApp, Application app, string configPath, ref string message)
    {
        try
        {
            if (!File.Exists(configPath))
            {
                message = $"Kanizu bootstrap sync config not found at '{configPath}'.";
                return Result.Failed;
            }

            string json = File.ReadAllText(configPath, Encoding.UTF8);
            KanizuBootstrapHeadlessConfig config = JsonConvert.DeserializeObject<KanizuBootstrapHeadlessConfig>(json)
                ?? throw new InvalidOperationException("Failed to deserialize KanizuBootstrapHeadlessConfig.");

            KanizuBootstrapSyncOptions options = new()
            {
                Mode = config.Mode,
                ExplicitTemplatePath = config.ExplicitTemplatePath,
                ProjectTemplatesDirectory = config.ProjectTemplatesDirectory,
                DxfOutputDirectory = config.DxfOutputDirectory,
                SaveAsRvtPath = config.SaveAsRvtPath,
                IncludeSiteMapDxf = config.IncludeSiteMapDxf,
                IncludeFloorGdbDxfs = config.IncludeFloorGdbDxfs,
                IncludeContextBuildings3D = config.IncludeContextBuildings3D,
                IncludeShellImport = config.IncludeShellImport,
                IncludeVerticalImport = config.IncludeVerticalImport,
                ContextBuildingsOptions = new ContextBuildingsPlanOptions
                {
                    Enabled = config.IncludeContextBuildings3D,
                    MaxRadiusMeters = config.ContextBuildingsMaxRadiusMeters ?? ContextBuildingsPlanOptions.DefaultMaxRadiusMeters,
                    MinFootprintAreaSqMeters = config.ContextBuildingsMinAreaSqMeters ?? ContextBuildingsPlanOptions.DefaultMinFootprintAreaSqMeters,
                    MaxBuildings = config.ContextBuildingsMaxCount ?? ContextBuildingsPlanOptions.DefaultMaxBuildings,
                },
            };

            if (config.Mode == KanizuBootstrapSyncMode.CreateNewProject
                && string.IsNullOrWhiteSpace(config.SaveAsRvtPath))
            {
                message = "Headless CreateNewProject mode requires a non-empty SaveAsRvtPath.";
                return Result.Failed;
            }

            (Document? returnedDoc, KanizuBootstrapSyncResult result) = KanizuBootstrapSyncCoordinator.Execute(
                app,
                config.ManifestPath,
                options,
                openDocument: uiApp.ActiveUIDocument?.Document,
                closeCreatedDocumentAfterSave: config.Mode == KanizuBootstrapSyncMode.CreateNewProject);

            if (config.Mode == KanizuBootstrapSyncMode.CreateNewProject
                && returnedDoc is not null
                && returnedDoc.IsValidObject)
            {
                try
                {
                    returnedDoc.Close(false);
                }
                catch (Exception)
                {
                    // Best-effort cleanup of any unclosed created document in headless mode.
                }
            }

            if (!string.IsNullOrWhiteSpace(config.ResultOutputPath))
            {
                string outPath = Path.GetFullPath(config.ResultOutputPath!.Trim());
                string? outDir = Path.GetDirectoryName(outPath);
                if (!string.IsNullOrEmpty(outDir))
                {
                    Directory.CreateDirectory(outDir);
                }

                File.WriteAllText(outPath, result.ToJson(indented: true), new UTF8Encoding(false));
            }

            return result.Succeeded ? Result.Succeeded : Result.Failed;
        }
        catch (Exception ex)
        {
            message = $"Kanizu Bootstrap Sync failed: {ex.Message}";
            return Result.Failed;
        }
    }
}
