using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using RevitGeoSuite.FloorPlanExport.Core.Standards;
using RevitGeoSuite.FloorPlanExport.Core.StarterKit;
using RevitGeoSuite.FloorPlanExport.Export;

namespace RevitGeoSuite.FloorPlanExport.Handover;

/// <summary>
/// Read-only Revit geometry collector that measures placed <see cref="FamilyInstance"/> 3D triangle
/// counts (excluding Forma Companion showcase elements and Coarse-only <c>K_Footprint</c> subcategory
/// geometry) to feed <see cref="HeavyFamilyBudgetAnalyzer"/> for the T11 handover receipt.
/// </summary>
public static class RevitHeavyFamilyCollector
{
    private const string FootprintSubcategoryName = "K_Footprint";

    public static IReadOnlyList<FamilyTriangleSample> Collect(
        Document document,
        ViewDetailLevel detailLevel = ViewDetailLevel.Medium,
        StarterKitSpec? kitSpec = null)
    {
        if (document is null)
        {
            throw new ArgumentNullException(nameof(document));
        }

        Dictionary<string, int> kitBudgets = BuildKitBudgetLookup(kitSpec);
        RevitShowcaseElementFilter.TypeClassificationCache showcaseCache = new();
        string docRole = GisStandardStateReader.ReadModelRoleText(document);

        Options geomOptions = new()
        {
            DetailLevel = detailLevel,
            IncludeNonVisibleObjects = false,
            ComputeReferences = false,
        };

        // Group placed instances by (FamilyName, CategoryName) using 64-bit ElementId.Value.
        Dictionary<string, FamilyAccumulator> buckets = new(StringComparer.Ordinal);
        Dictionary<long, long> symbolGeometryTriangleCache = new();

        foreach (FamilyInstance instance in new FilteredElementCollector(document)
            .OfClass(typeof(FamilyInstance))
            .WhereElementIsNotElementType()
            .Cast<FamilyInstance>())
        {
            if (RevitShowcaseElementFilter.ClassifyElement(instance, docRole, showcaseCache).IsShowcase)
            {
                continue;
            }

            FamilySymbol? symbol = instance.Symbol;
            string familyName = symbol?.FamilyName ?? instance.Name ?? $"Family_{instance.Id.Value}";
            string categoryName = instance.Category?.Name ?? symbol?.Category?.Name ?? "Uncategorized";
            long symbolId = symbol != null ? symbol.Id.Value : 0L;

            long triangles = MeasureInstanceTriangles(instance, symbolId, geomOptions, document, symbolGeometryTriangleCache);
            if (triangles <= 0)
            {
                continue;
            }

            string key = $"{familyName}\u001F{categoryName}";
            if (!buckets.TryGetValue(key, out FamilyAccumulator? acc))
            {
                int? kitBudget = kitBudgets.TryGetValue(familyName, out int knownBudget) ? knownBudget : (int?)null;
                acc = new FamilyAccumulator(familyName, categoryName, kitBudget);
                buckets[key] = acc;
            }

            acc.InstanceCount++;
            acc.TotalTriangles += triangles;
        }

        List<FamilyTriangleSample> samples = new(buckets.Count);
        foreach (FamilyAccumulator acc in buckets.Values)
        {
            long avgPerInstance = acc.InstanceCount > 0
                ? (long)Math.Round((double)acc.TotalTriangles / acc.InstanceCount, MidpointRounding.AwayFromZero)
                : 0L;

            samples.Add(new FamilyTriangleSample(
                familyName: acc.FamilyName,
                familyId: acc.FamilyName,
                categoryName: acc.CategoryName,
                instanceCount: acc.InstanceCount,
                trianglesPerInstance: avgPerInstance,
                totalTriangles: acc.TotalTriangles,
                triangleBudgetPerInstance: acc.BudgetOverride));
        }

        return samples;
    }

    private static long MeasureInstanceTriangles(
        FamilyInstance instance,
        long symbolId,
        Options geomOptions,
        Document document,
        Dictionary<long, long> symbolCache)
    {
        try
        {
            GeometryElement? geom = instance.get_Geometry(geomOptions);
            if (geom == null)
            {
                return 0L;
            }

            // Fast path: if the instance only carries a single non-modified GeometryInstance matching its symbol,
            // cache the symbol's tessellated triangle count to keep large station models fast.
            bool canUseSymbolCache = symbolId > 0 && !instance.HasModifiedGeometry();
            if (canUseSymbolCache && symbolCache.TryGetValue(symbolId, out long cachedTriangles))
            {
                return cachedTriangles;
            }

            long count = CountGeometryTriangles(document, geom);
            if (canUseSymbolCache)
            {
                symbolCache[symbolId] = count;
            }

            return count;
        }
        catch (Exception)
        {
            return 0L;
        }
    }

    private static long CountGeometryTriangles(Document document, GeometryElement geometry)
    {
        long total = 0L;
        foreach (GeometryObject obj in geometry)
        {
            if (obj is Solid solid)
            {
                if (solid.Faces.Size == 0 || IsExcludedGraphicsStyle(document, solid.GraphicsStyleId))
                {
                    continue;
                }

                total += CountSolidTriangles(document, solid);
            }
            else if (obj is Mesh mesh)
            {
                if (IsExcludedGraphicsStyle(document, mesh.GraphicsStyleId))
                {
                    continue;
                }

                total += Math.Max(0, mesh.NumTriangles);
            }
            else if (obj is GeometryInstance geoInstance)
            {
                GeometryElement? symbolGeom = geoInstance.GetSymbolGeometry();
                if (symbolGeom != null)
                {
                    total += CountGeometryTriangles(document, symbolGeom);
                }
            }
        }

        return total;
    }

    private static long CountSolidTriangles(Document document, Solid solid)
    {
        long total = 0L;
        foreach (Face face in solid.Faces)
        {
            if (face == null || IsExcludedGraphicsStyle(document, face.GraphicsStyleId))
            {
                continue;
            }

            try
            {
                Mesh? mesh = face.Triangulate();
                if (mesh != null)
                {
                    total += Math.Max(0, mesh.NumTriangles);
                }
            }
            catch (Exception)
            {
                // Skip degenerate faces cleanly.
            }
        }

        return total;
    }

    private static bool IsExcludedGraphicsStyle(Document document, ElementId graphicsStyleId)
    {
        if (graphicsStyleId == null || graphicsStyleId == ElementId.InvalidElementId)
        {
            return false;
        }

        if (document.GetElement(graphicsStyleId) is GraphicsStyle style)
        {
            string? subName = style.GraphicsStyleCategory?.Name;
            if (!string.IsNullOrWhiteSpace(subName)
                && string.Equals(subName!.Trim(), FootprintSubcategoryName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static Dictionary<string, int> BuildKitBudgetLookup(StarterKitSpec? kitSpec)
    {
        Dictionary<string, int> map = new(StringComparer.OrdinalIgnoreCase);
        StarterKitSpec? spec = kitSpec;
        if (spec == null)
        {
            try
            {
                spec = StarterKitSpecLoader.LoadEmbedded().Spec;
            }
            catch (Exception)
            {
                return map;
            }
        }

        if (spec == null)
        {
            return map;
        }

        foreach (FamilyGeometrySpec family in spec.Families)
        {
            if (!string.IsNullOrWhiteSpace(family.Id) && family.TriangleBudget.MediumFineMax > 0)
            {
                map[family.Id] = family.TriangleBudget.MediumFineMax;
            }
        }

        return map;
    }

    private sealed class FamilyAccumulator
    {
        public FamilyAccumulator(string familyName, string categoryName, int? budgetOverride)
        {
            FamilyName = familyName;
            CategoryName = categoryName;
            BudgetOverride = budgetOverride;
        }

        public string FamilyName { get; }

        public string CategoryName { get; }

        public int? BudgetOverride { get; }

        public int InstanceCount { get; set; }

        public long TotalTriangles { get; set; }
    }
}
