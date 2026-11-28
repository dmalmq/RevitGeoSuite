using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using RevitGeoSuite.FloorPlanExport.Core.Standards;
using Xunit;

namespace RevitGeoSuite.FloorPlanExport.Core.Tests.Standards;

public sealed class HeavyFamilyBudgetTests
{
    private static readonly DateTime FixedUtc = new(2026, 6, 1, 10, 0, 0, DateTimeKind.Utc);
    private static readonly Guid DocVersion = new("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");

    [Fact]
    public void RanksTop10DeterministicallyWithExactTieBreaking()
    {
        List<FamilyTriangleSample> samples = new();

        // Add 14 families, including exact total-triangle ties to verify deterministic tie-breaking.
        samples.Add(new FamilyTriangleSample("Fam_Tie_B", "Fam_Tie_B", "OST_GenericModel", instanceCount: 10, trianglesPerInstance: 500)); // 5000
        samples.Add(new FamilyTriangleSample("Fam_Tie_A", "Fam_Tie_A", "OST_GenericModel", instanceCount: 10, trianglesPerInstance: 500)); // 5000 (beats B by name)
        samples.Add(new FamilyTriangleSample("Fam_Tie_HigherPerInst", "Fam_Tie_HigherPerInst", "OST_GenericModel", instanceCount: 5, trianglesPerInstance: 1000)); // 5000 (beats A/B by tris/inst)
        samples.Add(new FamilyTriangleSample("Vendor_Heavy_Escalator", "Vendor_Heavy_Escalator", "OST_SpecialityEquipment", instanceCount: 4, trianglesPerInstance: 25000)); // 100000 (#1)
        samples.Add(new FamilyTriangleSample("Vendor_Heavy_Gate", "Vendor_Heavy_Gate", "OST_SpecialityEquipment", instanceCount: 20, trianglesPerInstance: 2000)); // 40000 (#2)

        for (int i = 1; i <= 9; i++)
        {
            samples.Add(new FamilyTriangleSample($"KNZ_ITEM_{i:00}", $"KNZ_ITEM_{i:00}", "OST_Furniture", instanceCount: 2, trianglesPerInstance: 100 * i));
        }

        // Duplicate sample for Vendor_Heavy_Gate should aggregate cleanly (+10 instances, +20000 tris -> 60000 total).
        samples.Add(new FamilyTriangleSample("Vendor_Heavy_Gate", "Vendor_Heavy_Gate", "OST_SpecialityEquipment", instanceCount: 10, trianglesPerInstance: 2000));

        HeavyFamilyBreakdown breakdown = HeavyFamilyBudgetAnalyzer.Analyze(samples);

        Assert.Equal(14, breakdown.TotalFamilyCount);
        Assert.Equal(10, breakdown.TopFamilies.Count);
        Assert.Equal(1, breakdown.TopFamilies[0].Rank);
        Assert.Equal("family-1", breakdown.TopFamilies[0].FamilyName);
        Assert.Equal("Vendor_Heavy_Escalator", breakdown.TopFamilies[0].LocalDisplayName);
        Assert.Equal(100_000, breakdown.TopFamilies[0].TotalTriangles);
        Assert.True(breakdown.TopFamilies[0].ExceedsPerInstanceBudget);

        Assert.Equal(2, breakdown.TopFamilies[1].Rank);
        Assert.Equal("family-2", breakdown.TopFamilies[1].FamilyName);
        Assert.Equal("Vendor_Heavy_Gate", breakdown.TopFamilies[1].LocalDisplayName);
        Assert.Equal(30, breakdown.TopFamilies[1].InstanceCount);
        Assert.Equal(60_000, breakdown.TopFamilies[1].TotalTriangles);

        // Tie-break at 5,000 total triangles: HigherPerInst (1000/inst) -> Fam_Tie_A -> Fam_Tie_B.
        Assert.Equal("Fam_Tie_HigherPerInst", breakdown.TopFamilies[2].LocalDisplayName);
        Assert.Equal("Fam_Tie_A", breakdown.TopFamilies[3].LocalDisplayName);
        Assert.Equal("Fam_Tie_B", breakdown.TopFamilies[4].LocalDisplayName);

        // Percentages match TotalModelTriangles.
        double expectedPct0 = Math.Round((100.0 * 100_000) / breakdown.TotalModelTriangles, 2, MidpointRounding.AwayFromZero);
        Assert.Equal(expectedPct0, breakdown.TopFamilies[0].PercentOfTotalBudget);
        Assert.True(breakdown.TopFamiliesTriangleSharePercent > 90.0);
        Assert.True(breakdown.TopFamiliesTriangleSharePercent <= 100.0);

        // Reversed input order produces identical output.
        samples.Reverse();
        HeavyFamilyBreakdown reversed = HeavyFamilyBudgetAnalyzer.Analyze(samples);
        Assert.Equal(
            breakdown.TopFamilies.Select(f => $"{f.Rank}:{f.FamilyName}:{f.LocalDisplayName}:{f.TotalTriangles}"),
            reversed.TopFamilies.Select(f => $"{f.Rank}:{f.FamilyName}:{f.LocalDisplayName}:{f.TotalTriangles}"));
    }

    [Fact]
    public void PeakInstanceTrianglesTriggersBudgetViolationEvenWhenAverageIsUnderBudget()
    {
        // 99 light instances (100 tris) + 1 heavy type instance (50,000 tris) => avg 599 <= 600, max 50,000 > 600!
        FamilyTriangleSample sample = new(
            familyName: "Mixed_Family",
            familyId: "Mixed_Family",
            categoryName: "OST_GenericModel",
            instanceCount: 100,
            trianglesPerInstance: 599,
            totalTriangles: 59_900,
            maxTrianglesPerInstance: 50_000);

        HeavyFamilyBreakdown breakdown = HeavyFamilyBudgetAnalyzer.Analyze(new[] { sample });

        Assert.Single(breakdown.TopFamilies);
        Assert.Equal(50_000, breakdown.TopFamilies[0].MaxTrianglesPerInstance);
        Assert.True(breakdown.TopFamilies[0].ExceedsPerInstanceBudget);
        Assert.Equal(1, breakdown.ExceedingFamilyCount);
        Assert.True(breakdown.HasAnyBudgetViolation);
    }

    [Fact]
    public void EmptyOrZeroTriangleInputProducesCleanZeroBreakdown()
    {
        HeavyFamilyBreakdown breakdown = HeavyFamilyBudgetAnalyzer.Analyze(new[]
        {
            new FamilyTriangleSample("ZeroInst", null, "OST_GenericModel", 0, 100),
            new FamilyTriangleSample("ZeroTri", null, "OST_GenericModel", 5, 0),
        });

        Assert.Equal(0, breakdown.TotalModelTriangles);
        Assert.Equal(0, breakdown.TotalFamilyCount);
        Assert.Empty(breakdown.TopFamilies);
        Assert.Equal(0d, breakdown.TopFamiliesTriangleSharePercent);
        Assert.False(breakdown.HasAnyBudgetViolation);
    }

    [Fact]
    public void ShareableReceiptAnonymizesCustomStationAndUserFamilyNamesWhilePreservingStarterKitKnzIds()
    {
        FamilyTriangleSample[] samples =
        {
            new(@"C:\Users\alice\TokyoStation_35.6812,139.7671_Bench_alice@corp.example", null, "OST_Furniture", 4, 1500),
            new("渋谷駅_改札機", null, "OST_SpecialityEquipment", 6, 900),
            new("Tanaka_bench", null, "OST_Furniture", 3, 800),
            new("KNZ_CIRC_Escalator", "KNZ_CIRC_Escalator", "OST_SpecialityEquipment", 2, 420, triangleBudgetPerInstance: 600),
        };

        HeavyFamilyBreakdown breakdown = HeavyFamilyBudgetAnalyzer.Analyze(samples);

        HandoverReceipt receipt = new(
            kitVersion: "1.0.0",
            standardVersion: 3,
            kanizuRevitVersion: "2.1.3",
            generatedUtc: FixedUtc,
            mode: "project",
            profile: "contractor",
            verdict: HandoverReceiptVerdict.Pass,
            scorePercent: 100,
            model: new HandoverReceiptModel("model-1", DocVersion, 7, "host"),
            rules: new[]
            {
                new HandoverRuleRow("KZ-HO-003", "handover-heavy-families", HandoverRuleSeverity.Warning, HandoverRuleStatus.Pass, 0, "OK"),
            },
            heavyFamilies: breakdown);

        string json = receipt.ToJson();
        string html = HandoverReceiptHtmlRenderer.Render(receipt);

        // Privacy assertions: zero local paths, emails, coordinates, station names, or usernames leaked in shareable receipt!
        foreach (string forbidden in new[] { @"C:\Users", "alice", "corp.example", "35.6812", "139.7671", "TokyoStation", "渋谷駅", "Tanaka" })
        {
            Assert.DoesNotContain(forbidden, json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(forbidden, html, StringComparison.OrdinalIgnoreCase);
        }

        // Known Starter Kit KNZ_* family ID is preserved verbatim; custom families use opaque family-N tokens.
        Assert.Contains("KNZ_CIRC_Escalator", json, StringComparison.Ordinal);
        Assert.Contains("KNZ_CIRC_Escalator", html, StringComparison.Ordinal);
        Assert.Contains("family-1", json, StringComparison.Ordinal);
        Assert.Contains("family-2", json, StringComparison.Ordinal);
        Assert.Contains("family-3", json, StringComparison.Ordinal);
        Assert.Contains("Top-10 Heaviest Families (3D Budget)", html, StringComparison.Ordinal);
        Assert.Contains("3D ポリゴン上位 10 ファミリ", html, StringComparison.Ordinal);

        // LocalDisplayName retains the real local name for contractor Revit dialog guidance!
        Assert.Contains(breakdown.TopFamilies, f => f.LocalDisplayName == "渋谷駅_改札機");
        Assert.Contains(breakdown.TopFamilies, f => f.LocalDisplayName == "Tanaka_bench");

        // JSON schema & SHA-256 verification succeeds with heavyFamilies included.
        JObject root = JObject.Parse(json);
        Assert.NotNull(root["heavyFamilies"]);
        Assert.Equal(4, ((JArray)root["heavyFamilies"]!["topFamilies"]!).Count);
        Assert.True(HandoverReceiptVerifier.Verify(json, DocVersion, 7).IsValid);
    }

    [Fact]
    public void HtmlRendererEscapesMaliciousCategoryAndAnonymizesMaliciousCustomFamilyName()
    {
        HeavyFamilyBreakdown breakdown = HeavyFamilyBudgetAnalyzer.Analyze(new[]
        {
            new FamilyTriangleSample("<script>alert('xss')</script>Bench", null, "<b>Furniture & Chairs</b>", 1, 900),
        });

        HandoverReceipt receipt = new(
            kitVersion: "1.0.0",
            standardVersion: 3,
            kanizuRevitVersion: "2.1.3",
            generatedUtc: FixedUtc,
            mode: "project",
            profile: "contractor",
            verdict: HandoverReceiptVerdict.Pass,
            scorePercent: 100,
            model: new HandoverReceiptModel("model-1", DocVersion, 3, "host"),
            rules: Array.Empty<HandoverRuleRow>(),
            heavyFamilies: breakdown);

        string html = HandoverReceiptHtmlRenderer.Render(receipt);
        Assert.DoesNotContain("<script>", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<b>Furniture", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("&lt;b&gt;Furniture &amp; Chairs", html, StringComparison.Ordinal);
        Assert.Contains("family-1", html, StringComparison.Ordinal);
    }

    [Fact]
    public void CustomKnzPrefixedFamilyNotInStarterKitAllowlistIsAnonymized()
    {
        FamilyTriangleSample[] samples =
        {
            new("KNZ_TokyoStation_Gate", "KNZ_TokyoStation_Gate", "OST_SpecialityEquipment", 5, 800),
            new("KNZ_TOKYO_GATE", "KNZ_TOKYO_GATE", "OST_SpecialityEquipment", 3, 700),
            new("KNZ_CIRC_Escalator", "KNZ_CIRC_Escalator", "OST_SpecialityEquipment", 2, 420),
        };

        HeavyFamilyBreakdown breakdown = HeavyFamilyBudgetAnalyzer.Analyze(samples);
        HandoverReceipt receipt = new(
            kitVersion: "1.0.0",
            standardVersion: 3,
            kanizuRevitVersion: "2.1.3",
            generatedUtc: FixedUtc,
            mode: "project",
            profile: "contractor",
            verdict: HandoverReceiptVerdict.Pass,
            scorePercent: 100,
            model: new HandoverReceiptModel("model-1", DocVersion, 7, "host"),
            rules: new[]
            {
                new HandoverRuleRow("KZ-HO-003", "handover-heavy-families", HandoverRuleSeverity.Warning, HandoverRuleStatus.Pass, 0, "OK"),
            },
            heavyFamilies: breakdown);

        string json = receipt.ToJson();
        string html = HandoverReceiptHtmlRenderer.Render(receipt);

        // Allowlisted Starter Kit ID is preserved verbatim.
        Assert.True(HandoverPrivacySanitizer.IsKnownStarterKitFamily("KNZ_CIRC_Escalator"));
        Assert.Contains("KNZ_CIRC_Escalator", json, StringComparison.Ordinal);
        Assert.Contains("KNZ_CIRC_Escalator", html, StringComparison.Ordinal);

        // Contractor-created KNZ_* names NOT in the allowlist MUST be anonymized to family-N!
        Assert.False(HandoverPrivacySanitizer.IsKnownStarterKitFamily("KNZ_TokyoStation_Gate"));
        Assert.False(HandoverPrivacySanitizer.IsKnownStarterKitFamily("KNZ_TOKYO_GATE"));
        Assert.DoesNotContain("KNZ_TokyoStation_Gate", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("KNZ_TOKYO_GATE", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("KNZ_TokyoStation_Gate", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("KNZ_TOKYO_GATE", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("family-1", json, StringComparison.Ordinal);
        Assert.Contains("family-2", json, StringComparison.Ordinal);
        Assert.Equal("KNZ_TokyoStation_Gate", breakdown.TopFamilies[0].LocalDisplayName);
        Assert.Equal("KNZ_TOKYO_GATE", breakdown.TopFamilies[1].LocalDisplayName);
    }
}
