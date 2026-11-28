using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RevitGeoSuite.FloorPlanExport.Core.Standards;

/// <summary>Reason a <see cref="HandoverReceiptVerifier"/> run succeeded or failed.</summary>
public enum HandoverVerificationStatus
{
    Valid,
    HashMismatch,
    DocumentVersionGuidMismatch,
    NumberOfSavesMismatch,
    MalformedJson,
    SchemaMismatch,
    UnreadableDocument,
    InvalidDocumentVersion,
    VerdictFail,
    WaiverExpiredAtVerification,
}

/// <summary>Result of a <see cref="HandoverReceiptVerifier"/> run with structured diagnostics.</summary>
public sealed class HandoverVerificationResult
{
    public HandoverVerificationResult(
        HandoverVerificationStatus status,
        string reason,
        HandoverReceiptVerdict? receiptVerdict = null,
        DateTime? receiptGeneratedUtc = null,
        DateTime? verifiedUtc = null,
        Guid? documentVersionGuid = null,
        int? numberOfSaves = null,
        IReadOnlyList<string>? expiredWaiverRuleIds = null,
        IReadOnlyList<string>? activeWaiverRuleIds = null,
        IReadOnlyList<string>? failedRuleIds = null)
    {
        Status = status;
        Reason = reason ?? string.Empty;
        ReceiptVerdict = receiptVerdict;
        ReceiptGeneratedUtc = receiptGeneratedUtc.HasValue ? HandoverReceipt.AsUtc(receiptGeneratedUtc.Value) : (DateTime?)null;
        VerifiedUtc = verifiedUtc.HasValue ? HandoverReceipt.AsUtc(verifiedUtc.Value) : (DateTime?)null;
        DocumentVersionGuid = documentVersionGuid;
        NumberOfSaves = numberOfSaves;
        ExpiredWaiverRuleIds = Array.AsReadOnly((expiredWaiverRuleIds ?? Array.Empty<string>()).Where(id => !string.IsNullOrWhiteSpace(id)).ToArray());
        ActiveWaiverRuleIds = Array.AsReadOnly((activeWaiverRuleIds ?? Array.Empty<string>()).Where(id => !string.IsNullOrWhiteSpace(id)).ToArray());
        FailedRuleIds = Array.AsReadOnly((failedRuleIds ?? Array.Empty<string>()).Where(id => !string.IsNullOrWhiteSpace(id)).ToArray());
    }

    public HandoverVerificationStatus Status { get; }

    public string Reason { get; }

    public bool IsValid => Status == HandoverVerificationStatus.Valid;

    public HandoverReceiptVerdict? ReceiptVerdict { get; }

    public DateTime? ReceiptGeneratedUtc { get; }

    public DateTime? VerifiedUtc { get; }

    public Guid? DocumentVersionGuid { get; }

    public int? NumberOfSaves { get; }

    public IReadOnlyList<string> ExpiredWaiverRuleIds { get; }

    public IReadOnlyList<string> ActiveWaiverRuleIds { get; }

    public IReadOnlyList<string> FailedRuleIds { get; }

    public static HandoverVerificationResult Valid(
        HandoverReceiptVerdict? receiptVerdict = null,
        DateTime? receiptGeneratedUtc = null,
        DateTime? verifiedUtc = null,
        Guid? documentVersionGuid = null,
        int? numberOfSaves = null,
        IReadOnlyList<string>? activeWaiverRuleIds = null) =>
        new(
            HandoverVerificationStatus.Valid,
            "Hash, document version GUID and save count match.",
            receiptVerdict: receiptVerdict,
            receiptGeneratedUtc: receiptGeneratedUtc,
            verifiedUtc: verifiedUtc,
            documentVersionGuid: documentVersionGuid,
            numberOfSaves: numberOfSaves,
            activeWaiverRuleIds: activeWaiverRuleIds);

    public string ToJson(bool indented = true)
    {
        JObject root = new()
        {
            ["isValid"] = IsValid,
            ["status"] = Status.ToString(),
            ["reason"] = Reason,
        };

        if (ReceiptVerdict.HasValue)
        {
            root["receiptVerdict"] = HandoverReceipt.VerdictText(ReceiptVerdict.Value);
        }

        if (ReceiptGeneratedUtc.HasValue)
        {
            root["receiptGeneratedUtc"] = ReceiptGeneratedUtc.Value.ToUniversalTime()
                .ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
        }

        if (VerifiedUtc.HasValue)
        {
            root["verifiedUtc"] = VerifiedUtc.Value.ToUniversalTime()
                .ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
        }

        if (DocumentVersionGuid.HasValue)
        {
            root["documentVersionGuid"] = DocumentVersionGuid.Value.ToString("D");
        }

        if (NumberOfSaves.HasValue)
        {
            root["numberOfSaves"] = NumberOfSaves.Value;
        }

        if (ActiveWaiverRuleIds.Count > 0)
        {
            root["activeWaiverRuleIds"] = new JArray(ActiveWaiverRuleIds);
        }

        if (ExpiredWaiverRuleIds.Count > 0)
        {
            root["expiredWaiverRuleIds"] = new JArray(ExpiredWaiverRuleIds);
        }

        if (FailedRuleIds.Count > 0)
        {
            root["failedRuleIds"] = new JArray(FailedRuleIds);
        }

        return root.ToString(indented ? Formatting.Indented : Formatting.None).Replace("\r\n", "\n")
            + (indented ? "\n" : string.Empty);
    }
}

/// <summary>
/// Verifies a <see cref="HandoverReceipt"/> JSON blob against the live <c>.rvt</c> it describes,
/// without opening the <c>.rvt</c> in Revit. Supports both direct <c>(documentVersionGuid, numberOfSaves)</c>
/// checks (e.g. from <c>BasicFileInfo.Extract(path).GetDocumentVersion()</c>) and zero-open file
/// verification via <see cref="Ole2BasicFileInfoReader"/>, including verdict enforcement and
/// verification-time waiver expiration re-checks.
/// </summary>
public static class HandoverReceiptVerifier
{
    /// <summary>
    /// Verifies receipt schema, canonical SHA-256 tamper seal, <c>documentVersionGuid</c>, and
    /// <c>numberOfSaves</c>. Preserved for T1 callers that only check cryptographic/version binding.
    /// </summary>
    public static HandoverVerificationResult Verify(string receiptJson, Guid documentVersionGuid, int numberOfSaves)
    {
        return VerifyCore(
            receiptJson,
            documentVersionGuid,
            numberOfSaves,
            checkAcceptancePolicy: false,
            verifiedUtc: null,
            allowPassWithWaivers: true);
    }

    /// <summary>
    /// Full contractor handover acceptance check: verifies schema, SHA-256 hash,
    /// <c>documentVersionGuid</c>, <c>numberOfSaves</c>, receipt verdict (<c>PASS</c> or
    /// <c>PASS_WITH_WAIVERS</c> vs <c>FAIL</c>), and re-checks every applied waiver's UTC expiry
    /// against <paramref name="verifiedUtc"/> (defaulting to <see cref="DateTime.UtcNow"/>).
    /// </summary>
    public static HandoverVerificationResult VerifyForAcceptance(
        string receiptJson,
        Guid documentVersionGuid,
        int numberOfSaves,
        DateTime? verifiedUtc = null,
        bool allowPassWithWaivers = true)
    {
        return VerifyCore(
            receiptJson,
            documentVersionGuid,
            numberOfSaves,
            checkAcceptancePolicy: true,
            verifiedUtc: verifiedUtc ?? DateTime.UtcNow,
            allowPassWithWaivers: allowPassWithWaivers);
    }

    /// <summary>
    /// Zero-open verification of a delivered <c>.rvt</c> file against its JSON receipt file on disk
    /// without opening Revit. Extracts <c>DocumentVersion</c> via <paramref name="versionReader"/>
    /// (defaulting to pure-C# <see cref="Ole2BasicFileInfoReader"/>).
    /// </summary>
    public static HandoverVerificationResult VerifyFile(
        string receiptJsonPath,
        string rvtPath,
        DateTime? verifiedUtc = null,
        IRvtDocumentVersionReader? versionReader = null,
        bool allowPassWithWaivers = true)
    {
        if (string.IsNullOrWhiteSpace(receiptJsonPath) || !File.Exists(receiptJsonPath))
        {
            return new HandoverVerificationResult(
                HandoverVerificationStatus.MalformedJson,
                "The target handover receipt JSON file could not be found.",
                verifiedUtc: verifiedUtc ?? DateTime.UtcNow);
        }

        string receiptJson;
        try
        {
            receiptJson = File.ReadAllText(receiptJsonPath, Encoding.UTF8);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new HandoverVerificationResult(
                HandoverVerificationStatus.MalformedJson,
                $"Could not read handover receipt JSON file: {ex.Message}",
                verifiedUtc: verifiedUtc ?? DateTime.UtcNow);
        }

        return VerifyJsonAgainstRvtFile(receiptJson, rvtPath, verifiedUtc, versionReader, allowPassWithWaivers);
    }

    /// <summary>
    /// Zero-open verification of receipt JSON text against a <c>.rvt</c> file on disk without opening Revit.
    /// </summary>
    public static HandoverVerificationResult VerifyJsonAgainstRvtFile(
        string receiptJson,
        string rvtPath,
        DateTime? verifiedUtc = null,
        IRvtDocumentVersionReader? versionReader = null,
        bool allowPassWithWaivers = true)
    {
        DateTime checkUtc = HandoverReceipt.AsUtc(verifiedUtc ?? DateTime.UtcNow);
        if (string.IsNullOrWhiteSpace(rvtPath)
            || !string.Equals(Path.GetExtension(rvtPath), ".rvt", StringComparison.OrdinalIgnoreCase))
        {
            return new HandoverVerificationResult(
                HandoverVerificationStatus.UnreadableDocument,
                "A saved .rvt project path is required.",
                verifiedUtc: checkUtc);
        }

        IRvtDocumentVersionReader reader = versionReader ?? Ole2BasicFileInfoReader.Instance;
        RvtDocumentVersionReadResult docVersion = reader.TryRead(rvtPath);
        if (!docVersion.Succeeded || docVersion.Version == null)
        {
            return new HandoverVerificationResult(
                docVersion.FailureStatus,
                docVersion.Reason,
                verifiedUtc: checkUtc);
        }

        return VerifyForAcceptance(
            receiptJson,
            docVersion.Version.VersionGuid,
            docVersion.Version.NumberOfSaves,
            checkUtc,
            allowPassWithWaivers);
    }

    private static HandoverVerificationResult VerifyCore(
        string receiptJson,
        Guid documentVersionGuid,
        int numberOfSaves,
        bool checkAcceptancePolicy,
        DateTime? verifiedUtc,
        bool allowPassWithWaivers)
    {
        DateTime? checkUtc = verifiedUtc.HasValue ? HandoverReceipt.AsUtc(verifiedUtc.Value) : (DateTime?)null;
        if (string.IsNullOrWhiteSpace(receiptJson))
        {
            return new HandoverVerificationResult(
                HandoverVerificationStatus.MalformedJson,
                "Receipt JSON was empty.",
                verifiedUtc: checkUtc);
        }

        JObject root;
        try
        {
            using StringReader input = new(receiptJson);
            using JsonTextReader reader = new(input) { DateParseHandling = DateParseHandling.None };
            root = JObject.Load(reader, new JsonLoadSettings
            {
                DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error,
            });
            if (reader.Read())
            {
                return Malformed("Unexpected content after the receipt object.", checkUtc);
            }
        }
        catch (JsonException)
        {
            return Malformed("Receipt JSON is malformed.", checkUtc);
        }

        if (!string.Equals(StringValue(root["schema"]), HandoverReceipt.SchemaName, StringComparison.Ordinal)
            || !TryReadNonNegativeInteger(root["version"], out int version) || version != HandoverReceipt.SchemaVersion)
        {
            return new HandoverVerificationResult(
                HandoverVerificationStatus.SchemaMismatch,
                "Expected kanizu.handover-receipt v1.",
                verifiedUtc: checkUtc);
        }

        string? declaredHash = StringValue(root["sha256"]);
        root.Remove("sha256");
        string computedHash = HandoverReceiptHashing.Sha256Hex(CanonicalJson.Serialize(root));
        if (!string.Equals(declaredHash, computedHash, StringComparison.Ordinal))
        {
            return new HandoverVerificationResult(
                HandoverVerificationStatus.HashMismatch,
                "Receipt sha256 is missing or does not match the content.",
                verifiedUtc: checkUtc);
        }

        if (root["model"] is not JObject model
            || !Guid.TryParseExact(StringValue(model["documentVersionGuid"]), "D", out Guid expectedGuid)
            || expectedGuid == Guid.Empty
            || !TryReadNonNegativeInteger(model["numberOfSaves"], out int expectedSaves))
        {
            return Malformed("Receipt model requires a document version GUID and a non-negative save count.", checkUtc);
        }

        HandoverReceiptVerdict? parsedVerdict = TryParseVerdict(StringValue(root["verdict"]));
        DateTime? generatedUtc = TryParseUtcTimestamp(StringValue(root["generatedUtc"]));

        if (documentVersionGuid == Guid.Empty || numberOfSaves < 0)
        {
            return new HandoverVerificationResult(
                HandoverVerificationStatus.InvalidDocumentVersion,
                "The target .rvt did not report a valid document version GUID and non-negative save count.",
                receiptVerdict: parsedVerdict,
                receiptGeneratedUtc: generatedUtc,
                verifiedUtc: checkUtc);
        }

        if (expectedGuid != documentVersionGuid)
        {
            return new HandoverVerificationResult(
                HandoverVerificationStatus.DocumentVersionGuidMismatch,
                $"Document version GUID mismatch. Receipt was generated for {expectedGuid:D} but the .rvt now reports {documentVersionGuid:D}.",
                receiptVerdict: parsedVerdict,
                receiptGeneratedUtc: generatedUtc,
                verifiedUtc: checkUtc,
                documentVersionGuid: documentVersionGuid,
                numberOfSaves: numberOfSaves);
        }

        if (expectedSaves != numberOfSaves)
        {
            return new HandoverVerificationResult(
                HandoverVerificationStatus.NumberOfSavesMismatch,
                $"Save-count mismatch. Receipt was generated at save {expectedSaves} but the .rvt now reports save {numberOfSaves}.",
                receiptVerdict: parsedVerdict,
                receiptGeneratedUtc: generatedUtc,
                verifiedUtc: checkUtc,
                documentVersionGuid: documentVersionGuid,
                numberOfSaves: numberOfSaves);
        }

        if (!checkAcceptancePolicy)
        {
            return HandoverVerificationResult.Valid(
                receiptVerdict: parsedVerdict,
                receiptGeneratedUtc: generatedUtc,
                verifiedUtc: checkUtc,
                documentVersionGuid: documentVersionGuid,
                numberOfSaves: numberOfSaves);
        }

        DateTime effectiveCheckUtc = checkUtc ?? DateTime.UtcNow;
        if (!parsedVerdict.HasValue)
        {
            return Malformed("Receipt verdict is missing or unrecognized.", effectiveCheckUtc);
        }

        if (root["rules"] is not JArray rulesArray)
        {
            return Malformed("Receipt rules array is missing.", effectiveCheckUtc);
        }

        List<string> failedRuleIds = new();
        List<string> expiredWaiverRuleIds = new();
        List<string> activeWaiverRuleIds = new();

        foreach (JToken token in rulesArray)
        {
            if (token is not JObject rowObj)
            {
                return Malformed("Receipt rules array contains a non-object entry.", effectiveCheckUtc);
            }

            string ruleId = StringValue(rowObj["ruleId"]) ?? "unknown";
            string statusText = StringValue(rowObj["status"]) ?? string.Empty;
            bool isFailingStatus = string.Equals(statusText, "fail", StringComparison.Ordinal)
                || string.Equals(statusText, "warn", StringComparison.Ordinal);

            if (rowObj["waiver"] is JObject waiverObj)
            {
                if (!HandoverWaiverEvaluator.IsWaivable(ruleId))
                {
                    failedRuleIds.Add(ruleId);
                    continue;
                }

                string? expiresText = StringValue(waiverObj["expiresUtc"]);
                if (!HandoverWaiverFile.TryParseStrictUtcExpiry(expiresText, out DateTime expiresUtc)
                    || expiresUtc <= effectiveCheckUtc)
                {
                    expiredWaiverRuleIds.Add(ruleId);
                }
                else
                {
                    activeWaiverRuleIds.Add(ruleId);
                }
            }
            else if (isFailingStatus)
            {
                failedRuleIds.Add(ruleId);
            }
        }

        if (parsedVerdict.Value == HandoverReceiptVerdict.Fail)
        {
            string summary = failedRuleIds.Count > 0
                ? $"Receipt verdict is FAIL ({failedRuleIds.Count} failing rule(s): {string.Join(", ", failedRuleIds.Distinct(StringComparer.Ordinal))})."
                : "Receipt verdict is FAIL and cannot be accepted for handover.";
            return new HandoverVerificationResult(
                HandoverVerificationStatus.VerdictFail,
                summary,
                receiptVerdict: parsedVerdict,
                receiptGeneratedUtc: generatedUtc,
                verifiedUtc: effectiveCheckUtc,
                documentVersionGuid: documentVersionGuid,
                numberOfSaves: numberOfSaves,
                expiredWaiverRuleIds: expiredWaiverRuleIds,
                activeWaiverRuleIds: activeWaiverRuleIds,
                failedRuleIds: failedRuleIds);
        }

        if (expiredWaiverRuleIds.Count > 0)
        {
            return new HandoverVerificationResult(
                HandoverVerificationStatus.WaiverExpiredAtVerification,
                $"One or more applied waivers expired before verification ({effectiveCheckUtc:yyyy-MM-ddTHH:mm:ssZ}): {string.Join(", ", expiredWaiverRuleIds.Distinct(StringComparer.Ordinal))}.",
                receiptVerdict: parsedVerdict,
                receiptGeneratedUtc: generatedUtc,
                verifiedUtc: effectiveCheckUtc,
                documentVersionGuid: documentVersionGuid,
                numberOfSaves: numberOfSaves,
                expiredWaiverRuleIds: expiredWaiverRuleIds,
                activeWaiverRuleIds: activeWaiverRuleIds,
                failedRuleIds: failedRuleIds);
        }

        if (failedRuleIds.Count > 0)
        {
            return new HandoverVerificationResult(
                HandoverVerificationStatus.VerdictFail,
                $"Receipt contains unwaived failing or non-waivable rule(s): {string.Join(", ", failedRuleIds.Distinct(StringComparer.Ordinal))}.",
                receiptVerdict: parsedVerdict,
                receiptGeneratedUtc: generatedUtc,
                verifiedUtc: effectiveCheckUtc,
                documentVersionGuid: documentVersionGuid,
                numberOfSaves: numberOfSaves,
                activeWaiverRuleIds: activeWaiverRuleIds,
                failedRuleIds: failedRuleIds);
        }

        if (parsedVerdict.Value == HandoverReceiptVerdict.PassWithWaivers && !allowPassWithWaivers)
        {
            return new HandoverVerificationResult(
                HandoverVerificationStatus.VerdictFail,
                "Receipt verdict is PASS_WITH_WAIVERS, but strict verification rejected waived findings.",
                receiptVerdict: parsedVerdict,
                receiptGeneratedUtc: generatedUtc,
                verifiedUtc: effectiveCheckUtc,
                documentVersionGuid: documentVersionGuid,
                numberOfSaves: numberOfSaves,
                activeWaiverRuleIds: activeWaiverRuleIds);
        }

        string okMessage = parsedVerdict.Value == HandoverReceiptVerdict.PassWithWaivers
            ? $"Hash, document version GUID, save count, and {activeWaiverRuleIds.Count} active waiver(s) verified (PASS_WITH_WAIVERS)."
            : "Hash, document version GUID, save count, and PASS verdict verified.";

        return new HandoverVerificationResult(
            HandoverVerificationStatus.Valid,
            okMessage,
            receiptVerdict: parsedVerdict,
            receiptGeneratedUtc: generatedUtc,
            verifiedUtc: effectiveCheckUtc,
            documentVersionGuid: documentVersionGuid,
            numberOfSaves: numberOfSaves,
            activeWaiverRuleIds: activeWaiverRuleIds);
    }

    private static HandoverReceiptVerdict? TryParseVerdict(string? value) => value switch
    {
        "PASS" => HandoverReceiptVerdict.Pass,
        "PASS_WITH_WAIVERS" => HandoverReceiptVerdict.PassWithWaivers,
        "FAIL" => HandoverReceiptVerdict.Fail,
        _ => null,
    };

    private static DateTime? TryParseUtcTimestamp(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return DateTimeOffset.TryParse(
            value!.Trim(),
            CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind,
            out DateTimeOffset dto)
            ? dto.UtcDateTime
            : (DateTime?)null;
    }

    private static string? StringValue(JToken? token) =>
        token?.Type == JTokenType.String ? (string?)token : null;

    private static bool TryReadNonNegativeInteger(JToken? token, out int value)
    {
        value = 0;
        return token?.Type == JTokenType.Integer
            && int.TryParse(token.ToString(Formatting.None), NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    private static HandoverVerificationResult Malformed(string reason, DateTime? verifiedUtc) =>
        new(HandoverVerificationStatus.MalformedJson, reason, verifiedUtc: verifiedUtc);
}
