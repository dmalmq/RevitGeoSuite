using System;
using System.Collections.Generic;
using System.Linq;
using NetTopologySuite.Geometries;
using RevitGeoSuite.Verticals.Attributes;
using RevitGeoSuite.Verticals.Diagnostics;
using RevitGeoSuite.Verticals.Geometry;
using RevitGeoSuite.Verticals.Specs;

namespace RevitGeoSuite.Verticals.Topology;

/// <summary>
/// Builds a Revit-API-independent run/landing connectivity graph, classifies <see cref="StairKind"/>,
/// computes exact mouth segments and climb azimuth, and builds Shapefile-safe <c>vc_*</c> attribute payloads.
/// </summary>
public static class StairTopologyBuilder
{
    private const double ElevationConnectionToleranceMeters = 0.25d;
    private const double FootprintTouchToleranceMeters = 0.15d;
    private const double MinimumValidAreaSquareMeters = 0.02d;
    private const double MinimumElevationRiseMeters = 0.05d;

    public static StairTopology Build(StairSpec spec)
    {
        if (spec is null)
        {
            throw new ArgumentNullException(nameof(spec));
        }

        List<VerticalDiagnostic> diagnostics = new List<VerticalDiagnostic>();
        List<PreparedRun> preparedRuns = new List<PreparedRun>();
        List<PreparedLanding> preparedLandings = new List<PreparedLanding>();

        // Sort inputs deterministically by ID for order-independent topology outputs.
        List<StairRunSpec> sortedRuns = spec.Runs
            .OrderBy(r => r.BaseElevationMeters)
            .ThenBy(r => r.RunId, StringComparer.Ordinal)
            .ToList();

        List<StairLandingSpec> sortedLandings = spec.Landings
            .OrderBy(l => l.ElevationMeters)
            .ThenBy(l => l.LandingId, StringComparer.Ordinal)
            .ToList();

        for (int i = 0; i < sortedLandings.Count; i++)
        {
            StairLandingSpec landing = sortedLandings[i];
            NetTopologySuite.Geometries.Geometry? geom = NtsGeometryHelper.ToNtsGeometry(landing.Footprint);
            if (geom is null || geom.Area < MinimumValidAreaSquareMeters)
            {
                diagnostics.Add(new VerticalDiagnostic(
                    VerticalDiagnosticSeverity.Warning,
                    "DEGENERATE_LANDING_FOOTPRINT",
                    $"Landing '{landing.LandingId}' has degenerate footprint area ({geom?.Area ?? 0d:F4} m²).",
                    landing.LandingId));
                continue;
            }

            Point ip = geom.InteriorPoint;
            preparedLandings.Add(new PreparedLanding(landing, geom, new VerticalPoint2D(ip.X, ip.Y)));
        }

        for (int i = 0; i < sortedRuns.Count; i++)
        {
            StairRunSpec run = sortedRuns[i];
            VerticalPolyline2D path = new VerticalPolyline2D(run.RunPath);
            NetTopologySuite.Geometries.Geometry? geom = NtsGeometryHelper.ToNtsGeometry(run.Footprint);

            if (!path.IsValid)
            {
                diagnostics.Add(new VerticalDiagnostic(
                    VerticalDiagnosticSeverity.Warning,
                    "EMPTY_RUN_PATH",
                    $"Run '{run.RunId}' does not have a valid walking path.",
                    run.RunId));
                continue;
            }

            if (geom is null || geom.Area < MinimumValidAreaSquareMeters)
            {
                diagnostics.Add(new VerticalDiagnostic(
                    VerticalDiagnosticSeverity.Warning,
                    "DEGENERATE_FOOTPRINT",
                    $"Run '{run.RunId}' has degenerate footprint area ({geom?.Area ?? 0d:F4} m²).",
                    run.RunId));
                continue;
            }

            if (run.TopElevationMeters <= run.BaseElevationMeters + MinimumElevationRiseMeters)
            {
                diagnostics.Add(new VerticalDiagnostic(
                    VerticalDiagnosticSeverity.Warning,
                    "INVALID_RUN_SPAN",
                    $"Run '{run.RunId}' has non-positive vertical rise ({run.BaseElevationMeters:F3} m -> {run.TopElevationMeters:F3} m).",
                    run.RunId));
                continue;
            }

            preparedRuns.Add(new PreparedRun(run, path, geom));
        }

        if (preparedRuns.Count == 0)
        {
            diagnostics.Add(new VerticalDiagnostic(
                VerticalDiagnosticSeverity.Error,
                "NO_VALID_RUNS",
                $"Stair '{spec.GroupId}' contains no valid runs."));

            VerticalCirculationAttributes emptyAttrs = new VerticalCirculationAttributes(
                spec.GroupId,
                VerticalUnitRole.Combined,
                StairKind.Irregular,
                VerticalFloorSide.Lower,
                0d,
                spec.BaseElevationMeters,
                spec.TopElevationMeters,
                0,
                0d);

            return new StairTopology(
                spec.GroupId,
                spec.MultistoryKey,
                StairKind.Irregular,
                spec.BaseLevelId,
                spec.BaseElevationMeters,
                spec.TopLevelId,
                spec.TopElevationMeters,
                Array.Empty<StairTopologyNode>(),
                Array.Empty<StairTopologyEdge>(),
                Array.Empty<MouthSegment>(),
                0d,
                0,
                0d,
                emptyAttrs,
                diagnostics);
        }

        // Build nodes: start with one candidate node per landing, then attach run endpoints to landings
        // or merge directly touching run endpoints into shared transition/fork nodes.
        List<MutableNode> mutableNodes = new List<MutableNode>();
        Dictionary<string, MutableNode> landingNodes = new Dictionary<string, MutableNode>(StringComparer.Ordinal);

        for (int i = 0; i < preparedLandings.Count; i++)
        {
            PreparedLanding pl = preparedLandings[i];
            MutableNode node = new MutableNode(
                $"landing:{pl.Spec.LandingId}",
                pl.Center,
                pl.Spec.ElevationMeters,
                pl.Spec.LandingId,
                pl.Geometry);
            mutableNodes.Add(node);
            landingNodes[pl.Spec.LandingId] = node;
        }

        Dictionary<string, MutableNode> runStartNode = new Dictionary<string, MutableNode>(StringComparer.Ordinal);
        Dictionary<string, MutableNode> runEndNode = new Dictionary<string, MutableNode>(StringComparer.Ordinal);
        int freeNodeCounter = 0;

        for (int i = 0; i < preparedRuns.Count; i++)
        {
            PreparedRun pr = preparedRuns[i];
            MutableNode? matchedStart = FindMatchingNode(
                mutableNodes,
                pr.Path.StartPoint,
                pr.Spec.BaseElevationMeters,
                pr.Geometry,
                pr.Spec.ActualRunWidthMeters);

            if (matchedStart is null)
            {
                matchedStart = new MutableNode(
                    $"node:{++freeNodeCounter}",
                    pr.Path.StartPoint,
                    pr.Spec.BaseElevationMeters,
                    null,
                    null);
                mutableNodes.Add(matchedStart);
            }

            matchedStart.OutgoingRuns.Add(pr.Spec.RunId);
            runStartNode[pr.Spec.RunId] = matchedStart;

            MutableNode? matchedEnd = FindMatchingNode(
                mutableNodes,
                pr.Path.EndPoint,
                pr.Spec.TopElevationMeters,
                pr.Geometry,
                pr.Spec.ActualRunWidthMeters,
                excludeNode: matchedStart);

            if (matchedEnd is null)
            {
                matchedEnd = new MutableNode(
                    $"node:{++freeNodeCounter}",
                    pr.Path.EndPoint,
                    pr.Spec.TopElevationMeters,
                    null,
                    null);
                mutableNodes.Add(matchedEnd);
            }

            matchedEnd.IncomingRuns.Add(pr.Spec.RunId);
            runEndNode[pr.Spec.RunId] = matchedEnd;
        }

        // Materialize classified nodes (drop completely isolated unused landings from node graph, or keep as warning).
        List<StairTopologyNode> nodes = new List<StairTopologyNode>(mutableNodes.Count);
        Dictionary<string, StairNodeKind> nodeKinds = new Dictionary<string, StairNodeKind>(StringComparer.Ordinal);
        for (int i = 0; i < mutableNodes.Count; i++)
        {
            MutableNode mn = mutableNodes[i];
            if (mn.IncomingRuns.Count == 0 && mn.OutgoingRuns.Count == 0)
            {
                continue;
            }

            StairNodeKind kind = ClassifyNode(mn);
            nodeKinds[mn.NodeId] = kind;
            nodes.Add(new StairTopologyNode(
                mn.NodeId,
                kind,
                mn.Position,
                mn.ElevationMeters,
                mn.LandingId,
                mn.IncomingRuns.OrderBy(id => id, StringComparer.Ordinal).ToArray(),
                mn.OutgoingRuns.OrderBy(id => id, StringComparer.Ordinal).ToArray()));
        }

        // Materialize edges and exact mouth segments.
        List<StairTopologyEdge> edges = new List<StairTopologyEdge>(preparedRuns.Count);
        List<MouthSegment> mouths = new List<MouthSegment>(preparedRuns.Count * 2);

        for (int i = 0; i < preparedRuns.Count; i++)
        {
            PreparedRun pr = preparedRuns[i];
            PathSample2D startSample = pr.Path.SampleAtDistance(0d);
            PathSample2D endSample = pr.Path.SampleAtDistance(pr.Path.LengthMeters);
            VerticalPoint2D avgVec = (pr.Path.EndPoint - pr.Path.StartPoint).Normalized();
            if (avgVec.LengthSquared < 0.5d)
            {
                avgVec = startSample.TangentUnit;
            }

            (double netTurn, double absTurn, bool hasSignReversal) = pr.Path.ComputeTurnMetrics();

            MutableNode fromNode = runStartNode[pr.Spec.RunId];
            MutableNode toNode = runEndNode[pr.Spec.RunId];

            edges.Add(new StairTopologyEdge(
                pr.Spec.RunId,
                fromNode.NodeId,
                toNode.NodeId,
                pr.Spec.BaseElevationMeters,
                pr.Spec.TopElevationMeters,
                pr.Path.LengthMeters,
                startSample.TangentUnit,
                endSample.TangentUnit,
                VerticalCirculationAttributes.ComputeAzimuthDegrees(startSample.TangentUnit.X, startSample.TangentUnit.Y),
                VerticalCirculationAttributes.ComputeAzimuthDegrees(endSample.TangentUnit.X, endSample.TangentUnit.Y),
                VerticalCirculationAttributes.ComputeAzimuthDegrees(avgVec.X, avgVec.Y),
                netTurn,
                absTurn,
                hasSignReversal));

            MouthRole startRole = nodeKinds.TryGetValue(fromNode.NodeId, out StairNodeKind fk) && fk == StairNodeKind.StartMouth
                ? MouthRole.Entry
                : MouthRole.Intermediate;

            MouthRole endRole = nodeKinds.TryGetValue(toNode.NodeId, out StairNodeKind tk) && tk == StairNodeKind.EndMouth
                ? MouthRole.Exit
                : MouthRole.Intermediate;

            mouths.Add(BuildMouthSegment(pr, atStart: true, startSample, pr.Spec.BaseElevationMeters, startRole, diagnostics));
            mouths.Add(BuildMouthSegment(pr, atStart: false, endSample, pr.Spec.TopElevationMeters, endRole, diagnostics));
        }

        // Auto-classify StairKind from topology and turn angles.
        StairKind stairKind = ClassifyStairKind(spec, preparedRuns, nodes, edges);

        // Compute primary climb azimuth from lowest entry edge (fallback to first edge).
        StairTopologyEdge primaryEdge = edges
            .OrderBy(e => nodeKinds.TryGetValue(e.FromNodeId, out StairNodeKind k) && k == StairNodeKind.StartMouth ? 0 : 1)
            .ThenBy(e => e.BaseElevationMeters)
            .ThenBy(e => e.RunId, StringComparer.Ordinal)
            .First();
        double climbAzimuth = primaryEdge.AverageAzimuthDegrees;

        int totalRisers = preparedRuns.Sum(r => Math.Max(0, r.Spec.RiserCount));
        double repWidth = preparedRuns
            .Select(r => r.Spec.ActualRunWidthMeters > 0d
                ? r.Spec.ActualRunWidthMeters
                : (mouths.FirstOrDefault(m => m.RunId == r.Spec.RunId)?.WidthMeters ?? 0d))
            .Where(w => w > 0d)
            .DefaultIfEmpty(0d)
            .Average();

        VerticalCirculationAttributes baseAttributes = new VerticalCirculationAttributes(
            spec.GroupId,
            VerticalUnitRole.Combined,
            stairKind,
            VerticalFloorSide.Lower,
            climbAzimuth,
            spec.BaseElevationMeters,
            spec.TopElevationMeters,
            totalRisers,
            repWidth);

        return new StairTopology(
            spec.GroupId,
            spec.MultistoryKey,
            stairKind,
            spec.BaseLevelId,
            spec.BaseElevationMeters,
            spec.TopLevelId,
            spec.TopElevationMeters,
            nodes,
            edges,
            mouths,
            climbAzimuth,
            totalRisers,
            repWidth,
            baseAttributes,
            diagnostics);
    }

    private static MutableNode? FindMatchingNode(
        List<MutableNode> candidates,
        VerticalPoint2D endpoint,
        double elevationMeters,
        NetTopologySuite.Geometries.Geometry runGeometry,
        double runWidthMeters,
        MutableNode? excludeNode = null)
    {
        double pointTolerance = Math.Max(0.5d * Math.Max(0.5d, runWidthMeters), 0.75d);
        Point endPt = NtsGeometryHelper.Factory.CreatePoint(new Coordinate(endpoint.X, endpoint.Y));
        NetTopologySuite.Geometries.Geometry endpointRegion =
            NtsGeometryHelper.SafeIntersection(runGeometry, endPt.Buffer(pointTolerance)) ?? endPt;

        MutableNode? best = null;
        double bestPointDist = double.PositiveInfinity;
        double bestLocalPolyDist = double.PositiveInfinity;

        for (int i = 0; i < candidates.Count; i++)
        {
            MutableNode c = candidates[i];
            if (ReferenceEquals(c, excludeNode))
            {
                continue;
            }

            if (Math.Abs(c.ElevationMeters - elevationMeters) > ElevationConnectionToleranceMeters)
            {
                continue;
            }

            if (c.LandingGeometry != null)
            {
                double ptDist = c.LandingGeometry.Distance(endPt);
                double localPolyDist = c.LandingGeometry.Distance(endpointRegion);
                if (ptDist <= pointTolerance || localPolyDist <= FootprintTouchToleranceMeters)
                {
                    if (ptDist < bestPointDist - 1e-6d ||
                        (Math.Abs(ptDist - bestPointDist) <= 1e-6d && localPolyDist < bestLocalPolyDist - 1e-6d))
                    {
                        bestPointDist = ptDist;
                        bestLocalPolyDist = localPolyDist;
                        best = c;
                    }
                }
            }
            else
            {
                double ptDist = c.Position.DistanceTo(endpoint);
                if (ptDist <= pointTolerance &&
                    (ptDist < bestPointDist - 1e-6d ||
                     (Math.Abs(ptDist - bestPointDist) <= 1e-6d && ptDist < bestLocalPolyDist - 1e-6d)))
                {
                    bestPointDist = ptDist;
                    bestLocalPolyDist = ptDist;
                    best = c;
                }
            }
        }

        return best;
    }

    private static StairNodeKind ClassifyNode(MutableNode node)
    {
        int inCount = node.IncomingRuns.Count;
        int outCount = node.OutgoingRuns.Count;

        if ((inCount >= 2 && outCount >= 1) || (outCount >= 2 && inCount >= 1) || (inCount >= 2 && outCount >= 2))
        {
            return StairNodeKind.BranchFork;
        }

        if (inCount == 0 && outCount >= 2)
        {
            return StairNodeKind.BranchFork;
        }

        if (outCount == 0 && inCount >= 2)
        {
            return StairNodeKind.BranchFork;
        }

        if (inCount == 0 && outCount == 1)
        {
            return StairNodeKind.StartMouth;
        }

        if (outCount == 0 && inCount == 1)
        {
            return StairNodeKind.EndMouth;
        }

        return node.LandingId != null ? StairNodeKind.LandingJunction : StairNodeKind.RunTransition;
    }

    private static StairKind ClassifyStairKind(
        StairSpec spec,
        List<PreparedRun> preparedRuns,
        List<StairTopologyNode> nodes,
        List<StairTopologyEdge> edges)
    {
        if (edges.Count == 0 || spec.TopElevationMeters <= spec.BaseElevationMeters + MinimumElevationRiseMeters)
        {
            return StairKind.Irregular;
        }

        bool hasBranchFork = nodes.Any(n => n.Kind == StairNodeKind.BranchFork);
        bool isConnected = IsGraphConnected(nodes, edges);

        if (hasBranchFork)
        {
            if (edges.Count == 3 && isConnected)
            {
                return StairKind.T;
            }

            return StairKind.Assembly;
        }

        if (edges.Count == 1)
        {
            StairTopologyEdge edge = edges[0];
            PreparedRun run = preparedRuns[0];
            double absNet = Math.Abs(edge.NetTurnDegrees);
            double absCum = edge.CumulativeAbsTurnDegrees;

            if (edge.HasTurnSignReversal || absCum > 215d)
            {
                return StairKind.Irregular;
            }

            if (absCum < 30d && absNet < 30d)
            {
                return StairKind.Straight;
            }

            if (absNet >= 60d && absNet <= 120d && Math.Abs(absCum - absNet) <= 25d)
            {
                return StairKind.L;
            }

            if (absNet >= 150d && absNet <= 210d && Math.Abs(absCum - absNet) <= 30d)
            {
                return StairKind.U;
            }

            return run.Spec.IsCurved || run.Spec.IsWinder ? StairKind.Irregular : StairKind.Straight;
        }

        if (edges.Count == 2)
        {
            if (!isConnected)
            {
                return StairKind.Irregular;
            }

            // Order along the directed connection: first -> shared node -> second.
            StairTopologyEdge first = edges[0];
            StairTopologyEdge second = edges[1];
            if (second.ToNodeId == first.FromNodeId)
            {
                (first, second) = (second, first);
            }

            double dot = NtsGeometryHelper.Clamp(
                VerticalPoint2D.Dot(first.ExitTangentUnit, second.EntryTangentUnit),
                -1d,
                1d);
            double cross = VerticalPoint2D.Cross(first.ExitTangentUnit, second.EntryTangentUnit);
            double junctionSignedDeg = Math.Atan2(cross, dot) * (180d / Math.PI);

            // For exact 180-deg switchbacks, align sign with any existing internal turn sense so we do not
            // create an artificial sign reversal at the +/-180 deg branch cut.
            if (Math.Abs(Math.Abs(junctionSignedDeg) - 180d) <= 1e-3d)
            {
                double internalSum = first.NetTurnDegrees + second.NetTurnDegrees;
                if (internalSum < -1e-3d)
                {
                    junctionSignedDeg = -180d;
                }
            }

            double totalNetTurn = first.NetTurnDegrees + junctionSignedDeg + second.NetTurnDegrees;
            double totalAbsTurn = first.CumulativeAbsTurnDegrees + Math.Abs(junctionSignedDeg) + second.CumulativeAbsTurnDegrees;

            double positiveTurns = 0d;
            double negativeTurns = 0d;
            double[] components = { first.NetTurnDegrees, junctionSignedDeg, second.NetTurnDegrees };
            for (int i = 0; i < components.Length; i++)
            {
                if (components[i] > 0d)
                {
                    positiveTurns += components[i];
                }
                else if (components[i] < 0d)
                {
                    negativeTurns += -components[i];
                }
            }

            bool hasSignReversal = first.HasTurnSignReversal
                || second.HasTurnSignReversal
                || (positiveTurns >= 25d && negativeTurns >= 25d);

            double absNet = Math.Abs(totalNetTurn);
            if (hasSignReversal || totalAbsTurn > 215d)
            {
                return StairKind.Irregular;
            }

            if (totalAbsTurn < 30d && absNet < 30d)
            {
                return StairKind.Straight;
            }

            if (absNet >= 60d && absNet <= 120d && Math.Abs(totalAbsTurn - absNet) <= 25d)
            {
                return StairKind.L;
            }

            if (absNet >= 150d && absNet <= 210d && Math.Abs(totalAbsTurn - absNet) <= 30d)
            {
                return StairKind.U;
            }

            return StairKind.Irregular;
        }

        // 3+ runs without a simple 3-run T fork -> Assembly.
        return StairKind.Assembly;
    }

    private static bool IsGraphConnected(List<StairTopologyNode> nodes, List<StairTopologyEdge> edges)
    {
        if (edges.Count <= 1)
        {
            return true;
        }

        Dictionary<string, List<string>> adj = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        for (int i = 0; i < edges.Count; i++)
        {
            StairTopologyEdge e = edges[i];
            if (!adj.TryGetValue(e.FromNodeId, out List<string>? fromList))
            {
                fromList = new List<string>();
                adj[e.FromNodeId] = fromList;
            }

            if (!adj.TryGetValue(e.ToNodeId, out List<string>? toList))
            {
                toList = new List<string>();
                adj[e.ToNodeId] = toList;
            }

            fromList.Add(e.ToNodeId);
            toList.Add(e.FromNodeId);
        }

        HashSet<string> visited = new HashSet<string>(StringComparer.Ordinal);
        Queue<string> queue = new Queue<string>();
        string start = edges[0].FromNodeId;
        visited.Add(start);
        queue.Enqueue(start);

        while (queue.Count > 0)
        {
            string curr = queue.Dequeue();
            if (!adj.TryGetValue(curr, out List<string>? neighbors))
            {
                continue;
            }

            for (int i = 0; i < neighbors.Count; i++)
            {
                if (visited.Add(neighbors[i]))
                {
                    queue.Enqueue(neighbors[i]);
                }
            }
        }

        for (int i = 0; i < edges.Count; i++)
        {
            if (!visited.Contains(edges[i].FromNodeId) || !visited.Contains(edges[i].ToNodeId))
            {
                return false;
            }
        }

        return true;
    }

    private static MouthSegment BuildMouthSegment(
        PreparedRun run,
        bool atStart,
        PathSample2D endSample,
        double elevationMeters,
        MouthRole role,
        List<VerticalDiagnostic> diagnostics)
    {
        VerticalSegment2D? chord = NtsGeometryHelper.ComputeCrossSectionChord(
            run.Geometry,
            endSample.Point,
            endSample.TangentUnit,
            run.Spec.ActualRunWidthMeters);

        if (!chord.HasValue)
        {
            double nudge = Math.Min(0.02d, run.Path.LengthMeters * 0.05d);
            double sampleDist = atStart ? nudge : Math.Max(0d, run.Path.LengthMeters - nudge);
            PathSample2D nudgedSample = run.Path.SampleAtDistance(sampleDist);
            VerticalSegment2D? nudgedChord = NtsGeometryHelper.ComputeCrossSectionChord(
                run.Geometry,
                nudgedSample.Point,
                nudgedSample.TangentUnit,
                run.Spec.ActualRunWidthMeters);
            if (nudgedChord.HasValue)
            {
                VerticalPoint2D shift = endSample.Point - nudgedSample.Point;
                chord = new VerticalSegment2D(nudgedChord.Value.Start + shift, nudgedChord.Value.End + shift);
            }
        }

        if (!chord.HasValue)
        {
            double halfWidth = Math.Max(0.25d, run.Spec.ActualRunWidthMeters * 0.5d);
            VerticalPoint2D normal = endSample.TangentUnit.PerpendicularLeft();
            chord = new VerticalSegment2D(
                endSample.Point - (normal * halfWidth),
                endSample.Point + (normal * halfWidth));
            diagnostics.Add(new VerticalDiagnostic(
                VerticalDiagnosticSeverity.Info,
                "FALLBACK_MOUTH_USED",
                $"Used parametric width fallback for {(atStart ? "entry" : "exit")} mouth of run '{run.Spec.RunId}'.",
                run.Spec.RunId));
        }

        return new MouthSegment(
            run.Spec.RunId,
            chord.Value,
            endSample.TangentUnit,
            elevationMeters,
            role);
    }

    private sealed class PreparedRun
    {
        public PreparedRun(StairRunSpec spec, VerticalPolyline2D path, NetTopologySuite.Geometries.Geometry geometry)
        {
            Spec = spec;
            Path = path;
            Geometry = geometry;
        }

        public StairRunSpec Spec { get; }

        public VerticalPolyline2D Path { get; }

        public NetTopologySuite.Geometries.Geometry Geometry { get; }
    }

    private sealed class PreparedLanding
    {
        public PreparedLanding(StairLandingSpec spec, NetTopologySuite.Geometries.Geometry geometry, VerticalPoint2D center)
        {
            Spec = spec;
            Geometry = geometry;
            Center = center;
        }

        public StairLandingSpec Spec { get; }

        public NetTopologySuite.Geometries.Geometry Geometry { get; }

        public VerticalPoint2D Center { get; }
    }

    private sealed class MutableNode
    {
        public MutableNode(
            string nodeId,
            VerticalPoint2D position,
            double elevationMeters,
            string? landingId,
            NetTopologySuite.Geometries.Geometry? landingGeometry)
        {
            NodeId = nodeId;
            Position = position;
            ElevationMeters = elevationMeters;
            LandingId = landingId;
            LandingGeometry = landingGeometry;
        }

        public string NodeId { get; }

        public VerticalPoint2D Position { get; }

        public double ElevationMeters { get; }

        public string? LandingId { get; }

        public NetTopologySuite.Geometries.Geometry? LandingGeometry { get; }

        public List<string> IncomingRuns { get; } = new List<string>();

        public List<string> OutgoingRuns { get; } = new List<string>();
    }
}
