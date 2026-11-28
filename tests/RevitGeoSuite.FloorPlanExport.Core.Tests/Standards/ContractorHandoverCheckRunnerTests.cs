using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using RevitGeoSuite.FloorPlanExport.Core.Federation;
using RevitGeoSuite.FloorPlanExport.Core.GisTools;
using RevitGeoSuite.FloorPlanExport.Core.Handover;
using RevitGeoSuite.FloorPlanExport.Core.Models;
using RevitGeoSuite.FloorPlanExport.Core.Standards;
using Xunit;

namespace RevitGeoSuite.FloorPlanExport.Core.Tests.Standards;

public sealed class ContractorHandoverCheckRunnerTests
{
    private static readonly DateTime FixedUtc = new(2026, 6, 1, 9, 0, 0, DateTimeKind.Utc);
    private static readonly Guid DocVersion = new("12345678-1234-1234-1234-123456789abc");

    private static ReadinessCheckSnapshot BuildPassingProjectSnapshot(bool missingQaSchedule = false)
    {
        GisToolStandard standard = GisToolStandard.LoadEmbedded();

        List<BoundParameterInfo> boundParams = standard.Parameters
            .Select(p => new BoundParameterInfo(p.Name, p.Guid, p.Binding, p.Categories))
            .ToList();

        List<MaterialInfo> materials = standard.Materials
            .Select((m, idx) => new MaterialInfo(100 + idx, m.Name, m.FillHex))
            .ToList();

        List<FloorTypeInfo> floorTypes = standard.FloorTypes
            .Select((ft, idx) => new FloorTypeInfo(
                200 + idx,
                ft.Name,
                ft.GisCategory,
                ft.GisRestriction,
                ft.Material,
                idx == 0 ? new long[] { 5000L } : Array.Empty<long>()))
            .ToList();

        List<LevelInfo> levels = new()
        {
            new LevelInfo(10L, "1F", ordinal: 0, shortName: "1F", hasFloors: true),
        };

        List<QaScheduleInfo> schedules = TemplateStandardDefinitions.QaSchedules
            .Where(s => !missingQaSchedule || s.Name != TemplateStandardDefinitions.QaSchedules[0].Name)
            .Select((s, idx) => new QaScheduleInfo(
                400 + idx,
                s.Name,
                s.RequiredFields,
                s.CategoryName,
                s.RequiredFields.Select(name => new QaScheduleFieldInfo(
                    name,
                    GisSharedParameters.TryGet(name, out GisParameterDefinition def) ? def.Guid : (Guid?)null))))
            .ToList();

        List<LoadedFamilyCheckInfo> loadedFamilies = new()
        {
            new LoadedFamilyCheckInfo(
                elementId: 2001L,
                familyName: "j エスカレータ-lightweight",
                typeName: "W1200",
                categoryName: "OST_GenericModel",
                gisKind: "escalator",
                hasGisKindParameter: true),
            new LoadedFamilyCheckInfo(
                elementId: 2002L,
                familyName: "StationDoor",
                typeName: "Sliding_1800",
                categoryName: "OST_Doors",
                gisDoor: "sliding",
                gisAccessCon: "none",
                hasGisDoorParameter: true,
                hasGisAccessConParameter: true),
        };

        return new ReadinessCheckSnapshot
        {
            DocumentTitle = "TokyoStation_Main.rvt",
            DocumentPath = @"C:\Users\alice\Clients\TokyoStation\TokyoStation_Main.rvt",
            IsEmptyModel = false,
            StandardVersionText = standard.Version.ToString(),
            BoundParameters = boundParams,
            Materials = materials,
            FloorTypes = floorTypes,
            Levels = levels,
            LoadedFamilies = loadedFamilies,
            Schedules = schedules,
            ViewTemplateNames = new[] { TemplateStandardDefinitions.ExportPlanViewTemplateName },
            ExportPlanTemplateIssues = Array.Empty<string>(),
            ExportViewHideFilterNames = Array.Empty<string>(),
            ProjectCrsEpsgCode = 6677,
            ProjectCrsName = "JGD2011 / Japan Plane Rectangular CS IX",
            IsGeoreferenceVerified = true,
            HostModelId = "11111111-aaaa-bbbb-cccc-222222222222",
            HostModelRole = "authoring",
            Federation = new FederationCheckSnapshot
            {
                HostDocumentTitle = "TokyoStation_Main.rvt",
                HostDocumentPath = @"C:\Users\alice\Clients\TokyoStation\TokyoStation_Main.rvt",
                HostDocumentKey = "doc-key-host",
                HostModelId = "11111111-aaaa-bbbb-cccc-222222222222",
                HostModelRole = "authoring",
                HostCrsEpsg = 6677,
                HostCrsName = "JGD2011 / Japan Plane Rectangular CS IX",
                IsHostGeoreferenceVerified = true,
                HostHeightDatum = "TP",
                HostLevels = new[]
                {
                    new FederationLevelSnapshot(10L, "lvl-1", "1F", "level-guid-1", 0, "1F", 0.0, hasFloors: true, isExportLevel: true),
                },
            },
        };
    }

    [Fact]
    public void FullPassingRunProducesPassReceiptCleansScratchDirAndPassesZeroOpenVerification()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "kanizu-ho-pass-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        string? observed2DScratch = null;
        string? observed3DScratch = null;

        try
        {
            ContractorHandoverCheckRequest request = new()
            {
                ReadinessSnapshot = BuildPassingProjectSnapshot(),
                HeavyFamilySamples = new[]
                {
                    new FamilyTriangleSample("KNZ_CIRC_Escalator", "KNZ_CIRC_Escalator", "OST_GenericModel", 4, 380, triangleBudgetPerInstance: 600),
                    new FamilyTriangleSample("KNZ_FIX_TicketGateBank", "KNZ_FIX_TicketGateBank", "OST_SpecialityEquipment", 6, 320, triangleBudgetPerInstance: 600),
                },
                Export2DProbe = dir =>
                {
                    observed2DScratch = dir;
                    Assert.True(Directory.Exists(dir));
                    File.WriteAllText(Path.Combine(dir, "1F.gpkg"), "dummy-gpkg");
                    return HandoverExportProbeResult.Pass(HandoverExportProbeKind.Export2DGeoPackage, artifactCount: 1, featureOrTriangleCount: 42);
                },
                Export3DProbe = dir =>
                {
                    observed3DScratch = dir;
                    Assert.True(Directory.Exists(dir));
                    File.WriteAllText(Path.Combine(dir, "tileset.json"), "{}");
                    return HandoverExportProbeResult.Pass(HandoverExportProbeKind.Export3DTiles, artifactCount: 2, featureOrTriangleCount: 3440);
                },
                Model = new HandoverReceiptModel("model-1", DocVersion, 12, "host"),
                GeneratedUtc = FixedUtc,
                ScratchRootDirectory = tempRoot,
                Metrics = new Dictionary<string, long>
                {
                    ["levelCount"] = 1,
                    ["elementCount"] = 11,
                    ["viewCount"] = 1,
                    ["linkCount"] = 0,
                },
            };

            ContractorHandoverCheckResult result = ContractorHandoverCheckRunner.Run(request);

            Assert.Equal(HandoverReceiptVerdict.Pass, result.Verdict);
            Assert.True(result.IsAccepted);
            Assert.True(result.HasRunMandatoryChecks);
            Assert.Equal(100, result.Receipt.ScorePercent);
            Assert.NotNull(result.HeavyFamilies);
            Assert.Equal(2, result.HeavyFamilies!.TopFamilies.Count);
            Assert.Contains(result.Receipt.Rules, r => r.RuleId == "KZ-HO-001" && r.Status == HandoverRuleStatus.Pass);
            Assert.Contains(result.Receipt.Rules, r => r.RuleId == "KZ-HO-002" && r.Status == HandoverRuleStatus.Pass);
            Assert.Contains(result.Receipt.Rules, r => r.RuleId == "KZ-HO-003" && r.Status == HandoverRuleStatus.Pass);
            Assert.Contains(result.Receipt.Rules, r => r.RuleId == "KZ-FED-001" && r.Status == HandoverRuleStatus.Pass);

            // Scratch directories must be cleaned up automatically.
            Assert.NotNull(observed2DScratch);
            Assert.NotNull(observed3DScratch);
            Assert.False(Directory.Exists(observed2DScratch));
            Assert.False(Directory.Exists(observed3DScratch));

            // Privacy audit: no local paths, station names, or usernames leaked.
            foreach (string forbidden in new[] { "TokyoStation", "alice", @"C:\Users" })
            {
                Assert.DoesNotContain(forbidden, result.ReceiptJson, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(forbidden, result.ReceiptHtml, StringComparison.OrdinalIgnoreCase);
            }

            // Write artifacts and verify end-to-end against a real binary OLE2/CFBF .rvt fixture!
            string outDir = Path.Combine(tempRoot, "out");
            (string jsonPath, string htmlPath) = result.WriteArtifacts(outDir);
            Assert.True(File.Exists(jsonPath));
            Assert.True(File.Exists(htmlPath));

            string rvtPath = Path.Combine(tempRoot, "Station.rvt");
            byte[] rvtBytes = Ole2BasicFileInfoFixtureWriter.BuildCompoundFile(
                Ole2BasicFileInfoFixtureWriter.BuildBasicFileInfoPayload(DocVersion, 12));
            File.WriteAllBytes(rvtPath, rvtBytes);

            HandoverVerificationResult verify = HandoverReceiptVerifier.VerifyFile(jsonPath, rvtPath, verifiedUtc: FixedUtc.AddHours(1));
            Assert.True(verify.IsValid);
            Assert.Equal(HandoverReceiptVerdict.Pass, verify.ReceiptVerdict);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void MandatoryExportUnrunOrThrowingOrEmptyFailsCleanlyAndNeverReports100Percent()
    {
        // Case 1: Missing 2D & 3D probes -> FAIL, not 100%, cannot be waived.
        ContractorHandoverCheckResult missingProbes = ContractorHandoverCheckRunner.Run(new ContractorHandoverCheckRequest
        {
            ReadinessSnapshot = BuildPassingProjectSnapshot(),
            Model = new HandoverReceiptModel("model-1", DocVersion, 5, "host"),
            GeneratedUtc = FixedUtc,
            WaiversJson = HandoverWaiverFile.Serialize(new[]
            {
                new HandoverWaiverEntry("KZ-HO-001", "Try to waive 2D", "PM", FixedUtc.AddDays(30)),
                new HandoverWaiverEntry("KZ-HO-002", "Try to waive 3D", "PM", FixedUtc.AddDays(30)),
            }),
        });

        Assert.Equal(HandoverReceiptVerdict.Fail, missingProbes.Verdict);
        Assert.False(missingProbes.HasRunMandatoryChecks);
        Assert.True(missingProbes.Receipt.ScorePercent < 100);
        Assert.Equal(2, missingProbes.Receipt.WaiverIssues.Count);
        Assert.All(missingProbes.Receipt.WaiverIssues, issue =>
            Assert.Equal(HandoverWaiverRejectionReason.NonWaivableRule, issue.Reason));

        // Case 2: Throwing 3D exporter probe -> FAIL cleanly without crashing.
        ContractorHandoverCheckResult throwingProbe = ContractorHandoverCheckRunner.Run(new ContractorHandoverCheckRequest
        {
            ReadinessSnapshot = BuildPassingProjectSnapshot(),
            Export2DProbe = _ => HandoverExportProbeResult.Pass(HandoverExportProbeKind.Export2DGeoPackage, 1, 10),
            Export3DProbe = _ => throw new InvalidOperationException("No exportable geometry in 3D view"),
            Model = new HandoverReceiptModel("model-1", DocVersion, 5, "host"),
            GeneratedUtc = FixedUtc,
        });

        Assert.Equal(HandoverReceiptVerdict.Fail, throwingProbe.Verdict);
        Assert.False(throwingProbe.HasRunMandatoryChecks);
        Assert.Contains(throwingProbe.Receipt.Rules, r => r.RuleId == "KZ-HO-002" && r.Status == HandoverRuleStatus.Fail);

        // Case 3: Empty request (no readiness snapshot, no probes, unsaved doc) -> FAIL and 0% (never 100%-on-empty!).
        ContractorHandoverCheckResult emptyRun = ContractorHandoverCheckRunner.Run(new ContractorHandoverCheckRequest
        {
            ReadinessSnapshot = null,
            RequireExport2D = false,
            RequireExport3D = false,
            Model = new HandoverReceiptModel("host", Guid.Empty, 0, "host"),
            GeneratedUtc = FixedUtc,
        });

        Assert.Equal(HandoverReceiptVerdict.Fail, emptyRun.Verdict);
        Assert.False(emptyRun.HasRunMandatoryChecks);
        Assert.Equal(0, emptyRun.Receipt.ScorePercent);
    }

    [Fact]
    public void ActiveWaiverProducesPassWithWaiversAndExpiredOrMalformedWaiversSurfaceInReceipt()
    {
        // Missing QA schedule fails KZ-TPL-003 (which IS waivable).
        ReadinessCheckSnapshot snapshot = BuildPassingProjectSnapshot(missingQaSchedule: true);

        string activeWaiversJson = HandoverWaiverFile.Serialize(new[]
        {
            new HandoverWaiverEntry("KZ-TPL-003", "Accepted for TokyoStation by alice@corp.example", "alice@corp.example", FixedUtc.AddDays(15), scope: "model-1"),
        });

        ContractorHandoverCheckResult waived = ContractorHandoverCheckRunner.Run(new ContractorHandoverCheckRequest
        {
            ReadinessSnapshot = snapshot,
            Export2DProbe = _ => HandoverExportProbeResult.Pass(HandoverExportProbeKind.Export2DGeoPackage, 1, 10),
            Export3DProbe = _ => HandoverExportProbeResult.Pass(HandoverExportProbeKind.Export3DTiles, 1, 500),
            WaiversJson = activeWaiversJson,
            Model = new HandoverReceiptModel("model-1", DocVersion, 8, "host"),
            GeneratedUtc = FixedUtc,
        });

        Assert.Equal(HandoverReceiptVerdict.PassWithWaivers, waived.Verdict);
        Assert.True(waived.IsAccepted);
        // Waiver PII must be sanitized in shareable JSON & HTML!
        Assert.DoesNotContain("alice", waived.ReceiptJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("TokyoStation", waived.ReceiptJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("alice", waived.ReceiptHtml, StringComparison.OrdinalIgnoreCase);

        // Expired waiver -> FAIL + waiverIssues surfaced in JSON and HTML!
        string expiredWaiversJson = HandoverWaiverFile.Serialize(new[]
        {
            new HandoverWaiverEntry("KZ-TPL-003", "Expired waiver", "Maintainer", FixedUtc.AddDays(-2), scope: "model-1"),
        });

        ContractorHandoverCheckResult expired = ContractorHandoverCheckRunner.Run(new ContractorHandoverCheckRequest
        {
            ReadinessSnapshot = snapshot,
            Export2DProbe = _ => HandoverExportProbeResult.Pass(HandoverExportProbeKind.Export2DGeoPackage, 1, 10),
            Export3DProbe = _ => HandoverExportProbeResult.Pass(HandoverExportProbeKind.Export3DTiles, 1, 500),
            WaiversJson = expiredWaiversJson,
            Model = new HandoverReceiptModel("model-1", DocVersion, 8, "host"),
            GeneratedUtc = FixedUtc,
        });

        Assert.Equal(HandoverReceiptVerdict.Fail, expired.Verdict);
        Assert.Single(expired.Receipt.WaiverIssues);
        Assert.Equal(HandoverWaiverRejectionReason.Expired, expired.Receipt.WaiverIssues[0].Reason);
        JObject root = JObject.Parse(expired.ReceiptJson);
        Assert.NotNull(root["waiverIssues"]);
        Assert.Contains("Rejected or Inactive Waivers", expired.ReceiptHtml, StringComparison.Ordinal);
        Assert.Contains("却下・無効な免除", expired.ReceiptHtml, StringComparison.Ordinal);
    }

    [Fact]
    public void UnsavedModelWithoutDocumentVersionGuidForcesFail()
    {
        ContractorHandoverCheckResult result = ContractorHandoverCheckRunner.Run(new ContractorHandoverCheckRequest
        {
            ReadinessSnapshot = BuildPassingProjectSnapshot(),
            Export2DProbe = _ => HandoverExportProbeResult.Pass(HandoverExportProbeKind.Export2DGeoPackage, 1, 10),
            Export3DProbe = _ => HandoverExportProbeResult.Pass(HandoverExportProbeKind.Export3DTiles, 1, 500),
            Model = new HandoverReceiptModel("model-1", Guid.Empty, 0, "host"),
            GeneratedUtc = FixedUtc,
        });

        Assert.Equal(HandoverReceiptVerdict.Fail, result.Verdict);
        Assert.False(result.HasRunMandatoryChecks);
        Assert.True(result.Receipt.ScorePercent < 100);
    }

    [Fact]
    public void OptionsRoundTripAndBilingualDialogSummariesRenderCleanly()
    {
        ContractorHandoverCheckOptions original = new()
        {
            OutputDirectory = "/tmp/handover",
            BaseFileName = "station-receipt",
            WaiversFilePath = "/tmp/handover/waivers.json",
            ModelAlias = "model-2",
            ModelRole = "link",
            ModelTriangleBudget = 350_000,
            PerInstanceTriangleBudget = 500,
            FailOnBudgetExceeded = true,
        };

        ContractorHandoverCheckOptions roundTripped = ContractorHandoverCheckOptions.FromJson(original.ToJson());
        Assert.Equal(original.OutputDirectory, roundTripped.OutputDirectory);
        Assert.Equal(original.BaseFileName, roundTripped.BaseFileName);
        Assert.Equal(original.WaiversFilePath, roundTripped.WaiversFilePath);
        Assert.Equal(original.ModelAlias, roundTripped.ModelAlias);
        Assert.Equal(original.ModelRole, roundTripped.ModelRole);
        Assert.Equal(original.ModelTriangleBudget, roundTripped.ModelTriangleBudget);
        Assert.Equal(original.PerInstanceTriangleBudget, roundTripped.PerInstanceTriangleBudget);
        Assert.True(roundTripped.FailOnBudgetExceeded);

        ContractorHandoverCheckResult run = ContractorHandoverCheckRunner.Run(new ContractorHandoverCheckRequest
        {
            ReadinessSnapshot = BuildPassingProjectSnapshot(),
            HeavyFamilySamples = new[] { new FamilyTriangleSample("KNZ_COL_Rect", "KNZ_COL_Rect", "OST_Columns", 10, 12) },
            Export2DProbe = _ => HandoverExportProbeResult.Pass(HandoverExportProbeKind.Export2DGeoPackage, 1, 10),
            Export3DProbe = _ => HandoverExportProbeResult.Pass(HandoverExportProbeKind.Export3DTiles, 1, 120),
            Model = new HandoverReceiptModel("model-1", DocVersion, 4, "host"),
            GeneratedUtc = FixedUtc,
        });

        string en = ContractorHandoverStrings.FormatSummaryDialogBody(run, "a.json", "a.html", japanese: false);
        string ja = ContractorHandoverStrings.FormatSummaryDialogBody(run, "a.json", "a.html", japanese: true);
        Assert.Contains("Verdict: PASS", en, StringComparison.Ordinal);
        Assert.Contains("判定: 合格 (PASS)", ja, StringComparison.Ordinal);
    }
}
