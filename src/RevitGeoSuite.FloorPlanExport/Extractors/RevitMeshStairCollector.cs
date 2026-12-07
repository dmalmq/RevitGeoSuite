using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using RevitGeoSuite.FloorPlanExport.Core.Models;
using RevitGeoSuite.Verticals.Diagnostics;
using RevitGeoSuite.Verticals.Mesh;

namespace RevitGeoSuite.FloorPlanExport.Extractors;

/// <summary>
/// Thin Revit geometry collector that triangulates non-parametric stair elements (<c>DirectShape</c>,
/// <c>GenericModel</c>, linked non-parametric stairs, or <c>Stairs</c> without readable parametric runs)
/// into right-handed metric <see cref="MeshTriangle3D"/> lists for <see cref="MeshStairAnalyzer"/>.
/// Preserves outward face winding under mirrored <see cref="RevitLinkInstance"/> and
/// <see cref="FamilyInstance"/> transforms (<c>Transform.HasReflection</c>) and enforces a triangle budget.
/// </summary>
internal static class RevitMeshStairCollector
{
    private const double FeetToMeters = 0.3048d;

    /// <summary>
    /// Collects host document levels as <see cref="KnownLevelElevation"/> entries in meters for
    /// snapping reconstructed mesh stair spans to canonical levels.
    /// </summary>
    public static IReadOnlyList<KnownLevelElevation> CollectKnownLevels(Document hostDocument)
    {
        if (hostDocument == null)
        {
            return Array.Empty<KnownLevelElevation>();
        }

        return new FilteredElementCollector(hostDocument)
            .OfClass(typeof(Level))
            .WhereElementIsNotElementType()
            .Cast<Level>()
            .OrderBy(level => level.ProjectElevation)
            .Select(level => new KnownLevelElevation(
                FormatLevelId(level.Id.Value),
                level.ProjectElevation * FeetToMeters))
            .ToList();
    }

    public static string FormatLevelId(long hostLevelId)
    {
        return string.Concat("L:", hostLevelId.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// Extracts metric 3D triangles from <paramref name="element"/>'s visible geometry
    /// (<c>IncludeNonVisibleObjects = false</c>, defaulting to <see cref="ViewDetailLevel.Medium"/>
    /// with coarse fallback when dense geometry exceeds <see cref="MeshStairAnalysisOptions.MaxTriangleCount"/>)
    /// and runs <see cref="MeshStairAnalyzer.Analyze"/>.
    /// </summary>
    public static bool TryAnalyzeElement(
        Element element,
        Func<XYZ, Point2D> projectPoint,
        Func<XYZ, XYZ> toHost,
        IReadOnlyList<KnownLevelElevation>? knownLevels,
        out MeshStairAnalysisResult result,
        string? multistoryKey = null,
        MeshStairAnalysisOptions? options = null)
    {
        result = null!;
        if (element == null || projectPoint == null || toHost == null)
        {
            return false;
        }

        MeshStairAnalysisOptions effective = (options ?? MeshStairAnalysisOptions.Default).GetEffective();
        string groupId = string.IsNullOrWhiteSpace(element.UniqueId)
            ? $"mesh-stair-{element.Id.Value.ToString(CultureInfo.InvariantCulture)}"
            : element.UniqueId;

        IReadOnlyList<MeshTriangle3D> triangles = CollectMetricTriangles(
            element,
            projectPoint,
            toHost,
            effective.MaxTriangleCount,
            out bool exceededBudget);

        if (exceededBudget)
        {
            // Retry at coarse detail level to handle high-poly imported stairs gracefully.
            triangles = CollectMetricTrianglesAtDetailLevel(
                element,
                projectPoint,
                toHost,
                ViewDetailLevel.Coarse,
                effective.MaxTriangleCount,
                out bool stillExceeded);
            if (stillExceeded)
            {
                result = new MeshStairAnalysisResult(
                    null,
                    new[]
                    {
                        new VerticalDiagnostic(
                            VerticalDiagnosticSeverity.Warning,
                            "MESH_TRIANGLE_BUDGET_EXCEEDED",
                            $"Non-parametric stair '{groupId}' exceeded the {effective.MaxTriangleCount} triangle budget even at coarse detail.",
                            groupId),
                    },
                    triangles.Count,
                    0,
                    0,
                    0);
                return false;
            }
        }

        result = MeshStairAnalyzer.Analyze(groupId, triangles, knownLevels, multistoryKey, effective);
        return result.Success;
    }

    /// <summary>
    /// Collects triangulated faces from solids, meshes, and geometry instances of <paramref name="element"/>
    /// in right-handed metric plan coordinates, preserving outward normal winding under reflections.
    /// </summary>
    public static IReadOnlyList<MeshTriangle3D> CollectMetricTriangles(
        Element element,
        Func<XYZ, Point2D> projectPoint,
        Func<XYZ, XYZ> toHost,
        int maxTriangleCount = MeshStairAnalysisOptions.DefaultMaxTriangleCount)
    {
        return CollectMetricTriangles(element, projectPoint, toHost, maxTriangleCount, out _);
    }

    /// <summary>
    /// Collects visible (<c>IncludeNonVisibleObjects = false</c>) metric 3D triangles at
    /// <see cref="ViewDetailLevel.Medium"/>, retrying at <see cref="ViewDetailLevel.Fine"/> when
    /// medium yields no triangles and falling back to <see cref="ViewDetailLevel.Coarse"/> when
    /// dense geometry exceeds <paramref name="maxTriangleCount"/>.
    /// </summary>
    public static IReadOnlyList<MeshTriangle3D> CollectMetricTrianglesWithDetailFallback(
        Element element,
        Func<XYZ, Point2D> projectPoint,
        Func<XYZ, XYZ> toHost,
        int maxTriangleCount,
        out bool exceededBudget)
    {
        IReadOnlyList<MeshTriangle3D> triangles = CollectMetricTrianglesAtDetailLevel(
            element,
            projectPoint,
            toHost,
            ViewDetailLevel.Medium,
            maxTriangleCount,
            out exceededBudget);

        if (!exceededBudget && triangles.Count == 0)
        {
            triangles = CollectMetricTrianglesAtDetailLevel(
                element,
                projectPoint,
                toHost,
                ViewDetailLevel.Fine,
                maxTriangleCount,
                out exceededBudget);
        }

        if (exceededBudget)
        {
            triangles = CollectMetricTrianglesAtDetailLevel(
                element,
                projectPoint,
                toHost,
                ViewDetailLevel.Coarse,
                maxTriangleCount,
                out exceededBudget);
        }

        return triangles;
    }

    private static IReadOnlyList<MeshTriangle3D> CollectMetricTriangles(
        Element element,
        Func<XYZ, Point2D> projectPoint,
        Func<XYZ, XYZ> toHost,
        int maxTriangleCount,
        out bool exceededBudget)
    {
        return CollectMetricTrianglesAtDetailLevel(
            element,
            projectPoint,
            toHost,
            ViewDetailLevel.Medium,
            maxTriangleCount,
            out exceededBudget);
    }

    private static IReadOnlyList<MeshTriangle3D> CollectMetricTrianglesAtDetailLevel(
        Element element,
        Func<XYZ, Point2D> projectPoint,
        Func<XYZ, XYZ> toHost,
        ViewDetailLevel detailLevel,
        int maxTriangleCount,
        out bool exceededBudget)
    {
        exceededBudget = false;
        if (element == null || projectPoint == null || toHost == null)
        {
            return Array.Empty<MeshTriangle3D>();
        }

        Options geomOptions = new()
        {
            DetailLevel = detailLevel,
            IncludeNonVisibleObjects = false,
            ComputeReferences = false,
        };

        GeometryElement? geometry;
        try
        {
            geometry = element.get_Geometry(geomOptions);
        }
        catch (Exception)
        {
            return Array.Empty<MeshTriangle3D>();
        }

        if (geometry == null)
        {
            return Array.Empty<MeshTriangle3D>();
        }

        // Compute the 3x3 orientation determinant sign of ToMetricPoint3D once per element so
        // mirrored RevitLinkInstances (Transform.HasReflection) or left-handed projections
        // never invert upward walkable normals (+1 -> -1).
        VerticalPoint3D o = ToMetricPoint3D(XYZ.Zero, projectPoint, toHost);
        VerticalPoint3D ex = ToMetricPoint3D(XYZ.BasisX, projectPoint, toHost);
        VerticalPoint3D ey = ToMetricPoint3D(XYZ.BasisY, projectPoint, toHost);
        VerticalPoint3D ez = ToMetricPoint3D(XYZ.BasisZ, projectPoint, toHost);
        bool baseReflected = MeshTriangle3D.IsOrientationReflected(o, ex, ey, ez);

        int budget = Math.Max(100, maxTriangleCount);
        List<MeshTriangle3D> triangles = new();
        CollectFromGeometryElement(
            geometry,
            projectPoint,
            toHost,
            baseReflected,
            instanceReflected: false,
            budget,
            triangles,
            ref exceededBudget);
        return triangles;
    }

    private static void CollectFromGeometryElement(
        GeometryElement geometryElement,
        Func<XYZ, Point2D> projectPoint,
        Func<XYZ, XYZ> toHost,
        bool baseReflected,
        bool instanceReflected,
        int maxTriangleCount,
        List<MeshTriangle3D> target,
        ref bool exceededBudget)
    {
        foreach (GeometryObject obj in geometryElement)
        {
            if (exceededBudget)
            {
                return;
            }

            switch (obj)
            {
                case Solid solid when solid.Faces.Size > 0:
                    CollectFromSolid(solid, projectPoint, toHost, baseReflected, instanceReflected, maxTriangleCount, target, ref exceededBudget);
                    break;
                case Mesh mesh when mesh.NumTriangles > 0:
                    CollectFromMesh(mesh, projectPoint, toHost, flipWinding: baseReflected ^ instanceReflected, expectedOutwardMetric: null, maxTriangleCount, target, ref exceededBudget);
                    break;
                case GeometryInstance instance:
                    bool childReflected = instanceReflected;
                    GeometryElement? instGeom = null;
                    try
                    {
                        Transform? instTransform = instance.Transform;
                        if (instTransform != null && instTransform.HasReflection)
                        {
                            childReflected = !childReflected;
                        }

                        instGeom = instance.GetInstanceGeometry();
                    }
                    catch (Exception)
                    {
                    }

                    if (instGeom != null)
                    {
                        CollectFromGeometryElement(
                            instGeom,
                            projectPoint,
                            toHost,
                            baseReflected,
                            childReflected,
                            maxTriangleCount,
                            target,
                            ref exceededBudget);
                    }

                    break;
            }
        }
    }

    private static void CollectFromSolid(
        Solid solid,
        Func<XYZ, Point2D> projectPoint,
        Func<XYZ, XYZ> toHost,
        bool baseReflected,
        bool instanceReflected,
        int maxTriangleCount,
        List<MeshTriangle3D> target,
        ref bool exceededBudget)
    {
        bool fallbackFlip = baseReflected ^ instanceReflected;
        foreach (Face face in solid.Faces)
        {
            if (exceededBudget)
            {
                return;
            }

            Mesh? mesh = null;
            try
            {
                mesh = face.Triangulate();
            }
            catch (Exception)
            {
            }

            if (mesh == null || mesh.NumTriangles == 0)
            {
                continue;
            }

            VerticalPoint3D? expectedOutwardMetric = TryComputeMetricFaceNormal(face, projectPoint, toHost);
            CollectFromMesh(mesh, projectPoint, toHost, fallbackFlip, expectedOutwardMetric, maxTriangleCount, target, ref exceededBudget);
        }
    }

    private static void CollectFromMesh(
        Mesh mesh,
        Func<XYZ, Point2D> projectPoint,
        Func<XYZ, XYZ> toHost,
        bool flipWinding,
        VerticalPoint3D? expectedOutwardMetric,
        int maxTriangleCount,
        List<MeshTriangle3D> target,
        ref bool exceededBudget)
    {
        int count = mesh.NumTriangles;
        for (int i = 0; i < count; i++)
        {
            if (target.Count >= maxTriangleCount)
            {
                exceededBudget = true;
                return;
            }

            MeshTriangle tri = mesh.get_Triangle(i);
            VerticalPoint3D a = ToMetricPoint3D(tri.get_Vertex(0), projectPoint, toHost);
            VerticalPoint3D b = ToMetricPoint3D(tri.get_Vertex(1), projectPoint, toHost);
            VerticalPoint3D c = ToMetricPoint3D(tri.get_Vertex(2), projectPoint, toHost);
            if (!a.IsFinite || !b.IsFinite || !c.IsFinite)
            {
                continue;
            }

            bool shouldFlip = flipWinding;
            if (expectedOutwardMetric.HasValue)
            {
                VerticalPoint3D rawNormal = VerticalPoint3D.Cross(b - a, c - a);
                if (rawNormal.Length > 1e-12d)
                {
                    shouldFlip = VerticalPoint3D.Dot(rawNormal, expectedOutwardMetric.Value) < 0d;
                }
            }

            target.Add(MeshTriangle3D.FromMappedVertices(a, b, c, shouldFlip));
        }
    }

    private static VerticalPoint3D? TryComputeMetricFaceNormal(
        Face face,
        Func<XYZ, Point2D> projectPoint,
        Func<XYZ, XYZ> toHost)
    {
        try
        {
            if (face is PlanarFace planar)
            {
                XYZ origin = planar.Origin;
                XYZ normal = planar.FaceNormal;
                if (normal != null && normal.GetLength() > 1e-9d)
                {
                    VerticalPoint3D m0 = ToMetricPoint3D(origin, projectPoint, toHost);
                    VerticalPoint3D m1 = ToMetricPoint3D(origin + normal, projectPoint, toHost);
                    VerticalPoint3D mapped = (m1 - m0).Normalized();
                    if (mapped.IsFinite && mapped.Length > 0.5d)
                    {
                        return mapped;
                    }
                }
            }

            BoundingBoxUV bbox = face.GetBoundingBox();
            UV mid = new((bbox.Min.U + bbox.Max.U) * 0.5d, (bbox.Min.V + bbox.Max.V) * 0.5d);
            XYZ pt = face.Evaluate(mid);
            XYZ n = face.ComputeNormal(mid);
            if (n != null && n.GetLength() > 1e-9d)
            {
                VerticalPoint3D m0 = ToMetricPoint3D(pt, projectPoint, toHost);
                VerticalPoint3D m1 = ToMetricPoint3D(pt + n, projectPoint, toHost);
                VerticalPoint3D mapped = (m1 - m0).Normalized();
                if (mapped.IsFinite && mapped.Length > 0.5d)
                {
                    return mapped;
                }
            }
        }
        catch (Exception)
        {
        }

        return null;
    }

    private static VerticalPoint3D ToMetricPoint3D(
        XYZ sourcePoint,
        Func<XYZ, Point2D> projectPoint,
        Func<XYZ, XYZ> toHost)
    {
        Point2D xy = projectPoint(sourcePoint);
        XYZ host = toHost(sourcePoint);
        return new VerticalPoint3D(xy.X, xy.Y, host.Z * FeetToMeters);
    }
}
