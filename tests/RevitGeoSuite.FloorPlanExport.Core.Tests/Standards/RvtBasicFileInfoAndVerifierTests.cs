using System;
using System.IO;
using Newtonsoft.Json.Linq;
using RevitGeoSuite.FloorPlanExport.Core.Standards;
using Xunit;

namespace RevitGeoSuite.FloorPlanExport.Core.Tests.Standards;

public sealed class RvtBasicFileInfoAndVerifierTests
{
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

            // 1. PASS receipt matches .rvt
            HandoverReceipt passReceipt = BuildReceipt(HandoverReceiptVerdict.Pass, DocGuid, 25, waiverExpiry: null);
            string passJsonPath = Path.Combine(tempDir, "pass.json");
            File.WriteAllText(passJsonPath, passReceipt.ToJson());

            HandoverVerificationResult passResult = HandoverReceiptVerifier.VerifyFile(passJsonPath, rvtPath, GeneratedUtc.AddDays(1));
            Assert.True(passResult.IsValid);
            Assert.Equal(HandoverVerificationStatus.Valid, passResult.Status);
            Assert.Equal(HandoverReceiptVerdict.Pass, passResult.ReceiptVerdict);

            // 2. PASS_WITH_WAIVERS before expiry -> Valid; AFTER expiry -> WaiverExpiredAtVerification!
            DateTime waiverExpiry = GeneratedUtc.AddDays(10);
            HandoverReceipt waivedReceipt = BuildReceipt(HandoverReceiptVerdict.PassWithWaivers, DocGuid, 25, waiverExpiry);
            string waivedJsonPath = Path.Combine(tempDir, "waived.json");
            File.WriteAllText(waivedJsonPath, waivedReceipt.ToJson());

            HandoverVerificationResult beforeExpiry = HandoverReceiptVerifier.VerifyFile(waivedJsonPath, rvtPath, GeneratedUtc.AddDays(5));
            Assert.True(beforeExpiry.IsValid);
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
            HandoverReceipt failReceipt = BuildReceipt(HandoverReceiptVerdict.Fail, DocGuid, 25, waiverExpiry: null);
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
    public void CustomVersionReaderAbstractionIntegratesWithVerifyJsonAgainstRvtFile()
    {
        HandoverReceipt receipt = BuildReceipt(HandoverReceiptVerdict.Pass, DocGuid, 9, waiverExpiry: null);
        IRvtDocumentVersionReader stubReader = new StubVersionReader(new RvtDocumentVersionInfo(DocGuid, 9));

        HandoverVerificationResult result = HandoverReceiptVerifier.VerifyJsonAgainstRvtFile(
            receipt.ToJson(),
            "dummy.rvt",
            verifiedUtc: GeneratedUtc.AddHours(2),
            versionReader: stubReader);

        Assert.True(result.IsValid);
        Assert.Equal(DocGuid, result.DocumentVersionGuid);
        Assert.Equal(9, result.NumberOfSaves);
    }

    private static HandoverReceipt BuildReceipt(
        HandoverReceiptVerdict verdict,
        Guid guid,
        int saves,
        DateTime? waiverExpiry)
    {
        HandoverRuleRow row = verdict switch
        {
            HandoverReceiptVerdict.Pass => new HandoverRuleRow("KZ-PARAM-001", "standard-version", HandoverRuleSeverity.Error, HandoverRuleStatus.Pass, 0, "OK"),
            HandoverReceiptVerdict.PassWithWaivers => new HandoverRuleRow(
                "KZ-TPL-003",
                "qa-schedule-floors",
                HandoverRuleSeverity.Error,
                HandoverRuleStatus.Fail,
                1,
                "Missing QA schedule.",
                new HandoverWaiver("KZ-TPL-003", "Waived", "Maintainer", waiverExpiry)),
            _ => new HandoverRuleRow("KZ-TPL-003", "qa-schedule-floors", HandoverRuleSeverity.Error, HandoverRuleStatus.Fail, 1, "Missing QA schedule."),
        };

        return new HandoverReceipt(
            kitVersion: "1.0.0",
            standardVersion: 3,
            kanizuRevitVersion: "2.1.3",
            generatedUtc: GeneratedUtc,
            mode: "project",
            profile: "contractor",
            verdict: verdict,
            scorePercent: verdict == HandoverReceiptVerdict.Pass ? 100 : 80,
            model: new HandoverReceiptModel("model-1", guid, saves, "host"),
            rules: new[] { row });
    }

    private sealed class StubVersionReader : IRvtDocumentVersionReader
    {
        private readonly RvtDocumentVersionInfo _info;

        public StubVersionReader(RvtDocumentVersionInfo info) => _info = info;

        public RvtDocumentVersionReadResult TryRead(string rvtPath) => RvtDocumentVersionReadResult.Ok(_info);
    }
}
