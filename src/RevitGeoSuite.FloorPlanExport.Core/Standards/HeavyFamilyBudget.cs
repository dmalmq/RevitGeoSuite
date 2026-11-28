using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
#if !KANIZU_RECEIPT_VERIFIER_STANDALONE
using RevitGeoSuite.FloorPlanExport.Core.StarterKit;
#endif

namespace RevitGeoSuite.FloorPlanExport.Core.Standards;

/// <summary>
/// Privacy sanitizer used for handover receipt strings.
/// In shareable receipts (JSON/HTML), ONLY known Kanizu Starter Kit <c>KNZ_*</c> family IDs are
/// preserved verbatim; all custom, vendor, or station-specific family names are anonymized to
/// deterministic opaque tokens (<c>family-1</c>, <c>family-2</c>, …) while local display names
/// stay strictly in local contractor UI summaries.
/// </summary>
public static class HandoverPrivacySanitizer
{
    private const int MaxFamilyLabelLength = 96;

    private static readonly Lazy<HashSet<string>> KnownStarterKitFamilyIds = new(LoadKnownStarterKitFamilyIds);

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

    private static readonly Regex OpaqueFamilyToken = new(
        @"\Afamily-[1-9][0-9]{0,3}\z",
        RegexOptions.CultureInvariant);

    private static readonly Regex KnownStarterKitPattern = new(
        @"\AKNZ_[A-Z0-9_]{2,60}\z",
        RegexOptions.CultureInvariant);

    /// <summary>
    /// Resolves the privacy-safe shareable receipt label for a family.
    /// Returns the canonical <c>KNZ_*</c> Starter Kit family ID when recognized, or the opaque
    /// fallback token (<c>family-N</c>) for any custom/vendor/station-specific family name so
    /// station names and usernames can never leak into shareable JSON or HTML receipts.
    /// </summary>
    public static string ToShareableFamilyLabel(string? rawName, string? rawId, string opaqueFallback)
    {
        if (TryMatchKnownStarterKitFamily(rawId, out string canonicalId))
        {
            return canonicalId;
        }

        if (TryMatchKnownStarterKitFamily(rawName, out string canonicalName))
        {
            return canonicalName;
        }

        string trimmedName = (rawName ?? string.Empty).Trim();
        if (OpaqueFamilyToken.IsMatch(trimmedName))
        {
            return trimmedName;
        }

        string trimmedId = (rawId ?? string.Empty).Trim();
        if (OpaqueFamilyToken.IsMatch(trimmedId))
        {
            return trimmedId;
        }

        return opaqueFallback;
    }

    public static bool IsKnownStarterKitFamily(string? candidate) =>
        TryMatchKnownStarterKitFamily(candidate, out _);

    private static bool TryMatchKnownStarterKitFamily(string? candidate, out string canonical)
    {
        canonical = string.Empty;
        if (string.IsNullOrWhiteSpace(candidate))
        {
            return false;
        }

        string trimmed = candidate!.Trim();
        HashSet<string> known = KnownStarterKitFamilyIds.Value;
        foreach (string id in known)
        {
            if (string.Equals(id, trimmed, StringComparison.OrdinalIgnoreCase))
            {
                canonical = id;
                return true;
            }
        }

        if (KnownStarterKitPattern.IsMatch(trimmed))
        {
            canonical = trimmed;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Sanitizes a family name for local contractor-only diagnostics (stripping drive/UNC/POSIX paths,
    /// emails, and coordinate pairs while retaining human-readable local names for Revit dialogs).
    /// </summary>
    public static string SanitizeLocalFamilyLabel(string? raw, string fallback)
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

    /// <summary>Backward-compatible alias for <see cref="SanitizeLocalFamilyLabel"/>.</summary>
    public static string SanitizeFamilyLabel(string? raw, string fallback) =>
        SanitizeLocalFamilyLabel(raw, fallback);

    /// <summary>Sanitizes a Revit category label (e.g. <c>OST_GenericModel</c> or <c>Furniture</c>).</summary>
    public static string SanitizeCategoryLabel(string? raw)
    {
        string sanitized = SanitizeLocalFamilyLabel(raw, "Uncategorized");
        return sanitized.Length > 48 ? sanitized.Substring(0, 48).TrimEnd() : sanitized;
    }

    private static HashSet<string> LoadKnownStarterKitFamilyIds()
    {
        HashSet<string> ids = new(StringComparer.OrdinalIgnoreCase);
#if !KANIZU_RECEIPT_VERIFIER_STANDALONE
        try
        {
            StarterKitSpec? spec = StarterKitSpecLoader.LoadEmbedded().Spec;
            if (spec != null)
            {
                foreach (FamilyGeometrySpec family in spec.Families)
                {
                    if (!string.IsNullOrWhiteSpace(family.Id))
                    {
                        ids.Add(family.Id.Trim());
                    }
                }
            }
        }
        catch (Exception)
        {
            // Fallback to KNZ_* pattern matching if embedded spec cannot be loaded.
        }
#endif

        return ids;
    }
}

/// <summary>Measured 3D triangle sample for one family (or placed type/instance group).</summary>
public sealed class FamilyTriangleSample
{
    public FamilyTriangleSample(
        string familyName,
        string? familyId,
        string? categoryName,
        int instanceCount,
        long trianglesPerInstance,
        long? totalTriangles = null,
        int? triangleBudgetPerInstance = null,
        long? maxTrianglesPerInstance = null)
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
        long avgOrSingle = InstanceCount > 0
            ? Math.Max(TrianglesPerInstance, (long)Math.Round((double)TotalTriangles / InstanceCount, MidpointRounding.AwayFromZero))
            : TrianglesPerInstance;
        MaxTrianglesPerInstance = maxTrianglesPerInstance.HasValue
            ? Math.Max(0L, Math.Max(maxTrianglesPerInstance.Value, avgOrSingle))
            : avgOrSingle;
    }

    public string FamilyName { get; }

    public string FamilyId { get; }

    public string CategoryName { get; }

    public int InstanceCount { get; }

    public long TrianglesPerInstance { get; }

    /// <summary>Maximum measured triangle count of any single placed instance/type in this family.</summary>
    public long MaxTrianglesPerInstance { get; }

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

    /// <summary>
    /// Returns a copy whose budgets are clamped to the Kanizu policy ceilings so contractor
    /// configuration may tighten budgets but never loosen them above policy defaults.
    /// </summary>
    public HeavyFamilyBudgetOptions ClampToPolicyCeilings() => new()
    {
        TopCount = Math.Max(1, Math.Min(TopCount, DefaultTopCount)),
        ModelTriangleBudget = Math.Min(Math.Max(1L, ModelTriangleBudget), DefaultModelTriangleBudget),
        PerInstanceTriangleBudget = Math.Min(Math.Max(1, PerInstanceTriangleBudget), DefaultPerInstanceTriangleBudget),
        FailOnBudgetExceeded = FailOnBudgetExceeded,
    };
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
        bool exceedsPerInstanceBudget = false,
        long? maxTrianglesPerInstance = null,
        string? localDisplayName = null)
    {
        Rank = Math.Max(1, rank);
        string opaqueFallback = $"family-{Rank.ToString(CultureInfo.InvariantCulture)}";
        FamilyName = HandoverPrivacySanitizer.ToShareableFamilyLabel(familyName, familyId, opaqueFallback);
        FamilyId = HandoverPrivacySanitizer.ToShareableFamilyLabel(
            string.IsNullOrWhiteSpace(familyId) ? familyName : familyId,
            familyName,
            opaqueFallback);
        LocalDisplayName = HandoverPrivacySanitizer.SanitizeLocalFamilyLabel(
            string.IsNullOrWhiteSpace(localDisplayName) ? familyName : localDisplayName,
            FamilyName);
        CategoryName = HandoverPrivacySanitizer.SanitizeCategoryLabel(categoryName);
        InstanceCount = Math.Max(0, instanceCount);
        TrianglesPerInstance = Math.Max(0L, trianglesPerInstance);
        MaxTrianglesPerInstance = maxTrianglesPerInstance.HasValue
            ? Math.Max(TrianglesPerInstance, Math.Max(0L, maxTrianglesPerInstance.Value))
            : TrianglesPerInstance;
        TotalTriangles = Math.Max(0L, totalTriangles);
        PercentOfTotalBudget = ClampPercent(percentOfTotalBudget);
        TriangleBudgetPerInstance = triangleBudgetPerInstance.HasValue && triangleBudgetPerInstance.Value > 0
            ? triangleBudgetPerInstance
            : (int?)null;
        ExceedsPerInstanceBudget = exceedsPerInstanceBudget;
    }

    public int Rank { get; }

    /// <summary>Privacy-clean shareable label (<c>KNZ_*</c> for Starter Kit families, opaque <c>family-N</c> for custom families).</summary>
    public string FamilyName { get; }

    /// <summary>Privacy-clean shareable identifier (<c>KNZ_*</c> or opaque <c>family-N</c>).</summary>
    public string FamilyId { get; }

    /// <summary>Sanitized local family name shown ONLY in Revit's local contractor summary dialog; never serialized to shareable receipts.</summary>
    public string LocalDisplayName { get; }

    public string CategoryName { get; }

    public int InstanceCount { get; }

    public long TrianglesPerInstance { get; }

    /// <summary>Highest single-instance/type triangle count observed in this family (compared against <see cref="TriangleBudgetPerInstance"/>).</summary>
    public long MaxTrianglesPerInstance { get; }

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
        int exceedingFamilyCount = 0,
        int measurementFailureCount = 0)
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
        MeasurementFailureCount = Math.Max(0, measurementFailureCount);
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

    public int MeasurementFailureCount { get; }

    public bool HasAnyBudgetViolation => ExceedsModelBudget || ExceedingFamilyCount > 0 || MeasurementFailureCount > 0;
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
        long? totalModelTrianglesOverride = null,
        int measurementFailureCount = 0)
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
            string localName = HandoverPrivacySanitizer.SanitizeLocalFamilyLabel(sample.FamilyName, fallback);
            string localId = HandoverPrivacySanitizer.SanitizeLocalFamilyLabel(
                string.IsNullOrWhiteSpace(sample.FamilyId) ? localName : sample.FamilyId,
                localName);
            string cleanCategory = HandoverPrivacySanitizer.SanitizeCategoryLabel(sample.CategoryName);

            string key = $"{localName}\u001F{localId}\u001F{cleanCategory}";
            if (!aggregated.TryGetValue(key, out AggregatedFamily? bucket))
            {
                bucket = new AggregatedFamily(localName, localId, cleanCategory, sample.TriangleBudgetPerInstance);
                aggregated[key] = bucket;
            }

            bucket.InstanceCount = checked(bucket.InstanceCount + sample.InstanceCount);
            bucket.TotalTriangles = checked(bucket.TotalTriangles + sample.TotalTriangles);
            bucket.MaxTrianglesPerInstance = Math.Max(bucket.MaxTrianglesPerInstance, sample.MaxTrianglesPerInstance);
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
            .ThenByDescending(item => item.EffectivePeakTrianglesPerInstance)
            .ThenByDescending(item => item.TrianglesPerInstance)
            .ThenByDescending(item => item.InstanceCount)
            .ThenBy(item => item.LocalName, StringComparer.Ordinal)
            .ThenBy(item => item.LocalId, StringComparer.Ordinal)
            .ThenBy(item => item.CategoryName, StringComparer.Ordinal)
            .ToList();

        int exceedingCount = 0;
        foreach (AggregatedFamily item in ordered)
        {
            int effectiveLimit = Math.Min(item.BudgetOverride ?? perInstanceBudget, perInstanceBudget);
            if (item.EffectivePeakTrianglesPerInstance > effectiveLimit)
            {
                exceedingCount++;
            }
        }

        List<HeavyFamilyEntry> topEntries = new();
        for (int i = 0; i < ordered.Count && i < topCount; i++)
        {
            AggregatedFamily item = ordered[i];
            int effectiveLimit = Math.Min(item.BudgetOverride ?? perInstanceBudget, perInstanceBudget);
            long avgPerInstance = item.TrianglesPerInstance;
            long maxPerInstance = item.EffectivePeakTrianglesPerInstance;
            double percent = totalModelTriangles > 0
                ? (100.0 * item.TotalTriangles) / totalModelTriangles
                : 0d;

            topEntries.Add(new HeavyFamilyEntry(
                rank: i + 1,
                familyName: item.LocalName,
                familyId: item.LocalId,
                categoryName: item.CategoryName,
                instanceCount: item.InstanceCount,
                trianglesPerInstance: avgPerInstance,
                totalTriangles: item.TotalTriangles,
                percentOfTotalBudget: percent,
                triangleBudgetPerInstance: effectiveLimit,
                exceedsPerInstanceBudget: maxPerInstance > effectiveLimit,
                maxTrianglesPerInstance: maxPerInstance,
                localDisplayName: item.LocalName));
        }

        return new HeavyFamilyBreakdown(
            totalModelTriangles: totalModelTriangles,
            totalFamilyCount: measured.Count,
            totalInstanceCount: totalInstances,
            modelTriangleBudget: modelBudget,
            perInstanceTriangleBudget: perInstanceBudget,
            topFamilies: topEntries,
            exceedingFamilyCount: exceedingCount,
            measurementFailureCount: measurementFailureCount);
    }

    private sealed class AggregatedFamily
    {
        public AggregatedFamily(string localName, string localId, string categoryName, int? budgetOverride)
        {
            LocalName = localName;
            LocalId = localId;
            CategoryName = categoryName;
            BudgetOverride = budgetOverride;
        }

        public string LocalName { get; }

        public string LocalId { get; }

        public string CategoryName { get; }

        public int InstanceCount { get; set; }

        public long TotalTriangles { get; set; }

        public long MaxTrianglesPerInstance { get; set; }

        public int? BudgetOverride { get; set; }

        public long TrianglesPerInstance => InstanceCount > 0
            ? (long)Math.Round((double)TotalTriangles / InstanceCount, MidpointRounding.AwayFromZero)
            : 0L;

        public long EffectivePeakTrianglesPerInstance => Math.Max(MaxTrianglesPerInstance, TrianglesPerInstance);
    }
}
