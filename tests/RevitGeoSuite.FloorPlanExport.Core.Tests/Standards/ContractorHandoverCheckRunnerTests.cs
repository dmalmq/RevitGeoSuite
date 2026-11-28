using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using RevitGeoSuite.FloorPlanExport.Core.Federation;
using RevitGeoSuite.FloorPlanExport.Core.GisTools;
using RevitGeoSuite.FloorPlanExport.Core.Handover;
using RevitGeoSuite.FloorPlanExport.Core.Standards;
using Xunit;

namespace RevitGeoSuite.FloorPlanExport.Core.Tests.Standards;

public sealed class ContractorHandoverCheckRunnerTests
{
    private const string HostModelId = "11111111-aaaa-bbbb-cccc-222222222222";
    private static readonly DateTime FixedUtc = new(2026, 6, 1, 9, 0, 0, DateTimeKind.Utc);
    private static readonly Guid DocVersion = new("12345678-1234-1234-1234-123456789abc");

    internal static ReadinessCheckSnapshot BuildPassingProjectSnapshot(
        bool missingQaSchedule = false,
        bool omitFederation = false,
        string? federationUnavailableReason = null)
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
            HostModelId = HostModelId,
            HostModelRole = "authoring",
            FederationUnavailableReason = federationUnavailableReason ?? string.Empty,
            Federation = omitFederation
                ? null
                : new FederationCheckSnapshot
                {
                    HostDocumentTitle = "TokyoStation_Main.rvt",
                    HostDocumentPath = @"C:\Users\alice\Clients\TokyoStation\TokyoStation_Main.rvt",
                    HostDocumentKey = "doc-key-host",
                    HostModelId = HostModelId,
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
                    return HandoverExportProbeResult.Pass(HandoverExportProbeKind.Export3DTiles, artifactCount: 2, featureOrTriangleCount: 12_440);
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
            Assert.Equal(12_440L, result.HeavyFamilies!.TotalModelTriangles);
            Assert.Equal(12_440L, result.Receipt.Metrics["totalTriangles3D"]);
            Assert.Equal(2, result.HeavyFamilies.TopFamilies.Count);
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
            string baseFileName = ContractorHandoverCheckOptions.BuildReceiptBaseFileName(null, "Station.rvt");
            (string jsonPath, string htmlPath) = result.WriteArtifacts(outDir, baseFileName);
            Assert.EndsWith("Station.handover-receipt.json", jsonPath);
            Assert.True(File.Exists(jsonPath));
            Assert.True(File.Exists(htmlPath));

            string rvtPath = Path.Combine(tempRoot, "Station.rvt");
            byte[] rvtBytes = Ole2BasicFileInfoFixtureWriter.BuildCompoundFile(
                Ole2BasicFileInfoFixtureWriter.BuildBasicFileInfoPayload(DocVersion, 12));
            File.WriteAllBytes(rvtPath, rvtBytes);

            HandoverVerificationResult verify = HandoverReceiptVerifier.VerifyFile(jsonPath, rvtPath, verifiedUtc: FixedUtc.AddHours(1));
            Assert.True(verify.IsValid, verify.Reason);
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
    public void UnsavedChangesOrPreconditionFailureForcesFailEvenWithActiveWaivers()
    {
        ContractorHandoverCheckResult unsaved = ContractorHandoverCheckRunner.Run(new ContractorHandoverCheckRequest
        {
            ReadinessSnapshot = BuildPassingProjectSnapshot(),
            HasUnsavedChanges = true,
            Export2DProbe = _ => HandoverExportProbeResult.Pass(HandoverExportProbeKind.Export2DGeoPackage, 1, 10),
            Export3DProbe = _ => HandoverExportProbeResult.Pass(HandoverExportProbeKind.Export3DTiles, 1, 500),
            Model = new HandoverReceiptModel("model-1", DocVersion, 12, "host"),
            GeneratedUtc = FixedUtc,
        });

        Assert.Equal(HandoverReceiptVerdict.Fail, unsaved.Verdict);
        Assert.False(unsaved.HasRunMandatoryChecks);
        Assert.True(unsaved.Receipt.ScorePercent < 100);

        ContractorHandoverCheckResult bfiFailed = ContractorHandoverCheckRunner.Run(new ContractorHandoverCheckRequest
        {
            ReadinessSnapshot = BuildPassingProjectSnapshot(),
            PreconditionFailures = new[] { "Could not read BasicFileInfo from the saved .rvt on disk." },
            Export2DProbe = _ => HandoverExportProbeResult.Pass(HandoverExportProbeKind.Export2DGeoPackage, 1, 10),
            Export3DProbe = _ => HandoverExportProbeResult.Pass(HandoverExportProbeKind.Export3DTiles, 1, 500),
            Model = new HandoverReceiptModel("model-1", DocVersion, 12, "host"),
            GeneratedUtc = FixedUtc,
        });

        Assert.Equal(HandoverReceiptVerdict.Fail, bfiFailed.Verdict);
        Assert.False(bfiFailed.HasRunMandatoryChecks);
    }

    [Fact]
    public void Export3DProbeTotalTrianglesCountsSystemElementsTowardModelBudget()
    {
        // Only 1,000 FamilyInstance triangles, but 3D Tiles export reports 620,000 total triangles (walls/floors/stairs/imports).
        ContractorHandoverCheckResult result = ContractorHandoverCheckRunner.Run(new ContractorHandoverCheckRequest
        {
            ReadinessSnapshot = BuildPassingProjectSnapshot(),
            HeavyFamilySamples = new[]
            {
                new FamilyTriangleSample("KNZ_COL_Rect", "KNZ_COL_Rect", "OST_Columns", 10, 100),
            },
            Export2DProbe = _ => HandoverExportProbeResult.Pass(HandoverExportProbeKind.Export2DGeoPackage, 1, 10),
            Export3DProbe = _ => HandoverExportProbeResult.Pass(HandoverExportProbeKind.Export3DTiles, 2, 620_000),
            Model = new HandoverReceiptModel("model-1", DocVersion, 4, "host"),
            GeneratedUtc = FixedUtc,
        });

        Assert.Equal(HandoverReceiptVerdict.Fail, result.Verdict);
        Assert.NotNull(result.HeavyFamilies);
        Assert.Equal(620_000L, result.HeavyFamilies!.TotalModelTriangles);
        Assert.True(result.HeavyFamilies.ExceedsModelBudget);
        Assert.Equal(620_000L, result.Receipt.Metrics["totalTriangles3D"]);
        Assert.Contains(result.Receipt.Rules, r => r.RuleId == "KZ-HO-003" && r.Status == HandoverRuleStatus.Fail);
    }

    [Fact]
    public void UnrunFederationChecksForceFailEvenWithKzFed008Waiver()
    {
        ReadinessCheckSnapshot snapshot = BuildPassingProjectSnapshot(
            omitFederation: true,
            federationUnavailableReason: "Simulated collector throw");

        string fed008WaiverJson = HandoverWaiverFile.Serialize(new[]
        {
            new HandoverWaiverEntry("KZ-FED-008", "Link hygiene waiver", "Maintainer", FixedUtc.AddDays(30), scope: HostModelId),
        });

        ContractorHandoverCheckResult result = ContractorHandoverCheckRunner.Run(new ContractorHandoverCheckRequest
        {
            ReadinessSnapshot = snapshot,
            Export2DProbe = _ => HandoverExportProbeResult.Pass(HandoverExportProbeKind.Export2DGeoPackage, 1, 10),
            Export3DProbe = _ => HandoverExportProbeResult.Pass(HandoverExportProbeKind.Export3DTiles, 1, 500),
            WaiversJson = fed008WaiverJson,
            Model = new HandoverReceiptModel("model-1", DocVersion, 6, "host"),
            GeneratedUtc = FixedUtc,
        });

        Assert.Equal(HandoverReceiptVerdict.Fail, result.Verdict);
        Assert.False(result.HasRunMandatoryChecks);
        Assert.Contains(result.Receipt.WaiverIssues, issue =>
            issue.RuleId == "KZ-FED-008" && issue.Reason == HandoverWaiverRejectionReason.MandatoryCheckNotRun);
    }

    [Fact]
    public void ContractorBudgetsCanOnlyTightenNeverExceedPolicyCeilings()
    {
        // Attempt to loosen budgets above policy ceilings (500,000 / 600) must be clamped back to 500,000 / 600.
        ContractorHandoverCheckResult loosened = ContractorHandoverCheckRunner.Run(new ContractorHandoverCheckRequest
        {
            ReadinessSnapshot = BuildPassingProjectSnapshot(),
            HeavyFamilySamples = new[]
            {
                new FamilyTriangleSample("CustomHeavy", "CustomHeavy", "OST_GenericModel", 1, 800),
            },
            HeavyFamilyOptions = new HeavyFamilyBudgetOptions
            {
                ModelTriangleBudget = 5_000_000,
                PerInstanceTriangleBudget = 50_000,
            },
            Export2DProbe = _ => HandoverExportProbeResult.Pass(HandoverExportProbeKind.Export2DGeoPackage, 1, 10),
            Export3DProbe = _ => HandoverExportProbeResult.Pass(HandoverExportProbeKind.Export3DTiles, 1, 550_000),
            Model = new HandoverReceiptModel("model-1", DocVersion, 6, "host"),
            GeneratedUtc = FixedUtc,
        });

        Assert.Equal(HeavyFamilyBudgetOptions.DefaultModelTriangleBudget, loosened.HeavyFamilies!.ModelTriangleBudget);
        Assert.Equal(HeavyFamilyBudgetOptions.DefaultPerInstanceTriangleBudget, loosened.HeavyFamilies.PerInstanceTriangleBudget);
        Assert.True(loosened.HeavyFamilies.ExceedsModelBudget);
        Assert.Equal(HandoverReceiptVerdict.Fail, loosened.Verdict);

        // Tightening below policy ceilings IS honored.
        ContractorHandoverCheckResult tightened = ContractorHandoverCheckRunner.Run(new ContractorHandoverCheckRequest
        {
            ReadinessSnapshot = BuildPassingProjectSnapshot(),
            HeavyFamilySamples = new[]
            {
                new FamilyTriangleSample("KNZ_COL_Rect", "KNZ_COL_Rect", "OST_Columns", 1, 250),
            },
            HeavyFamilyOptions = new HeavyFamilyBudgetOptions
            {
                ModelTriangleBudget = 200_000,
                PerInstanceTriangleBudget = 200,
            },
            Export2DProbe = _ => HandoverExportProbeResult.Pass(HandoverExportProbeKind.Export2DGeoPackage, 1, 10),
            Export3DProbe = _ => HandoverExportProbeResult.Pass(HandoverExportProbeKind.Export3DTiles, 1, 250),
            Model = new HandoverReceiptModel("model-1", DocVersion, 6, "host"),
            GeneratedUtc = FixedUtc,
        });

        Assert.Equal(200_000L, tightened.HeavyFamilies!.ModelTriangleBudget);
        Assert.Equal(200, tightened.HeavyFamilies.PerInstanceTriangleBudget);
        Assert.True(tightened.HeavyFamilies.TopFamilies[0].ExceedsPerInstanceBudget);
        Assert.Equal(HandoverReceiptVerdict.Fail, tightened.Verdict);
    }

    [Fact]
    public void WaiverScopeBindsStrictlyToStoredHostModelIdNotGenericAlias()
    {
        ReadinessCheckSnapshot snapshot = BuildPassingProjectSnapshot(missingQaSchedule: true);

        // Waiver scoped to generic "model-1" must NOT match a model with stored HostModelId.
        string aliasScopedWaiver = HandoverWaiverFile.Serialize(new[]
        {
            new HandoverWaiverEntry("KZ-TPL-003", "Alias scoped", "Maintainer", FixedUtc.AddDays(15), scope: "model-1"),
        });

        ContractorHandoverCheckResult rejectedAlias = ContractorHandoverCheckRunner.Run(new ContractorHandoverCheckRequest
        {
            ReadinessSnapshot = snapshot,
            Export2DProbe = _ => HandoverExportProbeResult.Pass(HandoverExportProbeKind.Export2DGeoPackage, 1, 10),
            Export3DProbe = _ => HandoverExportProbeResult.Pass(HandoverExportProbeKind.Export3DTiles, 1, 500),
            WaiversJson = aliasScopedWaiver,
            Model = new HandoverReceiptModel("model-1", DocVersion, 8, "host"),
            GeneratedUtc = FixedUtc,
        });

        Assert.Equal(HandoverReceiptVerdict.Fail, rejectedAlias.Verdict);
        Assert.Contains(rejectedAlias.Receipt.WaiverIssues, i => i.Reason == HandoverWaiverRejectionReason.ScopeMismatch);

        // Waiver scoped to the actual stored HostModelId succeeds.
        string modelIdScopedWaiver = HandoverWaiverFile.Serialize(new[]
        {
            new HandoverWaiverEntry("KZ-TPL-003", "ModelId scoped", "Maintainer", FixedUtc.AddDays(15), scope: HostModelId),
        });

        ContractorHandoverCheckResult acceptedModelId = ContractorHandoverCheckRunner.Run(new ContractorHandoverCheckRequest
        {
            ReadinessSnapshot = snapshot,
            Export2DProbe = _ => HandoverExportProbeResult.Pass(HandoverExportProbeKind.Export2DGeoPackage, 1, 10),
            Export3DProbe = _ => HandoverExportProbeResult.Pass(HandoverExportProbeKind.Export3DTiles, 1, 500),
            WaiversJson = modelIdScopedWaiver,
            Model = new HandoverReceiptModel("model-1", DocVersion, 8, "host"),
            GeneratedUtc = FixedUtc,
        });

        Assert.Equal(HandoverReceiptVerdict.PassWithWaivers, acceptedModelId.Verdict);
    }

    [Fact]
    public void HeavyFamilyMeasurementFailuresFlagKzHo003AndFailWhenNothingMeasured()
    {
        ContractorHandoverCheckResult partialFailure = ContractorHandoverCheckRunner.Run(new ContractorHandoverCheckRequest
        {
            ReadinessSnapshot = BuildPassingProjectSnapshot(),
            HeavyFamilySamples = new[]
            {
                new FamilyTriangleSample("KNZ_COL_Rect", "KNZ_COL_Rect", "OST_Columns", 2, 100),
            },
            HeavyFamilyMeasurementFailureCount = 2,
            Export2DProbe = _ => HandoverExportProbeResult.Pass(HandoverExportProbeKind.Export2DGeoPackage, 1, 10),
            Export3DProbe = _ => HandoverExportProbeResult.Pass(HandoverExportProbeKind.Export3DTiles, 1, 200),
            Model = new HandoverReceiptModel("model-1", DocVersion, 8, "host"),
            GeneratedUtc = FixedUtc,
        });

        Assert.Equal(HandoverReceiptVerdict.Fail, partialFailure.Verdict);
        Assert.Contains(partialFailure.Receipt.Rules, r => r.RuleId == "KZ-HO-003" && r.Status == HandoverRuleStatus.Warn);
        Assert.Equal(2, partialFailure.HeavyFamilies!.MeasurementFailureCount);

        ContractorHandoverCheckResult totalFailure = ContractorHandoverCheckRunner.Run(new ContractorHandoverCheckRequest
        {
            ReadinessSnapshot = BuildPassingProjectSnapshot(),
            HeavyFamilySamples = Array.Empty<FamilyTriangleSample>(),
            HeavyFamilyMeasurementFailureCount = 5,
            Export2DProbe = _ => HandoverExportProbeResult.Pass(HandoverExportProbeKind.Export2DGeoPackage, 1, 10),
            Export3DProbe = _ => HandoverExportProbeResult.Pass(HandoverExportProbeKind.Export3DTiles, 1, 200),
            Model = new HandoverReceiptModel("model-1", DocVersion, 8, "host"),
            GeneratedUtc = FixedUtc,
        });

        Assert.Equal(HandoverReceiptVerdict.Fail, totalFailure.Verdict);
        Assert.False(totalFailure.HasRunMandatoryChecks);
        Assert.Contains(totalFailure.Receipt.Rules, r => r.RuleId == "KZ-HO-003" && r.Status == HandoverRuleStatus.Fail);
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
            new HandoverWaiverEntry("KZ-TPL-003", "Accepted for TokyoStation by alice@corp.example", "alice@corp.example", FixedUtc.AddDays(15), scope: HostModelId),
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
            new HandoverWaiverEntry("KZ-TPL-003", "Expired waiver", "Maintainer", FixedUtc.AddDays(-2), scope: HostModelId),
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
    public void BuildReceiptBaseFileNameDerivesUniquePerModelNamesAndDialogShowsLocalNames()
    {
        string north = ContractorHandoverCheckOptions.BuildReceiptBaseFileName(null, @"C:\Station\NorthConcourse.rvt");
        string south = ContractorHandoverCheckOptions.BuildReceiptBaseFileName(null, @"C:\Station\SouthConcourse.rvt");
        Assert.Equal("NorthConcourse.handover-receipt", north);
        Assert.Equal("SouthConcourse.handover-receipt", south);
        Assert.NotEqual(north, south);

        Assert.Equal("custom-name", ContractorHandoverCheckOptions.BuildReceiptBaseFileName("custom-name", @"C:\Station\NorthConcourse.rvt"));
        Assert.Equal("model-abc.handover-receipt", ContractorHandoverCheckOptions.BuildReceiptBaseFileName(null, null, "model-abc"));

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
            HeavyFamilySamples = new[]
            {
                new FamilyTriangleSample("Custom_Bench", "Custom_Bench", "OST_Furniture", 2, 120),
                new FamilyTriangleSample("KNZ_COL_Rect", "KNZ_COL_Rect", "OST_Columns", 10, 12),
            },
            Export2DProbe = _ => HandoverExportProbeResult.Pass(HandoverExportProbeKind.Export2DGeoPackage, 1, 10),
            Export3DProbe = _ => HandoverExportProbeResult.Pass(HandoverExportProbeKind.Export3DTiles, 1, 360),
            Model = new HandoverReceiptModel("model-1", DocVersion, 4, "host"),
            GeneratedUtc = FixedUtc,
        });

        // Shareable JSON hides Custom_Bench, while local dialog displays [family-1] Custom_Bench for contractor remediation.
        Assert.DoesNotContain("Custom_Bench", run.ReceiptJson, StringComparison.Ordinal);
        string en = ContractorHandoverStrings.FormatSummaryDialogBody(run, "a.json", "a.html", japanese: false);
        string ja = ContractorHandoverStrings.FormatSummaryDialogBody(run, "a.json", "a.html", japanese: true);
        Assert.Contains("Verdict: PASS", en, StringComparison.Ordinal);
        Assert.Contains("[family-1] Custom_Bench", en, StringComparison.Ordinal);
        Assert.Contains("判定: 合格 (PASS)", ja, StringComparison.Ordinal);
        Assert.Contains("[family-1] Custom_Bench", ja, StringComparison.Ordinal);
    }

    [Fact]
    public void HostUnder500kPassesKzHo003EvenWhenCombinedExportWithLinksExceeds500k()
    {
        // Combined 3D export (host + linked buildings) = 950,000 tris, but host-only = 320,000 tris (< 500,000).
        ContractorHandoverCheckResult hostCompliant = ContractorHandoverCheckRunner.Run(new ContractorHandoverCheckRequest
        {
            ReadinessSnapshot = BuildPassingProjectSnapshot(),
            HeavyFamilySamples = new[]
            {
                new FamilyTriangleSample("KNZ_COL_Rect", "KNZ_COL_Rect", "OST_Columns", 10, 12),
            },
            Export2DProbe = _ => HandoverExportProbeResult.Pass(HandoverExportProbeKind.Export2DGeoPackage, 2, 120),
            Export3DProbe = _ => HandoverExportProbeResult.Pass(
                HandoverExportProbeKind.Export3DTiles,
                artifactCount: 4,
                featureOrTriangleCount: 950_000,
                usedScratchCopy: true,
                hostModelTriangleCount: 320_000),
            Model = new HandoverReceiptModel("model-1", DocVersion, 8, "host"),
            GeneratedUtc = FixedUtc,
        });

        Assert.Equal(HandoverReceiptVerdict.Pass, hostCompliant.Verdict);
        Assert.NotNull(hostCompliant.HeavyFamilies);
        Assert.Equal(320_000, hostCompliant.HeavyFamilies!.TotalModelTriangles);
        Assert.Equal(320_000, hostCompliant.Receipt.Metrics["totalTriangles3D"]);
        Assert.False(hostCompliant.HeavyFamilies.ExceedsModelBudget);
        Assert.Equal(HandoverRuleStatus.Pass, hostCompliant.Receipt.Rules.Single(r => r.RuleId == "KZ-HO-003").Status);

        // Conversely, when host-only triangles exceed 500,000 (e.g. 620,000 un-decimated Fine triangles), KZ-HO-003 MUST fail!
        ContractorHandoverCheckResult hostOver = ContractorHandoverCheckRunner.Run(new ContractorHandoverCheckRequest
        {
            ReadinessSnapshot = BuildPassingProjectSnapshot(),
            HeavyFamilySamples = new[]
            {
                new FamilyTriangleSample("KNZ_COL_Rect", "KNZ_COL_Rect", "OST_Columns", 10, 12),
            },
            Export2DProbe = _ => HandoverExportProbeResult.Pass(HandoverExportProbeKind.Export2DGeoPackage, 2, 120),
            Export3DProbe = _ => HandoverExportProbeResult.Pass(
                HandoverExportProbeKind.Export3DTiles,
                artifactCount: 4,
                featureOrTriangleCount: 950_000,
                usedScratchCopy: true,
                hostModelTriangleCount: 620_000),
            Model = new HandoverReceiptModel("model-1", DocVersion, 8, "host"),
            GeneratedUtc = FixedUtc,
        });

        Assert.Equal(HandoverReceiptVerdict.Fail, hostOver.Verdict);
        Assert.Equal(620_000, hostOver.HeavyFamilies!.TotalModelTriangles);
        Assert.True(hostOver.HeavyFamilies.ExceedsModelBudget);
        Assert.Equal(HandoverRuleStatus.Fail, hostOver.Receipt.Rules.Single(r => r.RuleId == "KZ-HO-003").Status);
    }

    [Fact]
    public void Probe3DValidatorCatchesSkippedModelElementWarningsAndMissingLinkMeshes()
    {
        IReadOnlyList<string> warnings = Handover3DProbeValidator.FindBlockingWarnings(new[]
        {
            "Info: exported 3 levels cleanly.",
            "Skipped linked model 'SouthWing.rvt': failed to open.",
            "Skipped host element #42: solid failed.",
            "Skipped linked element #99 from 'NorthWing.rvt': empty mesh.",
            "Skipped room #12: invalid boundary.",
        });
        Assert.Equal(4, warnings.Count);
        Assert.Empty(Handover3DProbeValidator.FindBlockingWarnings(new[] { "Exported 120 meshes." }));

        IReadOnlyList<string> missing = Handover3DProbeValidator.FindMissingLinkCoverage(
            expectedLinkUniqueIdsWithGeometry: new[] { "link-uid-1", "link-uid-2", "link-uid-3" },
            exportedLinkUniqueIds: new[] { "link-uid-1", "link-uid-3" });
        Assert.Single(missing);
        Assert.Equal("link-uid-2", missing[0]);

        Assert.Empty(Handover3DProbeValidator.FindMissingLinkCoverage(
            expectedLinkUniqueIdsWithGeometry: new[] { "link-uid-1" },
            exportedLinkUniqueIds: new[] { "link-uid-1" }));
    }
}
