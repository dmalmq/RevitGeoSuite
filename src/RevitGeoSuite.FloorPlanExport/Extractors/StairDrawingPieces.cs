using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using RevitGeoSuite.FloorPlanExport.Core.Models;

namespace RevitGeoSuite.FloorPlanExport.Extractors;

/// <summary>
/// Reads a Revit stair into the runs and landings the <see cref="StairDrawingRule"/> works on,
/// and decides which floor of the stair a plan view shows.
/// </summary>
internal static class StairDrawingPieces
{
    private const double LevelToleranceFeet = 0.05d;
    private const double ElevationGridFeet = 0.01d;

    /// <summary>
    /// <see cref="StairFloorSide.Lower"/> when the view is on the level the stair starts on,
    /// <see cref="StairFloorSide.Upper"/> on the level it arrives at, and null on any other level,
    /// where the export keeps drawing what the view shows. See <see cref="StairEnds"/>.
    /// </summary>
    public static StairFloorSide? ResolveSide(Stairs stairs, ViewPlan? view, Func<XYZ, XYZ> toHost)
    {
        Level? viewLevel = view?.GenLevel;
        if (stairs == null || viewLevel == null)
        {
            return null;
        }

        double? namedBase = TryGetHostLevelElevation(stairs, BuiltInParameter.STAIRS_BASE_LEVEL_PARAM, toHost, out double baseLevel)
            ? baseLevel
            : null;
        double? namedTop = TryGetHostLevelElevation(stairs, BuiltInParameter.STAIRS_TOP_LEVEL_PARAM, toHost, out double topLevel)
            ? topLevel
            : null;
        double? bottom = namedBase + (stairs.get_Parameter(BuiltInParameter.STAIRS_BASE_OFFSET)?.AsDouble() ?? 0d);
        StairEnds ends = new(bottom, bottom + stairs.Height, namedBase, namedTop);
        return ends.SideOn(
            viewLevel.ProjectElevation,
            elevation => SitsOnAnyLevel(stairs.Document, elevation, toHost),
            LevelToleranceFeet);
    }

    /// <summary>
    /// True when <paramref name="stairs"/> branches into two or more runs at the same base
    /// elevation (e.g., T/Y/split-landing stairs), where <see cref="TryRead"/> cannot build a
    /// single linear walking path.
    /// </summary>
    public static bool HasParallelRuns(Stairs stairs)
    {
        if (stairs == null)
        {
            return false;
        }

        Document document = stairs.Document;
        List<double> baseElevations = new();
        foreach (ElementId runId in stairs.GetStairsRuns())
        {
            if (document.GetElement(runId) is StairsRun run)
            {
                baseElevations.Add(Math.Round(run.BaseElevation / ElevationGridFeet));
            }
        }

        return baseElevations.Count > 1 && baseElevations.GroupBy(value => value).Any(group => group.Count() > 1);
    }

    /// <summary>
    /// Expands a <see cref="MultistoryStairs"/> member into its individual placement storeys when
    /// it spans more than one placement level. Returns false for regular single-storey stairs.
    /// </summary>
    public static bool TryExpandMultistoryStoreys(
        Stairs stairs,
        out IReadOnlyList<MultistoryStairStorey> storeys)
    {
        storeys = Array.Empty<MultistoryStairStorey>();
        if (stairs == null ||
            stairs.MultistoryStairsId == ElementId.InvalidElementId ||
            stairs.Document.GetElement(stairs.MultistoryStairsId) is not MultistoryStairs group)
        {
            return false;
        }

        ICollection<ElementId> placementIds;
        try
        {
            placementIds = group.GetStairsPlacementLevels(stairs);
        }
        catch (Exception)
        {
            return false;
        }

        if (placementIds == null || placementIds.Count <= 1)
        {
            return false;
        }

        Document document = stairs.Document;
        List<LevelElevationEntry> placementEntries = placementIds
            .Select(id => document.GetElement(id) as Level)
            .Where(level => level != null)
            .Select(level => new LevelElevationEntry(level!.Id.Value, level.ProjectElevation))
            .ToList();
        if (placementEntries.Count <= 1)
        {
            return false;
        }

        List<LevelElevationEntry> allDocumentLevels = new FilteredElementCollector(document)
            .OfClass(typeof(Level))
            .Cast<Level>()
            .Select(level => new LevelElevationEntry(level.Id.Value, level.ProjectElevation))
            .ToList();

        HashSet<long>? connectedIds = null;
        try
        {
            ISet<ElementId>? connected = group.GetAllConnectedLevels();
            if (connected != null && connected.Count > 0)
            {
                connectedIds = new HashSet<long>(connected.Select(id => id.Value));
            }
        }
        catch (Exception)
        {
        }

        double baseOffset = stairs.get_Parameter(BuiltInParameter.STAIRS_BASE_OFFSET)?.AsDouble() ?? 0d;
        storeys = MultistoryStairStoreyResolver.ExpandStoreys(
            placementEntries,
            allDocumentLevels,
            connectedIds,
            stairs.Height,
            baseOffset);
        return storeys.Count > 1;
    }

    /// <summary>
    /// Resolves every expanded storey of a multistory stair that starts or arrives on
    /// <paramref name="view"/>'s level. On an intermediate floor, returns both the arriving storey
    /// (<see cref="StairFloorSide.Upper"/>) and departing storey (<see cref="StairFloorSide.Lower"/>).
    /// </summary>
    public static IReadOnlyList<(MultistoryStairStorey Storey, StairFloorSide Side)> ResolveActiveMultistoryStoreys(
        Stairs stairs,
        ViewPlan? view,
        Func<XYZ, XYZ> toHost,
        IReadOnlyList<MultistoryStairStorey> storeys)
    {
        Level? viewLevel = view?.GenLevel;
        if (stairs == null || viewLevel == null || storeys == null || storeys.Count == 0)
        {
            return Array.Empty<(MultistoryStairStorey, StairFloorSide)>();
        }

        double linkZOffset = toHost(XYZ.Zero).Z;
        return MultistoryStairStoreyResolver.ResolveActiveStoreysOnLevel(
            storeys,
            viewLevel.ProjectElevation,
            linkZOffset,
            elevation => SitsOnAnyLevel(stairs.Document, elevation, toHost),
            LevelToleranceFeet);
    }

    /// <summary>
    /// Computes the stair's vertical span [bottomFeet, topFeet] in host project coordinates,
    /// using the expanded storey when supplied, otherwise the stair's parametric base/height or bbox.
    /// </summary>
    public static bool TryGetStairElevationSpanHostFeet(
        Stairs stairs,
        Func<XYZ, XYZ> toHost,
        MultistoryStairStorey? storey,
        out double bottomFeet,
        out double topFeet)
    {
        bottomFeet = 0d;
        topFeet = 0d;
        if (stairs == null)
        {
            return false;
        }

        if (storey.HasValue)
        {
            double linkZOffset = toHost(XYZ.Zero).Z;
            bottomFeet = storey.Value.BottomElevationFeet + linkZOffset;
            topFeet = storey.Value.TopElevationFeet + linkZOffset;
            if (topFeet < bottomFeet)
            {
                (bottomFeet, topFeet) = (topFeet, bottomFeet);
            }

            return true;
        }

        if (TryGetHostLevelElevation(stairs, BuiltInParameter.STAIRS_BASE_LEVEL_PARAM, toHost, out double baseLevel))
        {
            double baseOffset = stairs.get_Parameter(BuiltInParameter.STAIRS_BASE_OFFSET)?.AsDouble() ?? 0d;
            bottomFeet = baseLevel + baseOffset;
            if (stairs.Height > LevelToleranceFeet)
            {
                topFeet = bottomFeet + stairs.Height;
                return true;
            }

            if (TryGetHostLevelElevation(stairs, BuiltInParameter.STAIRS_TOP_LEVEL_PARAM, toHost, out double topLevel))
            {
                double topOffset = stairs.get_Parameter(BuiltInParameter.STAIRS_TOP_OFFSET)?.AsDouble() ?? 0d;
                topFeet = topLevel + topOffset;
                if (topFeet < bottomFeet)
                {
                    (bottomFeet, topFeet) = (topFeet, bottomFeet);
                }

                return true;
            }
        }

        BoundingBoxXYZ? box;
        try
        {
            box = stairs.get_BoundingBox(null);
        }
        catch (Exception)
        {
            box = null;
        }

        if (box == null)
        {
            return false;
        }

        Transform boxTransform = box.Transform ?? Transform.Identity;
        double minZ = double.MaxValue;
        double maxZ = double.MinValue;
        for (int i = 0; i < 8; i++)
        {
            XYZ localCorner = new(
                (i & 1) != 0 ? box.Max.X : box.Min.X,
                (i & 2) != 0 ? box.Max.Y : box.Min.Y,
                (i & 4) != 0 ? box.Max.Z : box.Min.Z);
            XYZ hostCorner = toHost(boxTransform.OfPoint(localCorner));
            if (hostCorner.Z < minZ) minZ = hostCorner.Z;
            if (hostCorner.Z > maxZ) maxZ = hostCorner.Z;
        }

        if (maxZ < minZ)
        {
            return false;
        }

        bottomFeet = minZ;
        topFeet = maxZ;
        return true;
    }

    /// <summary>
    /// A run on its own, for the runs of a stair that <see cref="TryRead"/> cannot read as one
    /// walking path, so their step lines still follow the rule's grid.
    /// </summary>
    public static bool TryReadRun(StairsRun run, Func<XYZ, Point2D> project, out StairPathPiece piece)
    {
        piece = null!;
        Polygon2D? footprint = TryFootprint(() => run.GetFootprintBoundary(), project);
        if (footprint == null)
        {
            return false;
        }

        List<Point2D> path;
        try
        {
            path = ProjectLoop(run.GetStairsPath(), project);
        }
        catch (Exception)
        {
            return false;
        }

        if (path.Count < 2)
        {
            return false;
        }

        piece = new StairPathPiece(StairPieceKind.Run, path, footprint, run.UniqueId);
        return true;
    }

    /// <summary>The stair's runs and landings from bottom to top, projected to export coordinates.</summary>
    public static bool TryRead(
        Stairs stairs,
        Func<XYZ, Point2D> project,
        out IReadOnlyList<StairPathPiece> pieces)
    {
        pieces = Array.Empty<StairPathPiece>();
        Document document = stairs.Document;

        List<(double Elevation, int Order, Element Element)> ordered = new();
        foreach (ElementId runId in stairs.GetStairsRuns())
        {
            if (document.GetElement(runId) is StairsRun run)
            {
                ordered.Add((run.BaseElevation, 1, run));
            }
        }

        foreach (ElementId landingId in stairs.GetStairsLandings())
        {
            if (document.GetElement(landingId) is StairsLanding landing)
            {
                ordered.Add((landing.BaseElevation, 0, landing));
            }
        }

        // A landing sits at the top elevation of the run below it, which is the base of the run
        // above, so it sorts between the two. Elevations are compared on a 0.01 ft grid so a
        // landing a hair above the next run's base still sorts before that run.
        ordered.Sort((left, right) =>
        {
            int byElevation = Math.Round(left.Elevation / ElevationGridFeet)
                .CompareTo(Math.Round(right.Elevation / ElevationGridFeet));
            return byElevation != 0 ? byElevation : left.Order.CompareTo(right.Order);
        });

        // The rule needs one walking path from bottom to top. A stair that branches into runs
        // side by side at the same height has no single path, so it keeps the view-based result.
        bool hasParallelRuns = ordered
            .Where(entry => entry.Element is StairsRun)
            .GroupBy(entry => Math.Round(entry.Elevation / ElevationGridFeet))
            .Any(group => group.Count() > 1);
        if (hasParallelRuns)
        {
            return false;
        }

        Dictionary<ElementId, IReadOnlyList<Point2D>> runPaths = new();
        foreach ((_, _, Element element) in ordered)
        {
            if (element is not StairsRun run)
            {
                continue;
            }

            try
            {
                List<Point2D> path = ProjectLoop(run.GetStairsPath(), project);
                if (path.Count >= 2)
                {
                    // A spiral or S-shaped run can't be cut straight across; keep the view's result.
                    if (!StairDrawingRule.CanCutAcross(path))
                    {
                        return false;
                    }

                    runPaths[run.Id] = path;
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        if (runPaths.Count == 0)
        {
            return false;
        }

        List<StairPathPiece> result = new(ordered.Count);
        for (int i = 0; i < ordered.Count; i++)
        {
            Element element = ordered[i].Element;
            Polygon2D? footprint = element switch
            {
                StairsRun run => TryFootprint(() => run.GetFootprintBoundary(), project),
                StairsLanding landing => TryFootprint(() => landing.GetFootprintBoundary(), project),
                _ => null,
            };
            if (footprint == null)
            {
                return false;
            }

            if (element is StairsRun stairsRun)
            {
                if (!runPaths.TryGetValue(stairsRun.Id, out IReadOnlyList<Point2D>? path))
                {
                    return false;
                }

                result.Add(new StairPathPiece(StairPieceKind.Run, path, footprint, stairsRun.UniqueId));
                continue;
            }

            // A landing's walking line joins the end of the run below to the start of the run above.
            IReadOnlyList<Point2D>? below = FindRunPath(ordered, runPaths, i, -1);
            IReadOnlyList<Point2D>? above = FindRunPath(ordered, runPaths, i, +1);
            IReadOnlyList<Point2D> landingPath = below != null && above != null
                ? new[] { below[below.Count - 1], above[0] }
                : new[] { below?[below.Count - 1] ?? above?[0] ?? default };
            result.Add(new StairPathPiece(StairPieceKind.Landing, landingPath, footprint, element.UniqueId));
        }

        pieces = result;
        return true;
    }

    private static IReadOnlyList<Point2D>? FindRunPath(
        List<(double Elevation, int Order, Element Element)> ordered,
        Dictionary<ElementId, IReadOnlyList<Point2D>> runPaths,
        int index,
        int step)
    {
        int next = index + step;
        if (next < 0 || next >= ordered.Count || ordered[next].Element is not StairsRun run)
        {
            return null;
        }

        return runPaths.TryGetValue(run.Id, out IReadOnlyList<Point2D>? path) ? path : null;
    }

    private static Polygon2D? TryFootprint(Func<CurveLoop> read, Func<XYZ, Point2D> project)
    {
        try
        {
            List<Point2D> ring = ProjectLoop(read(), project);
            if (ring.Count < 3)
            {
                return null;
            }

            ring.Add(ring[0]);
            return new Polygon2D(ring);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static List<Point2D> ProjectLoop(CurveLoop loop, Func<XYZ, Point2D> project)
    {
        List<Point2D> points = new();
        foreach (Curve curve in loop)
        {
            IList<XYZ> tessellated = curve.Tessellate();
            foreach (XYZ xyz in tessellated)
            {
                Point2D point = project(xyz);
                if (points.Count == 0 || !IsSamePoint(points[points.Count - 1], point))
                {
                    points.Add(point);
                }
            }
        }

        if (points.Count > 1 && IsSamePoint(points[0], points[points.Count - 1]))
        {
            points.RemoveAt(points.Count - 1);
        }

        return points;
    }

    private static bool SitsOnAnyLevel(Document document, double hostElevation, Func<XYZ, XYZ> toHost)
    {
        return new FilteredElementCollector(document)
            .OfClass(typeof(Level))
            .Cast<Level>()
            .Any(level => Math.Abs(toHost(new XYZ(0d, 0d, level.ProjectElevation)).Z - hostElevation) <= LevelToleranceFeet);
    }

    private static bool TryGetHostLevelElevation(
        Stairs stairs,
        BuiltInParameter parameter,
        Func<XYZ, XYZ> toHost,
        out double elevation)
    {
        elevation = 0d;
        ElementId? levelId = stairs.get_Parameter(parameter)?.AsElementId();
        if (levelId == null ||
            levelId == ElementId.InvalidElementId ||
            stairs.Document.GetElement(levelId) is not Level level)
        {
            return false;
        }

        elevation = toHost(new XYZ(0d, 0d, level.ProjectElevation)).Z;
        return true;
    }

    private static bool IsSamePoint(Point2D a, Point2D b)
    {
        return Math.Abs(a.X - b.X) <= 1e-6d && Math.Abs(a.Y - b.Y) <= 1e-6d;
    }
}
