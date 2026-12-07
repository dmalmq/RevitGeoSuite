using System;
using System.Collections.Generic;
using RevitGeoSuite.Verticals.Attributes;
using RevitGeoSuite.Verticals.Diagnostics;
using RevitGeoSuite.Verticals.Geometry;
using RevitGeoSuite.Verticals.Specs;

namespace RevitGeoSuite.Verticals.Topology;

public enum StairNodeKind
{
    StartMouth = 0,
    EndMouth = 1,
    LandingJunction = 2,
    BranchFork = 3,
    RunTransition = 4,
}

public sealed class StairTopologyNode
{
    public StairTopologyNode(
        string nodeId,
        StairNodeKind kind,
        VerticalPoint2D position,
        double elevationMeters,
        string? landingId,
        IReadOnlyList<string> incomingRunIds,
        IReadOnlyList<string> outgoingRunIds)
    {
        NodeId = nodeId ?? throw new ArgumentNullException(nameof(nodeId));
        Kind = kind;
        Position = position;
        ElevationMeters = elevationMeters;
        LandingId = landingId;
        IncomingRunIds = incomingRunIds ?? Array.Empty<string>();
        OutgoingRunIds = outgoingRunIds ?? Array.Empty<string>();
    }

    public string NodeId { get; }

    public StairNodeKind Kind { get; }

    public VerticalPoint2D Position { get; }

    public double ElevationMeters { get; }

    public string? LandingId { get; }

    public IReadOnlyList<string> IncomingRunIds { get; }

    public IReadOnlyList<string> OutgoingRunIds { get; }
}

public sealed class StairTopologyEdge
{
    public StairTopologyEdge(
        string runId,
        string fromNodeId,
        string toNodeId,
        double baseElevationMeters,
        double topElevationMeters,
        double pathLengthMeters,
        VerticalPoint2D entryTangentUnit,
        VerticalPoint2D exitTangentUnit,
        double entryAzimuthDegrees,
        double exitAzimuthDegrees,
        double averageAzimuthDegrees,
        double netTurnDegrees,
        double cumulativeAbsTurnDegrees,
        bool hasTurnSignReversal)
    {
        RunId = runId ?? throw new ArgumentNullException(nameof(runId));
        FromNodeId = fromNodeId ?? throw new ArgumentNullException(nameof(fromNodeId));
        ToNodeId = toNodeId ?? throw new ArgumentNullException(nameof(toNodeId));
        BaseElevationMeters = baseElevationMeters;
        TopElevationMeters = topElevationMeters;
        PathLengthMeters = pathLengthMeters;
        EntryTangentUnit = entryTangentUnit;
        ExitTangentUnit = exitTangentUnit;
        EntryAzimuthDegrees = entryAzimuthDegrees;
        ExitAzimuthDegrees = exitAzimuthDegrees;
        AverageAzimuthDegrees = averageAzimuthDegrees;
        NetTurnDegrees = netTurnDegrees;
        CumulativeAbsTurnDegrees = cumulativeAbsTurnDegrees;
        HasTurnSignReversal = hasTurnSignReversal;
    }

    public string RunId { get; }

    public string FromNodeId { get; }

    public string ToNodeId { get; }

    public double BaseElevationMeters { get; }

    public double TopElevationMeters { get; }

    public double PathLengthMeters { get; }

    public VerticalPoint2D EntryTangentUnit { get; }

    public VerticalPoint2D ExitTangentUnit { get; }

    public double EntryAzimuthDegrees { get; }

    public double ExitAzimuthDegrees { get; }

    public double AverageAzimuthDegrees { get; }

    public double NetTurnDegrees { get; }

    public double CumulativeAbsTurnDegrees { get; }

    public bool HasTurnSignReversal { get; }
}

/// <summary>
/// Classified run-landing connectivity topology, mouths, azimuth, and Shapefile-safe base attributes of a stair.
/// </summary>
public sealed class StairTopology
{
    public StairTopology(
        string groupId,
        string? multistoryKey,
        StairKind stairKind,
        string baseLevelId,
        double baseElevationMeters,
        string topLevelId,
        double topElevationMeters,
        IReadOnlyList<StairTopologyNode> nodes,
        IReadOnlyList<StairTopologyEdge> edges,
        IReadOnlyList<MouthSegment> mouths,
        double climbAzimuthDegrees,
        int totalRiserCount,
        double representativeWidthMeters,
        VerticalCirculationAttributes baseAttributes,
        IReadOnlyList<VerticalDiagnostic> diagnostics)
    {
        GroupId = groupId ?? throw new ArgumentNullException(nameof(groupId));
        MultistoryKey = multistoryKey;
        StairKind = stairKind;
        BaseLevelId = baseLevelId ?? throw new ArgumentNullException(nameof(baseLevelId));
        BaseElevationMeters = baseElevationMeters;
        TopLevelId = topLevelId ?? throw new ArgumentNullException(nameof(topLevelId));
        TopElevationMeters = topElevationMeters;
        Nodes = nodes ?? Array.Empty<StairTopologyNode>();
        Edges = edges ?? Array.Empty<StairTopologyEdge>();
        Mouths = mouths ?? Array.Empty<MouthSegment>();
        ClimbAzimuthDegrees = climbAzimuthDegrees;
        TotalRiserCount = totalRiserCount;
        RepresentativeWidthMeters = representativeWidthMeters;
        BaseAttributes = baseAttributes ?? throw new ArgumentNullException(nameof(baseAttributes));
        Diagnostics = diagnostics ?? Array.Empty<VerticalDiagnostic>();
    }

    public string GroupId { get; }

    public string? MultistoryKey { get; }

    public StairKind StairKind { get; }

    public string BaseLevelId { get; }

    public double BaseElevationMeters { get; }

    public string TopLevelId { get; }

    public double TopElevationMeters { get; }

    public IReadOnlyList<StairTopologyNode> Nodes { get; }

    public IReadOnlyList<StairTopologyEdge> Edges { get; }

    public IReadOnlyList<MouthSegment> Mouths { get; }

    public double ClimbAzimuthDegrees { get; }

    public int TotalRiserCount { get; }

    public double RepresentativeWidthMeters { get; }

    public VerticalCirculationAttributes BaseAttributes { get; }

    public IReadOnlyList<VerticalDiagnostic> Diagnostics { get; }
}
