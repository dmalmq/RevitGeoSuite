using System;
using System.Collections.Generic;
using RevitGeoSuite.FloorPlanExport.Core.Models;

namespace RevitGeoSuite.FloorPlanExport.Core.Preview;

/// <summary>
/// Thins rings and lines for the preview payload without losing their corners. It is a greedy
/// Ramer-Douglas-Peucker: starting from the end points, it keeps adding the vertex that lies
/// farthest from the outline kept so far, until the point budget is spent or every vertex left
/// lies on that outline. The sharpest corners therefore always go in first, and vertices on a
/// straight edge never use up the budget.
/// </summary>
public static class PreviewShapeSimplifier
{
    // Vertices this close to the outline kept so far count as on it: float noise, not corners.
    private const double OnOutlineTolerance = 1e-9;

    /// <summary>
    /// Returns <paramref name="ring"/> with at most <paramref name="maxPoints"/> points, closing
    /// point included. A ring that already fits comes back unchanged.
    /// </summary>
    public static IReadOnlyList<Point2D> SimplifyClosedRing(IReadOnlyList<Point2D> ring, int maxPoints)
    {
        if (ring is null)
        {
            throw new ArgumentNullException(nameof(ring));
        }

        if (ring.Count <= maxPoints || maxPoints < 4)
        {
            return ring;
        }

        int vertexCount = SamePoint(ring[0], ring[ring.Count - 1]) ? ring.Count - 1 : ring.Count;
        if (vertexCount < 3)
        {
            return ring;
        }

        // Split the ring at two vertices that are surely corners: the one farthest from the
        // first vertex, and the one farthest from that. Both lie on the ring's convex hull.
        int a = FarthestFrom(ring, vertexCount, ring[0]);
        int b = FarthestFrom(ring, vertexCount, ring[a]);
        if (a == b)
        {
            return ring;
        }

        // Unroll the ring into an open path that starts and ends at vertex a.
        Point2D[] path = new Point2D[vertexCount + 1];
        for (int i = 0; i <= vertexCount; i++)
        {
            path[i] = ring[(a + i) % vertexCount];
        }

        int split = (b - a + vertexCount) % vertexCount;
        bool[] keep = new bool[path.Length];
        keep[0] = keep[split] = keep[path.Length - 1] = true;
        KeepFarthestVertices(path, keep, new[] { (0, split), (split, path.Length - 1) }, maxPoints - 3);
        return Collect(path, keep);
    }

    /// <summary>
    /// Returns <paramref name="line"/> with at most <paramref name="maxPoints"/> points, both end
    /// points included. A line that already fits comes back unchanged.
    /// </summary>
    public static IReadOnlyList<Point2D> SimplifyOpenLine(IReadOnlyList<Point2D> line, int maxPoints)
    {
        if (line is null)
        {
            throw new ArgumentNullException(nameof(line));
        }

        if (line.Count <= maxPoints || maxPoints < 2)
        {
            return line;
        }

        Point2D[] path = new Point2D[line.Count];
        for (int i = 0; i < line.Count; i++)
        {
            path[i] = line[i];
        }

        bool[] keep = new bool[path.Length];
        keep[0] = keep[path.Length - 1] = true;
        KeepFarthestVertices(path, keep, new[] { (0, path.Length - 1) }, maxPoints - 2);
        return Collect(path, keep);
    }

    private static void KeepFarthestVertices(Point2D[] path, bool[] keep, IEnumerable<(int Start, int End)> spans, int budget)
    {
        List<Candidate> candidates = new();
        foreach ((int start, int end) in spans)
        {
            AddCandidate(path, start, end, candidates);
        }

        while (budget > 0 && candidates.Count > 0)
        {
            int best = 0;
            for (int i = 1; i < candidates.Count; i++)
            {
                if (candidates[i].Distance > candidates[best].Distance)
                {
                    best = i;
                }
            }

            Candidate chosen = candidates[best];
            candidates[best] = candidates[candidates.Count - 1];
            candidates.RemoveAt(candidates.Count - 1);

            keep[chosen.Index] = true;
            budget--;
            AddCandidate(path, chosen.Start, chosen.Index, candidates);
            AddCandidate(path, chosen.Index, chosen.End, candidates);
        }
    }

    /// <summary>Adds the vertex between <paramref name="start"/> and <paramref name="end"/> that lies farthest off their chord, if any lies measurably off it.</summary>
    private static void AddCandidate(Point2D[] path, int start, int end, List<Candidate> candidates)
    {
        int farthest = -1;
        double farthestDistance = OnOutlineTolerance;
        for (int i = start + 1; i < end; i++)
        {
            double distance = DistanceToSegment(path[i], path[start], path[end]);
            if (distance > farthestDistance)
            {
                farthest = i;
                farthestDistance = distance;
            }
        }

        if (farthest >= 0)
        {
            candidates.Add(new Candidate(start, farthest, end, farthestDistance));
        }
    }

    private static List<Point2D> Collect(Point2D[] path, bool[] keep)
    {
        List<Point2D> result = new();
        for (int i = 0; i < path.Length; i++)
        {
            if (keep[i])
            {
                result.Add(path[i]);
            }
        }

        return result;
    }

    private static int FarthestFrom(IReadOnlyList<Point2D> ring, int vertexCount, Point2D origin)
    {
        int farthest = 0;
        double farthestDistance = -1d;
        for (int i = 0; i < vertexCount; i++)
        {
            double dx = ring[i].X - origin.X;
            double dy = ring[i].Y - origin.Y;
            double distance = (dx * dx) + (dy * dy);
            if (distance > farthestDistance)
            {
                farthest = i;
                farthestDistance = distance;
            }
        }

        return farthest;
    }

    internal static double DistanceToSegment(Point2D point, Point2D start, Point2D end)
    {
        double dx = end.X - start.X;
        double dy = end.Y - start.Y;
        double lengthSquared = (dx * dx) + (dy * dy);
        double t = lengthSquared <= 0d
            ? 0d
            : Math.Max(0d, Math.Min(1d, (((point.X - start.X) * dx) + ((point.Y - start.Y) * dy)) / lengthSquared));
        double px = start.X + (t * dx) - point.X;
        double py = start.Y + (t * dy) - point.Y;
        return Math.Sqrt((px * px) + (py * py));
    }

    private static bool SamePoint(Point2D a, Point2D b)
    {
        return Math.Abs(a.X - b.X) < 1e-9 && Math.Abs(a.Y - b.Y) < 1e-9;
    }

    private readonly struct Candidate
    {
        public Candidate(int start, int index, int end, double distance)
        {
            Start = start;
            Index = index;
            End = end;
            Distance = distance;
        }

        public int Start { get; }

        public int Index { get; }

        public int End { get; }

        public double Distance { get; }
    }
}
