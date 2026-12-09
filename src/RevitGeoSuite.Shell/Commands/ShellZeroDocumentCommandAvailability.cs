using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace RevitGeoSuite.Shell.Commands;

/// <summary>
/// Keeps Shell-hosted ribbon commands enabled in Revit's zero-document state (Revit Home) and on
/// project documents, while disabling them on family documents. Revit resolves a button's
/// availability class from the same assembly as its command, so Shell commands cannot reuse the
/// FloorPlanExport availability class.
/// </summary>
public sealed class ShellZeroDocumentCommandAvailability : IExternalCommandAvailability
{
    public bool IsCommandAvailable(UIApplication applicationData, CategorySet selectedCategories)
    {
        if (applicationData is null)
        {
            return false;
        }

        Document? activeDoc = applicationData.ActiveUIDocument?.Document;
        return activeDoc is null || !activeDoc.IsFamilyDocument;
    }
}
