using System;
using System.Collections.Generic;
using System.Linq;

namespace RevitGeoSuite.Verticals.Escalators;

/// <summary>
/// Pure descriptor representing a moving-circulation <c>FamilyInstance</c> or one of its nested
/// subcomponents returned by <c>FamilyInstance.GetSubComponentIds()</c>.
/// </summary>
public sealed class EscalatorComponentDescriptor
{
    public EscalatorComponentDescriptor(
        long elementId,
        string familyName,
        string? category,
        string? direction,
        bool isExplicitMovingCirculation,
        double estimatedWidthMeters,
        double estimatedFootprintAreaSquareMeters,
        bool hasWalkableGeometry,
        long? parentElementId = null,
        IReadOnlyList<long>? subComponentIds = null)
    {
        ElementId = elementId;
        FamilyName = familyName ?? string.Empty;
        Category = category;
        Direction = EscalatorEnvelopeSolver.NormalizeDirection(direction);
        IsExplicitMovingCirculation = isExplicitMovingCirculation;
        EstimatedWidthMeters = Math.Max(0d, estimatedWidthMeters);
        EstimatedFootprintAreaSquareMeters = Math.Max(0d, estimatedFootprintAreaSquareMeters);
        HasWalkableGeometry = hasWalkableGeometry;
        ParentElementId = parentElementId;
        SubComponentIds = subComponentIds ?? Array.Empty<long>();
    }

    public long ElementId { get; }

    public string FamilyName { get; }

    public string? Category { get; }

    public string? Direction { get; }

    public bool IsExplicitMovingCirculation { get; }

    public double EstimatedWidthMeters { get; }

    public double EstimatedFootprintAreaSquareMeters { get; }

    public bool HasWalkableGeometry { get; }

    public long? ParentElementId { get; }

    public IReadOnlyList<long> SubComponentIds { get; }
}

/// <summary>
/// A resolved individual escalator or moving-walkway target after twin/multi-bank disaggregation.
/// </summary>
public sealed class DisaggregatedEscalatorTarget
{
    public DisaggregatedEscalatorTarget(
        long elementId,
        string effectiveCategory,
        string? effectiveDirection,
        long? disaggregatedFromParentId,
        int bankIndex,
        int bankCount)
    {
        ElementId = elementId;
        EffectiveCategory = effectiveCategory ?? throw new ArgumentNullException(nameof(effectiveCategory));
        EffectiveDirection = EscalatorEnvelopeSolver.NormalizeDirection(effectiveDirection);
        DisaggregatedFromParentId = disaggregatedFromParentId;
        BankIndex = bankIndex;
        BankCount = Math.Max(1, bankCount);
    }

    public long ElementId { get; }

    public string EffectiveCategory { get; }

    public string? EffectiveDirection { get; }

    public long? DisaggregatedFromParentId { get; }

    public int BankIndex { get; }

    public int BankCount { get; }

    public bool IsDisaggregatedSubComponent => DisaggregatedFromParentId.HasValue;
}

/// <summary>
/// Result of running <see cref="EscalatorBankDisaggregator.Disaggregate"/>.
/// </summary>
public sealed class EscalatorDisaggregationResult
{
    public EscalatorDisaggregationResult(
        IReadOnlyList<DisaggregatedEscalatorTarget> targets,
        IReadOnlyCollection<long> consumedElementIds)
    {
        Targets = targets ?? Array.Empty<DisaggregatedEscalatorTarget>();
        ConsumedElementIds = consumedElementIds ?? Array.Empty<long>();
    }

    public IReadOnlyList<DisaggregatedEscalatorTarget> Targets { get; }

    /// <summary>Every parent and subcomponent ElementId consumed (so downstream family loops never double-emit).</summary>
    public IReadOnlyCollection<long> ConsumedElementIds { get; }
}

/// <summary>
/// Pure, Revit-API-free disaggregator for nested twin/multi-bank escalator <c>FamilyInstance</c>s.
/// Expands parent banks via <c>GetSubComponentIds()</c> into distinct individual escalator targets
/// when two or more valid escalator/walkway subcomponents exist, filters out decorative subcomponents
/// (signs, safety brackets, guards), preserves per-lane <c>direction</c> (<c>up</c>/<c>down</c>/<c>both</c>)
/// with parent fallback, and deduplicates shared nested components that also appear at top level.
/// </summary>
public static class EscalatorBankDisaggregator
{
    public const double MinSubComponentWidthMeters = 0.45d;
    public const double MinSubComponentFootprintAreaSquareMeters = 0.50d;

    public static EscalatorDisaggregationResult Disaggregate(
        IReadOnlyList<EscalatorComponentDescriptor> topLevelMovingCirculation,
        IReadOnlyDictionary<long, EscalatorComponentDescriptor> subComponentById)
    {
        if (topLevelMovingCirculation is null)
        {
            throw new ArgumentNullException(nameof(topLevelMovingCirculation));
        }

        IReadOnlyDictionary<long, EscalatorComponentDescriptor> subLookup =
            subComponentById ?? new Dictionary<long, EscalatorComponentDescriptor>();

        List<DisaggregatedEscalatorTarget> targets = new List<DisaggregatedEscalatorTarget>();
        HashSet<long> emittedIds = new HashSet<long>();
        HashSet<long> consumedIds = new HashSet<long>();

        // Index parents that will disaggregate so shared subcomponents also present in
        // topLevelMovingCirculation are processed cleanly via their parent bank once.
        Dictionary<long, List<EscalatorComponentDescriptor>> disaggregatedByParent =
            new Dictionary<long, List<EscalatorComponentDescriptor>>();
        HashSet<long> ownedSubIds = new HashSet<long>();

        for (int i = 0; i < topLevelMovingCirculation.Count; i++)
        {
            EscalatorComponentDescriptor candidate = topLevelMovingCirculation[i];
            if (candidate.SubComponentIds.Count < 2)
            {
                continue;
            }

            List<EscalatorComponentDescriptor> validSubs = CollectValidSubComponents(candidate, subLookup);
            if (validSubs.Count >= 2)
            {
                disaggregatedByParent[candidate.ElementId] = validSubs;
                consumedIds.Add(candidate.ElementId);
                for (int s = 0; s < validSubs.Count; s++)
                {
                    ownedSubIds.Add(validSubs[s].ElementId);
                    consumedIds.Add(validSubs[s].ElementId);
                }
            }
        }

        for (int i = 0; i < topLevelMovingCirculation.Count; i++)
        {
            EscalatorComponentDescriptor item = topLevelMovingCirculation[i];
            consumedIds.Add(item.ElementId);

            if (disaggregatedByParent.TryGetValue(item.ElementId, out List<EscalatorComponentDescriptor>? validSubs))
            {
                string parentCategory = string.IsNullOrWhiteSpace(item.Category) ? "escalator" : item.Category!.Trim();
                int bankCount = validSubs.Count;
                for (int s = 0; s < validSubs.Count; s++)
                {
                    EscalatorComponentDescriptor sub = validSubs[s];
                    if (!emittedIds.Add(sub.ElementId))
                    {
                        continue;
                    }

                    string effectiveCategory = !string.IsNullOrWhiteSpace(sub.Category)
                        ? sub.Category!.Trim()
                        : parentCategory;
                    string? effectiveDirection = sub.Direction ?? item.Direction;
                    targets.Add(new DisaggregatedEscalatorTarget(
                        elementId: sub.ElementId,
                        effectiveCategory: effectiveCategory,
                        effectiveDirection: effectiveDirection,
                        disaggregatedFromParentId: item.ElementId,
                        bankIndex: s,
                        bankCount: bankCount));
                }

                continue;
            }

            // Skip shared subcomponents already emitted as part of a disaggregated parent bank.
            if (ownedSubIds.Contains(item.ElementId))
            {
                continue;
            }

            if (!emittedIds.Add(item.ElementId))
            {
                continue;
            }

            string category = string.IsNullOrWhiteSpace(item.Category) ? "escalator" : item.Category!.Trim();
            targets.Add(new DisaggregatedEscalatorTarget(
                elementId: item.ElementId,
                effectiveCategory: category,
                effectiveDirection: item.Direction,
                disaggregatedFromParentId: null,
                bankIndex: 0,
                bankCount: 1));
        }

        return new EscalatorDisaggregationResult(targets, consumedIds);
    }

    private static List<EscalatorComponentDescriptor> CollectValidSubComponents(
        EscalatorComponentDescriptor parent,
        IReadOnlyDictionary<long, EscalatorComponentDescriptor> subLookup)
    {
        List<EscalatorComponentDescriptor> valid = new List<EscalatorComponentDescriptor>();
        HashSet<long> seen = new HashSet<long>();

        for (int i = 0; i < parent.SubComponentIds.Count; i++)
        {
            long subId = parent.SubComponentIds[i];
            if (subId == parent.ElementId || !seen.Add(subId))
            {
                continue;
            }

            if (!subLookup.TryGetValue(subId, out EscalatorComponentDescriptor? sub) || sub is null)
            {
                continue;
            }

            if (IsValidBankLane(sub))
            {
                valid.Add(sub);
            }
        }

        // Deterministic ordering by ElementId so bank indices are stable across runs.
        return valid.OrderBy(s => s.ElementId).ToList();
    }

    private static bool IsValidBankLane(EscalatorComponentDescriptor sub)
    {
        if (sub.IsExplicitMovingCirculation)
        {
            return sub.HasWalkableGeometry || sub.EstimatedFootprintAreaSquareMeters >= 0.20d;
        }

        // Exclude decorative subcomponents (brackets, safety signs, glass trim) that lack
        // walkable escalator/walkway footprint dimensions.
        return sub.HasWalkableGeometry &&
               sub.EstimatedWidthMeters >= MinSubComponentWidthMeters &&
               sub.EstimatedFootprintAreaSquareMeters >= MinSubComponentFootprintAreaSquareMeters;
    }
}
