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
/// verification via <see cref="Ole2BasicFileInfoReader"/>, including handover completeness,
/// verdict-vs-row recomputation, policy budget ceiling validation, and verification-time waiver
/// expiration re-checks.
/// </summary>
public static class HandoverReceiptVerifier
{
    private static readonly string[] MandatoryProjectHandoverRuleIds =
    {
        "KZ-PARAM-001",
        "KZ-PARAM-002",
        "KZ-FLOOR-001",
        "KZ-FLOOR-002",
        "KZ-RFA-001",
        "KZ-RFA-002",
        "KZ-TPL-003",
        "KZ-VIEW-001",
        "KZ-VIEW-004",
        "KZ-ELEM-005",
        "KZ-FED-001",
        "KZ-FED-002",
        "KZ-FED-003",
        "KZ-FED-004",
        "KZ-FED-005",
        "KZ-FED-007",
        "KZ-FED-008",
        "KZ-FED-009",
        "KZ-HO-001",
        "KZ-HO-002",
        "KZ-HO-003",
    };

    // KZ-FED-006 (station-folder federation) must be present in the receipt, and may legitimately be
    // not_applicable when no shared station folder is configured for the project.
    private static readonly string[] RequiredPresentProjectRuleIds =
    {
        "KZ-FED-006",
    };

    private static readonly string[] MandatoryExportProbeRuleIds =
    {
        "KZ-HO-001",
        "KZ-HO-002",
    };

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
    /// <c>documentVersionGuid</c>, <c>numberOfSaves</c>, <c>mode == "project"</c>, mandatory handover
    /// rule completeness (<c>KZ-HO-001</c>, <c>KZ-HO-002</c>, readiness, and <c>KZ-FED-001..009</c>),
    /// policy triangle budget ceilings, verdict consistency recomputed strictly from rule rows,
    /// <paramref name="allowPassWithWaivers"/> policy, and every applied waiver's UTC expiry at
    /// <paramref name="verifiedUtc"/> (defaulting to <see cref="DateTime.UtcNow"/>).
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

        string? modeText = StringValue(root["mode"]);
        if (!string.Equals(modeText, "project", StringComparison.Ordinal))
        {
            return new HandoverVerificationResult(
                HandoverVerificationStatus.VerdictFail,
                $"Contractor handover acceptance requires mode 'project', but receipt reported '{modeText ?? "(missing)"}'.",
                receiptVerdict: parsedVerdict,
                receiptGeneratedUtc: generatedUtc,
                verifiedUtc: effectiveCheckUtc,
                documentVersionGuid: documentVersionGuid,
                numberOfSaves: numberOfSaves);
        }

        if (root["rules"] is not JArray rulesArray || rulesArray.Count == 0)
        {
            return new HandoverVerificationResult(
                HandoverVerificationStatus.VerdictFail,
                "Receipt rules array is missing or empty; handover checks did not run.",
                receiptVerdict: parsedVerdict,
                receiptGeneratedUtc: generatedUtc,
                verifiedUtc: effectiveCheckUtc,
                documentVersionGuid: documentVersionGuid,
                numberOfSaves: numberOfSaves);
        }

        List<string> failedRuleIds = new();
        List<string> expiredWaiverRuleIds = new();
        List<string> activeWaiverRuleIds = new();
        Dictionary<string, string> ruleStatuses = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> seenSingleRowRuleIds = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> seenRuleItemPairs = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> evaluatedRuleIds = new(StringComparer.Ordinal);
        HashSet<string> passingExportProbeIds = new(StringComparer.Ordinal);

        foreach (JToken token in rulesArray)
        {
            if (token is not JObject rowObj)
            {
                return Malformed("Receipt rules array contains a non-object entry.", effectiveCheckUtc);
            }

            string? ruleId = StringValue(rowObj["ruleId"]);
            if (string.IsNullOrWhiteSpace(ruleId))
            {
                return Malformed("Receipt rule row is missing a ruleId.", effectiveCheckUtc);
            }

            string legacyItemId = (StringValue(rowObj["legacyItemId"]) ?? string.Empty).Trim();
            bool allowsMultipleLegacyItems = RuleCatalog.TryLookup(ruleId!, out RuleCatalogEntry catalogEntry)
                && catalogEntry.LegacyItemIds.Count > 1;
            if (!allowsMultipleLegacyItems)
            {
                if (!seenSingleRowRuleIds.Add(ruleId!))
                {
                    return Malformed($"Receipt rules array contains duplicate ruleId '{ruleId}'.", effectiveCheckUtc);
                }
            }
            else
            {
                string pairKey = $"{ruleId!.Trim()}\u001F{legacyItemId}";
                if (!seenRuleItemPairs.Add(pairKey))
                {
                    return Malformed($"Receipt rules array contains duplicate rule row '{ruleId}' ({legacyItemId}).", effectiveCheckUtc);
                }
            }

            string? statusText = StringValue(rowObj["status"]);
            if (statusText is not ("pass" or "warn" or "fail" or "not_applicable"))
            {
                return Malformed($"Receipt rule '{ruleId}' carries an unknown status '{statusText ?? "(missing)"}'.", effectiveCheckUtc);
            }

            ruleStatuses[ruleId!] = statusText;
            if (!string.Equals(statusText, "not_applicable", StringComparison.Ordinal))
            {
                evaluatedRuleIds.Add(ruleId!);
            }

            bool isFailingStatus = statusText is "fail" or "warn";
            JToken? waiverToken = rowObj["waiver"];
            if (waiverToken != null && waiverToken.Type != JTokenType.Null)
            {
                if (waiverToken is not JObject waiverObj)
                {
                    return Malformed($"Receipt rule '{ruleId}' has a malformed waiver object.", effectiveCheckUtc);
                }

                string? waiverRuleId = StringValue(waiverObj["ruleId"]);
                if (string.IsNullOrWhiteSpace(waiverRuleId)
                    || !string.Equals(waiverRuleId!.Trim(), ruleId!.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    return Malformed($"Receipt rule '{ruleId}' waiver ruleId '{waiverRuleId ?? "(missing)"}' does not match the row ruleId.", effectiveCheckUtc);
                }

                string? waiverReason = StringValue(waiverObj["reason"]);
                if (string.IsNullOrWhiteSpace(waiverReason))
                {
                    return Malformed($"Receipt rule '{ruleId}' waiver is missing a non-empty reason.", effectiveCheckUtc);
                }

                string? waiverApprovedBy = StringValue(waiverObj["approvedBy"]);
                if (string.IsNullOrWhiteSpace(waiverApprovedBy))
                {
                    return Malformed($"Receipt rule '{ruleId}' waiver is missing a non-empty approvedBy.", effectiveCheckUtc);
                }

                if (!HandoverWaiverEvaluator.IsWaivable(ruleId))
                {
                    failedRuleIds.Add(ruleId!);
                    continue;
                }

                string? expiresText = StringValue(waiverObj["expiresUtc"]);
                if (!HandoverWaiverFile.TryParseStrictUtcExpiry(expiresText, out DateTime expiresUtc))
                {
                    return Malformed($"Receipt rule '{ruleId}' waiver is missing a valid ISO-8601 UTC expiresUtc.", effectiveCheckUtc);
                }

                if (expiresUtc <= effectiveCheckUtc)
                {
                    expiredWaiverRuleIds.Add(ruleId!);
                }
                else
                {
                    activeWaiverRuleIds.Add(ruleId!);
                }
            }
            else if (isFailingStatus)
            {
                failedRuleIds.Add(ruleId!);
            }
            else if (string.Equals(statusText, "pass", StringComparison.Ordinal)
                && MandatoryExportProbeRuleIds.Contains(ruleId!, StringComparer.Ordinal))
            {
                passingExportProbeIds.Add(ruleId!);
            }
        }

        // Reject FAIL receipts directly (with full failing rule list).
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

        // Check waiver expiration BEFORE verdict recomputation so an expired PASS_WITH_WAIVERS receipt
        // always reports the specific WaiverExpiredAtVerification status.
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

        // Verify mandatory handover rules ran (no 100%-on-empty or readiness-only receipts accepted at intake).
        List<string> missingMandatoryRules = MandatoryProjectHandoverRuleIds
            .Where(requiredId => !evaluatedRuleIds.Contains(requiredId))
            .Concat(RequiredPresentProjectRuleIds.Where(requiredId => !ruleStatuses.ContainsKey(requiredId)))
            .ToList();
        foreach (string probeId in MandatoryExportProbeRuleIds)
        {
            if (evaluatedRuleIds.Contains(probeId) && !passingExportProbeIds.Contains(probeId) && !failedRuleIds.Contains(probeId))
            {
                failedRuleIds.Add(probeId);
            }
        }

        if (missingMandatoryRules.Count > 0)
        {
            return new HandoverVerificationResult(
                HandoverVerificationStatus.VerdictFail,
                $"Receipt is incomplete: mandatory handover/readiness rule(s) did not run ({string.Join(", ", missingMandatoryRules)}).",
                receiptVerdict: parsedVerdict,
                receiptGeneratedUtc: generatedUtc,
                verifiedUtc: effectiveCheckUtc,
                documentVersionGuid: documentVersionGuid,
                numberOfSaves: numberOfSaves,
                activeWaiverRuleIds: activeWaiverRuleIds,
                failedRuleIds: missingMandatoryRules);
        }

        // Recompute expected verdict strictly from rule rows and reject disagreement as MalformedJson.
        HandoverReceiptVerdict recomputedVerdict = failedRuleIds.Count > 0
            ? HandoverReceiptVerdict.Fail
            : activeWaiverRuleIds.Count > 0
                ? HandoverReceiptVerdict.PassWithWaivers
                : HandoverReceiptVerdict.Pass;

        if (parsedVerdict.Value != recomputedVerdict)
        {
            return new HandoverVerificationResult(
                HandoverVerificationStatus.MalformedJson,
                $"Receipt verdict '{HandoverReceipt.VerdictText(parsedVerdict.Value)}' disagrees with its rule rows (expected '{HandoverReceipt.VerdictText(recomputedVerdict)}').",
                receiptVerdict: parsedVerdict,
                receiptGeneratedUtc: generatedUtc,
                verifiedUtc: effectiveCheckUtc,
                documentVersionGuid: documentVersionGuid,
                numberOfSaves: numberOfSaves,
                activeWaiverRuleIds: activeWaiverRuleIds,
                failedRuleIds: failedRuleIds);
        }

        // Enforce strict no-waivers policy against row-level waivers AND verdict.
        if (!allowPassWithWaivers && (activeWaiverRuleIds.Count > 0 || parsedVerdict.Value == HandoverReceiptVerdict.PassWithWaivers))
        {
            return new HandoverVerificationResult(
                HandoverVerificationStatus.VerdictFail,
                "Receipt contains waived findings, which strict verification (--strict-no-waivers) rejects.",
                receiptVerdict: parsedVerdict,
                receiptGeneratedUtc: generatedUtc,
                verifiedUtc: effectiveCheckUtc,
                documentVersionGuid: documentVersionGuid,
                numberOfSaves: numberOfSaves,
                activeWaiverRuleIds: activeWaiverRuleIds);
        }

        // Require heavyFamilies 3D triangle budget payload and validate against Kanizu policy ceilings
        // (contractors may tighten budgets, never omit or loosen them above 500,000 / 600).
        if (root["heavyFamilies"] is not JObject heavyObj)
        {
            return new HandoverVerificationResult(
                HandoverVerificationStatus.VerdictFail,
                "Receipt is missing required heavyFamilies 3D triangle budget payload (KZ-HO-003).",
                receiptVerdict: parsedVerdict,
                receiptGeneratedUtc: generatedUtc,
                verifiedUtc: effectiveCheckUtc,
                documentVersionGuid: documentVersionGuid,
                numberOfSaves: numberOfSaves,
                activeWaiverRuleIds: activeWaiverRuleIds,
                failedRuleIds: new[] { "KZ-HO-003" });
        }

        if (!TryReadNonNegativeLong(heavyObj["modelTriangleBudget"], out long reportedModelBudget)
            || reportedModelBudget <= 0
            || reportedModelBudget > HeavyFamilyBudgetOptions.DefaultModelTriangleBudget)
        {
            return new HandoverVerificationResult(
                HandoverVerificationStatus.VerdictFail,
                $"Receipt modelTriangleBudget ({heavyObj["modelTriangleBudget"]?.ToString(Formatting.None) ?? "missing"}) is missing, non-positive, or exceeds Kanizu policy ceiling ({HeavyFamilyBudgetOptions.DefaultModelTriangleBudget}).",
                receiptVerdict: parsedVerdict,
                receiptGeneratedUtc: generatedUtc,
                verifiedUtc: effectiveCheckUtc,
                documentVersionGuid: documentVersionGuid,
                numberOfSaves: numberOfSaves,
                activeWaiverRuleIds: activeWaiverRuleIds,
                failedRuleIds: new[] { "KZ-HO-003" });
        }

        if (!TryReadNonNegativeInteger(heavyObj["perInstanceTriangleBudget"], out int reportedPerInstanceBudget)
            || reportedPerInstanceBudget <= 0
            || reportedPerInstanceBudget > HeavyFamilyBudgetOptions.DefaultPerInstanceTriangleBudget)
        {
            return new HandoverVerificationResult(
                HandoverVerificationStatus.VerdictFail,
                $"Receipt perInstanceTriangleBudget ({heavyObj["perInstanceTriangleBudget"]?.ToString(Formatting.None) ?? "missing"}) is missing, non-positive, or exceeds Kanizu policy ceiling ({HeavyFamilyBudgetOptions.DefaultPerInstanceTriangleBudget}).",
                receiptVerdict: parsedVerdict,
                receiptGeneratedUtc: generatedUtc,
                verifiedUtc: effectiveCheckUtc,
                documentVersionGuid: documentVersionGuid,
                numberOfSaves: numberOfSaves,
                activeWaiverRuleIds: activeWaiverRuleIds,
                failedRuleIds: new[] { "KZ-HO-003" });
        }

        if (!TryReadNonNegativeLong(heavyObj["totalModelTriangles"], out long reportedTotalTriangles))
        {
            return Malformed("Receipt heavyFamilies.totalModelTriangles is missing or invalid.", effectiveCheckUtc);
        }

        if (!TryReadNonNegativeInteger(heavyObj["exceedingFamilyCount"], out int exceedingFamilyCount))
        {
            return Malformed("Receipt heavyFamilies.exceedingFamilyCount is missing or negative.", effectiveCheckUtc);
        }

        if (!TryReadNonNegativeInteger(heavyObj["measurementFailureCount"], out int measurementFailureCount))
        {
            return Malformed("Receipt heavyFamilies.measurementFailureCount is missing or negative.", effectiveCheckUtc);
        }

        if (heavyObj["topFamilies"] is not JArray topFamiliesArray)
        {
            return Malformed("Receipt heavyFamilies.topFamilies is missing or not an array.", effectiveCheckUtc);
        }

        bool anyTopFamilyExceedsBudget = false;
        foreach (JToken familyToken in topFamiliesArray)
        {
            if (familyToken is not JObject familyObj)
            {
                return Malformed("Receipt heavyFamilies.topFamilies contains a non-object entry.", effectiveCheckUtc);
            }

            if (!TryReadNonNegativeLong(familyObj["maxTrianglesPerInstance"], out long entryMaxTriangles))
            {
                return Malformed("Receipt heavyFamilies.topFamilies entry is missing a valid non-negative maxTrianglesPerInstance.", effectiveCheckUtc);
            }

            int effectiveEntryBudget = reportedPerInstanceBudget;
            JToken? entryBudgetToken = familyObj["triangleBudgetPerInstance"];
            if (entryBudgetToken != null && entryBudgetToken.Type != JTokenType.Null)
            {
                if (!TryReadNonNegativeInteger(entryBudgetToken, out int entryBudget)
                    || entryBudget <= 0
                    || entryBudget > HeavyFamilyBudgetOptions.DefaultPerInstanceTriangleBudget)
                {
                    return new HandoverVerificationResult(
                        HandoverVerificationStatus.VerdictFail,
                        $"Receipt heavyFamilies.topFamilies entry triangleBudgetPerInstance ({entryBudgetToken.ToString(Formatting.None)}) is invalid or exceeds Kanizu policy ceiling ({HeavyFamilyBudgetOptions.DefaultPerInstanceTriangleBudget}).",
                        receiptVerdict: parsedVerdict,
                        receiptGeneratedUtc: generatedUtc,
                        verifiedUtc: effectiveCheckUtc,
                        documentVersionGuid: documentVersionGuid,
                        numberOfSaves: numberOfSaves,
                        activeWaiverRuleIds: activeWaiverRuleIds,
                        failedRuleIds: new[] { "KZ-HO-003" });
                }

                effectiveEntryBudget = Math.Min(entryBudget, reportedPerInstanceBudget);
            }

            bool entryExceedsFlag = familyObj["exceedsBudget"]?.Type == JTokenType.Boolean
                && (bool)familyObj["exceedsBudget"]!;
            if (entryExceedsFlag || entryMaxTriangles > effectiveEntryBudget)
            {
                anyTopFamilyExceedsBudget = true;
            }
        }

        bool exceedsModelBudgetFlag = heavyObj["exceedsModelBudget"]?.Type == JTokenType.Boolean
            && (bool)heavyObj["exceedsModelBudget"]!;

        if (ruleStatuses.TryGetValue("KZ-HO-003", out string? ho3Status)
            && string.Equals(ho3Status, "pass", StringComparison.Ordinal))
        {
            if (reportedTotalTriangles > reportedModelBudget || exceedsModelBudgetFlag)
            {
                return Malformed(
                    $"Receipt KZ-HO-003 reports 'pass' while heavyFamilies.totalModelTriangles ({reportedTotalTriangles}) exceeds modelTriangleBudget ({reportedModelBudget}).",
                    effectiveCheckUtc);
            }

            if (exceedingFamilyCount > 0 || anyTopFamilyExceedsBudget)
            {
                return Malformed(
                    $"Receipt KZ-HO-003 reports 'pass' while heavyFamilies contains per-instance triangle budget violation(s) (exceedingFamilyCount={exceedingFamilyCount}).",
                    effectiveCheckUtc);
            }

            if (measurementFailureCount > 0)
            {
                return Malformed(
                    $"Receipt KZ-HO-003 reports 'pass' while heavyFamilies.measurementFailureCount is {measurementFailureCount}.",
                    effectiveCheckUtc);
            }
        }

        string okMessage = recomputedVerdict == HandoverReceiptVerdict.PassWithWaivers
            ? $"Hash, document version GUID, save count, mandatory checks, and {activeWaiverRuleIds.Count} active waiver(s) verified (PASS_WITH_WAIVERS)."
            : "Hash, document version GUID, save count, mandatory checks, and PASS verdict verified.";

        return new HandoverVerificationResult(
            HandoverVerificationStatus.Valid,
            okMessage,
            receiptVerdict: recomputedVerdict,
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

    private static bool TryReadNonNegativeLong(JToken? token, out long value)
    {
        value = 0;
        return token?.Type == JTokenType.Integer
            && long.TryParse(token.ToString(Formatting.None), NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    private static HandoverVerificationResult Malformed(string reason, DateTime? verifiedUtc) =>
        new(HandoverVerificationStatus.MalformedJson, reason, verifiedUtc: verifiedUtc);
}
