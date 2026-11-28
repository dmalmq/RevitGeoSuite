using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using RevitGeoSuite.FloorPlanExport.Core.Standards;
using RevitGeoSuite.FloorPlanExport.Core.StarterKit;
using RevitGeoSuite.FloorPlanExport.Export;

namespace RevitGeoSuite.FloorPlanExport.Handover;

/// <summary>Result of collecting placed <see cref="FamilyInstance"/> 3D triangle counts from a Revit document.</summary>
public sealed class RevitHeavyFamilyCollectionResult
{
    public RevitHeavyFamilyCollectionResult(
        IReadOnlyList<FamilyTriangleSample> samples,
        int measurementFailureCount,
        IReadOnlyList<string> failureDiagnostics)
    {
        Samples = Array.AsReadOnly((samples ?? Array.Empty<FamilyTriangleSample>()).ToArray());
        MeasurementFailureCount = Math.Max(0, measurementFailureCount);
        FailureDiagnostics = Array.AsReadOnly((failureDiagnostics ?? Array.Empty<string>()).ToArray());
    }

    public IReadOnlyList<FamilyTriangleSample> Samples { get; }

    public int MeasurementFailureCount { get; }

    public IReadOnlyList<string> FailureDiagnostics { get; }
}

/// <summary>
/// Read-only Revit geometry collector that measures EVERY placed <see cref="FamilyInstance"/>'s
/// actual 3D triangle count (excluding Forma Companion showcase elements and Coarse-only
/// <c>K_Footprint</c> subcategory geometry) to feed <see cref="HeavyFamilyBudgetAnalyzer"/>.
/// <para>
/// Measures each instance independently (no symbol-only cache, because instance parameters such as
/// arrays, lengths, and visibility toggles change per-instance geometry without marking
/// <c>HasModifiedGeometry()</c>), tracks the peak single-instance triangle count per family so a
/// heavy type is never hidden by averaging, and surfaces geometry/triangulation failures rather than
/// silently dropping them.
/// </para>
/// </summary>
public static class RevitHeavyFamilyCollector
{
    private const string FootprintSubcategoryName = "K_Footprint";

    public static IReadOnlyList<FamilyTriangleSample> Collect(
        Document document,
        ViewDetailLevel detailLevel = ViewDetailLevel.Medium,
        StarterKitSpec? kitSpec = null) =>
        CollectDetailed(document, detailLevel, kitSpec).Samples;

    public static RevitHeavyFamilyCollectionResult CollectDetailed(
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
        List<string> failureDiagnostics = new();
        int measurementFailureCount = 0;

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

            (long triangles, int faceErrors, string? errorMessage) = MeasureInstanceTriangles(instance, geomOptions, document);
            if (errorMessage != null || faceErrors > 0)
            {
                measurementFailureCount++;
                if (failureDiagnostics.Count < 10)
                {
                    failureDiagnostics.Add(
                        errorMessage != null
                            ? $"Element #{instance.Id.Value} ({familyName}): {errorMessage}"
                            : $"Element #{instance.Id.Value} ({familyName}): {faceErrors} face triangulation failure(s).");
                }
            }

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
            if (triangles > acc.MaxTrianglesPerInstance)
            {
                acc.MaxTrianglesPerInstance = triangles;
            }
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
                triangleBudgetPerInstance: acc.BudgetOverride,
                maxTrianglesPerInstance: acc.MaxTrianglesPerInstance));
        }

        return new RevitHeavyFamilyCollectionResult(samples, measurementFailureCount, failureDiagnostics);
    }

    private static (long Triangles, int FaceErrors, string? ErrorMessage) MeasureInstanceTriangles(
        FamilyInstance instance,
        Options geomOptions,
        Document document)
    {
        try
        {
            GeometryElement? geom = instance.get_Geometry(geomOptions);
            if (geom == null)
            {
                return (0L, 0, null);
            }

            int faceErrors = 0;
            long count = CountGeometryTriangles(document, geom, ref faceErrors);
            return (count, faceErrors, null);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return (0L, 1, $"Geometry extraction failed ({ex.GetType().Name}: {ex.Message})");
        }
    }

    private static long CountGeometryTriangles(Document document, GeometryElement geometry, ref int faceErrors)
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

                total += CountSolidTriangles(document, solid, ref faceErrors);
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
                // Use instance geometry (or fallback to symbol geometry) so per-instance parameters are respected.
                GeometryElement? instanceGeom = geoInstance.GetInstanceGeometry() ?? geoInstance.GetSymbolGeometry();
                if (instanceGeom != null)
                {
                    total += CountGeometryTriangles(document, instanceGeom, ref faceErrors);
                }
            }
        }

        return total;
    }

    private static long CountSolidTriangles(Document document, Solid solid, ref int faceErrors)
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
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                faceErrors++;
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

        public long MaxTrianglesPerInstance { get; set; }
    }
}
