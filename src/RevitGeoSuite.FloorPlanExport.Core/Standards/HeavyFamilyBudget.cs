using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace RevitGeoSuite.FloorPlanExport.Core.Standards;

/// <summary>
/// Privacy sanitizer used for shareable handover receipt strings such as family labels,
/// stripping local drive/UNC/POSIX paths, emails, usernames, and raw coordinate pairs.
/// </summary>
public static class HandoverPrivacySanitizer
{
    private const int MaxFamilyLabelLength = 96;

    private static readonly Regex WindowsPathPattern = new(
        @"[A-Za-z]:\\[^\s""'<>|]+|\\\\[^\s""'<>|]+",
        RegexOptions.CultureInvariant);

    private static readonly Regex UnixUserPathPattern = new(
        @"/(?:Users|home|Volumes|mnt|tmp|var|private|opt)/[^\s""'<>|]+",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static readonly Regex EmailPattern = new(
        @"[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}",
        RegexOptions.CultureInvariant);

    private static readonly Regex CoordinatePairPattern = new(
        @"-?\d{1,3}\.\d{3,}\s*[,/_;\s]\s*-?\d{1,3}\.\d{3,}",
        RegexOptions.CultureInvariant);

    private static readonly Regex WhitespaceCollapse = new(
        @"\s+",
        RegexOptions.CultureInvariant);

    /// <summary>
    /// Sanitizes a family name or identifier for inclusion in a shareable handover receipt.
    /// Preserves clean family names (e.g. <c>KNZ_CIRC_Escalator</c>, <c>j エスカレータ-lightweight</c>)
    /// while stripping local paths, emails, and coordinate pairs.
    /// </summary>
    public static string SanitizeFamilyLabel(string? raw, string fallback)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return fallback;
        }

        string text = raw!.Trim();
        text = WindowsPathPattern.Replace(text, string.Empty);
        text = UnixUserPathPattern.Replace(text, string.Empty);
        text = EmailPattern.Replace(text, string.Empty);
        text = CoordinatePairPattern.Replace(text, string.Empty);

        // Strip any remaining path separators or control characters.
        StringBuilder cleaned = new(text.Length);
        foreach (char ch in text)
        {
            if (char.IsControl(ch) || ch == '\\' || ch == '/' || ch == ':')
            {
                cleaned.Append(' ');
            }
            else
            {
                cleaned.Append(ch);
            }
        }

        string collapsed = WhitespaceCollapse.Replace(cleaned.ToString(), " ").Trim(' ', '_', '-', '.');
        if (collapsed.Length == 0)
        {
            return fallback;
        }

        return collapsed.Length > MaxFamilyLabelLength
            ? collapsed.Substring(0, MaxFamilyLabelLength).TrimEnd()
            : collapsed;
    }

    /// <summary>Sanitizes a Revit category label (e.g. <c>OST_GenericModel</c> or <c>Furniture</c>).</summary>
    public static string SanitizeCategoryLabel(string? raw)
    {
        string sanitized = SanitizeFamilyLabel(raw, "Uncategorized");
        return sanitized.Length > 48 ? sanitized.Substring(0, 48).TrimEnd() : sanitized;
    }
}

/// <summary>Measured 3D triangle sample for one family (or aggregated family symbol group).</summary>
public sealed class FamilyTriangleSample
{
    public FamilyTriangleSample(
        string familyName,
        string? familyId,
        string? categoryName,
        int instanceCount,
        long trianglesPerInstance,
        long? totalTriangles = null,
        int? triangleBudgetPerInstance = null)
    {
        FamilyName = familyName ?? string.Empty;
        FamilyId = familyId ?? string.Empty;
        CategoryName = categoryName ?? string.Empty;
        InstanceCount = Math.Max(0, instanceCount);
        TrianglesPerInstance = Math.Max(0L, trianglesPerInstance);
        TotalTriangles = totalTriangles.HasValue
            ? Math.Max(0L, totalTriangles.Value)
            : checked(InstanceCount * TrianglesPerInstance);
        TriangleBudgetPerInstance = triangleBudgetPerInstance.HasValue && triangleBudgetPerInstance.Value > 0
            ? triangleBudgetPerInstance
            : (int?)null;
    }

    public string FamilyName { get; }

    public string FamilyId { get; }

    public string CategoryName { get; }

    public int InstanceCount { get; }

    public long TrianglesPerInstance { get; }

    public long TotalTriangles { get; }

    public int? TriangleBudgetPerInstance { get; }
}

/// <summary>Budget thresholds and ranking options for <see cref="HeavyFamilyBudgetAnalyzer"/>.</summary>
public sealed class HeavyFamilyBudgetOptions
{
    public const int DefaultTopCount = 10;
    public const long DefaultModelTriangleBudget = 500_000L;
    public const int DefaultPerInstanceTriangleBudget = 600;

    public static HeavyFamilyBudgetOptions Default { get; } = new();

    public int TopCount { get; set; } = DefaultTopCount;

    public long ModelTriangleBudget { get; set; } = DefaultModelTriangleBudget;

    public int PerInstanceTriangleBudget { get; set; } = DefaultPerInstanceTriangleBudget;

    public bool FailOnBudgetExceeded { get; set; }
}

/// <summary>One ranked entry in the Top-10 heaviest families 3D budget breakdown.</summary>
public sealed class HeavyFamilyEntry
{
    public HeavyFamilyEntry(
        int rank,
        string familyName,
        string familyId,
        string categoryName,
        int instanceCount,
        long trianglesPerInstance,
        long totalTriangles,
        double percentOfTotalBudget,
        int? triangleBudgetPerInstance = null,
        bool exceedsPerInstanceBudget = false)
    {
        Rank = Math.Max(1, rank);
        string fallback = $"family-{Rank.ToString(CultureInfo.InvariantCulture)}";
        FamilyName = HandoverPrivacySanitizer.SanitizeFamilyLabel(familyName, fallback);
        FamilyId = HandoverPrivacySanitizer.SanitizeFamilyLabel(
            string.IsNullOrWhiteSpace(familyId) ? FamilyName : familyId,
            fallback);
        CategoryName = HandoverPrivacySanitizer.SanitizeCategoryLabel(categoryName);
        InstanceCount = Math.Max(0, instanceCount);
        TrianglesPerInstance = Math.Max(0L, trianglesPerInstance);
        TotalTriangles = Math.Max(0L, totalTriangles);
        PercentOfTotalBudget = ClampPercent(percentOfTotalBudget);
        TriangleBudgetPerInstance = triangleBudgetPerInstance.HasValue && triangleBudgetPerInstance.Value > 0
            ? triangleBudgetPerInstance
            : (int?)null;
        ExceedsPerInstanceBudget = exceedsPerInstanceBudget;
    }

    public int Rank { get; }

    public string FamilyName { get; }

    public string FamilyId { get; }

    public string CategoryName { get; }

    public int InstanceCount { get; }

    public long TrianglesPerInstance { get; }

    public long TotalTriangles { get; }

    public double PercentOfTotalBudget { get; }

    public int? TriangleBudgetPerInstance { get; }

    public bool ExceedsPerInstanceBudget { get; }

    private static double ClampPercent(double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value) || value < 0d)
        {
            return 0d;
        }

        return Math.Round(Math.Min(100d, value), 2, MidpointRounding.AwayFromZero);
    }
}

/// <summary>Deterministic Top-10 heaviest families 3D triangle budget breakdown.</summary>
public sealed class HeavyFamilyBreakdown
{
    public HeavyFamilyBreakdown(
        long totalModelTriangles,
        int totalFamilyCount,
        int totalInstanceCount,
        long modelTriangleBudget,
        int perInstanceTriangleBudget,
        IReadOnlyList<HeavyFamilyEntry> topFamilies,
        int exceedingFamilyCount = 0)
    {
        TotalModelTriangles = Math.Max(0L, totalModelTriangles);
        TotalFamilyCount = Math.Max(0, totalFamilyCount);
        TotalInstanceCount = Math.Max(0, totalInstanceCount);
        ModelTriangleBudget = Math.Max(1L, modelTriangleBudget);
        PerInstanceTriangleBudget = Math.Max(1, perInstanceTriangleBudget);
        TopFamilies = Array.AsReadOnly((topFamilies ?? Array.Empty<HeavyFamilyEntry>()).Where(f => f != null).ToArray());

        long topTotal = TopFamilies.Sum(f => f.TotalTriangles);
        TopFamiliesTriangleSharePercent = TotalModelTriangles > 0
            ? Math.Round(Math.Min(100d, (100.0 * topTotal) / TotalModelTriangles), 2, MidpointRounding.AwayFromZero)
            : 0d;

        ExceedingFamilyCount = Math.Max(
            exceedingFamilyCount,
            TopFamilies.Count(f => f.ExceedsPerInstanceBudget));
    }

    public long TotalModelTriangles { get; }

    public int TotalFamilyCount { get; }

    public int TotalInstanceCount { get; }

    public long ModelTriangleBudget { get; }

    public int PerInstanceTriangleBudget { get; }

    public IReadOnlyList<HeavyFamilyEntry> TopFamilies { get; }

    public double TopFamiliesTriangleSharePercent { get; }

    public bool ExceedsModelBudget => TotalModelTriangles > ModelTriangleBudget;

    public int ExceedingFamilyCount { get; }

    public bool HasAnyBudgetViolation => ExceedsModelBudget || ExceedingFamilyCount > 0;
}

/// <summary>
/// Aggregates placed family triangle samples and produces a deterministic, tie-broken
/// Top-10 heaviest families 3D budget breakdown for handover receipts.
/// </summary>
public static class HeavyFamilyBudgetAnalyzer
{
    public static HeavyFamilyBreakdown Analyze(
        IEnumerable<FamilyTriangleSample>? samples,
        HeavyFamilyBudgetOptions? options = null,
        long? totalModelTrianglesOverride = null)
    {
        HeavyFamilyBudgetOptions effective = options ?? HeavyFamilyBudgetOptions.Default;
        int topCount = Math.Max(1, effective.TopCount);
        long modelBudget = Math.Max(1L, effective.ModelTriangleBudget);
        int perInstanceBudget = Math.Max(1, effective.PerInstanceTriangleBudget);

        Dictionary<string, AggregatedFamily> aggregated = new(StringComparer.Ordinal);
        int fallbackSeq = 0;

        foreach (FamilyTriangleSample sample in samples ?? Array.Empty<FamilyTriangleSample>())
        {
            if (sample is null || sample.InstanceCount <= 0)
            {
                continue;
            }

            fallbackSeq++;
            string fallback = $"family-{fallbackSeq.ToString(CultureInfo.InvariantCulture)}";
            string cleanName = HandoverPrivacySanitizer.SanitizeFamilyLabel(sample.FamilyName, fallback);
            string cleanId = HandoverPrivacySanitizer.SanitizeFamilyLabel(
                string.IsNullOrWhiteSpace(sample.FamilyId) ? cleanName : sample.FamilyId,
                cleanName);
            string cleanCategory = HandoverPrivacySanitizer.SanitizeCategoryLabel(sample.CategoryName);

            string key = $"{cleanName}\u001F{cleanId}\u001F{cleanCategory}";
            if (!aggregated.TryGetValue(key, out AggregatedFamily? bucket))
            {
                bucket = new AggregatedFamily(cleanName, cleanId, cleanCategory, sample.TriangleBudgetPerInstance);
                aggregated[key] = bucket;
            }

            bucket.InstanceCount = checked(bucket.InstanceCount + sample.InstanceCount);
            bucket.TotalTriangles = checked(bucket.TotalTriangles + sample.TotalTriangles);
            if (sample.TriangleBudgetPerInstance.HasValue)
            {
                bucket.BudgetOverride = bucket.BudgetOverride.HasValue
                    ? Math.Min(bucket.BudgetOverride.Value, sample.TriangleBudgetPerInstance.Value)
                    : sample.TriangleBudgetPerInstance.Value;
            }
        }

        List<AggregatedFamily> measured = aggregated.Values
            .Where(item => item.InstanceCount > 0 && item.TotalTriangles > 0)
            .ToList();

        long sumFamilyTriangles = measured.Sum(item => item.TotalTriangles);
        long totalModelTriangles = totalModelTrianglesOverride.HasValue
            ? Math.Max(sumFamilyTriangles, Math.Max(0L, totalModelTrianglesOverride.Value))
            : sumFamilyTriangles;
        int totalInstances = measured.Sum(item => item.InstanceCount);

        List<AggregatedFamily> ordered = measured
            .OrderByDescending(item => item.TotalTriangles)
            .ThenByDescending(item => item.TrianglesPerInstance)
            .ThenByDescending(item => item.InstanceCount)
            .ThenBy(item => item.FamilyName, StringComparer.Ordinal)
            .ThenBy(item => item.FamilyId, StringComparer.Ordinal)
            .ThenBy(item => item.CategoryName, StringComparer.Ordinal)
            .ToList();

        int exceedingCount = 0;
        foreach (AggregatedFamily item in ordered)
        {
            int effectiveLimit = item.BudgetOverride ?? perInstanceBudget;
            if (item.TrianglesPerInstance > effectiveLimit)
            {
                exceedingCount++;
            }
        }

        List<HeavyFamilyEntry> topEntries = new();
        for (int i = 0; i < ordered.Count && i < topCount; i++)
        {
            AggregatedFamily item = ordered[i];
            int effectiveLimit = item.BudgetOverride ?? perInstanceBudget;
            long trisPerInstance = item.TrianglesPerInstance;
            double percent = totalModelTriangles > 0
                ? (100.0 * item.TotalTriangles) / totalModelTriangles
                : 0d;

            topEntries.Add(new HeavyFamilyEntry(
                rank: i + 1,
                familyName: item.FamilyName,
                familyId: item.FamilyId,
                categoryName: item.CategoryName,
                instanceCount: item.InstanceCount,
                trianglesPerInstance: trisPerInstance,
                totalTriangles: item.TotalTriangles,
                percentOfTotalBudget: percent,
                triangleBudgetPerInstance: effectiveLimit,
                exceedsPerInstanceBudget: trisPerInstance > effectiveLimit));
        }

        return new HeavyFamilyBreakdown(
            totalModelTriangles: totalModelTriangles,
            totalFamilyCount: measured.Count,
            totalInstanceCount: totalInstances,
            modelTriangleBudget: modelBudget,
            perInstanceTriangleBudget: perInstanceBudget,
            topFamilies: topEntries,
            exceedingFamilyCount: exceedingCount);
    }

    private sealed class AggregatedFamily
    {
        public AggregatedFamily(string familyName, string familyId, string categoryName, int? budgetOverride)
        {
            FamilyName = familyName;
            FamilyId = familyId;
            CategoryName = categoryName;
            BudgetOverride = budgetOverride;
        }

        public string FamilyName { get; }

        public string FamilyId { get; }

        public string CategoryName { get; }

        public int InstanceCount { get; set; }

        public long TotalTriangles { get; set; }

        public int? BudgetOverride { get; set; }

        public long TrianglesPerInstance => InstanceCount > 0
            ? (long)Math.Round((double)TotalTriangles / InstanceCount, MidpointRounding.AwayFromZero)
            : 0L;
    }
}
