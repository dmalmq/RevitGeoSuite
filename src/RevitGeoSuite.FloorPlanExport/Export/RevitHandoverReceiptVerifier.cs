using System;
using System.IO;
using Autodesk.Revit.DB;
using RevitGeoSuite.FloorPlanExport.Core.Standards;

namespace RevitGeoSuite.FloorPlanExport.Export;

/// <summary>Verifies a handover receipt using only metadata from a saved local Revit project.</summary>
public static class RevitHandoverReceiptVerifier
{
    public static HandoverVerificationResult Verify(string receiptJson, string projectPath)
    {
        return VerifyInternal(receiptJson, projectPath, checkAcceptancePolicy: false, verifiedUtc: null, allowPassWithWaivers: true);
    }

    /// <summary>
    /// Full zero-open acceptance verification using Revit's <c>BasicFileInfo.Extract(path).GetDocumentVersion()</c>:
    /// checks SHA-256 hash, schema, <c>documentVersionGuid</c>, <c>numberOfSaves</c>, receipt verdict
    /// (<c>PASS</c> / <c>PASS_WITH_WAIVERS</c> vs <c>FAIL</c>), and re-checks waiver expiry at <paramref name="verifiedUtc"/>.
    /// </summary>
    public static HandoverVerificationResult VerifyForAcceptance(
        string receiptJson,
        string projectPath,
        DateTime? verifiedUtc = null,
        bool allowPassWithWaivers = true)
    {
        return VerifyInternal(receiptJson, projectPath, checkAcceptancePolicy: true, verifiedUtc ?? DateTime.UtcNow, allowPassWithWaivers);
    }

    private static HandoverVerificationResult VerifyInternal(
        string receiptJson,
        string projectPath,
        bool checkAcceptancePolicy,
        DateTime? verifiedUtc,
        bool allowPassWithWaivers)
    {
        if (string.IsNullOrWhiteSpace(projectPath)
            || !string.Equals(Path.GetExtension(projectPath), ".rvt", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("A saved .rvt project is required.", nameof(projectPath));
        }

        if (!File.Exists(projectPath))
        {
            return new HandoverVerificationResult(
                HandoverVerificationStatus.UnreadableDocument,
                "The target .rvt project file could not be found.",
                verifiedUtc: verifiedUtc);
        }

        BasicFileInfo? file;
        try
        {
            file = BasicFileInfo.Extract(projectPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Autodesk.Revit.Exceptions.ApplicationException)
        {
            return new HandoverVerificationResult(
                HandoverVerificationStatus.UnreadableDocument,
                "Could not read BasicFileInfo from the target .rvt project.",
                verifiedUtc: verifiedUtc);
        }

        if (file == null || !file.IsValidObject)
        {
            file?.Dispose();
            return new HandoverVerificationResult(
                HandoverVerificationStatus.UnreadableDocument,
                "Could not read BasicFileInfo from the target .rvt project.",
                verifiedUtc: verifiedUtc);
        }

        using (file)
        {
            DocumentVersion? version;
            try
            {
                version = file.GetDocumentVersion();
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException)
            {
                return new HandoverVerificationResult(
                    HandoverVerificationStatus.InvalidDocumentVersion,
                    "The target .rvt project does not expose a readable document version.",
                    verifiedUtc: verifiedUtc);
            }

            if (version == null || !version.IsValidObject)
            {
                version?.Dispose();
                return new HandoverVerificationResult(
                    HandoverVerificationStatus.InvalidDocumentVersion,
                    "The target .rvt project does not expose a valid document version.",
                    verifiedUtc: verifiedUtc);
            }

            using (version)
            {
                if (version.VersionGUID == Guid.Empty || version.NumberOfSaves < 0)
                {
                    return new HandoverVerificationResult(
                        HandoverVerificationStatus.InvalidDocumentVersion,
                        "The target .rvt project has an uninitialized document version or save count.",
                        verifiedUtc: verifiedUtc);
                }

                return checkAcceptancePolicy
                    ? HandoverReceiptVerifier.VerifyForAcceptance(receiptJson, version.VersionGUID, version.NumberOfSaves, verifiedUtc, allowPassWithWaivers)
                    : HandoverReceiptVerifier.Verify(receiptJson, version.VersionGUID, version.NumberOfSaves);
            }
        }
    }
}
