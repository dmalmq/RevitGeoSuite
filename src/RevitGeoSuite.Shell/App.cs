using System;
using System.Diagnostics;
using System.Linq;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using RevitGeoSuite.Core.Modules;
using RevitGeoSuite.Core.Text;
using RevitGeoSuite.FloorPlanExport.Core.Handover;
using RevitGeoSuite.FloorPlanExport.Core.StarterKit;
using RevitGeoSuite.FloorPlanExport.StarterKit;
using RevitGeoSuite.Shell.Commands;
using RevitGeoSuite.Shell.Standards;

namespace RevitGeoSuite.Shell;

public sealed class App : IExternalApplication
{
    internal const string TabName = "Kanizu Revit";
    private const int MaxExitIdlingAttempts = 10;

    private UIControlledApplication? _uiControlledApplication;
    private string? _pendingStarterKitConfigPath;
    private int? _pendingUnattendedExitCode;
    private int _pendingExitIdlingAttempts;

    public Result OnStartup(UIControlledApplication application)
    {
        // Before any CSV or shapefile is read: Revit 2025+ runs on .NET, which lacks CP932 until registered.
        CodePageEncodings.EnsureRegistered();

        // Create the shared ExternalEvent marshaller while we're in a valid Revit API context.
        RevitContext.Initialize();

        EnsureRibbonTab(application);
        PushButton? standardButton = AddWebShellButtons(application);
        GisStandardNotifier.Instance.Attach(application, standardButton);

        string? starterKitConfigPath = StarterKitBuildStartupSupport.NormalizeConfigPath(
            Environment.GetEnvironmentVariable(StarterKitBuildConfig.DefaultConfigEnvironmentVariable));
        if (starterKitConfigPath != null)
        {
            _uiControlledApplication = application;
            _pendingStarterKitConfigPath = starterKitConfigPath;
            application.ControlledApplication.ApplicationInitialized += OnStarterKitBuildApplicationInitialized;
        }

        return Result.Succeeded;
    }

    public Result OnShutdown(UIControlledApplication application)
    {
        application.ControlledApplication.ApplicationInitialized -= OnStarterKitBuildApplicationInitialized;
        application.Idling -= OnPendingStarterKitExitIdling;
        GisStandardNotifier.Instance.Detach(application);
        return Result.Succeeded;
    }

    private void OnStarterKitBuildApplicationInitialized(object? sender, ApplicationInitializedEventArgs e)
    {
        if (_uiControlledApplication != null)
        {
            _uiControlledApplication.ControlledApplication.ApplicationInitialized -= OnStarterKitBuildApplicationInitialized;
        }

        string? configPath = _pendingStarterKitConfigPath;
        _pendingStarterKitConfigPath = null;
        if (string.IsNullOrWhiteSpace(configPath))
        {
            return;
        }

        if (sender is not Autodesk.Revit.ApplicationServices.Application revitApp)
        {
            RecordStarterKitFailure(
                configPath!,
                new InvalidOperationException("ApplicationInitialized sender was not an Autodesk.Revit.ApplicationServices.Application instance."));
            Environment.ExitCode = 1;
            Environment.Exit(1);
            return;
        }

        int exitCode = 0;
        try
        {
            Trace.WriteLine($"Kanizu Starter Kit unattended build starting from config '{configPath}'.");
            StarterKitBuildRunResult result = StarterKitBuildEntryPoint.RunFromConfigFile(revitApp, configPath!);
            if (!result.Succeeded)
            {
                exitCode = 1;
                string summary = StarterKitBuildStartupSupport.FormatVerificationFailure(
                    configPath!,
                    result.VerificationReport,
                    result.BuildReportPath);
                TryWriteStarterKitErrorSummary(configPath!, summary);
                Trace.WriteLine(summary);
            }
            else
            {
                Trace.WriteLine($"Kanizu Starter Kit unattended build succeeded. Report: '{result.BuildReportPath}'.");
            }
        }
        catch (Exception ex)
        {
            exitCode = 1;
            RecordStarterKitFailure(configPath!, ex);
        }

        RequestUnattendedRevitExit(revitApp, exitCode);
    }

    private void RequestUnattendedRevitExit(Autodesk.Revit.ApplicationServices.Application revitApp, int exitCode)
    {
        Environment.ExitCode = exitCode;

        UIApplication uiApp = new(revitApp);
        if (TryPostExitRevit(uiApp))
        {
            return;
        }

        // PostCommand can be refused before Revit reaches its first Idling tick.
        // Defer ExitRevit to a one-shot Idling handler so Revit closes cleanly instead of idling at Home.
        if (_uiControlledApplication != null)
        {
            _pendingUnattendedExitCode = exitCode;
            _pendingExitIdlingAttempts = 0;
            _uiControlledApplication.Idling += OnPendingStarterKitExitIdling;
            return;
        }

        if (exitCode != 0)
        {
            Environment.Exit(exitCode);
        }
    }

    private void OnPendingStarterKitExitIdling(object? sender, IdlingEventArgs e)
    {
        int exitCode = _pendingUnattendedExitCode ?? 0;
        _pendingExitIdlingAttempts++;

        if (sender is UIApplication uiApp && TryPostExitRevit(uiApp))
        {
            DetachPendingStarterKitExitIdling();
            return;
        }

        if (_pendingExitIdlingAttempts >= MaxExitIdlingAttempts)
        {
            DetachPendingStarterKitExitIdling();
            Trace.WriteLine(
                $"PostCommand(ExitRevit) stayed unavailable after {_pendingExitIdlingAttempts} Idling tick(s); exiting with code {exitCode}.");
            Environment.Exit(exitCode);
        }
    }

    private void DetachPendingStarterKitExitIdling()
    {
        _pendingUnattendedExitCode = null;
        if (_uiControlledApplication != null)
        {
            _uiControlledApplication.Idling -= OnPendingStarterKitExitIdling;
        }
    }

    private static bool TryPostExitRevit(UIApplication uiApp)
    {
        try
        {
            RevitCommandId? exitCommand = RevitCommandId.LookupPostableCommandId(PostableCommand.ExitRevit);
            if (exitCommand is null || !uiApp.CanPostCommand(exitCommand))
            {
                return false;
            }

            uiApp.PostCommand(exitCommand);
            return true;
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"Could not post ExitRevit command: {ex}");
            return false;
        }
    }

    private static void RecordStarterKitFailure(string configPath, Exception ex)
    {
        string summary = StarterKitBuildStartupSupport.FormatExceptionFailure(configPath, ex);
        TryWriteStarterKitErrorSummary(configPath, summary);
        Trace.WriteLine(summary);
    }

    private static void TryWriteStarterKitErrorSummary(string configPath, string summary)
    {
        try
        {
            StarterKitBuildStartupSupport.WriteErrorSummary(configPath, summary);
        }
        catch (Exception writeEx)
        {
            Trace.WriteLine($"Failed to write Starter Kit build error summary: {writeEx}");
        }
    }

    // Adds the web-shell entry points to a single panel: Georeference, Import, Export and Send to
    // Kanizu, then the GIS standard button last, because its label shows the model's state. Each
    // opens the shared WebView2 shell on its route; icons are the sidebar's Lucide glyphs.
    // Returns the GIS standard button, whose label shows the active model's state.
    private static PushButton? AddWebShellButtons(UIControlledApplication application)
    {
        try
        {
            RibbonPanel panel = GetOrCreatePanel(application, "Kanizu Revit");

            // Separators between the three large buttons give a little horizontal breathing
            // room (Revit has no per-button margin API) while keeping the single "Kanizu Revit"
            // panel label.
            panel.AddItem(CreateButton(
                "NewKanizuProject",
                NewKanizuProjectStrings.RibbonButtonLabel,
                typeof(NewKanizuProjectCommand),
                RibbonIconKind.WebNewProject,
                NewKanizuProjectStrings.RibbonTooltip,
                typeof(ZeroDocumentCommandAvailability)));

            panel.AddSeparator();

            panel.AddItem(CreateButton(
                "GeoreferenceSetup",
                "Georeference",
                typeof(GeoreferenceSetupCommand),
                RibbonIconKind.WebGeoreference,
                "Open the georeference workflow"));

            panel.AddSeparator();

            panel.AddItem(CreateButton(
                "PlateauImportNew",
                "Import",
                typeof(ImportCommand),
                RibbonIconKind.WebImport,
                "Open the PLATEAU import workflow"));

            panel.AddSeparator();

            panel.AddItem(CreateButton(
                "ExportNew",
                "Export",
                typeof(ExportCommand),
                RibbonIconKind.WebExport,
                "Open the export workflow"));

            panel.AddItem(CreateButton(
                "SendToKanizu",
                "Send to\nKanizu",
                typeof(SendToKanizuCommand),
                RibbonIconKind.WebSend,
                "Audit the model and write its GIS package to the station folder for Kanizu, without 3D Tiles"));

            panel.AddItem(CreateButton(
                "ContractorHandoverCheck",
                ContractorHandoverStrings.RibbonButtonLabel,
                typeof(ContractorHandoverCheckCommand),
                RibbonIconKind.WebHandoverCheck,
                ContractorHandoverStrings.RibbonTooltip));

            panel.AddSeparator();

            return panel.AddItem(CreateButton(
                "GisStandard",
                "GIS standard",
                typeof(GisStandardCommand),
                RibbonIconKind.Default,
                "Where the active model stands against the Kanizu GIS standard")) as PushButton;
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"Failed to add web shell buttons: {ex}");
            return null;
        }
    }

    private static PushButtonData CreateButton(
        string commandId,
        string buttonText,
        Type commandType,
        RibbonIconKind iconKind,
        string toolTip,
        Type? availabilityType = null)
    {
        PushButtonData data = new PushButtonData(
            commandId,
            buttonText,
            commandType.Assembly.Location,
            commandType.FullName)
        {
            ToolTip = toolTip,
            Image = RibbonIconFactory.CreateSmall(iconKind),
            LargeImage = RibbonIconFactory.CreateLarge(iconKind)
        };

        if (availabilityType != null)
        {
            data.AvailabilityClassName = availabilityType.FullName;
        }

        return data;
    }

    private static RibbonPanel GetOrCreatePanel(UIControlledApplication application, string panelName)
    {
        RibbonPanel? existing = application
            .GetRibbonPanels(TabName)
            .FirstOrDefault(panel => panel.Name == panelName);

        return existing ?? application.CreateRibbonPanel(TabName, panelName);
    }

    private static void EnsureRibbonTab(UIControlledApplication application)
    {
        try
        {
            application.CreateRibbonTab(TabName);
        }
        catch (Exception ex) when (IsDuplicateRibbonTabException(ex))
        {
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"Failed to create ribbon tab '{TabName}': {ex}");
            throw;
        }
    }

    internal static bool IsDuplicateRibbonTabException(Exception exception)
    {
        return exception.GetType().Name.EndsWith("ArgumentException", StringComparison.Ordinal)
            && exception.Message.IndexOf("already exists", StringComparison.OrdinalIgnoreCase) >= 0;
    }
}
