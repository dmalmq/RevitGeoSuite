using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RevitGeoSuite.FloorPlanExport.Core.Standards;

/// <summary>Why a maintainer waiver entry could not be applied to a handover finding.</summary>
public enum HandoverWaiverRejectionReason
{
    Expired,
    MalformedEntry,
    UnknownRuleId,
    NonWaivableRule,
    ScopeMismatch,
    MandatoryCheckNotRun,
    DuplicateRuleWaiver,
}

/// <summary>
/// Privacy-clean diagnostic surfaced in a <see cref="HandoverReceipt"/> whenever a maintainer
/// <c>handover/waivers.json</c> entry is expired, malformed, targets a non-waivable rule, or
/// cannot apply because mandatory checks failed to run.
/// </summary>
public sealed class HandoverWaiverIssue
{
    public HandoverWaiverIssue(
        string ruleId,
        HandoverWaiverRejectionReason reason,
        string? message = null,
        DateTime? expiresUtc = null)
    {
        RuleId = NormalizePublicRuleId(ruleId);
        Reason = reason;
        ExpiresUtc = expiresUtc.HasValue ? HandoverReceipt.AsUtc(expiresUtc.Value) : (DateTime?)null;
        Message = string.IsNullOrWhiteSpace(message) ? DefaultMessage(reason) : message!.Trim();
    }

    public string RuleId { get; }

    public HandoverWaiverRejectionReason Reason { get; }

    public string Message { get; }

    public DateTime? ExpiresUtc { get; }

    /// <summary>Returns a strictly sanitized copy whose message comes only from the fixed catalog vocabulary.</summary>
    public HandoverWaiverIssue SanitizeForReceipt() =>
        new(RuleId, Reason, DefaultMessage(Reason), ExpiresUtc);

    public static string ReasonToken(HandoverWaiverRejectionReason reason) => reason switch
    {
        HandoverWaiverRejectionReason.Expired => "expired",
        HandoverWaiverRejectionReason.MalformedEntry => "malformed_entry",
        HandoverWaiverRejectionReason.UnknownRuleId => "unknown_rule_id",
        HandoverWaiverRejectionReason.NonWaivableRule => "non_waivable_rule",
        HandoverWaiverRejectionReason.ScopeMismatch => "scope_mismatch",
        HandoverWaiverRejectionReason.MandatoryCheckNotRun => "mandatory_check_not_run",
        HandoverWaiverRejectionReason.DuplicateRuleWaiver => "duplicate_rule_waiver",
        _ => "malformed_entry",
    };

    public static string DefaultMessage(HandoverWaiverRejectionReason reason) => reason switch
    {
        HandoverWaiverRejectionReason.Expired => "Waiver expired prior to evaluation and was not applied.",
        HandoverWaiverRejectionReason.MalformedEntry => "Malformed waiver entry was ignored and not applied.",
        HandoverWaiverRejectionReason.UnknownRuleId => "Waiver references an unknown KZ-* rule ID and was not applied.",
        HandoverWaiverRejectionReason.NonWaivableRule => "Rule is mandatory and non-waivable; waiver was rejected.",
        HandoverWaiverRejectionReason.ScopeMismatch => "Waiver target scope does not match this model.",
        HandoverWaiverRejectionReason.MandatoryCheckNotRun => "Mandatory handover checks did not run; waivers cannot mask unrun checks.",
        HandoverWaiverRejectionReason.DuplicateRuleWaiver => "Duplicate waiver entry for the same rule was ignored.",
        _ => "Waiver entry could not be applied.",
    };

    public static string DefaultMessageJa(HandoverWaiverRejectionReason reason) => reason switch
    {
        HandoverWaiverRejectionReason.Expired => "免除の有効期限が切れているため適用されませんでした。",
        HandoverWaiverRejectionReason.MalformedEntry => "形式不正の免除エントリは無視されました。",
        HandoverWaiverRejectionReason.UnknownRuleId => "未知の KZ-* ルール ID を指定した免除は適用されませんでした。",
        HandoverWaiverRejectionReason.NonWaivableRule => "免除不可の必須ルールのため免除は却下されました。",
        HandoverWaiverRejectionReason.ScopeMismatch => "免除の対象スコープがこのモデルと一致しません。",
        HandoverWaiverRejectionReason.MandatoryCheckNotRun => "必須チェックが未実行のため免除は適用できません。",
        HandoverWaiverRejectionReason.DuplicateRuleWaiver => "同一ルールに対する重複免除エントリは無視されました。",
        _ => "免除エントリを適用できませんでした。",
    };

    private static string NormalizePublicRuleId(string? ruleId)
    {
        string trimmed = (ruleId ?? string.Empty).Trim();
        return RuleCatalog.TryLookup(trimmed, out RuleCatalogEntry entry)
            ? entry.RuleId
            : "unknown";
    }
}

/// <summary>
/// One validated entry loaded from maintainer-owned <c>handover/waivers.json</c>.
/// </summary>
public sealed class HandoverWaiverEntry
{
    public HandoverWaiverEntry(
        string ruleId,
        string reason,
        string approvedBy,
        DateTime expiresUtc,
        string? scope = null)
    {
        RuleId = (ruleId ?? throw new ArgumentNullException(nameof(ruleId))).Trim();
        Reason = (reason ?? string.Empty).Trim();
        ApprovedBy = (approvedBy ?? string.Empty).Trim();
        ExpiresUtc = HandoverReceipt.AsUtc(expiresUtc);
        Scope = string.IsNullOrWhiteSpace(scope) ? string.Empty : scope!.Trim();
    }

    public string RuleId { get; }

    /// <summary>Optional target scope (e.g. model alias, ModelId, role, or <c>"*"</c>/empty for any target).</summary>
    public string Scope { get; }

    public string Reason { get; }

    public string ApprovedBy { get; }

    public DateTime ExpiresUtc { get; }

    public bool IsActive(DateTime nowUtc) =>
        ExpiresUtc > HandoverReceipt.AsUtc(nowUtc);

    public bool MatchesScope(IReadOnlyCollection<string>? targetScopes)
    {
        if (string.IsNullOrWhiteSpace(Scope) || string.Equals(Scope, "*", StringComparison.Ordinal))
        {
            return true;
        }

        if (targetScopes is null || targetScopes.Count == 0)
        {
            return false;
        }

        foreach (string candidate in targetScopes)
        {
            if (!string.IsNullOrWhiteSpace(candidate)
                && string.Equals(candidate.Trim(), Scope, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public HandoverWaiver ToHandoverWaiver() =>
        new(RuleId, Reason, ApprovedBy, ExpiresUtc);
}

/// <summary>Outcome of loading and validating a maintainer <c>handover/waivers.json</c> document.</summary>
public sealed class HandoverWaiverLoadResult
{
    public HandoverWaiverLoadResult(
        bool schemaValid,
        IReadOnlyList<HandoverWaiverEntry> entries,
        IReadOnlyList<HandoverWaiverIssue> issues,
        string? errorMessage = null)
    {
        SchemaValid = schemaValid;
        Entries = Array.AsReadOnly((entries ?? Array.Empty<HandoverWaiverEntry>()).ToArray());
        Issues = Array.AsReadOnly((issues ?? Array.Empty<HandoverWaiverIssue>()).ToArray());
        ErrorMessage = errorMessage ?? string.Empty;
    }

    public bool SchemaValid { get; }

    public IReadOnlyList<HandoverWaiverEntry> Entries { get; }

    public IReadOnlyList<HandoverWaiverIssue> Issues { get; }

    public string ErrorMessage { get; }

    public static HandoverWaiverLoadResult Empty() =>
        new(schemaValid: true, Array.Empty<HandoverWaiverEntry>(), Array.Empty<HandoverWaiverIssue>());
}

/// <summary>
/// Loader and writer for maintainer-owned <c>handover/waivers.json</c>.
/// Enforces versioned schema (<c>kanizu.handover-waivers</c> v1), strict JSON parsing
/// (rejecting duplicate property names), required fields, and explicit UTC ISO-8601 expiry.
/// </summary>
public static class HandoverWaiverFile
{
    public const string SchemaName = "kanizu.handover-waivers";
    public const int SchemaVersion = 1;
    public const string DefaultRelativePath = "handover/waivers.json";

    private static readonly string[] DateOnlyFormats =
    {
        "yyyy-MM-dd",
    };

    public static HandoverWaiverLoadResult LoadFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return new HandoverWaiverLoadResult(
                schemaValid: false,
                Array.Empty<HandoverWaiverEntry>(),
                new[] { new HandoverWaiverIssue("unknown", HandoverWaiverRejectionReason.MalformedEntry) },
                "Waivers file path was empty.");
        }

        if (!File.Exists(path))
        {
            return new HandoverWaiverLoadResult(
                schemaValid: false,
                Array.Empty<HandoverWaiverEntry>(),
                new[] { new HandoverWaiverIssue("unknown", HandoverWaiverRejectionReason.MalformedEntry) },
                $"Waivers file not found at '{path}'.");
        }

        try
        {
            string json = File.ReadAllText(path, Encoding.UTF8);
            return Load(json);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new HandoverWaiverLoadResult(
                schemaValid: false,
                Array.Empty<HandoverWaiverEntry>(),
                new[] { new HandoverWaiverIssue("unknown", HandoverWaiverRejectionReason.MalformedEntry) },
                $"Could not read waivers file: {ex.Message}");
        }
    }

    public static HandoverWaiverLoadResult Load(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new HandoverWaiverLoadResult(
                schemaValid: false,
                Array.Empty<HandoverWaiverEntry>(),
                new[] { new HandoverWaiverIssue("unknown", HandoverWaiverRejectionReason.MalformedEntry) },
                "Waivers JSON was empty.");
        }

        JObject root;
        try
        {
            using StringReader input = new(json);
            using JsonTextReader reader = new(input) { DateParseHandling = DateParseHandling.None };
            root = JObject.Load(reader, new JsonLoadSettings
            {
                DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error,
            });
            if (reader.Read())
            {
                return InvalidSchema("Unexpected trailing content after waivers JSON object.");
            }
        }
        catch (JsonException ex)
        {
            return InvalidSchema($"Waivers JSON is malformed: {ex.Message}");
        }

        string? schema = ReadString(root["schema"]);
        if (!string.Equals(schema, SchemaName, StringComparison.Ordinal))
        {
            return InvalidSchema($"Expected schema '{SchemaName}', found '{schema ?? "(missing)"}'.");
        }

        if (!TryReadPositiveInt(root["version"] ?? root["schemaVersion"], out int version)
            || version != SchemaVersion)
        {
            return InvalidSchema($"Expected waivers schema version {SchemaVersion}.");
        }

        if (root["waivers"] is not JArray waiversArray)
        {
            return InvalidSchema("Waivers JSON must include a 'waivers' array.");
        }

        List<HandoverWaiverEntry> entries = new();
        List<HandoverWaiverIssue> issues = new();

        for (int index = 0; index < waiversArray.Count; index++)
        {
            if (waiversArray[index] is not JObject item)
            {
                issues.Add(new HandoverWaiverIssue("unknown", HandoverWaiverRejectionReason.MalformedEntry));
                continue;
            }

            string? ruleId = ReadString(item["ruleId"])?.Trim();
            string? reason = ReadString(item["reason"])?.Trim();
            string? approvedBy = (ReadString(item["approvedBy"]) ?? ReadString(item["approver"]))?.Trim();
            string? scope = (ReadString(item["scope"]) ?? ReadString(item["target"]))?.Trim();
            string? expiresText = ReadString(item["expiresUtc"])?.Trim();

            if (string.IsNullOrWhiteSpace(ruleId))
            {
                issues.Add(new HandoverWaiverIssue("unknown", HandoverWaiverRejectionReason.MalformedEntry));
                continue;
            }

            if (!RuleCatalog.TryLookup(ruleId!, out RuleCatalogEntry catalogEntry))
            {
                issues.Add(new HandoverWaiverIssue(ruleId!, HandoverWaiverRejectionReason.UnknownRuleId));
                continue;
            }

            if (string.IsNullOrWhiteSpace(reason) || string.IsNullOrWhiteSpace(approvedBy)
                || !TryParseStrictUtcExpiry(expiresText, out DateTime expiresUtc))
            {
                issues.Add(new HandoverWaiverIssue(catalogEntry.RuleId, HandoverWaiverRejectionReason.MalformedEntry));
                continue;
            }

            entries.Add(new HandoverWaiverEntry(
                catalogEntry.RuleId,
                reason!,
                approvedBy!,
                expiresUtc,
                scope));
        }

        return new HandoverWaiverLoadResult(schemaValid: true, entries, issues);
    }

    public static string Serialize(IEnumerable<HandoverWaiverEntry> entries, bool indented = true)
    {
        JArray waiversArray = new();
        foreach (HandoverWaiverEntry entry in entries ?? Array.Empty<HandoverWaiverEntry>())
        {
            if (entry is null)
            {
                continue;
            }

            JObject obj = new()
            {
                ["ruleId"] = entry.RuleId,
            };
            if (!string.IsNullOrWhiteSpace(entry.Scope))
            {
                obj["scope"] = entry.Scope;
            }

            obj["reason"] = entry.Reason;
            obj["approvedBy"] = entry.ApprovedBy;
            obj["expiresUtc"] = entry.ExpiresUtc.ToUniversalTime()
                .ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
            waiversArray.Add(obj);
        }

        JObject root = new()
        {
            ["schema"] = SchemaName,
            ["version"] = SchemaVersion,
            ["waivers"] = waiversArray,
        };

        return root.ToString(indented ? Formatting.Indented : Formatting.None).Replace("\r\n", "\n")
            + (indented ? "\n" : string.Empty);
    }

    /// <summary>
    /// Parses a strict UTC ISO-8601 expiry string: either a full ISO-8601 timestamp carrying an
    /// explicit timezone (<c>Z</c> or <c>+HH:MM</c>/<c>-HH:MM</c>) or an ISO-8601 date
    /// (<c>yyyy-MM-dd</c>, interpreted as <c>23:59:59Z</c> on that UTC date). Ambiguous timestamps
    /// without a timezone offset are rejected as malformed.
    /// </summary>
    public static bool TryParseStrictUtcExpiry(string? text, out DateTime expiresUtc)
    {
        expiresUtc = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        string trimmed = text!.Trim();
        if (DateTime.TryParseExact(
            trimmed,
            DateOnlyFormats,
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out DateTime dateOnly))
        {
            expiresUtc = new DateTime(dateOnly.Year, dateOnly.Month, dateOnly.Day, 23, 59, 59, DateTimeKind.Utc);
            return true;
        }

        // Require explicit 'T' separator and timezone indicator ('Z' or '+HH:MM' / '-HH:MM').
        int tIndex = trimmed.IndexOf('T');
        if (tIndex < 0)
        {
            return false;
        }

        string timePart = trimmed.Substring(tIndex + 1);
        bool hasTimezone = timePart.EndsWith("Z", StringComparison.Ordinal)
            || timePart.EndsWith("z", StringComparison.Ordinal)
            || timePart.IndexOf('+') >= 0
            || timePart.IndexOf('-') >= 0;
        if (!hasTimezone)
        {
            return false;
        }

        if (DateTimeOffset.TryParse(
            trimmed,
            CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind,
            out DateTimeOffset dto))
        {
            expiresUtc = dto.UtcDateTime;
            return true;
        }

        return false;
    }

    private static HandoverWaiverLoadResult InvalidSchema(string error) =>
        new(
            schemaValid: false,
            Array.Empty<HandoverWaiverEntry>(),
            new[] { new HandoverWaiverIssue("unknown", HandoverWaiverRejectionReason.MalformedEntry) },
            error);

    private static string? ReadString(JToken? token) =>
        token?.Type == JTokenType.String ? (string?)token : null;

    private static bool TryReadPositiveInt(JToken? token, out int value)
    {
        value = 0;
        return token?.Type == JTokenType.Integer
            && int.TryParse(token.ToString(Formatting.None), NumberStyles.None, CultureInfo.InvariantCulture, out value)
            && value > 0;
    }
}

/// <summary>Result of evaluating maintainer waivers against handover rule rows.</summary>
public sealed class HandoverWaiverEvaluationResult
{
    public HandoverWaiverEvaluationResult(
        HandoverReceiptVerdict verdict,
        IReadOnlyList<HandoverRuleRow> evaluatedRows,
        IReadOnlyList<HandoverWaiverIssue> issues,
        int appliedWaiverCount,
        int unwaivedFailureCount)
    {
        Verdict = verdict;
        EvaluatedRows = Array.AsReadOnly((evaluatedRows ?? Array.Empty<HandoverRuleRow>()).ToArray());
        Issues = Array.AsReadOnly((issues ?? Array.Empty<HandoverWaiverIssue>()).ToArray());
        AppliedWaiverCount = appliedWaiverCount;
        UnwaivedFailureCount = unwaivedFailureCount;
    }

    public HandoverReceiptVerdict Verdict { get; }

    public IReadOnlyList<HandoverRuleRow> EvaluatedRows { get; }

    public IReadOnlyList<HandoverWaiverIssue> Issues { get; }

    public int AppliedWaiverCount { get; }

    public int UnwaivedFailureCount { get; }
}

/// <summary>
/// Evaluates maintainer <see cref="HandoverWaiverEntry"/> records against rule findings and computes
/// the final <see cref="HandoverReceiptVerdict"/> (<c>PASS</c>, <c>PASS_WITH_WAIVERS</c>, or <c>FAIL</c>).
/// Non-waivable rules, expired waivers, malformed entries, scope mismatches, and mandatory-unrun
/// checks are strictly enforced and surfaced as <see cref="HandoverWaiverIssue"/> items.
/// </summary>
public static class HandoverWaiverEvaluator
{
    private static readonly HashSet<string> NonWaivableRules = new(StringComparer.Ordinal)
    {
        "KZ-PARAM-002", // Shipped frozen shared-parameter GUIDs
        "KZ-VIEW-004",  // No parameter hide-filter on export views
        "KZ-ELEM-005",  // No Forma Companion showcase elements in authoring model
        "KZ-FED-001",   // CRS & 3-control-point pose consistency
        "KZ-FED-002",   // Unique stable ModelId (anti Save-As cloning)
        "KZ-FED-009",   // No showcase companion model role conflict
        "KZ-HO-001",    // Scratch-copy 2D GeoPackage export verification
        "KZ-HO-002",    // Scratch-copy 3D Tiles export verification
    };

    /// <summary>Canonical rule IDs that can never be waived by <c>handover/waivers.json</c>.</summary>
    public static IReadOnlyCollection<string> NonWaivableRuleIds => NonWaivableRules;

    /// <summary>True when <paramref name="ruleId"/> is a known canonical rule that permits maintainer waivers.</summary>
    public static bool IsWaivable(string? ruleId) =>
        !string.IsNullOrWhiteSpace(ruleId)
        && RuleCatalog.TryLookup(ruleId!.Trim(), out RuleCatalogEntry entry)
        && !NonWaivableRules.Contains(entry.RuleId);

    public static HandoverWaiverEvaluationResult Evaluate(
        IReadOnlyList<HandoverRuleRow> rawRows,
        DateTime evaluatedUtc,
        bool hasRunMandatoryChecks,
        IReadOnlyList<HandoverWaiverEntry>? waiverEntries = null,
        IReadOnlyList<HandoverWaiverIssue>? preExistingIssues = null,
        IReadOnlyCollection<string>? targetScopes = null,
        IReadOnlyCollection<string>? mandatoryUnrunRuleIds = null)
    {
        DateTime nowUtc = HandoverReceipt.AsUtc(evaluatedUtc);
        List<HandoverWaiverIssue> issues = new();
        if (preExistingIssues != null)
        {
            foreach (HandoverWaiverIssue issue in preExistingIssues)
            {
                if (issue != null)
                {
                    issues.Add(issue);
                }
            }
        }

        HashSet<string> unrunRules = new(
            (mandatoryUnrunRuleIds ?? Array.Empty<string>()).Where(id => !string.IsNullOrWhiteSpace(id)),
            StringComparer.Ordinal);

        Dictionary<string, HandoverWaiverEntry> activeByRule = new(StringComparer.Ordinal);
        foreach (HandoverWaiverEntry entry in waiverEntries ?? Array.Empty<HandoverWaiverEntry>())
        {
            if (entry is null)
            {
                issues.Add(new HandoverWaiverIssue("unknown", HandoverWaiverRejectionReason.MalformedEntry));
                continue;
            }

            if (!RuleCatalog.TryLookup(entry.RuleId, out RuleCatalogEntry catalogEntry))
            {
                issues.Add(new HandoverWaiverIssue(entry.RuleId, HandoverWaiverRejectionReason.UnknownRuleId));
                continue;
            }

            if (string.IsNullOrWhiteSpace(entry.Reason) || string.IsNullOrWhiteSpace(entry.ApprovedBy))
            {
                issues.Add(new HandoverWaiverIssue(catalogEntry.RuleId, HandoverWaiverRejectionReason.MalformedEntry));
                continue;
            }

            if (NonWaivableRules.Contains(catalogEntry.RuleId))
            {
                issues.Add(new HandoverWaiverIssue(catalogEntry.RuleId, HandoverWaiverRejectionReason.NonWaivableRule, expiresUtc: entry.ExpiresUtc));
                continue;
            }

            if (!hasRunMandatoryChecks || unrunRules.Contains(catalogEntry.RuleId))
            {
                issues.Add(new HandoverWaiverIssue(catalogEntry.RuleId, HandoverWaiverRejectionReason.MandatoryCheckNotRun, expiresUtc: entry.ExpiresUtc));
                continue;
            }

            if (!entry.IsActive(nowUtc))
            {
                issues.Add(new HandoverWaiverIssue(catalogEntry.RuleId, HandoverWaiverRejectionReason.Expired, expiresUtc: entry.ExpiresUtc));
                continue;
            }

            if (!entry.MatchesScope(targetScopes))
            {
                issues.Add(new HandoverWaiverIssue(catalogEntry.RuleId, HandoverWaiverRejectionReason.ScopeMismatch, expiresUtc: entry.ExpiresUtc));
                continue;
            }

            if (activeByRule.ContainsKey(catalogEntry.RuleId))
            {
                issues.Add(new HandoverWaiverIssue(catalogEntry.RuleId, HandoverWaiverRejectionReason.DuplicateRuleWaiver, expiresUtc: entry.ExpiresUtc));
                continue;
            }

            activeByRule[catalogEntry.RuleId] = entry;
        }

        List<HandoverRuleRow> evaluatedRows = new();
        int appliedWaivers = 0;
        int unwaivedFailures = 0;

        foreach (HandoverRuleRow row in (rawRows ?? Array.Empty<HandoverRuleRow>()).Where(r => r != null))
        {
            HandoverWaiver? appliedWaiver = null;
            if (row.Status is HandoverRuleStatus.Fail or HandoverRuleStatus.Warn)
            {
                bool canApply = hasRunMandatoryChecks
                    && !unrunRules.Contains(row.RuleId)
                    && !NonWaivableRules.Contains(row.RuleId)
                    && activeByRule.TryGetValue(row.RuleId, out HandoverWaiverEntry? matched)
                    && matched != null;

                if (canApply)
                {
                    appliedWaiver = activeByRule[row.RuleId].ToHandoverWaiver();
                    appliedWaivers++;
                }
                else
                {
                    unwaivedFailures++;
                }
            }

            evaluatedRows.Add(new HandoverRuleRow(
                row.RuleId,
                row.LegacyItemId,
                row.Severity,
                row.Status,
                row.Count,
                row.Summary,
                appliedWaiver));
        }

        HandoverReceiptVerdict verdict = (!hasRunMandatoryChecks || unwaivedFailures > 0)
            ? HandoverReceiptVerdict.Fail
            : appliedWaivers > 0
                ? HandoverReceiptVerdict.PassWithWaivers
                : HandoverReceiptVerdict.Pass;

        return new HandoverWaiverEvaluationResult(
            verdict,
            evaluatedRows,
            issues,
            appliedWaivers,
            unwaivedFailures);
    }
}
