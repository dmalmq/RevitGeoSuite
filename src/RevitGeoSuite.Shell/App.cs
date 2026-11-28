using System;
using System.Diagnostics;
using System.Linq;
using Autodesk.Revit.UI;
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

    public Result OnStartup(UIControlledApplication application)
    {
        // Before any CSV or shapefile is read: Revit 2025+ runs on .NET, which lacks CP932 until registered.
        CodePageEncodings.EnsureRegistered();

        // Create the shared ExternalEvent marshaller while we're in a valid Revit API context.
        RevitContext.Initialize();

        EnsureRibbonTab(application);
        PushButton? standardButton = AddWebShellButtons(application);
        GisStandardNotifier.Instance.Attach(application, standardButton);

        return Result.Succeeded;
    }

    public Result OnShutdown(UIControlledApplication application)
    {
        GisStandardNotifier.Instance.Detach(application);
        return Result.Succeeded;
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
