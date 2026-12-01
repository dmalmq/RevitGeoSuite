using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RevitGeoSuite.FloorPlanExport.Core.Handover;
using RevitGeoSuite.FloorPlanExport.Core.Standards;
using Xunit;

namespace RevitGeoSuite.FloorPlanExport.Core.Tests.Standards;

public sealed class RvtBasicFileInfoAndVerifierTests
{
    private const string HostModelId = "11111111-aaaa-bbbb-cccc-222222222222";
    private static readonly DateTime GeneratedUtc = new(2026, 6, 1, 10, 0, 0, DateTimeKind.Utc);
    private static readonly Guid DocGuid = new("22222222-3333-4444-5555-666666666666");

    [Theory]
    [InlineData((ushort)3, 0)]     // CFBF v3 (512B sectors), MiniStream (< 4096B)
    [InlineData((ushort)3, 6000)]  // CFBF v3 (512B sectors), Regular FAT stream (>= 4096B)
    [InlineData((ushort)4, 0)]     // CFBF v4 (4096B sectors), MiniStream (< 4096B)
    [InlineData((ushort)4, 9000)]  // CFBF v4 (4096B sectors), Regular FAT stream (>= 4096B)
    public void Ole2ReaderExtractsDocumentVersionFromMiniAndRegularStreams(ushort cfbVersion, int padBytes)
    {
        byte[] payload = Ole2BasicFileInfoFixtureWriter.BuildBasicFileInfoPayload(
            DocGuid,
            numberOfSaves: 17,
            revitFormat: "2024",
            revitBuild: "20240508_1515(x64)",
            includeBinaryPrefix: true,
            padToMinBytes: padBytes);
        byte[] rvtBytes = Ole2BasicFileInfoFixtureWriter.BuildCompoundFile(payload, majorVersion: cfbVersion);

        using MemoryStream ms = new(rvtBytes);
        RvtDocumentVersionReadResult read = Ole2BasicFileInfoReader.Instance.TryRead(ms);

        Assert.True(read.Succeeded, read.Reason);
        Assert.NotNull(read.Version);
        Assert.Equal(DocGuid, read.Version!.VersionGuid);
        Assert.Equal(17, read.Version.NumberOfSaves);
        Assert.Equal("2024", read.Version.RevitFormat);
    }

    [Fact]
    public void Ole2ReaderRejectsCorruptTruncatedMissingStreamAndInvalidPayload()
    {
        // Corrupt magic bytes
        using (MemoryStream badMagic = new(new byte[1024]))
        {
            RvtDocumentVersionReadResult res = Ole2BasicFileInfoReader.Instance.TryRead(badMagic);
            Assert.False(res.Succeeded);
            Assert.Equal(HandoverVerificationStatus.UnreadableDocument, res.FailureStatus);
        }

        // Truncated header
        using (MemoryStream truncated = new(new byte[] { 0xD0, 0xCF, 0x11, 0xE0 }))
        {
            RvtDocumentVersionReadResult res = Ole2BasicFileInfoReader.Instance.TryRead(truncated);
            Assert.False(res.Succeeded);
            Assert.Equal(HandoverVerificationStatus.UnreadableDocument, res.FailureStatus);
        }

        // Valid CFBF but missing BasicFileInfo stream
        byte[] otherStream = Ole2BasicFileInfoFixtureWriter.BuildCompoundFile(
            new byte[] { 1, 2, 3, 4 },
            majorVersion: 3,
            streamName: "SomeOtherStream");
        using (MemoryStream ms = new(otherStream))
        {
            RvtDocumentVersionReadResult res = Ole2BasicFileInfoReader.Instance.TryRead(ms);
            Assert.False(res.Succeeded);
            Assert.Equal(HandoverVerificationStatus.UnreadableDocument, res.FailureStatus);
        }

        // Valid CFBF + BasicFileInfo stream but negative save count
        byte[] negativePayload = Ole2BasicFileInfoFixtureWriter.BuildBasicFileInfoPayload(DocGuid, numberOfSaves: -3);
        byte[] negativeRvt = Ole2BasicFileInfoFixtureWriter.BuildCompoundFile(negativePayload, majorVersion: 3);
        using (MemoryStream ms = new(negativeRvt))
        {
            RvtDocumentVersionReadResult res = Ole2BasicFileInfoReader.Instance.TryRead(ms);
            Assert.False(res.Succeeded);
            Assert.Equal(HandoverVerificationStatus.InvalidDocumentVersion, res.FailureStatus);
        }
    }

    [Fact]
    public void ZeroOpenVerifyFileHandlesPassWaiverExpiryFailAndMismatches()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "kanizu-verifier-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string rvtPath = Path.Combine(tempDir, "Station.rvt");
            File.WriteAllBytes(
                rvtPath,
                Ole2BasicFileInfoFixtureWriter.BuildCompoundFile(
                    Ole2BasicFileInfoFixtureWriter.BuildBasicFileInfoPayload(DocGuid, numberOfSaves: 25)));

            // 1. Complete PASS handover receipt matches .rvt
            HandoverReceipt passReceipt = BuildCompleteHandoverReceipt(HandoverReceiptVerdict.Pass, DocGuid, 25, waiverExpiry: null);
            string passJsonPath = Path.Combine(tempDir, "pass.json");
            File.WriteAllText(passJsonPath, passReceipt.ToJson());

            HandoverVerificationResult passResult = HandoverReceiptVerifier.VerifyFile(passJsonPath, rvtPath, GeneratedUtc.AddDays(1));
            Assert.True(passResult.IsValid, passResult.Reason);
            Assert.Equal(HandoverVerificationStatus.Valid, passResult.Status);
            Assert.Equal(HandoverReceiptVerdict.Pass, passResult.ReceiptVerdict);

            // 2. Complete PASS_WITH_WAIVERS before expiry -> Valid; AFTER expiry -> WaiverExpiredAtVerification!
            DateTime waiverExpiry = GeneratedUtc.AddDays(10);
            HandoverReceipt waivedReceipt = BuildCompleteHandoverReceipt(HandoverReceiptVerdict.PassWithWaivers, DocGuid, 25, waiverExpiry);
            string waivedJsonPath = Path.Combine(tempDir, "waived.json");
            File.WriteAllText(waivedJsonPath, waivedReceipt.ToJson());

            HandoverVerificationResult beforeExpiry = HandoverReceiptVerifier.VerifyFile(waivedJsonPath, rvtPath, GeneratedUtc.AddDays(5));
            Assert.True(beforeExpiry.IsValid, beforeExpiry.Reason);
            Assert.Contains("KZ-TPL-003", beforeExpiry.ActiveWaiverRuleIds);

            HandoverVerificationResult afterExpiry = HandoverReceiptVerifier.VerifyFile(waivedJsonPath, rvtPath, GeneratedUtc.AddDays(11));
            Assert.False(afterExpiry.IsValid);
            Assert.Equal(HandoverVerificationStatus.WaiverExpiredAtVerification, afterExpiry.Status);
            Assert.Contains("KZ-TPL-003", afterExpiry.ExpiredWaiverRuleIds);

            // Strict mode rejects PASS_WITH_WAIVERS even before expiry
            HandoverVerificationResult strictReject = HandoverReceiptVerifier.VerifyFile(
                waivedJsonPath,
                rvtPath,
                GeneratedUtc.AddDays(5),
                allowPassWithWaivers: false);
            Assert.False(strictReject.IsValid);
            Assert.Equal(HandoverVerificationStatus.VerdictFail, strictReject.Status);

            // 3. FAIL receipt -> VerdictFail even when hash & GUID & save count match!
            HandoverReceipt failReceipt = BuildCompleteHandoverReceipt(HandoverReceiptVerdict.Fail, DocGuid, 25, waiverExpiry: null);
            string failJsonPath = Path.Combine(tempDir, "fail.json");
            File.WriteAllText(failJsonPath, failReceipt.ToJson());

            HandoverVerificationResult failResult = HandoverReceiptVerifier.VerifyFile(failJsonPath, rvtPath, GeneratedUtc.AddDays(1));
            Assert.False(failResult.IsValid);
            Assert.Equal(HandoverVerificationStatus.VerdictFail, failResult.Status);
            Assert.Contains("KZ-TPL-003", failResult.FailedRuleIds);

            // 4. Mismatched NumberOfSaves (contractor re-saved .rvt after generating receipt)
            string resavedRvt = Path.Combine(tempDir, "Station_resaved.rvt");
            File.WriteAllBytes(
                resavedRvt,
                Ole2BasicFileInfoFixtureWriter.BuildCompoundFile(
                    Ole2BasicFileInfoFixtureWriter.BuildBasicFileInfoPayload(DocGuid, numberOfSaves: 26)));

            HandoverVerificationResult saveMismatch = HandoverReceiptVerifier.VerifyFile(passJsonPath, resavedRvt, GeneratedUtc.AddDays(1));
            Assert.False(saveMismatch.IsValid);
            Assert.Equal(HandoverVerificationStatus.NumberOfSavesMismatch, saveMismatch.Status);

            // 5. Mismatched DocumentVersionGuid (different .rvt / Save-As)
            string differentRvt = Path.Combine(tempDir, "Other.rvt");
            File.WriteAllBytes(
                differentRvt,
                Ole2BasicFileInfoFixtureWriter.BuildCompoundFile(
                    Ole2BasicFileInfoFixtureWriter.BuildBasicFileInfoPayload(Guid.NewGuid(), numberOfSaves: 25)));

            HandoverVerificationResult guidMismatch = HandoverReceiptVerifier.VerifyFile(passJsonPath, differentRvt, GeneratedUtc.AddDays(1));
            Assert.False(guidMismatch.IsValid);
            Assert.Equal(HandoverVerificationStatus.DocumentVersionGuidMismatch, guidMismatch.Status);

            // 6. Structured JSON diagnostic output
            JObject diagJson = JObject.Parse(afterExpiry.ToJson());
            Assert.False((bool)diagJson["isValid"]!);
            Assert.Equal("WaiverExpiredAtVerification", (string)diagJson["status"]!);
            Assert.Contains("KZ-TPL-003", diagJson["expiredWaiverRuleIds"]!.Values<string>());
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void AcceptanceVerifierRejectsEmptyRulesTemplateModeMissingProbesUnknownStatusVerdictDisagreementAndLoosenedBudgets()
    {
        // 1. Empty rules array claiming PASS -> rejected!
        HandoverReceipt emptyRules = new(
            "1.0.0", 3, "2.1.3", GeneratedUtc, "project", "contractor",
            HandoverReceiptVerdict.Pass, 100,
            new HandoverReceiptModel("model-1", DocGuid, 10, "host"),
            Array.Empty<HandoverRuleRow>());
        HandoverVerificationResult emptyRes = HandoverReceiptVerifier.VerifyForAcceptance(emptyRules.ToJson(), DocGuid, 10, GeneratedUtc.AddHours(1));
        Assert.False(emptyRes.IsValid);
        Assert.Equal(HandoverVerificationStatus.VerdictFail, emptyRes.Status);

        // 2. Template mode receipt claiming PASS -> rejected!
        HandoverReceipt templateMode = new(
            "1.0.0", 3, "2.1.3", GeneratedUtc, "template", "contractor",
            HandoverReceiptVerdict.Pass, 100,
            new HandoverReceiptModel("model-1", DocGuid, 10, "host"),
            BuildCompleteHandoverReceipt(HandoverReceiptVerdict.Pass, DocGuid, 10, null).Rules);
        HandoverVerificationResult tplRes = HandoverReceiptVerifier.VerifyForAcceptance(templateMode.ToJson(), DocGuid, 10, GeneratedUtc.AddHours(1));
        Assert.False(tplRes.IsValid);
        Assert.Equal(HandoverVerificationStatus.VerdictFail, tplRes.Status);

        // 3. Readiness-only receipt missing KZ-HO-001 / KZ-HO-002 -> rejected!
        HandoverReceipt readinessOnly = new(
            "1.0.0", 3, "2.1.3", GeneratedUtc, "project", "contractor",
            HandoverReceiptVerdict.Pass, 100,
            new HandoverReceiptModel("model-1", DocGuid, 10, "host"),
            BuildCompleteHandoverReceipt(HandoverReceiptVerdict.Pass, DocGuid, 10, null).Rules
                .Where(r => r.RuleId != "KZ-HO-001" && r.RuleId != "KZ-HO-002")
                .ToList());
        HandoverVerificationResult missingProbesRes = HandoverReceiptVerifier.VerifyForAcceptance(readinessOnly.ToJson(), DocGuid, 10, GeneratedUtc.AddHours(1));
        Assert.False(missingProbesRes.IsValid);
        Assert.Equal(HandoverVerificationStatus.VerdictFail, missingProbesRes.Status);
        Assert.Contains("KZ-HO-001", missingProbesRes.FailedRuleIds);
        Assert.Contains("KZ-HO-002", missingProbesRes.FailedRuleIds);

        // 4. Forged receipt with verdict="PASS" but row-level active waiver -> rejected as MalformedJson (and rejected in strict mode)!
        string waivedJson = BuildCompleteHandoverReceipt(HandoverReceiptVerdict.PassWithWaivers, DocGuid, 10, GeneratedUtc.AddDays(30)).ToJson();
        string forgedPassWithWaiver = ResealJson(waivedJson, root => root["verdict"] = "PASS");
        HandoverVerificationResult forgedRes = HandoverReceiptVerifier.VerifyForAcceptance(forgedPassWithWaiver, DocGuid, 10, GeneratedUtc.AddHours(1), allowPassWithWaivers: false);
        Assert.False(forgedRes.IsValid);
        Assert.Equal(HandoverVerificationStatus.MalformedJson, forgedRes.Status);

        // 5. Unknown status string (e.g. "skipped") -> rejected as MalformedJson!
        string passJson = BuildCompleteHandoverReceipt(HandoverReceiptVerdict.Pass, DocGuid, 10, null).ToJson();
        string unknownStatus = ResealJson(passJson, root => ((JObject)((JArray)root["rules"]!)[0])["status"] = "skipped");
        HandoverVerificationResult unknownRes = HandoverReceiptVerifier.VerifyForAcceptance(unknownStatus, DocGuid, 10, GeneratedUtc.AddHours(1));
        Assert.False(unknownRes.IsValid);
        Assert.Equal(HandoverVerificationStatus.MalformedJson, unknownRes.Status);

        // 6. Forged receipt loosening heavyFamilies.modelTriangleBudget above 500,000 policy ceiling -> rejected!
        string loosenedBudget = ResealJson(passJson, root =>
        {
            if (root["heavyFamilies"] is JObject hf)
            {
                hf["modelTriangleBudget"] = 9_999_999;
            }
        });
        HandoverVerificationResult budgetRes = HandoverReceiptVerifier.VerifyForAcceptance(loosenedBudget, DocGuid, 10, GeneratedUtc.AddHours(1));
        Assert.False(budgetRes.IsValid);
        Assert.Equal(HandoverVerificationStatus.VerdictFail, budgetRes.Status);

        // 7. Forged receipt stripping KZ-HO-003 row -> rejected!
        string strippedKzHo003 = ResealJson(passJson, root =>
        {
            JArray rules = (JArray)root["rules"]!;
            JToken? ho3 = rules.FirstOrDefault(r => string.Equals((string?)r["ruleId"], "KZ-HO-003", StringComparison.Ordinal));
            ho3?.Remove();
        });
        HandoverVerificationResult missingHo3Res = HandoverReceiptVerifier.VerifyForAcceptance(strippedKzHo003, DocGuid, 10, GeneratedUtc.AddHours(1));
        Assert.False(missingHo3Res.IsValid);
        Assert.Equal(HandoverVerificationStatus.VerdictFail, missingHo3Res.Status);
        Assert.Contains("KZ-HO-003", missingHo3Res.FailedRuleIds);

        // 8. Forged receipt stripping heavyFamilies payload while keeping KZ-HO-003 row -> rejected!
        string strippedHeavyPayload = ResealJson(passJson, root => root.Remove("heavyFamilies"));
        HandoverVerificationResult missingPayloadRes = HandoverReceiptVerifier.VerifyForAcceptance(strippedHeavyPayload, DocGuid, 10, GeneratedUtc.AddHours(1));
        Assert.False(missingPayloadRes.IsValid);
        Assert.Equal(HandoverVerificationStatus.VerdictFail, missingPayloadRes.Status);
        Assert.Contains("KZ-HO-003", missingPayloadRes.FailedRuleIds);

        // 9. Forged receipt where KZ-HO-003 claims "pass" despite totalModelTriangles > modelTriangleBudget -> rejected as MalformedJson!
        string forgedOverBudgetPass = ResealJson(passJson, root =>
        {
            if (root["heavyFamilies"] is JObject hf)
            {
                hf["totalModelTriangles"] = 750_000;
            }
        });
        HandoverVerificationResult forgedBudgetRes = HandoverReceiptVerifier.VerifyForAcceptance(forgedOverBudgetPass, DocGuid, 10, GeneratedUtc.AddHours(1));
        Assert.False(forgedBudgetRes.IsValid);
        Assert.Equal(HandoverVerificationStatus.MalformedJson, forgedBudgetRes.Status);
    }

    [Fact]
    public void AcceptanceVerifierValidatesWaiverIdentityDuplicateRulesAndPerInstanceBudgetConsistency()
    {
        string passJson = BuildCompleteHandoverReceipt(HandoverReceiptVerdict.Pass, DocGuid, 10, null).ToJson();
        string waivedJson = BuildCompleteHandoverReceipt(HandoverReceiptVerdict.PassWithWaivers, DocGuid, 10, GeneratedUtc.AddDays(30)).ToJson();

        // 1. Valid matching waiver is accepted as PASS_WITH_WAIVERS.
        HandoverVerificationResult validWaiverRes = HandoverReceiptVerifier.VerifyForAcceptance(waivedJson, DocGuid, 10, GeneratedUtc.AddHours(1));
        Assert.True(validWaiverRes.IsValid, validWaiverRes.Reason);
        Assert.Equal(HandoverReceiptVerdict.PassWithWaivers, validWaiverRes.ReceiptVerdict);

        // 2. Forged waiver with mismatched ruleId -> rejected as MalformedJson!
        string mismatchedWaiverRule = ResealJson(waivedJson, root =>
        {
            JObject row = (JObject)((JArray)root["rules"]!).First(r => r["waiver"] != null && r["waiver"]!.Type == JTokenType.Object);
            ((JObject)row["waiver"]!)["ruleId"] = "KZ-HO-003";
        });
        HandoverVerificationResult mismatchRes = HandoverReceiptVerifier.VerifyForAcceptance(mismatchedWaiverRule, DocGuid, 10, GeneratedUtc.AddHours(1));
        Assert.False(mismatchRes.IsValid);
        Assert.Equal(HandoverVerificationStatus.MalformedJson, mismatchRes.Status);

        // 3. Forged waiver with blank reason -> rejected as MalformedJson!
        string blankReason = ResealJson(waivedJson, root =>
        {
            JObject row = (JObject)((JArray)root["rules"]!).First(r => r["waiver"] != null && r["waiver"]!.Type == JTokenType.Object);
            ((JObject)row["waiver"]!)["reason"] = "   ";
        });
        HandoverVerificationResult blankReasonRes = HandoverReceiptVerifier.VerifyForAcceptance(blankReason, DocGuid, 10, GeneratedUtc.AddHours(1));
        Assert.False(blankReasonRes.IsValid);
        Assert.Equal(HandoverVerificationStatus.MalformedJson, blankReasonRes.Status);

        // 4. Forged waiver with blank approvedBy -> rejected as MalformedJson!
        string blankApprovedBy = ResealJson(waivedJson, root =>
        {
            JObject row = (JObject)((JArray)root["rules"]!).First(r => r["waiver"] != null && r["waiver"]!.Type == JTokenType.Object);
            ((JObject)row["waiver"]!)["approvedBy"] = "";
        });
        HandoverVerificationResult blankApproverRes = HandoverReceiptVerifier.VerifyForAcceptance(blankApprovedBy, DocGuid, 10, GeneratedUtc.AddHours(1));
        Assert.False(blankApproverRes.IsValid);
        Assert.Equal(HandoverVerificationStatus.MalformedJson, blankApproverRes.Status);

        // 5. Duplicate KZ-HO-003 rows (e.g. pass followed by not_applicable) -> rejected as MalformedJson!
        string duplicateKzHo003 = ResealJson(passJson, root =>
        {
            JArray rules = (JArray)root["rules"]!;
            rules.Add(new JObject
            {
                ["ruleId"] = "kz-ho-003",
                ["legacyItemId"] = "handover-heavy-families",
                ["severity"] = "warning",
                ["status"] = "not_applicable",
                ["count"] = 0,
                ["summary"] = "Duplicate",
            });
        });
        HandoverVerificationResult dupRes = HandoverReceiptVerifier.VerifyForAcceptance(duplicateKzHo003, DocGuid, 10, GeneratedUtc.AddHours(1));
        Assert.False(dupRes.IsValid);
        Assert.Equal(HandoverVerificationStatus.MalformedJson, dupRes.Status);

        // 6. KZ-HO-003: pass with exceedingFamilyCount > 0 -> rejected as MalformedJson!
        string exceedingFamilyPass = ResealJson(passJson, root =>
        {
            ((JObject)root["heavyFamilies"]!)["exceedingFamilyCount"] = 1;
        });
        Assert.Equal(
            HandoverVerificationStatus.MalformedJson,
            HandoverReceiptVerifier.VerifyForAcceptance(exceedingFamilyPass, DocGuid, 10, GeneratedUtc.AddHours(1)).Status);

        // 7. KZ-HO-003: pass with measurementFailureCount > 0 -> rejected as MalformedJson!
        string measurementFailurePass = ResealJson(passJson, root =>
        {
            ((JObject)root["heavyFamilies"]!)["measurementFailureCount"] = 2;
        });
        Assert.Equal(
            HandoverVerificationStatus.MalformedJson,
            HandoverReceiptVerifier.VerifyForAcceptance(measurementFailurePass, DocGuid, 10, GeneratedUtc.AddHours(1)).Status);

        // 8. Negative exceedingFamilyCount or measurementFailureCount -> rejected as MalformedJson!
        string negativeCount = ResealJson(passJson, root =>
        {
            ((JObject)root["heavyFamilies"]!)["measurementFailureCount"] = -1;
        });
        Assert.Equal(
            HandoverVerificationStatus.MalformedJson,
            HandoverReceiptVerifier.VerifyForAcceptance(negativeCount, DocGuid, 10, GeneratedUtc.AddHours(1)).Status);

        // 9. KZ-HO-003: pass with a topFamilies entry exceeding per-instance budget -> rejected as MalformedJson!
        string topFamilyOverBudgetPass = ResealJson(passJson, root =>
        {
            JObject firstFam = (JObject)((JArray)((JObject)root["heavyFamilies"]!)["topFamilies"]!)[0];
            firstFam["maxTrianglesPerInstance"] = 1200;
        });
        Assert.Equal(
            HandoverVerificationStatus.MalformedJson,
            HandoverReceiptVerifier.VerifyForAcceptance(topFamilyOverBudgetPass, DocGuid, 10, GeneratedUtc.AddHours(1)).Status);

        // 10. Exact boundary totalModelTriangles == 500,000 passes cleanly!
        string exactBoundaryPass = ResealJson(passJson, root =>
        {
            ((JObject)root["heavyFamilies"]!)["totalModelTriangles"] = 500_000;
        });
        HandoverVerificationResult boundaryRes = HandoverReceiptVerifier.VerifyForAcceptance(exactBoundaryPass, DocGuid, 10, GeneratedUtc.AddHours(1));
        Assert.True(boundaryRes.IsValid, boundaryRes.Reason);
        Assert.Equal(HandoverReceiptVerdict.Pass, boundaryRes.ReceiptVerdict);

        // 11. Waived over-budget KZ-HO-003 with valid matching maintainer waiver passes as PASS_WITH_WAIVERS!
        string overBudgetWaivers = HandoverWaiverFile.Serialize(new[]
        {
            new HandoverWaiverEntry("KZ-HO-003", "Approved curved skylight mesh exception", "Maintainer", GeneratedUtc.AddDays(30), scope: HostModelId),
        });
        ContractorHandoverCheckResult waivedHo3Run = ContractorHandoverCheckRunner.Run(new ContractorHandoverCheckRequest
        {
            ReadinessSnapshot = ContractorHandoverCheckRunnerTests.BuildPassingProjectSnapshot(),
            HeavyFamilySamples = new[]
            {
                new FamilyTriangleSample("Custom_Skylight", "Custom_Skylight", "OST_GenericModel", 1, 2_400),
            },
            Export2DProbe = _ => HandoverExportProbeResult.Pass(HandoverExportProbeKind.Export2DGeoPackage, 1, 20),
            Export3DProbe = _ => HandoverExportProbeResult.Pass(HandoverExportProbeKind.Export3DTiles, 1, 620_000, hostModelTriangleCount: 620_000),
            WaiversJson = overBudgetWaivers,
            Model = new HandoverReceiptModel("model-1", DocGuid, 10, "host"),
            GeneratedUtc = GeneratedUtc,
        });
        Assert.Equal(HandoverReceiptVerdict.PassWithWaivers, waivedHo3Run.Verdict);
        HandoverVerificationResult waivedHo3Verify = HandoverReceiptVerifier.VerifyForAcceptance(
            waivedHo3Run.ReceiptJson,
            DocGuid,
            10,
            GeneratedUtc.AddHours(1));
        Assert.True(waivedHo3Verify.IsValid, waivedHo3Verify.Reason);
        Assert.Equal(HandoverReceiptVerdict.PassWithWaivers, waivedHo3Verify.ReceiptVerdict);
        Assert.Contains("KZ-HO-003", waivedHo3Verify.ActiveWaiverRuleIds);
    }

    [Fact]
    public void CustomVersionReaderAbstractionIntegratesWithVerifyJsonAgainstRvtFile()
    {
        HandoverReceipt receipt = BuildCompleteHandoverReceipt(HandoverReceiptVerdict.Pass, DocGuid, 9, waiverExpiry: null);
        IRvtDocumentVersionReader stubReader = new StubVersionReader(new RvtDocumentVersionInfo(DocGuid, 9));

        HandoverVerificationResult result = HandoverReceiptVerifier.VerifyJsonAgainstRvtFile(
            receipt.ToJson(),
            "dummy.rvt",
            verifiedUtc: GeneratedUtc.AddHours(2),
            versionReader: stubReader);

        Assert.True(result.IsValid, result.Reason);
        Assert.Equal(DocGuid, result.DocumentVersionGuid);
        Assert.Equal(9, result.NumberOfSaves);
    }

    private static HandoverReceipt BuildCompleteHandoverReceipt(
        HandoverReceiptVerdict targetVerdict,
        Guid guid,
        int saves,
        DateTime? waiverExpiry)
    {
        bool missingQa = targetVerdict != HandoverReceiptVerdict.Pass;
        string? waiversJson = targetVerdict == HandoverReceiptVerdict.PassWithWaivers && waiverExpiry.HasValue
            ? HandoverWaiverFile.Serialize(new[]
            {
                new HandoverWaiverEntry("KZ-TPL-003", "Waived for acceptance test", "Maintainer", waiverExpiry.Value, scope: HostModelId),
            })
            : null;

        ContractorHandoverCheckResult run = ContractorHandoverCheckRunner.Run(new ContractorHandoverCheckRequest
        {
            ReadinessSnapshot = ContractorHandoverCheckRunnerTests.BuildPassingProjectSnapshot(missingQaSchedule: missingQa),
            HeavyFamilySamples = new[]
            {
                new FamilyTriangleSample("KNZ_COL_Rect", "KNZ_COL_Rect", "OST_Columns", 4, 12),
            },
            Export2DProbe = _ => HandoverExportProbeResult.Pass(HandoverExportProbeKind.Export2DGeoPackage, 1, 20),
            Export3DProbe = _ => HandoverExportProbeResult.Pass(HandoverExportProbeKind.Export3DTiles, 1, 1000),
            WaiversJson = waiversJson,
            Model = new HandoverReceiptModel("model-1", guid, saves, "host"),
            GeneratedUtc = GeneratedUtc,
        });

        Assert.Equal(targetVerdict, run.Verdict);
        return run.Receipt;
    }

    private static string ResealJson(string originalJson, Action<JObject> mutate)
    {
        using StringReader sr = new(originalJson);
        using JsonTextReader reader = new(sr) { DateParseHandling = DateParseHandling.None };
        JObject root = JObject.Load(reader);
        root.Remove("sha256");
        mutate(root);
        string canonical = CanonicalJsonHelper.Serialize(root);
        root["sha256"] = Sha256Helper.Hex(canonical);
        return root.ToString(Formatting.None);
    }

    private sealed class StubVersionReader : IRvtDocumentVersionReader
    {
        private readonly RvtDocumentVersionInfo _info;

        public StubVersionReader(RvtDocumentVersionInfo info) => _info = info;

        public RvtDocumentVersionReadResult TryRead(string rvtPath) => RvtDocumentVersionReadResult.Ok(_info);
    }
}
