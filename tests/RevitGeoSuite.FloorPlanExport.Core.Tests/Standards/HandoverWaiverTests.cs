using System;
using System.IO;
using System.Linq;
using RevitGeoSuite.FloorPlanExport.Core.Standards;
using Xunit;

namespace RevitGeoSuite.FloorPlanExport.Core.Tests.Standards;

public sealed class HandoverWaiverTests
{
    private static readonly DateTime NowUtc = new(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void LoadValidWaiversJsonRoundTripsAndParsesUtcExpiry()
    {
        HandoverWaiverEntry[] entries =
        {
            new("KZ-TPL-003", "Legacy schedule layout", "Kanizu Maintainer", new DateTime(2026, 12, 31, 23, 59, 59, DateTimeKind.Utc), "model-1"),
            new("KZ-HO-003", "Phase 2 family swap", "Lead QA", new DateTime(2026, 9, 15, 0, 0, 0, DateTimeKind.Utc), "*"),
        };

        string json = HandoverWaiverFile.Serialize(entries);
        HandoverWaiverLoadResult loaded = HandoverWaiverFile.Load(json);

        Assert.True(loaded.SchemaValid);
        Assert.Empty(loaded.Issues);
        Assert.Equal(2, loaded.Entries.Count);
        Assert.Equal("KZ-TPL-003", loaded.Entries[0].RuleId);
        Assert.Equal("model-1", loaded.Entries[0].Scope);
        Assert.Equal("Kanizu Maintainer", loaded.Entries[0].ApprovedBy);
        Assert.True(loaded.Entries[0].IsActive(NowUtc));
    }

    [Fact]
    public void LoadAcceptsDateOnlyAndOffsetIso8601AndRejectsAmbiguousLocalTimestamp()
    {
        string json = @"{
          ""schema"": ""kanizu.handover-waivers"",
          ""version"": 1,
          ""waivers"": [
            { ""ruleId"": ""KZ-TPL-003"", ""reason"": ""Date only"", ""approvedBy"": ""PM"", ""expiresUtc"": ""2026-06-01"" },
            { ""ruleId"": ""KZ-FLOOR-003"", ""reason"": ""Offset"", ""approver"": ""PM"", ""target"": ""host"", ""expiresUtc"": ""2026-06-02T09:00:00+09:00"" },
            { ""ruleId"": ""KZ-HO-003"", ""reason"": ""Missing timezone"", ""approvedBy"": ""PM"", ""expiresUtc"": ""2026-06-15T12:00:00"" }
          ]
        }";

        HandoverWaiverLoadResult loaded = HandoverWaiverFile.Load(json);
        Assert.True(loaded.SchemaValid);
        Assert.Equal(2, loaded.Entries.Count);
        Assert.Equal(new DateTime(2026, 6, 1, 23, 59, 59, DateTimeKind.Utc), loaded.Entries[0].ExpiresUtc);
        Assert.Equal(new DateTime(2026, 6, 2, 0, 0, 0, DateTimeKind.Utc), loaded.Entries[1].ExpiresUtc);
        Assert.Equal("host", loaded.Entries[1].Scope);

        HandoverWaiverIssue malformed = Assert.Single(loaded.Issues);
        Assert.Equal("KZ-HO-003", malformed.RuleId);
        Assert.Equal(HandoverWaiverRejectionReason.MalformedEntry, malformed.Reason);
    }

    [Fact]
    public void LoadRejectsInvalidSchemaDuplicateKeysUnknownRuleAndMissingFields()
    {
        HandoverWaiverLoadResult wrongSchema = HandoverWaiverFile.Load(@"{""schema"":""other"",""version"":1,""waivers"":[]}");
        Assert.False(wrongSchema.SchemaValid);
        Assert.Single(wrongSchema.Issues);

        HandoverWaiverLoadResult wrongVersion = HandoverWaiverFile.Load(@"{""schema"":""kanizu.handover-waivers"",""version"":2,""waivers"":[]}");
        Assert.False(wrongVersion.SchemaValid);

        HandoverWaiverLoadResult duplicateKeys = HandoverWaiverFile.Load(@"{""schema"":""kanizu.handover-waivers"",""schema"":""kanizu.handover-waivers"",""version"":1,""waivers"":[]}");
        Assert.False(duplicateKeys.SchemaValid);

        string mixedJson = @"{
          ""schema"": ""kanizu.handover-waivers"",
          ""version"": 1,
          ""waivers"": [
            { ""ruleId"": ""KZ-FAKE-999"", ""reason"": ""Unknown"", ""approvedBy"": ""PM"", ""expiresUtc"": ""2026-12-31Z"" },
            { ""ruleId"": ""KZ-TPL-003"", ""reason"": """", ""approvedBy"": ""PM"", ""expiresUtc"": ""2026-12-31"" },
            ""not-an-object""
          ]
        }";
        HandoverWaiverLoadResult mixed = HandoverWaiverFile.Load(mixedJson);
        Assert.True(mixed.SchemaValid);
        Assert.Empty(mixed.Entries);
        Assert.Equal(3, mixed.Issues.Count);
        Assert.Contains(mixed.Issues, i => i.Reason == HandoverWaiverRejectionReason.UnknownRuleId);
        Assert.Equal(2, mixed.Issues.Count(i => i.Reason == HandoverWaiverRejectionReason.MalformedEntry));
    }

    [Theory]
    [InlineData("KZ-PARAM-002")]
    [InlineData("KZ-VIEW-004")]
    [InlineData("KZ-ELEM-005")]
    [InlineData("KZ-FED-001")]
    [InlineData("KZ-FED-002")]
    [InlineData("KZ-FED-009")]
    [InlineData("KZ-HO-001")]
    [InlineData("KZ-HO-002")]
    public void NonWaivableRulesNeverWaiveAndSurfaceIssue(string nonWaivableRuleId)
    {
        Assert.False(HandoverWaiverEvaluator.IsWaivable(nonWaivableRuleId));

        HandoverRuleRow[] rows =
        {
            new(nonWaivableRuleId, string.Empty, HandoverRuleSeverity.Error, HandoverRuleStatus.Fail, 1, "Failed"),
        };
        HandoverWaiverEntry[] waivers =
        {
            new(nonWaivableRuleId, "Attempt to waive mandatory rule", "Maintainer", NowUtc.AddDays(30)),
        };

        HandoverWaiverEvaluationResult eval = HandoverWaiverEvaluator.Evaluate(
            rows,
            NowUtc,
            hasRunMandatoryChecks: true,
            waiverEntries: waivers);

        Assert.Equal(HandoverReceiptVerdict.Fail, eval.Verdict);
        Assert.Equal(0, eval.AppliedWaiverCount);
        Assert.Equal(1, eval.UnwaivedFailureCount);
        Assert.Null(eval.EvaluatedRows[0].Waiver);
        HandoverWaiverIssue issue = Assert.Single(eval.Issues);
        Assert.Equal(nonWaivableRuleId, issue.RuleId);
        Assert.Equal(HandoverWaiverRejectionReason.NonWaivableRule, issue.Reason);
    }

    [Fact]
    public void VerdictTransitionsAcrossPassPassWithWaiversAndFail()
    {
        HandoverRuleRow passing = new("KZ-PARAM-001", "standard-version", HandoverRuleSeverity.Error, HandoverRuleStatus.Pass, 0, "OK");
        HandoverRuleRow failing = new("KZ-TPL-003", "qa-schedule-floors", HandoverRuleSeverity.Error, HandoverRuleStatus.Fail, 1, "Missing");

        // 0 fails, 0 waivers -> PASS
        HandoverWaiverEvaluationResult pass = HandoverWaiverEvaluator.Evaluate(
            new[] { passing },
            NowUtc,
            hasRunMandatoryChecks: true);
        Assert.Equal(HandoverReceiptVerdict.Pass, pass.Verdict);
        Assert.Equal(0, pass.AppliedWaiverCount);

        // 1 fail + active valid waiver -> PASS_WITH_WAIVERS
        HandoverWaiverEntry active = new("KZ-TPL-003", "Accepted", "Maintainer", NowUtc.AddDays(10), scope: "model-1");
        HandoverWaiverEvaluationResult passWithWaivers = HandoverWaiverEvaluator.Evaluate(
            new[] { passing, failing },
            NowUtc,
            hasRunMandatoryChecks: true,
            waiverEntries: new[] { active },
            targetScopes: new[] { "model-1", "host" });
        Assert.Equal(HandoverReceiptVerdict.PassWithWaivers, passWithWaivers.Verdict);
        Assert.Equal(1, passWithWaivers.AppliedWaiverCount);
        Assert.NotNull(passWithWaivers.EvaluatedRows[1].Waiver);

        // Scope mismatch -> FAIL
        HandoverWaiverEvaluationResult wrongScope = HandoverWaiverEvaluator.Evaluate(
            new[] { passing, failing },
            NowUtc,
            hasRunMandatoryChecks: true,
            waiverEntries: new[] { active },
            targetScopes: new[] { "model-2" });
        Assert.Equal(HandoverReceiptVerdict.Fail, wrongScope.Verdict);
        Assert.Contains(wrongScope.Issues, i => i.Reason == HandoverWaiverRejectionReason.ScopeMismatch);

        // Expired waiver -> FAIL
        HandoverWaiverEntry expired = new("KZ-TPL-003", "Expired", "Maintainer", NowUtc.AddSeconds(-1));
        HandoverWaiverEvaluationResult expiredEval = HandoverWaiverEvaluator.Evaluate(
            new[] { passing, failing },
            NowUtc,
            hasRunMandatoryChecks: true,
            waiverEntries: new[] { expired });
        Assert.Equal(HandoverReceiptVerdict.Fail, expiredEval.Verdict);
        Assert.Contains(expiredEval.Issues, i => i.Reason == HandoverWaiverRejectionReason.Expired);

        // Mandatory checks not run -> FAIL even with active waiver
        HandoverWaiverEvaluationResult unrunEval = HandoverWaiverEvaluator.Evaluate(
            new[] { passing, failing },
            NowUtc,
            hasRunMandatoryChecks: false,
            waiverEntries: new[] { active },
            targetScopes: new[] { "model-1" });
        Assert.Equal(HandoverReceiptVerdict.Fail, unrunEval.Verdict);
        Assert.Equal(0, unrunEval.AppliedWaiverCount);
        Assert.Contains(unrunEval.Issues, i => i.Reason == HandoverWaiverRejectionReason.MandatoryCheckNotRun);
    }

    [Fact]
    public void LoadFileReadsFromDiskAndRejectsMissingFileCleanly()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "kanizu-waiver-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string missingPath = Path.Combine(tempDir, "does-not-exist.json");
            Assert.False(HandoverWaiverFile.LoadFile(missingPath).SchemaValid);

            string filePath = Path.Combine(tempDir, "waivers.json");
            File.WriteAllText(
                filePath,
                HandoverWaiverFile.Serialize(new[]
                {
                    new HandoverWaiverEntry("KZ-HO-003", "Budget waiver", "QA Lead", NowUtc.AddDays(14)),
                }));

            HandoverWaiverLoadResult loaded = HandoverWaiverFile.LoadFile(filePath);
            Assert.True(loaded.SchemaValid);
            Assert.Single(loaded.Entries);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }
}
