using System;
using Autodesk.Revit.ApplicationServices;
using Autodesk.Revit.DB;
using RevitGeoSuite.Core.Versioning;

namespace RevitGeoSuite.RevitInterop.Storage;

/// <summary>
/// Checks the live Revit <see cref="Document"/>'s host build against <see cref="RevitVersionGuard"/>
/// before any <c>ExtensibleStorage</c> write or delete executes.
/// </summary>
public static class RevitExtensibleStorageGuard
{
    public static RevitVersionGuardResult Evaluate(Document? document)
    {
        Application? application = document?.Application;
        if (application is null)
        {
            return RevitVersionGuardResult.Allowed(null);
        }

        return RevitVersionGuard.Evaluate(
            application.VersionNumber,
            application.SubVersionNumber,
            application.VersionBuild);
    }

    public static bool IsWriteAllowed(Document? document)
    {
        return Evaluate(document).IsExtensibleStorageWriteSupported;
    }

    public static void EnsureWriteAllowed(Document? document)
    {
        Application? application = document?.Application;
        if (application is null)
        {
            return;
        }

        RevitVersionGuard.EnsureExtensibleStorageWriteSupported(
            application.VersionNumber,
            application.SubVersionNumber,
            application.VersionBuild);
    }
}
