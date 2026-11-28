using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RevitGeoSuite.FloorPlanExport.Core.Federation;
using RevitGeoSuite.FloorPlanExport.Core.Standards;

namespace RevitGeoSuite.FloorPlanExport.Core.Handover;

/// <summary>
/// Pure-C# orchestrator for the T11 Contractor Handover Check.
/// Combines:
/// <list type="number">
/// <item><description>Template/Project readiness evaluation (<see cref="ProjectReadinessEvaluator"/>).</description></item>
/// <item><description>T10 federation rules (<c>KZ-FED-001..009</c>) — enforced mandatory in Project mode (never masked by a <c>KZ-FED-008</c> waiver).</description></item>
/// <item><description>Scratch-copy 2D GeoPackage (<c>KZ-HO-001</c>) and 3D Tiles (<c>KZ-HO-002</c>) export probes.</description></item>
/// <item><description>Top-10 heaviest families 3D triangle budget breakdown (<c>KZ-HO-003</c>), using the 3D probe's total exported triangle count and policy-clamped budgets.</description></item>
/// <item><description>Maintainer <c>handover/waivers.json</c> evaluation with strict expiry, <c>HostModelId</c>-bound scope, and non-waivable guards.</description></item>
/// <item><description>Privacy-clean canonical JSON + bilingual EN/JA HTML <see cref="HandoverReceipt"/> generation.</description></item>
/// </list>
/// Never reports 100%-on-empty: if any mandatory check fails to run, the verdict is forced to <c>FAIL</c>
/// and score is capped below 100%.
/// </summary>
public static class ContractorHandoverCheckRunner
{
    public const string RuleExport2D = "KZ-HO-001";
    public const string RuleExport3D = "KZ-HO-002";
    public const string RuleHeavyFamilies = "KZ-HO-003";

    private static readonly string[] AllFederationRuleIds =
    {
        "KZ-FED-001",
        "KZ-FED-002",
        "KZ-FED-003",
        "KZ-FED-004",
        "KZ-FED-005",
        "KZ-FED-006",
        "KZ-FED-007",
        "KZ-FED-008",
        "KZ-FED-009",
    };

    public static ContractorHandoverCheckResult Run(ContractorHandoverCheckRequest request)
    {
        if (request is null)
        {
            throw new ArgumentNullException(nameof(request));
        }

        DateTime generatedUtc = HandoverReceipt.AsUtc(request.GeneratedUtc ?? DateTime.UtcNow);
        List<string> diagnostics = new();
        List<HandoverRuleRow> rawRows = new();
        HashSet<string> mandatoryUnrunRuleIds = new(StringComparer.Ordinal);
        bool hasRunMandatoryChecks = true;

        // 0. Precondition checks (unsaved edits, unreadable BasicFileInfo, scratch-copy mismatch).
        if (request.HasUnsavedChanges)
        {
            hasRunMandatoryChecks = false;
            diagnostics.Add("Document has unsaved edits in memory; save the .rvt before running Contractor Handover Check. / 未保存の変更があるため、先に .rvt を保存してから引渡しチェックを実行してください。");
        }

        if (request.PreconditionFailures != null)
        {
            foreach (string failure in request.PreconditionFailures)
            {
                if (!string.IsNullOrWhiteSpace(failure))
                {
                    hasRunMandatoryChecks = false;
                    diagnostics.Add(failure.Trim());
                }
            }
        }

        // 1. Evaluate readiness (includes T10 KZ-FED-001..009 when ReadinessSnapshot.Federation is set).
        ProjectReadinessReport? readinessReport = null;
        string modeText = request.ReadinessModeOverride == ReadinessMode.Template ? "template" : "project";
        if (request.ReadinessSnapshot != null)
        {
            readinessReport = ProjectReadinessEvaluator.Evaluate(
                request.ReadinessSnapshot,
                request.ReadinessModeOverride,
                request.StandardOverride);
            modeText = readinessReport.Mode == ReadinessMode.Template ? "template" : "project";
            if (!readinessReport.HasRunMandatoryChecks)
            {
                hasRunMandatoryChecks = false;
                diagnostics.Add("Mandatory readiness checks did not complete.");
            }

            foreach (ReadinessCheckItem item in readinessReport.Groups.SelectMany(g => g.Items))
            {
                rawRows.Add(MapReadinessItem(item));
            }
        }
        else
        {
            hasRunMandatoryChecks = false;
            diagnostics.Add("Readiness snapshot was not provided; mandatory readiness checks did not run.");
        }

        // 2. Enforce T10 Federation Checker ran in Project mode (never allow a KZ-FED-008 waiver to mask unrun federation checks).
        if (request.FederationReport != null)
        {
            HashSet<string> existingRuleIds = new(rawRows.Select(r => r.RuleId), StringComparer.Ordinal);
            foreach (HandoverRuleRow fedRow in request.FederationReport.ToHandoverRuleRows())
            {
                if (!existingRuleIds.Contains(fedRow.RuleId))
                {
                    rawRows.Add(fedRow);
                    existingRuleIds.Add(fedRow.RuleId);
                }
            }
        }
        else if (string.Equals(modeText, "project", StringComparison.Ordinal)
            && readinessReport?.FederationReport == null)
        {
            hasRunMandatoryChecks = false;
            foreach (string fedRuleId in AllFederationRuleIds)
            {
                mandatoryUnrunRuleIds.Add(fedRuleId);
            }

            diagnostics.Add("Mandatory T10 federation checks (KZ-FED-001..009) did not run; waivers cannot mask unrun federation checks.");
        }

        // 3. Create isolated scratch workspace and run actual 2D & 3D export probes.
        HandoverExportProbeResult? export2DResult = null;
        HandoverExportProbeResult? export3DResult = null;
        string scratchBase = string.IsNullOrWhiteSpace(request.ScratchRootDirectory)
            ? Path.GetTempPath()
            : request.ScratchRootDirectory!;
        string scratchWorkDir = Path.Combine(scratchBase, "kanizu-handover-" + Guid.NewGuid().ToString("N"));

        try
        {
            Directory.CreateDirectory(scratchWorkDir);

            if (request.RequireExport2D || request.Export2DProbe != null)
            {
                string scratch2D = Path.Combine(scratchWorkDir, "export-2d");
                Directory.CreateDirectory(scratch2D);
                export2DResult = ExecuteProbe(
                    HandoverExportProbeKind.Export2DGeoPackage,
                    request.Export2DProbe,
                    scratch2D,
                    diagnostics);

                if (request.RequireExport2D && !export2DResult.Executed)
                {
                    hasRunMandatoryChecks = false;
                    mandatoryUnrunRuleIds.Add(RuleExport2D);
                }

                rawRows.Add(BuildExportProbeRow(RuleExport2D, "handover-export-2d", export2DResult));
            }

            if (request.RequireExport3D || request.Export3DProbe != null)
            {
                string scratch3D = Path.Combine(scratchWorkDir, "export-3d");
                Directory.CreateDirectory(scratch3D);
                export3DResult = ExecuteProbe(
                    HandoverExportProbeKind.Export3DTiles,
                    request.Export3DProbe,
                    scratch3D,
                    diagnostics);

                if (request.RequireExport3D && !export3DResult.Executed)
                {
                    hasRunMandatoryChecks = false;
                    mandatoryUnrunRuleIds.Add(RuleExport3D);
                }

                rawRows.Add(BuildExportProbeRow(RuleExport3D, "handover-export-3d", export3DResult));
            }
        }
        finally
        {
            TryDeleteDirectory(scratchWorkDir);
        }

        // 4. Compute deterministic Top-10 heaviest host families 3D triangle breakdown.
        //    - Tighten-only budget enforcement via ClampToPolicyCeilings().
        //    - Use the 3D export probe's un-decimated HOST-ONLY triangle count (excluding linked
        //      meshes owned by other contractors) when reported, falling back to FeatureOrTriangleCount
        //      only for single-model stubs that do not report HostModelTriangleCount separately.
        long? effectiveTotalModelTriangles = request.TotalModelTrianglesOverride;
        if (export3DResult != null && export3DResult.Executed)
        {
            long? probeHostTriangles = export3DResult.HostModelTriangleCount.HasValue
                ? export3DResult.HostModelTriangleCount.Value
                : (export3DResult.FeatureOrTriangleCount > 0 ? export3DResult.FeatureOrTriangleCount : (long?)null);

            if (probeHostTriangles.HasValue)
            {
                effectiveTotalModelTriangles = effectiveTotalModelTriangles.HasValue
                    ? Math.Max(effectiveTotalModelTriangles.Value, probeHostTriangles.Value)
                    : probeHostTriangles.Value;
            }
        }

        HeavyFamilyBreakdown? heavyFamilies = null;
        if (request.HeavyFamilySamples != null
            || effectiveTotalModelTriangles.HasValue
            || request.HeavyFamilyMeasurementFailureCount > 0)
        {
            HeavyFamilyBudgetOptions budgetOptions = (request.HeavyFamilyOptions ?? HeavyFamilyBudgetOptions.Default)
                .ClampToPolicyCeilings();

            heavyFamilies = HeavyFamilyBudgetAnalyzer.Analyze(
                request.HeavyFamilySamples,
                budgetOptions,
                effectiveTotalModelTriangles,
                request.HeavyFamilyMeasurementFailureCount);

            if (request.HeavyFamilyMeasurementFailureCount > 0)
            {
                diagnostics.Add($"3D triangle measurement failed for {request.HeavyFamilyMeasurementFailureCount} family instance(s); KZ-HO-003 flagged for review.");
                if (heavyFamilies.TotalFamilyCount == 0)
                {
                    hasRunMandatoryChecks = false;
                    mandatoryUnrunRuleIds.Add(RuleHeavyFamilies);
                }
            }

            HandoverRuleStatus budgetStatus;
            int violationCount;
            if (!heavyFamilies.HasAnyBudgetViolation)
            {
                budgetStatus = HandoverRuleStatus.Pass;
                violationCount = 0;
            }
            else
            {
                bool isHardFail = budgetOptions.FailOnBudgetExceeded
                    || heavyFamilies.ExceedsModelBudget
                    || (request.HeavyFamilyMeasurementFailureCount > 0 && heavyFamilies.TotalFamilyCount == 0);
                budgetStatus = isHardFail ? HandoverRuleStatus.Fail : HandoverRuleStatus.Warn;
                violationCount = Math.Max(
                    1,
                    heavyFamilies.ExceedingFamilyCount
                        + (heavyFamilies.ExceedsModelBudget ? 1 : 0)
                        + heavyFamilies.MeasurementFailureCount);
            }

            rawRows.Add(new HandoverRuleRow(
                RuleHeavyFamilies,
                "handover-heavy-families",
                budgetStatus == HandoverRuleStatus.Fail ? HandoverRuleSeverity.Error : HandoverRuleSeverity.Warning,
                budgetStatus,
                violationCount,
                RuleCatalog.Lookup(RuleHeavyFamilies).Title));
        }
        else if (string.Equals(modeText, "project", StringComparison.Ordinal))
        {
            hasRunMandatoryChecks = false;
            mandatoryUnrunRuleIds.Add(RuleHeavyFamilies);
            diagnostics.Add("Mandatory 3D triangle budget check (KZ-HO-003) did not run.");
            rawRows.Add(new HandoverRuleRow(
                RuleHeavyFamilies,
                "handover-heavy-families",
                HandoverRuleSeverity.Error,
                HandoverRuleStatus.Fail,
                1,
                RuleCatalog.Lookup(RuleHeavyFamilies).Title));
        }

        // 5. Verify model version binding (Document.GetDocumentVersion() must be non-empty).
        HandoverReceiptModel model = request.Model ?? new HandoverReceiptModel("host", Guid.Empty, 0, "host");
        if (model.DocumentVersionGuid == Guid.Empty)
        {
            hasRunMandatoryChecks = false;
            diagnostics.Add("Document has no saved DocumentVersion GUID; save the .rvt before running Contractor Handover Check.");
        }

        // 6. Load optional maintainer waivers.json and evaluate verdict (scope bound strictly to stored HostModelId).
        HandoverWaiverLoadResult waiverLoad = LoadWaivers(request, diagnostics);
        List<string> targetScopes = BuildTargetScopes(request);
        HandoverWaiverEvaluationResult waiverEval = HandoverWaiverEvaluator.Evaluate(
            rawRows,
            generatedUtc,
            hasRunMandatoryChecks,
            waiverLoad.Entries,
            waiverLoad.Issues,
            targetScopes,
            mandatoryUnrunRuleIds);

        // 7. Compute score (never 100%-on-empty or when mandatory checks did not run).
        int applicableCount = waiverEval.EvaluatedRows.Count(r => r.Status != HandoverRuleStatus.NotApplicable);
        int passCount = waiverEval.EvaluatedRows.Count(r => r.Status == HandoverRuleStatus.Pass);
        int rawScore = applicableCount == 0
            ? 0
            : (int)Math.Round((100.0 * passCount) / applicableCount, MidpointRounding.AwayFromZero);
        int finalScore = (hasRunMandatoryChecks && waiverEval.Verdict == HandoverReceiptVerdict.Pass && applicableCount > 0)
            ? rawScore
            : Math.Min(99, rawScore);
        if (!hasRunMandatoryChecks && applicableCount == 0)
        {
            finalScore = 0;
        }

        // 8. Build metrics dictionary (only allowlisted keys survive HandoverReceipt sanitization).
        Dictionary<string, long> metrics = new(StringComparer.Ordinal);
        if (request.Metrics != null)
        {
            foreach (KeyValuePair<string, long> kv in request.Metrics)
            {
                metrics[kv.Key] = kv.Value;
            }
        }

        if (heavyFamilies != null)
        {
            metrics["totalTriangles3D"] = heavyFamilies.TotalModelTriangles;
        }
        else if (effectiveTotalModelTriangles.HasValue)
        {
            metrics["totalTriangles3D"] = Math.Max(0L, effectiveTotalModelTriangles.Value);
        }

        HandoverReceipt receipt = new(
            kitVersion: request.KitVersion,
            standardVersion: request.StandardVersionOverride ?? GisStandard.Version,
            kanizuRevitVersion: request.KanizuRevitVersion,
            generatedUtc: generatedUtc,
            mode: modeText,
            profile: request.Profile,
            verdict: waiverEval.Verdict,
            scorePercent: finalScore,
            model: model,
            rules: waiverEval.EvaluatedRows,
            metrics: metrics,
            heavyFamilies: heavyFamilies,
            waiverIssues: waiverEval.Issues);

        string json = receipt.ToJson();
        string html = HandoverReceiptHtmlRenderer.Render(receipt);

        return new ContractorHandoverCheckResult(
            receipt,
            json,
            html,
            readinessReport,
            export2DResult,
            export3DResult,
            heavyFamilies,
            waiverEval,
            diagnostics,
            hasRunMandatoryChecks);
    }

    private static HandoverExportProbeResult ExecuteProbe(
        HandoverExportProbeKind kind,
        Func<string, HandoverExportProbeResult>? probe,
        string scratchDir,
        List<string> diagnostics)
    {
        string label = kind == HandoverExportProbeKind.Export2DGeoPackage ? "2D GeoPackage" : "3D Tiles";
        if (probe is null)
        {
            string msg = $"Mandatory {label} scratch-copy export probe was not configured and could not run.";
            diagnostics.Add(msg);
            return HandoverExportProbeResult.NotRun(kind, msg);
        }

        try
        {
            HandoverExportProbeResult? result = probe(scratchDir);
            if (result is null)
            {
                string msg = $"Mandatory {label} scratch-copy export probe returned null.";
                diagnostics.Add(msg);
                return HandoverExportProbeResult.NotRun(kind, msg);
            }

            if (!result.IsPassing)
            {
                string detail = string.IsNullOrWhiteSpace(result.FailureReason)
                    ? $"{label} scratch export failed (executed={result.Executed}, succeeded={result.Succeeded}, artifacts={result.ArtifactCount}, count={result.FeatureOrTriangleCount})."
                    : $"{label} scratch export failed: {result.FailureReason}";
                diagnostics.Add(detail);
            }

            return result;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            string msg = $"{label} scratch-copy export threw {ex.GetType().Name}: {ex.Message}";
            diagnostics.Add(msg);
            return HandoverExportProbeResult.NotRun(kind, msg);
        }
    }

    private static HandoverRuleRow BuildExportProbeRow(string ruleId, string legacyId, HandoverExportProbeResult result)
    {
        RuleCatalogEntry entry = RuleCatalog.Lookup(ruleId);
        if (result.IsPassing)
        {
            return new HandoverRuleRow(ruleId, legacyId, HandoverRuleSeverity.Error, HandoverRuleStatus.Pass, 0, entry.Title);
        }

        int errorCount = Math.Max(1, result.ErrorCount);
        return new HandoverRuleRow(ruleId, legacyId, HandoverRuleSeverity.Error, HandoverRuleStatus.Fail, errorCount, entry.Title);
    }

    private static HandoverWaiverLoadResult LoadWaivers(ContractorHandoverCheckRequest request, List<string> diagnostics)
    {
        if (request.WaiversJson != null)
        {
            HandoverWaiverLoadResult loaded = HandoverWaiverFile.Load(request.WaiversJson);
            if (!loaded.SchemaValid)
            {
                diagnostics.Add($"Waivers JSON rejected: {loaded.ErrorMessage}");
            }

            return loaded;
        }

        if (!string.IsNullOrWhiteSpace(request.WaiversFilePath))
        {
            HandoverWaiverLoadResult loaded = HandoverWaiverFile.LoadFile(request.WaiversFilePath!);
            if (!loaded.SchemaValid)
            {
                diagnostics.Add($"Waivers file rejected: {loaded.ErrorMessage}");
            }

            return loaded;
        }

        return HandoverWaiverLoadResult.Empty();
    }

    /// <summary>
    /// Builds waiver scope targets strictly from the model's stored <c>HostModelId</c> (plus any
    /// explicit caller-provided scopes), never from contractor-editable aliases or generic
    /// <c>"model-1"</c>/<c>"host"</c> labels.
    /// </summary>
    private static List<string> BuildTargetScopes(ContractorHandoverCheckRequest request)
    {
        List<string> scopes = new();
        if (request.ReadinessSnapshot != null && !string.IsNullOrWhiteSpace(request.ReadinessSnapshot.HostModelId))
        {
            scopes.Add(request.ReadinessSnapshot.HostModelId.Trim());
        }

        if (request.ReadinessSnapshot?.Federation != null
            && !string.IsNullOrWhiteSpace(request.ReadinessSnapshot.Federation.HostModelId)
            && !scopes.Contains(request.ReadinessSnapshot.Federation.HostModelId.Trim(), StringComparer.OrdinalIgnoreCase))
        {
            scopes.Add(request.ReadinessSnapshot.Federation.HostModelId.Trim());
        }

        if (request.WaiverTargetScopes != null)
        {
            foreach (string scope in request.WaiverTargetScopes)
            {
                if (!string.IsNullOrWhiteSpace(scope))
                {
                    scopes.Add(scope.Trim());
                }
            }
        }

        return scopes;
    }

    private static HandoverRuleRow MapReadinessItem(ReadinessCheckItem item)
    {
        HandoverRuleSeverity severity = RuleCatalog.TryLookup(item.RuleId, out RuleCatalogEntry entry)
            ? entry.Severity switch
            {
                RuleSeverity.Error => HandoverRuleSeverity.Error,
                RuleSeverity.Warning => HandoverRuleSeverity.Warning,
                _ => HandoverRuleSeverity.Info,
            }
            : HandoverRuleSeverity.Warning;

        HandoverRuleStatus status = item.Status switch
        {
            ReadinessCheckStatus.Pass => HandoverRuleStatus.Pass,
            ReadinessCheckStatus.Warn => HandoverRuleStatus.Warn,
            ReadinessCheckStatus.Fail => HandoverRuleStatus.Fail,
            _ => HandoverRuleStatus.NotApplicable,
        };

        int count = Math.Max(item.ElementIds?.Count ?? 0, status is HandoverRuleStatus.Fail or HandoverRuleStatus.Warn ? 1 : 0);
        return new HandoverRuleRow(item.RuleId, item.Id, severity, status, count, string.Empty);
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception)
        {
            // Best-effort cleanup of temp scratch directory.
        }
    }
}
