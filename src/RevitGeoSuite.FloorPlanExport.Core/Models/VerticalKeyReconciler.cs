using System;
using System.Collections.Generic;
using System.Globalization;
using RevitGeoSuite.Verticals.Attributes;

namespace RevitGeoSuite.FloorPlanExport.Core.Models;

/// <summary>
/// Reconciles <c>vc_group</c> and handover sidecar group keys after <see cref="RevitKey.EnsureUnique"/>
/// resolves <c>revit_key</c> collisions on a floor layer.
/// </summary>
public static class VerticalKeyReconciler
{
    private static readonly IReadOnlyDictionary<string, string> EmptyMap =
        new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>
    /// Runs <see cref="RevitKey.EnsureUnique"/> on <paramref name="layer"/> and keeps <c>vc_group</c>
    /// aligned when a distinct element's <c>revit_key</c> is bumped due to a collision.
    /// Multi-part polygons from the same vertical element keep their shared <c>vc_group</c>.
    /// </summary>
    public static ExportLayer EnsureUniqueAndReconcile(
        ExportLayer layer,
        out IReadOnlyDictionary<string, string> rekeyedGroups)
    {
        if (layer is null)
        {
            throw new ArgumentNullException(nameof(layer));
        }

        ExportLayer unique = RevitKey.EnsureUnique(layer);
        if (ReferenceEquals(unique, layer))
        {
            rekeyedGroups = EmptyMap;
            return layer;
        }

        Dictionary<string, (string? SourceIdentity, bool HasSameVcGroup)> firstClaimantByScopedKey =
            new(StringComparer.Ordinal);
        Dictionary<string, string>? rekeyed = null;
        List<IExportFeature>? updatedFeatures = null;

        for (int i = 0; i < layer.Features.Count; i++)
        {
            IExportFeature original = layer.Features[i];
            IExportFeature candidate = unique.Features[i];
            string? oldKey = RevitKey.ReadKey(original);
            string? newKey = RevitKey.ReadKey(candidate);
            string scope = RevitKey.ReadScope(original);
            string? sourceIdentity = ReadSourceIdentity(original);
            string? vcGroup = ReadNonEmptyString(original, VerticalCirculationAttributes.GroupField);

            if (oldKey == null || newKey == null || string.Equals(oldKey, newKey, StringComparison.Ordinal))
            {
                if (oldKey != null)
                {
                    string scopedOld = RevitKey.Scoped(scope, oldKey);
                    if (!firstClaimantByScopedKey.ContainsKey(scopedOld))
                    {
                        firstClaimantByScopedKey[scopedOld] = (
                            sourceIdentity,
                            string.Equals(vcGroup, oldKey, StringComparison.Ordinal));
                    }
                }

                updatedFeatures?.Add(candidate);
                continue;
            }

            string scoped = RevitKey.Scoped(scope, oldKey);
            bool hasFirst = firstClaimantByScopedKey.TryGetValue(scoped, out var firstClaimant);
            bool isSameElementSplit =
                hasFirst &&
                sourceIdentity != null &&
                firstClaimant.SourceIdentity != null &&
                string.Equals(sourceIdentity, firstClaimant.SourceIdentity, StringComparison.Ordinal);

            IExportFeature finalFeature = candidate;
            if (!isSameElementSplit && string.Equals(vcGroup, oldKey, StringComparison.Ordinal))
            {
                finalFeature = RevitKey.WithAttribute(candidate, VerticalCirculationAttributes.GroupField, newKey);
                if (!hasFirst || !firstClaimant.HasSameVcGroup)
                {
                    rekeyed ??= new Dictionary<string, string>(StringComparer.Ordinal);
                    if (!rekeyed.ContainsKey(oldKey))
                    {
                        rekeyed[oldKey] = newKey;
                    }
                }

                if (updatedFeatures == null)
                {
                    updatedFeatures = new List<IExportFeature>(unique.Features.Count);
                    for (int j = 0; j < i; j++)
                    {
                        updatedFeatures.Add(unique.Features[j]);
                    }
                }
            }

            updatedFeatures?.Add(finalFeature);
        }

        rekeyedGroups = rekeyed ?? EmptyMap;
        if (updatedFeatures == null)
        {
            return unique;
        }

        ExportLayer reconciled = new(unique.Name, unique.GeometryType, unique.Attributes);
        for (int i = 0; i < updatedFeatures.Count; i++)
        {
            reconciled.AddFeature(updatedFeatures[i]);
        }

        return reconciled;
    }

    /// <summary>
    /// Resolves a stable group key for an elevator shaft polygon so multi-part polygons of one
    /// elevator element collapse into a single shaft entry.
    /// </summary>
    public static string? ResolveShaftGroupKey(ExportPolygon polygon)
    {
        if (polygon is null)
        {
            throw new ArgumentNullException(nameof(polygon));
        }

        string? vcGroup = ReadNonEmptyString(polygon, VerticalCirculationAttributes.GroupField);
        if (vcGroup != null)
        {
            return vcGroup;
        }

        string? revitKey = RevitKey.ReadKey(polygon);
        if (revitKey != null)
        {
            if (RevitKey.TryParse(revitKey, out string modelPart, out string uniqueId, out _))
            {
                return RevitKey.Create(modelPart, uniqueId, 0) ?? revitKey;
            }

            return revitKey;
        }

        return ReadNonEmptyString(polygon, "id");
    }

    private static string? ReadSourceIdentity(IExportFeature feature)
    {
        string? elementId = ReadNonEmptyString(feature, "source_element_id");
        if (elementId == null)
        {
            return null;
        }

        string? docKey = ReadNonEmptyString(feature, "source_document_key") ?? string.Empty;
        return string.Concat(docKey, "\u001f", elementId);
    }

    private static string? ReadNonEmptyString(IExportFeature feature, string attributeName)
    {
        if (!feature.Attributes.TryGetValue(attributeName, out object? raw) || raw == null)
        {
            return null;
        }

        string? text = Convert.ToString(raw, CultureInfo.InvariantCulture)?.Trim();
        return string.IsNullOrEmpty(text) ? null : text;
    }
}
