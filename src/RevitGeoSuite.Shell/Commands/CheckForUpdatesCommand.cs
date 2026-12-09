using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevitGeoSuite.Shell.Updates;

namespace RevitGeoSuite.Shell.Commands;

/// <summary>The "Check for updates" ribbon button. The check runs in the background and always reports back.</summary>
[Transaction(TransactionMode.ReadOnly)]
public sealed class CheckForUpdatesCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        SelfUpdater.Instance.CheckNow();
        return Result.Succeeded;
    }
}

/// <summary>Keeps "Check for updates" enabled with no document open and in family documents.</summary>
public sealed class AlwaysAvailable : IExternalCommandAvailability
{
    public bool IsCommandAvailable(UIApplication applicationData, CategorySet selectedCategories) => true;
}
