using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RevitGeoSuite.FloorPlanExport.Core.Federation;
using RevitGeoSuite.FloorPlanExport.Core.GisTools;
using RevitGeoSuite.FloorPlanExport.Core.Standards;

namespace RevitGeoSuite.FloorPlanExport.Core.Handover;

/// <summary>Which actual exporter was exercised during a scratch-copy handover probe.</summary>
public enum HandoverExportProbeKind
{
    Export2DGeoPackage,
    Export3DTiles,
}

/// <summary>Outcome of exercising the actual 2D or 3D exporter against a scratch copy.</summary>
public sealed class HandoverExportProbeResult
{
    public HandoverExportProbeResult(
        HandoverExportProbeKind kind,
        bool executed,
        bool succeeded,
        bool usedScratchCopy,
        int artifactCount,
        long featureOrTriangleCount,
        int errorCount = 0,
        string? failureReason = null,
        long? hostModelTriangleCount = null)
    {
        Kind = kind;
        Executed = executed;
        Succeeded = succeeded;
        UsedScratchCopy = usedScratchCopy;
        ArtifactCount = Math.Max(0, artifactCount);
        FeatureOrTriangleCount = Math.Max(0L, featureOrTriangleCount);
        HostModelTriangleCount = hostModelTriangleCount.HasValue
            ? Math.Max(0L, hostModelTriangleCount.Value)
            : (long?)null;
        ErrorCount = Math.Max(0, errorCount);
        FailureReason = failureReason ?? string.Empty;
    }

    public HandoverExportProbeKind Kind { get; }

    /// <summary>False when the exporter could not start or threw before completing.</summary>
    public bool Executed { get; }

    /// <summary>True when the exporter completed without blocking errors and wrote non-empty output.</summary>
    public bool Succeeded { get; }

    /// <summary>True when the probe ran against an isolated scratch copy/output directory.</summary>
    public bool UsedScratchCopy { get; }

    public int ArtifactCount { get; }

    public long FeatureOrTriangleCount { get; }

    /// <summary>
    /// Optional host-only un-decimated 3D triangle count (excluding linked model meshes where
    /// <c>SourceLinkInstanceUniqueId</c> is set). Used by <c>KZ-HO-003</c> so linked buildings
    /// owned by other contractors do not count against the host model's 500,000-triangle budget.
    /// </summary>
    public long? HostModelTriangleCount { get; }

    public int ErrorCount { get; }

    /// <summary>Local diagnostic message (surfaced in Revit UI/logs only, never written raw to shareable receipts).</summary>
    public string FailureReason { get; }

    public bool IsPassing => Executed && Succeeded && ArtifactCount > 0 && FeatureOrTriangleCount > 0 && ErrorCount == 0;

    public static HandoverExportProbeResult Pass(
        HandoverExportProbeKind kind,
        int artifactCount,
        long featureOrTriangleCount,
        bool usedScratchCopy = true,
        long? hostModelTriangleCount = null) =>
        new(kind, executed: true, succeeded: true, usedScratchCopy: usedScratchCopy, artifactCount: artifactCount, featureOrTriangleCount: featureOrTriangleCount, hostModelTriangleCount: hostModelTriangleCount);

    public static HandoverExportProbeResult NotRun(HandoverExportProbeKind kind, string reason, bool usedScratchCopy = true) =>
        new(kind, executed: false, succeeded: false, usedScratchCopy: usedScratchCopy, artifactCount: 0, featureOrTriangleCount: 0, errorCount: 1, failureReason: reason);

    public static HandoverExportProbeResult Fail(
        HandoverExportProbeKind kind,
        string reason,
        int errorCount = 1,
        int artifactCount = 0,
        long featureOrTriangleCount = 0,
        bool usedScratchCopy = true,
        long? hostModelTriangleCount = null) =>
        new(kind, executed: true, succeeded: false, usedScratchCopy: usedScratchCopy, artifactCount: artifactCount, featureOrTriangleCount: featureOrTriangleCount, errorCount: Math.Max(1, errorCount), failureReason: reason, hostModelTriangleCount: hostModelTriangleCount);
}

/// <summary>
/// Pure-C# validation helpers for the 3D Tiles handover export probe (<c>KZ-HO-002</c>), ensuring
/// skipped linked models, skipped host/linked elements, or missing link mesh coverage always fail
/// <c>KZ-HO-002</c>.
/// </summary>
public static class Handover3DProbeValidator
{
    public static IReadOnlyList<string> FindBlockingWarnings(IReadOnlyCollection<string>? warnings)
    {
        if (warnings == null || warnings.Count == 0)
        {
            return Array.Empty<string>();
        }

        List<string> blocking = new();
        foreach (string warning in warnings)
        {
            if (string.IsNullOrWhiteSpace(warning))
            {
                continue;
            }

            string trimmed = warning.Trim();
            if (trimmed.StartsWith("Skipped ", StringComparison.OrdinalIgnoreCase)
                || trimmed.IndexOf("skipped linked model", StringComparison.OrdinalIgnoreCase) >= 0
                || trimmed.IndexOf("skipped linked element", StringComparison.OrdinalIgnoreCase) >= 0
                || trimmed.IndexOf("skipped host element", StringComparison.OrdinalIgnoreCase) >= 0
                || trimmed.IndexOf("skipped room", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                blocking.Add(trimmed);
            }
        }

        return blocking;
    }

    public static IReadOnlyList<string> FindMissingLinkCoverage(
        IReadOnlyCollection<string>? expectedLinkUniqueIdsWithGeometry,
        IReadOnlyCollection<string>? exportedLinkUniqueIds)
    {
        if (expectedLinkUniqueIdsWithGeometry == null || expectedLinkUniqueIdsWithGeometry.Count == 0)
        {
            return Array.Empty<string>();
        }

        HashSet<string> exported = new(
            (exportedLinkUniqueIds ?? Array.Empty<string>()).Where(id => !string.IsNullOrWhiteSpace(id)),
            StringComparer.Ordinal);

        return expectedLinkUniqueIdsWithGeometry
            .Where(id => !string.IsNullOrWhiteSpace(id) && !exported.Contains(id))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }
}

/// <summary>
/// Input parameters for <see cref="ContractorHandoverCheckRunner.Run"/>.
/// Designed so the entire handover orchestration is testable in pure C# on Linux CI while
/// Revit-side callers plug in live snapshots, heavy-family collectors, and real 2D/3D scratch probes.
/// </summary>
public sealed class ContractorHandoverCheckRequest
{
    public ReadinessCheckSnapshot? ReadinessSnapshot { get; set; }

    public ReadinessMode? ReadinessModeOverride { get; set; } = ReadinessMode.Project;

    /// <summary>Optional T10 federation report when not already attached to <see cref="ReadinessSnapshot"/>.</summary>
    public FederationCheckReport? FederationReport { get; set; }

    /// <summary>Optional pre-collected 3D family triangle samples for the Top-10 heaviest families breakdown.</summary>
    public IReadOnlyList<FamilyTriangleSample>? HeavyFamilySamples { get; set; }

    /// <summary>Count of placed families whose 3D geometry measurement failed during collection (never silently dropped).</summary>
    public int HeavyFamilyMeasurementFailureCount { get; set; }

    /// <summary>True when the live document has unsaved in-memory edits (must fail handover rather than bind to an older saved .rvt).</summary>
    public bool HasUnsavedChanges { get; set; }

    /// <summary>Optional precondition failure messages (e.g. unsaved document, unreadable BasicFileInfo, scratch copy mismatch) that force FAIL.</summary>
    public IReadOnlyList<string>? PreconditionFailures { get; set; }

    /// <summary>Optional override for total model 3D triangles (including system families/walls/floors).</summary>
    public long? TotalModelTrianglesOverride { get; set; }

    public HeavyFamilyBudgetOptions HeavyFamilyOptions { get; set; } = new();

    /// <summary>Scratch-copy 2D GeoPackage export verification hook. Receives an isolated scratch output directory.</summary>
    public Func<string, HandoverExportProbeResult>? Export2DProbe { get; set; }

    /// <summary>Scratch-copy 3D Tiles export verification hook. Receives an isolated scratch output directory.</summary>
    public Func<string, HandoverExportProbeResult>? Export3DProbe { get; set; }

    public bool RequireExport2D { get; set; } = true;

    public bool RequireExport3D { get; set; } = true;

    /// <summary>Optional raw JSON of maintainer-owned <c>handover/waivers.json</c>.</summary>
    public string? WaiversJson { get; set; }

    /// <summary>Optional file path to maintainer-owned <c>handover/waivers.json</c> (used if <see cref="WaiversJson"/> is null).</summary>
    public string? WaiversFilePath { get; set; }

    /// <summary>Optional scope tokens matched against waiver <c>scope</c>/<c>target</c> (e.g. alias, ModelId, role).</summary>
    public IReadOnlyList<string>? WaiverTargetScopes { get; set; }

    /// <summary>Model identity bound to <c>Document.GetDocumentVersion()</c> (<c>documentVersionGuid</c> + <c>numberOfSaves</c>).</summary>
    public HandoverReceiptModel? Model { get; set; }

    public string KitVersion { get; set; } = "1.0.0";

    public string KanizuRevitVersion { get; set; } = string.Empty;

    public string Profile { get; set; } = "contractor";

    public DateTime? GeneratedUtc { get; set; }

    public int? StandardVersionOverride { get; set; }

    public IReadOnlyDictionary<string, long>? Metrics { get; set; }

    /// <summary>Optional parent directory for temporary scratch folders (defaults to <see cref="Path.GetTempPath"/>).</summary>
    public string? ScratchRootDirectory { get; set; }

    /// <summary>Optional embedded standard override for testing.</summary>
    public GisToolStandard? StandardOverride { get; set; }
}

/// <summary>Complete result of a <see cref="ContractorHandoverCheckRunner"/> execution.</summary>
public sealed class ContractorHandoverCheckResult
{
    public ContractorHandoverCheckResult(
        HandoverReceipt receipt,
        string receiptJson,
        string receiptHtml,
        ProjectReadinessReport? readinessReport,
        HandoverExportProbeResult? export2DResult,
        HandoverExportProbeResult? export3DResult,
        HeavyFamilyBreakdown? heavyFamilies,
        HandoverWaiverEvaluationResult waiverEvaluation,
        IReadOnlyList<string> diagnostics,
        bool hasRunMandatoryChecks)
    {
        Receipt = receipt ?? throw new ArgumentNullException(nameof(receipt));
        ReceiptJson = receiptJson ?? string.Empty;
        ReceiptHtml = receiptHtml ?? string.Empty;
        ReadinessReport = readinessReport;
        Export2DResult = export2DResult;
        Export3DResult = export3DResult;
        HeavyFamilies = heavyFamilies;
        WaiverEvaluation = waiverEvaluation ?? throw new ArgumentNullException(nameof(waiverEvaluation));
        Diagnostics = Array.AsReadOnly((diagnostics ?? Array.Empty<string>()).Where(d => !string.IsNullOrWhiteSpace(d)).ToArray());
        HasRunMandatoryChecks = hasRunMandatoryChecks;
    }

    public HandoverReceipt Receipt { get; }

    public string ReceiptJson { get; }

    public string ReceiptHtml { get; }

    public HandoverReceiptVerdict Verdict => Receipt.Verdict;

    public bool IsAccepted => Verdict is HandoverReceiptVerdict.Pass or HandoverReceiptVerdict.PassWithWaivers;

    public ProjectReadinessReport? ReadinessReport { get; }

    public HandoverExportProbeResult? Export2DResult { get; }

    public HandoverExportProbeResult? Export3DResult { get; }

    public HeavyFamilyBreakdown? HeavyFamilies { get; }

    public HandoverWaiverEvaluationResult WaiverEvaluation { get; }

    public IReadOnlyList<string> Diagnostics { get; }

    public bool HasRunMandatoryChecks { get; }

    /// <summary>Writes the canonical JSON and bilingual EN/JA HTML receipt files to <paramref name="outputDirectory"/>.</summary>
    public (string JsonPath, string HtmlPath) WriteArtifacts(string outputDirectory, string baseFileName = "handover-receipt")
    {
        if (string.IsNullOrWhiteSpace(outputDirectory))
        {
            throw new ArgumentException("Output directory is required.", nameof(outputDirectory));
        }

        string safeBase = string.IsNullOrWhiteSpace(baseFileName) ? "handover-receipt" : baseFileName.Trim();
        Directory.CreateDirectory(outputDirectory);
        string jsonPath = Path.Combine(outputDirectory, safeBase + ".json");
        string htmlPath = Path.Combine(outputDirectory, safeBase + ".html");
        UTF8Encoding utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
        File.WriteAllText(jsonPath, ReceiptJson + "\n", utf8NoBom);
        File.WriteAllText(htmlPath, ReceiptHtml, utf8NoBom);
        return (jsonPath, htmlPath);
    }
}

/// <summary>Headless JSON configuration for <c>KANIZU_HANDOVER_CHECK_CONFIG</c> automation in Revit.</summary>
public sealed class ContractorHandoverCheckOptions
{
    public const string DefaultConfigEnvironmentVariable = "KANIZU_HANDOVER_CHECK_CONFIG";
    public const string DefaultBaseFileNameSuffix = "handover-receipt";

    public string OutputDirectory { get; set; } = string.Empty;

    /// <summary>Optional explicit receipt file base name. When empty, a per-model filename is derived from the .rvt stem or ModelId so multiple models in one folder never overwrite each other.</summary>
    public string BaseFileName { get; set; } = string.Empty;

    public string? WaiversFilePath { get; set; }

    public string? StationFolderOverride { get; set; }

    public string ModelAlias { get; set; } = "model-1";

    public string ModelRole { get; set; } = "host";

    public string Profile { get; set; } = "contractor";

    public bool RequireExport2D { get; set; } = true;

    public bool RequireExport3D { get; set; } = true;

    public long ModelTriangleBudget { get; set; } = HeavyFamilyBudgetOptions.DefaultModelTriangleBudget;

    public int PerInstanceTriangleBudget { get; set; } = HeavyFamilyBudgetOptions.DefaultPerInstanceTriangleBudget;

    public bool FailOnBudgetExceeded { get; set; }

    /// <summary>
    /// Computes a collision-free receipt file base name (without extension). Uses an explicit
    /// <paramref name="configuredBaseFileName"/> when provided; otherwise prefixes with the sanitized
    /// <c>.rvt</c> filename stem (or <paramref name="hostModelId"/>) so two models in one directory
    /// never overwrite each other's receipts.
    /// </summary>
    public static string BuildReceiptBaseFileName(
        string? configuredBaseFileName,
        string? documentPath,
        string? hostModelId = null)
    {
        string explicitBase = SanitizeFileStem(configuredBaseFileName);
        if (explicitBase.Length > 0)
        {
            return explicitBase;
        }

        string modelStem = string.Empty;
        if (!string.IsNullOrWhiteSpace(documentPath))
        {
            string normalizedPath = documentPath!.Trim();
            int lastSlash = normalizedPath.LastIndexOfAny(new[] { '/', '\\' });
            string fileNameOnly = lastSlash >= 0 ? normalizedPath.Substring(lastSlash + 1) : normalizedPath;
            modelStem = SanitizeFileStem(Path.GetFileNameWithoutExtension(fileNameOnly));
        }

        if (modelStem.Length == 0 && !string.IsNullOrWhiteSpace(hostModelId))
        {
            modelStem = SanitizeFileStem(hostModelId!.Trim());
        }

        return modelStem.Length > 0
            ? $"{modelStem}.{DefaultBaseFileNameSuffix}"
            : DefaultBaseFileNameSuffix;
    }

    private static string SanitizeFileStem(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        char[] invalid = Path.GetInvalidFileNameChars();
        StringBuilder sb = new(raw!.Length);
        foreach (char ch in raw.Trim())
        {
            if (Array.IndexOf(invalid, ch) >= 0 || ch == '/' || ch == '\\' || ch == ':' || char.IsControl(ch))
            {
                sb.Append('_');
            }
            else
            {
                sb.Append(ch);
            }
        }

        string cleaned = sb.ToString().Trim(' ', '.', '_');
        return cleaned.Length > 80 ? cleaned.Substring(0, 80).TrimEnd(' ', '.', '_') : cleaned;
    }

    public static ContractorHandoverCheckOptions FromJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new ArgumentException("Handover check config JSON was empty.", nameof(json));
        }

        JObject obj = JObject.Parse(json);
        return new ContractorHandoverCheckOptions
        {
            OutputDirectory = obj.Value<string>("outputDirectory")?.Trim() ?? string.Empty,
            BaseFileName = obj.Value<string>("baseFileName")?.Trim() ?? string.Empty,
            WaiversFilePath = obj.Value<string>("waiversFilePath")?.Trim(),
            StationFolderOverride = obj.Value<string>("stationFolderOverride")?.Trim(),
            ModelAlias = obj.Value<string>("modelAlias")?.Trim() ?? "model-1",
            ModelRole = obj.Value<string>("modelRole")?.Trim() ?? "host",
            Profile = obj.Value<string>("profile")?.Trim() ?? "contractor",
            RequireExport2D = obj.Value<bool?>("requireExport2D") ?? true,
            RequireExport3D = obj.Value<bool?>("requireExport3D") ?? true,
            ModelTriangleBudget = obj.Value<long?>("modelTriangleBudget") ?? HeavyFamilyBudgetOptions.DefaultModelTriangleBudget,
            PerInstanceTriangleBudget = obj.Value<int?>("perInstanceTriangleBudget") ?? HeavyFamilyBudgetOptions.DefaultPerInstanceTriangleBudget,
            FailOnBudgetExceeded = obj.Value<bool?>("failOnBudgetExceeded") ?? false,
        };
    }

    public string ToJson(bool indented = true)
    {
        JObject obj = new()
        {
            ["outputDirectory"] = OutputDirectory,
            ["baseFileName"] = BaseFileName,
            ["waiversFilePath"] = WaiversFilePath,
            ["stationFolderOverride"] = StationFolderOverride,
            ["modelAlias"] = ModelAlias,
            ["modelRole"] = ModelRole,
            ["profile"] = Profile,
            ["requireExport2D"] = RequireExport2D,
            ["requireExport3D"] = RequireExport3D,
            ["modelTriangleBudget"] = ModelTriangleBudget,
            ["perInstanceTriangleBudget"] = PerInstanceTriangleBudget,
            ["failOnBudgetExceeded"] = FailOnBudgetExceeded,
        };
        return obj.ToString(indented ? Formatting.Indented : Formatting.None).Replace("\r\n", "\n")
            + (indented ? "\n" : string.Empty);
    }
}

/// <summary>Bilingual EN/JA labels and summaries for the Contractor Handover Check command and CLI.</summary>
public static class ContractorHandoverStrings
{
    public const string RibbonButtonLabel = "Handover\nCheck";
    public const string RibbonTooltip =
        "Run the Contractor Handover Check (readiness, federation, Top-10 heavy families, scratch 2D/3D export) and write a verifiable receipt";

    public static string CommandTitle(bool japanese) =>
        japanese ? "Kanizu 引渡しチェック (Contractor Handover Check)" : "Kanizu Contractor Handover Check";

    public static string VerdictLabel(HandoverReceiptVerdict verdict, bool japanese) => (verdict, japanese) switch
    {
        (HandoverReceiptVerdict.Pass, true) => "合格 (PASS)",
        (HandoverReceiptVerdict.Pass, false) => "PASS",
        (HandoverReceiptVerdict.PassWithWaivers, true) => "条件付き合格 (PASS_WITH_WAIVERS)",
        (HandoverReceiptVerdict.PassWithWaivers, false) => "PASS_WITH_WAIVERS",
        (_, true) => "不合格 (FAIL)",
        (_, false) => "FAIL",
    };

    public static string FormatSummaryDialogBody(
        ContractorHandoverCheckResult result,
        string jsonPath,
        string htmlPath,
        bool japanese)
    {
        HandoverReceipt receipt = result.Receipt;
        int passCount = receipt.Rules.Count(r => r.Status == HandoverRuleStatus.Pass);
        int warnCount = receipt.Rules.Count(r => r.Status == HandoverRuleStatus.Warn);
        int failCount = receipt.Rules.Count(r => r.Status == HandoverRuleStatus.Fail);
        int waivedCount = receipt.Rules.Count(r => r.Waiver != null);

        StringBuilder sb = new();
        if (japanese)
        {
            sb.AppendLine($"判定: {VerdictLabel(receipt.Verdict, japanese: true)}");
            sb.AppendLine($"スコア: {receipt.ScorePercent}%  (合格 {passCount} / 警告 {warnCount} / 不合格 {failCount} / 免除 {waivedCount})");
            sb.AppendLine($"ドキュメント版 GUID: {receipt.Model.DocumentVersionGuid:D} (保存回数: {receipt.Model.NumberOfSaves})");
            if (receipt.WaiverIssues.Count > 0)
            {
                sb.AppendLine($"却下・期限切れ免除: {receipt.WaiverIssues.Count} 件");
            }

            if (receipt.HeavyFamilies != null)
            {
                sb.AppendLine($"3D 三角形合計: {receipt.HeavyFamilies.TotalModelTriangles:N0} / 上限 {receipt.HeavyFamilies.ModelTriangleBudget:N0}");
                foreach (HeavyFamilyEntry top in receipt.HeavyFamilies.TopFamilies.Take(3))
                {
                    string display = string.Equals(top.FamilyName, top.LocalDisplayName, StringComparison.Ordinal)
                        ? top.FamilyName
                        : $"[{top.FamilyName}] {top.LocalDisplayName}";
                    sb.AppendLine($"  #{top.Rank} {display}: {top.TotalTriangles:N0} tris ({top.InstanceCount} 個, max {top.MaxTrianglesPerInstance:N0}/個, {top.PercentOfTotalBudget:0.00}%)");
                }
            }

            sb.AppendLine();
            sb.AppendLine($"JSON レシート: {jsonPath}");
            sb.AppendLine($"HTML レシート: {htmlPath}");
        }
        else
        {
            sb.AppendLine($"Verdict: {VerdictLabel(receipt.Verdict, japanese: false)}");
            sb.AppendLine($"Score: {receipt.ScorePercent}%  (Pass {passCount} / Warn {warnCount} / Fail {failCount} / Waived {waivedCount})");
            sb.AppendLine($"Document Version GUID: {receipt.Model.DocumentVersionGuid:D} (Saves: {receipt.Model.NumberOfSaves})");
            if (receipt.WaiverIssues.Count > 0)
            {
                sb.AppendLine($"Rejected/Expired Waivers: {receipt.WaiverIssues.Count}");
            }

            if (receipt.HeavyFamilies != null)
            {
                sb.AppendLine($"3D Triangles Total: {receipt.HeavyFamilies.TotalModelTriangles:N0} / Budget {receipt.HeavyFamilies.ModelTriangleBudget:N0}");
                foreach (HeavyFamilyEntry top in receipt.HeavyFamilies.TopFamilies.Take(3))
                {
                    string display = string.Equals(top.FamilyName, top.LocalDisplayName, StringComparison.Ordinal)
                        ? top.FamilyName
                        : $"[{top.FamilyName}] {top.LocalDisplayName}";
                    sb.AppendLine($"  #{top.Rank} {display}: {top.TotalTriangles:N0} tris ({top.InstanceCount} inst, max {top.MaxTrianglesPerInstance:N0}/inst, {top.PercentOfTotalBudget:0.00}%)");
                }
            }

            sb.AppendLine();
            sb.AppendLine($"JSON Receipt: {jsonPath}");
            sb.AppendLine($"HTML Receipt: {htmlPath}");
        }

        if (result.Diagnostics.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine(japanese ? "診断メモ:" : "Diagnostics:");
            foreach (string diag in result.Diagnostics.Take(5))
            {
                sb.AppendLine(" - " + diag);
            }
        }

        return sb.ToString().TrimEnd();
    }
}
