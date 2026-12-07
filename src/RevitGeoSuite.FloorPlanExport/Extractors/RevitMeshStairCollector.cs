using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using RevitGeoSuite.FloorPlanExport.Core.Models;
using RevitGeoSuite.Verticals.Mesh;

namespace RevitGeoSuite.FloorPlanExport.Extractors;

/// <summary>
/// Thin Revit geometry collector that triangulates non-parametric stair elements (<c>DirectShape</c>,
/// <c>GenericModel</c>, linked non-parametric stairs, or <c>Stairs</c> without readable parametric runs)
/// into right-handed metric <see cref="MeshTriangle3D"/> lists for <see cref="MeshStairAnalyzer"/>.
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
    /// Extracts metric 3D triangles from <paramref name="element"/>'s visible fine-detail geometry
    /// (<c>IncludeNonVisibleObjects = false</c>) and runs <see cref="MeshStairAnalyzer.Analyze"/>.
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

        IReadOnlyList<MeshTriangle3D> triangles = CollectMetricTriangles(element, projectPoint, toHost);
        string groupId = string.IsNullOrWhiteSpace(element.UniqueId)
            ? $"mesh-stair-{element.Id.Value.ToString(CultureInfo.InvariantCulture)}"
            : element.UniqueId;

        result = MeshStairAnalyzer.Analyze(groupId, triangles, knownLevels, multistoryKey, options);
        return result.Success;
    }

    /// <summary>
    /// Collects triangulated faces from solids, meshes, and geometry instances of <paramref name="element"/>
    /// in right-handed metric plan coordinates (XY from <paramref name="projectPoint"/>, Z from
    /// <paramref name="toHost"/> converted to meters).
    /// </summary>
    public static IReadOnlyList<MeshTriangle3D> CollectMetricTriangles(
        Element element,
        Func<XYZ, Point2D> projectPoint,
        Func<XYZ, XYZ> toHost)
    {
        if (element == null || projectPoint == null || toHost == null)
        {
            return Array.Empty<MeshTriangle3D>();
        }

        Options geomOptions = new()
        {
            DetailLevel = ViewDetailLevel.Fine,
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

        List<MeshTriangle3D> triangles = new();
        CollectFromGeometryElement(geometry, projectPoint, toHost, triangles);
        return triangles;
    }

    private static void CollectFromGeometryElement(
        GeometryElement geometryElement,
        Func<XYZ, Point2D> projectPoint,
        Func<XYZ, XYZ> toHost,
        List<MeshTriangle3D> target)
    {
        foreach (GeometryObject obj in geometryElement)
        {
            switch (obj)
            {
                case Solid solid when solid.Faces.Size > 0:
                    CollectFromSolid(solid, projectPoint, toHost, target);
                    break;
                case Mesh mesh when mesh.NumTriangles > 0:
                    CollectFromMesh(mesh, projectPoint, toHost, target);
                    break;
                case GeometryInstance instance:
                    GeometryElement? instGeom = null;
                    try
                    {
                        instGeom = instance.GetInstanceGeometry();
                    }
                    catch (Exception)
                    {
                    }

                    if (instGeom != null)
                    {
                        CollectFromGeometryElement(instGeom, projectPoint, toHost, target);
                    }

                    break;
            }
        }
    }

    private static void CollectFromSolid(
        Solid solid,
        Func<XYZ, Point2D> projectPoint,
        Func<XYZ, XYZ> toHost,
        List<MeshTriangle3D> target)
    {
        foreach (Face face in solid.Faces)
        {
            Mesh? mesh = null;
            try
            {
                mesh = face.Triangulate();
            }
            catch (Exception)
            {
            }

            if (mesh != null && mesh.NumTriangles > 0)
            {
                CollectFromMesh(mesh, projectPoint, toHost, target);
            }
        }
    }

    private static void CollectFromMesh(
        Mesh mesh,
        Func<XYZ, Point2D> projectPoint,
        Func<XYZ, XYZ> toHost,
        List<MeshTriangle3D> target)
    {
        int count = mesh.NumTriangles;
        for (int i = 0; i < count; i++)
        {
            MeshTriangle tri = mesh.get_Triangle(i);
            VerticalPoint3D a = ToMetricPoint3D(tri.get_Vertex(0), projectPoint, toHost);
            VerticalPoint3D b = ToMetricPoint3D(tri.get_Vertex(1), projectPoint, toHost);
            VerticalPoint3D c = ToMetricPoint3D(tri.get_Vertex(2), projectPoint, toHost);
            if (a.IsFinite && b.IsFinite && c.IsFinite)
            {
                target.Add(new MeshTriangle3D(a, b, c));
            }
        }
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
