using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NetTopologySuite.Geometries;
using NetTopologySuite.Operation.Buffer;
using RevitGeoSuite.Verticals.Diagnostics;
using RevitGeoSuite.Verticals.Geometry;
using RevitGeoSuite.Verticals.Specs;

namespace RevitGeoSuite.Verticals.Mesh;

/// <summary>
/// Pure, Revit-API-free geometry fallback analyzer for non-parametric stairs (<c>DirectShape</c>,
/// <c>GenericModel</c>, or linked/imported stairs lacking parametric <c>StairsRun</c> paths).
/// Extracts upward walkable tread and landing faces (<c>normal.Z &gt; 0.70</c>), reconstructs
/// flights, landings, elevation spans, and run centerlines, and emits a standard <see cref="StairSpec"/>
/// ready for <see cref="Topology.StairTopologyBuilder"/> and <see cref="Projection.StairPlanProjector"/>.
/// </summary>
public static class MeshStairAnalyzer
{
    private const double MinPatchAreaSquareMeters = 0.02d;
    private const double InclinedFaceZSpanThresholdMeters = 0.25d;
    private const double TreadHorizontalGapCloseMeters = 0.035d;
    private const double RunSpatialProximityToleranceMeters = 0.85d;
    private const double CollinearSimplifyToleranceMeters = 0.03d;

    /// <summary>
    /// Analyzes raw 3D triangles belonging to a non-parametric stair and reconstructs a <see cref="StairSpec"/>.
    /// </summary>
    public static MeshStairAnalysisResult Analyze(
        string groupId,
        IReadOnlyList<MeshTriangle3D> triangles,
        IReadOnlyList<KnownLevelElevation>? knownLevels = null,
        string? multistoryKey = null,
        MeshStairAnalysisOptions? options = null)
    {
        if (string.IsNullOrWhiteSpace(groupId))
        {
            throw new ArgumentException("GroupId is required.", nameof(groupId));
        }

        if (triangles is null)
        {
            throw new ArgumentNullException(nameof(triangles));
        }

        MeshStairAnalysisOptions effective = (options ?? MeshStairAnalysisOptions.Default).GetEffective();
        List<VerticalDiagnostic> diagnostics = new List<VerticalDiagnostic>();

        if (triangles.Count == 0)
        {
            diagnostics.Add(new VerticalDiagnostic(
                VerticalDiagnosticSeverity.Error,
                "MESH_NO_TRIANGLES",
                $"Non-parametric stair '{groupId}' supplied no mesh triangles.",
                groupId));
            return new MeshStairAnalysisResult(null, diagnostics, 0, 0, 0, 0);
        }

        if (triangles.Count > effective.MaxTriangleCount)
        {
            diagnostics.Add(new VerticalDiagnostic(
                VerticalDiagnosticSeverity.Warning,
                "MESH_TRIANGLE_BUDGET_EXCEEDED",
                $"Non-parametric stair '{groupId}' supplied {triangles.Count} triangles, exceeding budget ({effective.MaxTriangleCount}).",
                groupId));
            return new MeshStairAnalysisResult(null, diagnostics, triangles.Count, 0, 0, 0);
        }

        // 1. Filter upward walkable faces (normal.Z > 0.70).
        List<MeshTriangle3D> walkable = new List<MeshTriangle3D>();
        for (int i = 0; i < triangles.Count; i++)
        {
            MeshTriangle3D tri = triangles[i];
            if (!tri.IsFinite)
            {
                continue;
            }

            if (tri.Area3D < effective.MinTriangleAreaSquareMeters ||
                tri.AreaXY < effective.MinTriangleAreaSquareMeters)
            {
                continue;
            }

            if (tri.Normal.Z > effective.MinWalkableNormalZ)
            {
                walkable.Add(tri);
            }
        }

        if (walkable.Count == 0)
        {
            diagnostics.Add(new VerticalDiagnostic(
                VerticalDiagnosticSeverity.Error,
                "MESH_NO_WALKABLE_FACES",
                $"Non-parametric stair '{groupId}' has no upward walkable faces (normal.Z > {effective.MinWalkableNormalZ:F2}).",
                groupId));
            return new MeshStairAnalysisResult(null, diagnostics, triangles.Count, 0, 0, 0);
        }

        // Separate nearly-horizontal stepped faces from inclined ramp-proxy faces.
        List<MeshTriangle3D> horizontalTris = new List<MeshTriangle3D>();
        List<MeshTriangle3D> inclinedTris = new List<MeshTriangle3D>();
        for (int i = 0; i < walkable.Count; i++)
        {
            MeshTriangle3D tri = walkable[i];
            if (tri.ZSpan <= InclinedFaceZSpanThresholdMeters && tri.Normal.Z >= 0.94d)
            {
                horizontalTris.Add(tri);
            }
            else
            {
                inclinedTris.Add(tri);
            }
        }

        // 2. Primary stepped-tread reconstruction when horizontal treads exist.
        if (horizontalTris.Count > 0)
        {
            List<HorizontalPatch> patches = ClusterHorizontalPatches(horizontalTris, effective);
            if (patches.Count >= 2)
            {
                MeshStairAnalysisResult steppedResult = ReconstructFromSteppedPatches(
                    groupId,
                    patches,
                    knownLevels,
                    multistoryKey,
                    effective,
                    diagnostics,
                    triangles.Count,
                    walkable.Count);
                if (steppedResult.Success)
                {
                    return steppedResult;
                }
            }
        }

        // 3. Fallback: sloped monolithic proxy faces (0.70 < normal.Z < 0.98) when individual steps are not modeled.
        if (inclinedTris.Count > 0)
        {
            MeshStairAnalysisResult slopedResult = ReconstructFromInclinedFaces(
                groupId,
                inclinedTris,
                horizontalTris,
                knownLevels,
                multistoryKey,
                effective,
                diagnostics,
                triangles.Count,
                walkable.Count);
            if (slopedResult.Success)
            {
                return slopedResult;
            }
        }

        if (!diagnostics.Any(d => d.Severity == VerticalDiagnosticSeverity.Error))
        {
            diagnostics.Add(new VerticalDiagnostic(
                VerticalDiagnosticSeverity.Error,
                "MESH_INSUFFICIENT_RISE",
                $"Non-parametric stair '{groupId}' did not yield a valid vertical stair flight (min rise {effective.MinStairRiseMeters:F2} m).",
                groupId));
        }

        return new MeshStairAnalysisResult(null, diagnostics, triangles.Count, walkable.Count, 0, 0);
    }

    private static List<HorizontalPatch> ClusterHorizontalPatches(
        List<MeshTriangle3D> horizontalTris,
        MeshStairAnalysisOptions options)
    {
        List<MeshTriangle3D> sorted = horizontalTris
            .OrderBy(t => t.Centroid.Z)
            .ThenBy(t => t.Centroid.X)
            .ThenBy(t => t.Centroid.Y)
            .ToList();

        List<List<MeshTriangle3D>> zBands = new List<List<MeshTriangle3D>>();
        List<MeshTriangle3D> currentBand = new List<MeshTriangle3D> { sorted[0] };
        double bandAnchorZ = sorted[0].Centroid.Z;

        for (int i = 1; i < sorted.Count; i++)
        {
            double z = sorted[i].Centroid.Z;
            if (Math.Abs(z - bandAnchorZ) <= options.ZClusterToleranceMeters)
            {
                currentBand.Add(sorted[i]);
            }
            else
            {
                zBands.Add(currentBand);
                currentBand = new List<MeshTriangle3D> { sorted[i] };
                bandAnchorZ = z;
            }
        }

        zBands.Add(currentBand);

        List<HorizontalPatch> patches = new List<HorizontalPatch>();
        for (int b = 0; b < zBands.Count; b++)
        {
            List<MeshTriangle3D> band = zBands[b];
            double totalArea = 0d;
            double weightedZ = 0d;
            List<NetTopologySuite.Geometries.Geometry> triGeoms = new List<NetTopologySuite.Geometries.Geometry>(band.Count);

            for (int i = 0; i < band.Count; i++)
            {
                MeshTriangle3D tri = band[i];
                double areaXY = tri.AreaXY;
                if (areaXY < options.MinTriangleAreaSquareMeters)
                {
                    continue;
                }

                NetTopologySuite.Geometries.Geometry? poly = TryTriangleToNtsPolygon(tri);
                if (poly is null || poly.IsEmpty)
                {
                    continue;
                }

                triGeoms.Add(poly);
                totalArea += areaXY;
                weightedZ += tri.Centroid.Z * areaXY;
            }

            if (triGeoms.Count == 0 || totalArea < MinPatchAreaSquareMeters)
            {
                continue;
            }

            double meanZ = weightedZ / totalArea;
            NetTopologySuite.Geometries.Geometry? unioned = NtsGeometryHelper.SafeUnion(triGeoms);
            if (unioned is null || unioned.IsEmpty)
            {
                continue;
            }

            // Split spatially disjoint components within the same Z band (e.g. parallel runs of a T/U stair).
            List<VerticalPolygon2D> components = NtsGeometryHelper.ExtractPolygons(unioned, MinPatchAreaSquareMeters);
            for (int c = 0; c < components.Count; c++)
            {
                VerticalPolygon2D poly2D = components[c];
                NetTopologySuite.Geometries.Geometry? ntsPoly = NtsGeometryHelper.ToNtsGeometry(poly2D);
                if (ntsPoly is null || ntsPoly.IsEmpty || ntsPoly.Area < MinPatchAreaSquareMeters)
                {
                    continue;
                }

                Point centroid = ntsPoly.Centroid;
                (double majorExtent, double minorExtent) = ComputePrincipalExtents(poly2D);
                patches.Add(new HorizontalPatch(
                    meanZ,
                    poly2D,
                    ntsPoly,
                    new VerticalPoint2D(centroid.X, centroid.Y),
                    ntsPoly.Area,
                    majorExtent,
                    minorExtent));
            }
        }

        return patches
            .OrderBy(p => p.ElevationMeters)
            .ThenBy(p => Math.Round(p.Centroid.X, 3))
            .ThenBy(p => Math.Round(p.Centroid.Y, 3))
            .ToList();
    }

    private static MeshStairAnalysisResult ReconstructFromSteppedPatches(
        string groupId,
        List<HorizontalPatch> patches,
        IReadOnlyList<KnownLevelElevation>? knownLevels,
        string? multistoryKey,
        MeshStairAnalysisOptions options,
        List<VerticalDiagnostic> diagnostics,
        int totalTriCount,
        int walkableTriCount)
    {
        double minPatchZ = patches.Min(p => p.ElevationMeters);
        double maxPatchZ = patches.Max(p => p.ElevationMeters);
        if (maxPatchZ - minPatchZ < options.MinStairRiseMeters * 0.5d)
        {
            diagnostics.Add(new VerticalDiagnostic(
                VerticalDiagnosticSeverity.Error,
                "MESH_INSUFFICIENT_RISE",
                $"Non-parametric stair '{groupId}' has insufficient elevation rise ({maxPatchZ - minPatchZ:F3} m).",
                groupId));
            return new MeshStairAnalysisResult(null, diagnostics, totalTriCount, walkableTriCount, 0, 0);
        }

        // Classify landings vs treads using median patch area & minor OBB extent.
        List<double> sortedAreas = patches.Select(p => p.AreaSquareMeters).OrderBy(a => a).ToList();
        double medianArea = sortedAreas[sortedAreas.Count / 2];

        List<HorizontalPatch> landingPatches = new List<HorizontalPatch>();
        List<HorizontalPatch> treadPatches = new List<HorizontalPatch>();

        for (int i = 0; i < patches.Count; i++)
        {
            HorizontalPatch patch = patches[i];
            bool isLanding = patches.Count >= 3 &&
                             patch.AreaSquareMeters >= medianArea * options.MinLandingAreaRatio &&
                             patch.MinorExtentMeters >= options.MinLandingMinorExtentMeters;
            if (isLanding)
            {
                landingPatches.Add(patch);
            }
            else
            {
                treadPatches.Add(patch);
            }
        }

        if (treadPatches.Count < 2)
        {
            // All patches looked large (e.g. very short 2-step stair): treat all as treads.
            treadPatches = new List<HorizontalPatch>(patches);
            landingPatches.Clear();
        }

        // Estimate typical riser height from positive consecutive Z deltas among treads.
        List<double> stepDzValues = new List<double>();
        for (int i = 1; i < treadPatches.Count; i++)
        {
            double dz = treadPatches[i].ElevationMeters - treadPatches[i - 1].ElevationMeters;
            if (dz > options.ZClusterToleranceMeters && dz <= options.MaxRiserStepMeters)
            {
                stepDzValues.Add(dz);
            }
        }

        double medianRiserHeight = stepDzValues.Count > 0
            ? Median(stepDzValues)
            : Math.Max(0.15d, Math.Min(0.22d, (maxPatchZ - minPatchZ) / Math.Max(1, treadPatches.Count)));

        // Group treads into monotonic flights, splitting across landing elevations, large Z/XY jumps, or sharp direction turns.
        List<List<HorizontalPatch>> runGroups = PartitionTreadsIntoFlights(treadPatches, landingPatches, options);

        // Build StairLandingSpecs.
        List<StairLandingSpec> landings = new List<StairLandingSpec>(landingPatches.Count);
        for (int i = 0; i < landingPatches.Count; i++)
        {
            HorizontalPatch lp = landingPatches[i];
            landings.Add(new StairLandingSpec(
                landingId: $"{groupId}-mesh-landing-{i + 1}",
                footprint: lp.Footprint,
                elevationMeters: lp.ElevationMeters,
                thicknessMeters: 0.20d));
        }

        // Build StairRunSpecs.
        List<StairRunSpec> runs = new List<StairRunSpec>(runGroups.Count);
        for (int g = 0; g < runGroups.Count; g++)
        {
            List<HorizontalPatch> group = runGroups[g];
            if (group.Count == 0)
            {
                continue;
            }

            StairRunSpec? runSpec = BuildRunSpecFromTreads(
                $"{groupId}-mesh-run-{g + 1}",
                group,
                landings,
                medianRiserHeight,
                isFirstGroup: g == 0,
                isLastGroup: g == runGroups.Count - 1,
                knownLevels,
                options);
            if (runSpec != null)
            {
                runs.Add(runSpec);
            }
        }

        if (runs.Count == 0)
        {
            diagnostics.Add(new VerticalDiagnostic(
                VerticalDiagnosticSeverity.Error,
                "MESH_NO_VALID_FLIGHTS",
                $"Non-parametric stair '{groupId}' could not reconstruct any valid stair flight from {treadPatches.Count} treads.",
                groupId));
            return new MeshStairAnalysisResult(null, diagnostics, totalTriCount, walkableTriCount, treadPatches.Count, landingPatches.Count);
        }

        double overallBaseZ = runs.Min(r => r.BaseElevationMeters);
        double overallTopZ = runs.Max(r => r.TopElevationMeters);
        if (landings.Count > 0)
        {
            overallBaseZ = Math.Min(overallBaseZ, landings.Min(l => l.ElevationMeters));
            overallTopZ = Math.Max(overallTopZ, landings.Max(l => l.ElevationMeters));
        }

        if (overallTopZ - overallBaseZ < options.MinStairRiseMeters)
        {
            diagnostics.Add(new VerticalDiagnostic(
                VerticalDiagnosticSeverity.Error,
                "MESH_INSUFFICIENT_RISE",
                $"Non-parametric stair '{groupId}' reconstructed rise ({overallTopZ - overallBaseZ:F3} m) is below threshold ({options.MinStairRiseMeters:F2} m).",
                groupId));
            return new MeshStairAnalysisResult(null, diagnostics, totalTriCount, walkableTriCount, treadPatches.Count, landingPatches.Count);
        }

        (string baseLevelId, double resolvedBaseZ) = ResolveLevelBinding(overallBaseZ, knownLevels, options.LevelSnapToleranceMeters, "mesh-base");
        (string topLevelId, double resolvedTopZ) = ResolveLevelBinding(overallTopZ, knownLevels, options.LevelSnapToleranceMeters, "mesh-top");

        if (string.Equals(baseLevelId, topLevelId, StringComparison.Ordinal))
        {
            topLevelId = $"mesh-top-{resolvedTopZ.ToString("F2", CultureInfo.InvariantCulture)}";
        }

        diagnostics.Add(new VerticalDiagnostic(
            VerticalDiagnosticSeverity.Info,
            "MESH_FALLBACK_USED",
            $"Reconstructed non-parametric stair '{groupId}' from {walkableTriCount} walkable mesh triangles ({runs.Count} run(s), {landings.Count} landing(s)).",
            groupId));

        StairSpec spec = new StairSpec(
            groupId: groupId,
            baseLevelId: baseLevelId,
            baseElevationMeters: resolvedBaseZ,
            topLevelId: topLevelId,
            topElevationMeters: resolvedTopZ,
            runs: runs,
            landings: landings,
            stairKind: null,
            multistoryKey: multistoryKey);

        return new MeshStairAnalysisResult(
            spec,
            diagnostics,
            totalTriCount,
            walkableTriCount,
            treadPatches.Count,
            landingPatches.Count);
    }

    private static List<List<HorizontalPatch>> PartitionTreadsIntoFlights(
        List<HorizontalPatch> treads,
        List<HorizontalPatch> landings,
        MeshStairAnalysisOptions options)
    {
        List<List<HorizontalPatch>> groups = new List<List<HorizontalPatch>>();
        bool[] visited = new bool[treads.Count];
        double turnCosThreshold = Math.Cos(options.TurnSplitAngleDegrees * (Math.PI / 180d));

        for (int startIdx = 0; startIdx < treads.Count; startIdx++)
        {
            if (visited[startIdx])
            {
                continue;
            }

            List<HorizontalPatch> chain = new List<HorizontalPatch> { treads[startIdx] };
            visited[startIdx] = true;
            VerticalPoint2D? activeDir = null;

            while (true)
            {
                HorizontalPatch current = chain[chain.Count - 1];
                int bestNext = -1;
                double bestScore = double.PositiveInfinity;

                for (int j = 0; j < treads.Count; j++)
                {
                    if (visited[j])
                    {
                        continue;
                    }

                    HorizontalPatch candidate = treads[j];
                    double dz = candidate.ElevationMeters - current.ElevationMeters;
                    if (dz <= options.ZClusterToleranceMeters * 0.5d || dz > options.MaxRiserStepMeters)
                    {
                        continue;
                    }

                    // Do not cross an intermediate landing elevation in a single run.
                    if (HasLandingBetween(current.ElevationMeters, candidate.ElevationMeters, landings, options.ZClusterToleranceMeters))
                    {
                        continue;
                    }

                    // Fast AABB envelope reject before exact NTS geometry distance.
                    if (current.NtsGeometry.EnvelopeInternal.Distance(candidate.NtsGeometry.EnvelopeInternal) > RunSpatialProximityToleranceMeters)
                    {
                        continue;
                    }

                    double polyDist = current.NtsGeometry.Distance(candidate.NtsGeometry);
                    if (polyDist > RunSpatialProximityToleranceMeters)
                    {
                        continue;
                    }

                    VerticalPoint2D stepVec = candidate.Centroid - current.Centroid;
                    double stepLen = stepVec.Length;
                    if (stepLen < 0.03d)
                    {
                        continue;
                    }

                    VerticalPoint2D stepDir = stepVec.Normalized();
                    if (activeDir.HasValue)
                    {
                        double align = VerticalPoint2D.Dot(activeDir.Value, stepDir);
                        if (align < turnCosThreshold)
                        {
                            continue;
                        }
                    }

                    double score = (dz * 2.0d) + polyDist + (stepLen * 0.5d);
                    if (score < bestScore)
                    {
                        bestScore = score;
                        bestNext = j;
                    }
                }

                if (bestNext < 0)
                {
                    break;
                }

                HorizontalPatch nextPatch = treads[bestNext];
                VerticalPoint2D delta = nextPatch.Centroid - current.Centroid;
                if (delta.Length >= 0.03d)
                {
                    VerticalPoint2D nextDir = delta.Normalized();
                    activeDir = activeDir.HasValue
                        ? (activeDir.Value + nextDir).Normalized()
                        : nextDir;
                }

                chain.Add(nextPatch);
                visited[bestNext] = true;
            }

            groups.Add(chain);
        }

        return groups
            .OrderBy(g => g[0].ElevationMeters)
            .ThenBy(g => Math.Round(g[0].Centroid.X, 3))
            .ThenBy(g => Math.Round(g[0].Centroid.Y, 3))
            .ToList();
    }

    private static bool HasLandingBetween(
        double zLow,
        double zHigh,
        List<HorizontalPatch> landings,
        double zTol)
    {
        for (int i = 0; i < landings.Count; i++)
        {
            double lz = landings[i].ElevationMeters;
            if (lz > zLow + (zTol * 0.5d) && lz < zHigh - (zTol * 0.5d))
            {
                return true;
            }
        }

        return false;
    }

    private static StairRunSpec? BuildRunSpecFromTreads(
        string runId,
        List<HorizontalPatch> treads,
        List<StairLandingSpec> landings,
        double medianRiserHeight,
        bool isFirstGroup,
        bool isLastGroup,
        IReadOnlyList<KnownLevelElevation>? knownLevels,
        MeshStairAnalysisOptions options)
    {
        // Build unified footprint polygon for the run.
        NetTopologySuite.Geometries.Geometry? footprintGeom = BuildRunFootprintGeometry(treads);
        if (footprintGeom is null || footprintGeom.IsEmpty)
        {
            return null;
        }

        List<VerticalPolygon2D> footprintPolys = NtsGeometryHelper.ExtractPolygons(footprintGeom, MinPatchAreaSquareMeters);
        if (footprintPolys.Count == 0)
        {
            return null;
        }

        VerticalPolygon2D footprint = footprintPolys
            .OrderByDescending(p => p.AreaSquareMeters)
            .First();

        // Build centerline path extending cleanly to the entry and exit edges of the footprint.
        List<VerticalPoint2D> pathPoints = BuildRunCenterline(treads);
        if (pathPoints.Count < 2)
        {
            return null;
        }

        VerticalPolyline2D polyline = new VerticalPolyline2D(pathPoints);
        if (!polyline.IsValid)
        {
            return null;
        }

        // Estimate run width perpendicular to climb direction across treads.
        List<double> widths = new List<double>(treads.Count);
        for (int i = 0; i < treads.Count; i++)
        {
            VerticalPoint2D dir = GetLocalDirection(treads, i, polyline);
            VerticalPoint2D perp = dir.PerpendicularLeft().Normalized();
            double width = MeasureExtentAlongAxis(treads[i].Footprint, perp);
            if (width > 0.10d)
            {
                widths.Add(width);
            }
        }

        double runWidth = widths.Count > 0
            ? Median(widths)
            : Math.Max(0.60d, footprint.AreaSquareMeters / polyline.LengthMeters);

        // Compute base & top elevation of the run, connecting smoothly to adjacent landings or known floor levels.
        double lowestTreadZ = treads[0].ElevationMeters;
        double highestTreadZ = treads[treads.Count - 1].ElevationMeters;

        double baseZ = lowestTreadZ - medianRiserHeight;
        StairLandingSpec? belowLanding = FindNearestLanding(landings, lowestTreadZ, below: true, options.MaxRiserStepMeters + 0.10d);
        if (belowLanding != null)
        {
            baseZ = belowLanding.ElevationMeters;
        }
        else if (isFirstGroup && knownLevels != null)
        {
            if (TrySnapElevationToKnownLevel(baseZ, knownLevels, options.LevelSnapToleranceMeters, out double snappedBase))
            {
                baseZ = snappedBase;
            }
            else if (TrySnapElevationToKnownLevel(lowestTreadZ, knownLevels, options.LevelSnapToleranceMeters * 0.5d, out double snappedFlush))
            {
                baseZ = snappedFlush;
            }
        }

        double topZ = highestTreadZ;
        StairLandingSpec? aboveLanding = FindNearestLanding(landings, highestTreadZ, below: false, options.MaxRiserStepMeters + 0.10d);
        if (aboveLanding != null)
        {
            topZ = aboveLanding.ElevationMeters;
        }
        else if (isLastGroup && knownLevels != null)
        {
            if (TrySnapElevationToKnownLevel(highestTreadZ + medianRiserHeight, knownLevels, options.LevelSnapToleranceMeters, out double snappedTopPlusOne))
            {
                topZ = snappedTopPlusOne;
            }
            else if (TrySnapElevationToKnownLevel(highestTreadZ, knownLevels, options.LevelSnapToleranceMeters, out double snappedTopFlush))
            {
                topZ = snappedTopFlush;
            }
        }

        if (topZ <= baseZ + 0.05d)
        {
            topZ = baseZ + Math.Max(0.15d, treads.Count * medianRiserHeight);
        }

        int riserCount = Math.Max(treads.Count, (int)Math.Round((topZ - baseZ) / Math.Max(0.10d, medianRiserHeight), MidpointRounding.AwayFromZero));
        double treadDepth = polyline.LengthMeters / Math.Max(1, riserCount);
        bool isCurved = pathPoints.Count > 2;

        return new StairRunSpec(
            runId: runId,
            runPath: pathPoints,
            footprint: footprint,
            actualRunWidthMeters: runWidth,
            baseElevationMeters: baseZ,
            topElevationMeters: topZ,
            riserCount: riserCount,
            treadDepthMeters: treadDepth,
            isMonolithic: false,
            isWinder: false,
            isCurved: isCurved);
    }

    private static NetTopologySuite.Geometries.Geometry? BuildRunFootprintGeometry(List<HorizontalPatch> treads)
    {
        List<NetTopologySuite.Geometries.Geometry> geoms = treads.Select(t => t.NtsGeometry).ToList();
        NetTopologySuite.Geometries.Geometry? exactUnion = NtsGeometryHelper.SafeUnion(geoms);
        if (exactUnion is null || exactUnion.IsEmpty)
        {
            return null;
        }

        // If touching treads already formed a single polygon, keep the exact sharp corners.
        if (exactUnion is Polygon)
        {
            return exactUnion;
        }

        // Otherwise close tiny horizontal open-riser gaps between treads with a small mitre closing buffer.
        BufferParameters bufferParams = new BufferParameters(4, EndCapStyle.Flat, JoinStyle.Mitre, 4.0d);
        NetTopologySuite.Geometries.Geometry? expanded = NtsGeometryHelper.SafeUnion(
            geoms.Select(g => g.Buffer(TreadHorizontalGapCloseMeters, bufferParams)));
        if (expanded is null || expanded.IsEmpty)
        {
            return exactUnion;
        }

        NetTopologySuite.Geometries.Geometry closed = expanded.Buffer(-TreadHorizontalGapCloseMeters, bufferParams).Buffer(0d);
        return !closed.IsEmpty && closed.Area >= exactUnion.Area * 0.85d ? closed : exactUnion;
    }

    private static List<VerticalPoint2D> BuildRunCenterline(List<HorizontalPatch> treads)
    {
        if (treads.Count == 0)
        {
            return new List<VerticalPoint2D>();
        }

        if (treads.Count == 1)
        {
            // Single tread: orient along minor axis (climb direction is perpendicular to width).
            HorizontalPatch sole = treads[0];
            VerticalPoint2D majorAxis = ComputeMajorAxis(sole.Footprint);
            VerticalPoint2D climbAxis = majorAxis.PerpendicularLeft().Normalized();
            (double minP, double maxP) = ProjectRangeAlongAxis(sole.Footprint, sole.Centroid, climbAxis);
            if (maxP - minP < 0.05d)
            {
                return new List<VerticalPoint2D>();
            }

            return new List<VerticalPoint2D>
            {
                sole.Centroid + (climbAxis * minP),
                sole.Centroid + (climbAxis * maxP),
            };
        }

        List<VerticalPoint2D> raw = new List<VerticalPoint2D>(treads.Count + 2);
        VerticalPoint2D startDir = (treads[1].Centroid - treads[0].Centroid).Normalized();
        VerticalPoint2D endDir = (treads[treads.Count - 1].Centroid - treads[treads.Count - 2].Centroid).Normalized();

        (double firstMin, _) = ProjectRangeAlongAxis(treads[0].Footprint, treads[0].Centroid, startDir);
        (_, double lastMax) = ProjectRangeAlongAxis(treads[treads.Count - 1].Footprint, treads[treads.Count - 1].Centroid, endDir);

        VerticalPoint2D entryPoint = treads[0].Centroid + (startDir * firstMin);
        VerticalPoint2D exitPoint = treads[treads.Count - 1].Centroid + (endDir * lastMax);

        raw.Add(entryPoint);
        for (int i = 0; i < treads.Count; i++)
        {
            raw.Add(treads[i].Centroid);
        }

        raw.Add(exitPoint);

        return SimplifyPolyline(raw, CollinearSimplifyToleranceMeters);
    }

    private static MeshStairAnalysisResult ReconstructFromInclinedFaces(
        string groupId,
        List<MeshTriangle3D> inclinedTris,
        List<MeshTriangle3D> horizontalTris,
        IReadOnlyList<KnownLevelElevation>? knownLevels,
        string? multistoryKey,
        MeshStairAnalysisOptions options,
        List<VerticalDiagnostic> diagnostics,
        int totalTriCount,
        int walkableTriCount)
    {
        double minZ = inclinedTris.Min(t => t.MinZ);
        double maxZ = inclinedTris.Max(t => t.MaxZ);
        if (maxZ - minZ < options.MinStairRiseMeters)
        {
            return new MeshStairAnalysisResult(null, diagnostics, totalTriCount, walkableTriCount, 0, 0);
        }

        // Extract intermediate/terminal horizontal landings first so multi-flight inclined proxies connect cleanly.
        List<StairLandingSpec> landings = new List<StairLandingSpec>();
        if (horizontalTris.Count > 0)
        {
            List<HorizontalPatch> hPatches = ClusterHorizontalPatches(horizontalTris, options);
            for (int i = 0; i < hPatches.Count; i++)
            {
                HorizontalPatch hp = hPatches[i];
                if (hp.MinorExtentMeters >= options.MinLandingMinorExtentMeters)
                {
                    landings.Add(new StairLandingSpec(
                        $"{groupId}-mesh-landing-{i + 1}",
                        hp.Footprint,
                        hp.ElevationMeters));
                }
            }
        }

        // Cluster inclined triangles by connected XY component AND horizontal normal azimuth agreement
        // so L-shaped and U-shaped sloped-ramp proxy stairs emit one StairRunSpec per flight instead
        // of cancelling opposite normals.
        List<InclinedTriItem> items = new List<InclinedTriItem>(inclinedTris.Count);
        for (int i = 0; i < inclinedTris.Count; i++)
        {
            MeshTriangle3D tri = inclinedTris[i];
            VerticalPoint3D n = tri.Normal;
            VerticalPoint2D climbUnit = new VerticalPoint2D(-n.X, -n.Y).Normalized();
            if (climbUnit.LengthSquared < 0.5d)
            {
                continue;
            }

            NetTopologySuite.Geometries.Geometry? poly = TryTriangleToNtsPolygon(tri);
            if (poly is null || poly.IsEmpty)
            {
                continue;
            }

            items.Add(new InclinedTriItem(tri, poly, climbUnit));
        }

        if (items.Count == 0)
        {
            return new MeshStairAnalysisResult(null, diagnostics, totalTriCount, walkableTriCount, 0, landings.Count);
        }

        const double inclinedProximityMeters = 0.25d;
        double azimuthCosThreshold = Math.Cos(options.TurnSplitAngleDegrees * (Math.PI / 180d));
        bool[] visited = new bool[items.Count];
        List<List<InclinedTriItem>> clusters = new List<List<InclinedTriItem>>();

        for (int start = 0; start < items.Count; start++)
        {
            if (visited[start])
            {
                continue;
            }

            List<InclinedTriItem> cluster = new List<InclinedTriItem>();
            Queue<int> queue = new Queue<int>();
            visited[start] = true;
            queue.Enqueue(start);

            while (queue.Count > 0)
            {
                int idx = queue.Dequeue();
                InclinedTriItem curr = items[idx];
                cluster.Add(curr);

                for (int j = 0; j < items.Count; j++)
                {
                    if (visited[j])
                    {
                        continue;
                    }

                    InclinedTriItem cand = items[j];
                    if (VerticalPoint2D.Dot(curr.ClimbUnit, cand.ClimbUnit) < azimuthCosThreshold)
                    {
                        continue;
                    }

                    if (curr.NtsGeometry.EnvelopeInternal.Distance(cand.NtsGeometry.EnvelopeInternal) > inclinedProximityMeters)
                    {
                        continue;
                    }

                    if (curr.NtsGeometry.Distance(cand.NtsGeometry) <= inclinedProximityMeters)
                    {
                        visited[j] = true;
                        queue.Enqueue(j);
                    }
                }
            }

            clusters.Add(cluster);
        }

        List<StairRunSpec> runs = new List<StairRunSpec>(clusters.Count);
        List<List<InclinedTriItem>> orderedClusters = clusters
            .OrderBy(c => c.Min(x => x.Triangle.MinZ))
            .ThenBy(c => c.Min(x => x.Triangle.Centroid.X))
            .ThenBy(c => c.Min(x => x.Triangle.Centroid.Y))
            .ToList();

        for (int cIdx = 0; cIdx < orderedClusters.Count; cIdx++)
        {
            List<InclinedTriItem> cluster = orderedClusters[cIdx];
            double sumCx = 0d;
            double sumCy = 0d;
            double flightMinZ = double.PositiveInfinity;
            double flightMaxZ = double.NegativeInfinity;
            List<NetTopologySuite.Geometries.Geometry> geoms = new List<NetTopologySuite.Geometries.Geometry>(cluster.Count);

            for (int i = 0; i < cluster.Count; i++)
            {
                InclinedTriItem item = cluster[i];
                double weight = item.Triangle.Area3D;
                sumCx += item.ClimbUnit.X * weight;
                sumCy += item.ClimbUnit.Y * weight;
                if (item.Triangle.MinZ < flightMinZ) flightMinZ = item.Triangle.MinZ;
                if (item.Triangle.MaxZ > flightMaxZ) flightMaxZ = item.Triangle.MaxZ;
                geoms.Add(item.NtsGeometry);
            }

            VerticalPoint2D climbDir = new VerticalPoint2D(sumCx, sumCy).Normalized();
            if (climbDir.LengthSquared < 0.5d || flightMaxZ - flightMinZ <= 0.05d)
            {
                continue;
            }

            NetTopologySuite.Geometries.Geometry? unioned = NtsGeometryHelper.SafeUnion(geoms);
            if (unioned is null || unioned.IsEmpty)
            {
                continue;
            }

            List<VerticalPolygon2D> polys = NtsGeometryHelper.ExtractPolygons(unioned, MinPatchAreaSquareMeters);
            if (polys.Count == 0)
            {
                continue;
            }

            VerticalPolygon2D footprint = polys.OrderByDescending(p => p.AreaSquareMeters).First();
            NetTopologySuite.Geometries.Geometry? fpGeom = NtsGeometryHelper.ToNtsGeometry(footprint);
            Point centroidPt = fpGeom!.Centroid;
            VerticalPoint2D center = new VerticalPoint2D(centroidPt.X, centroidPt.Y);

            (double minAlong, double maxAlong) = ProjectRangeAlongAxis(footprint, center, climbDir);
            double runLength = maxAlong - minAlong;
            if (runLength < 0.20d)
            {
                continue;
            }

            VerticalPoint2D perp = climbDir.PerpendicularLeft().Normalized();
            double width = MeasureExtentAlongAxis(footprint, perp);
            VerticalPoint2D start = center + (climbDir * minAlong);
            VerticalPoint2D end = center + (climbDir * maxAlong);

            // Connect flight endpoints cleanly to adjacent landings or known floor levels.
            double runBaseZ = flightMinZ;
            StairLandingSpec? belowLanding = FindNearestLanding(landings, flightMinZ, below: true, 0.30d);
            if (belowLanding != null)
            {
                runBaseZ = belowLanding.ElevationMeters;
            }
            else if (cIdx == 0 && knownLevels != null &&
                     TrySnapElevationToKnownLevel(flightMinZ, knownLevels, options.LevelSnapToleranceMeters, out double snappedBase))
            {
                runBaseZ = snappedBase;
            }

            double runTopZ = flightMaxZ;
            StairLandingSpec? aboveLanding = FindNearestLanding(landings, flightMaxZ, below: false, 0.30d);
            if (aboveLanding != null)
            {
                runTopZ = aboveLanding.ElevationMeters;
            }
            else if (cIdx == orderedClusters.Count - 1 && knownLevels != null &&
                     TrySnapElevationToKnownLevel(flightMaxZ, knownLevels, options.LevelSnapToleranceMeters, out double snappedTop))
            {
                runTopZ = snappedTop;
            }

            if (runTopZ <= runBaseZ + 0.05d)
            {
                continue;
            }

            int estimatedRisers = Math.Max(2, (int)Math.Round((runTopZ - runBaseZ) / 0.18d, MidpointRounding.AwayFromZero));
            runs.Add(new StairRunSpec(
                runId: $"{groupId}-mesh-sloped-{runs.Count + 1}",
                runPath: new[] { start, end },
                footprint: footprint,
                actualRunWidthMeters: width > 0.10d ? width : 1.20d,
                baseElevationMeters: runBaseZ,
                topElevationMeters: runTopZ,
                riserCount: estimatedRisers,
                treadDepthMeters: runLength / estimatedRisers,
                isMonolithic: true,
                isWinder: false,
                isCurved: false));
        }

        if (runs.Count == 0)
        {
            return new MeshStairAnalysisResult(null, diagnostics, totalTriCount, walkableTriCount, 0, landings.Count);
        }

        double overallBaseZ = runs.Min(r => r.BaseElevationMeters);
        double overallTopZ = runs.Max(r => r.TopElevationMeters);
        if (landings.Count > 0)
        {
            overallBaseZ = Math.Min(overallBaseZ, landings.Min(l => l.ElevationMeters));
            overallTopZ = Math.Max(overallTopZ, landings.Max(l => l.ElevationMeters));
        }

        (string baseLevelId, double resolvedBaseZ) = ResolveLevelBinding(overallBaseZ, knownLevels, options.LevelSnapToleranceMeters, "mesh-base");
        (string topLevelId, double resolvedTopZ) = ResolveLevelBinding(overallTopZ, knownLevels, options.LevelSnapToleranceMeters, "mesh-top");
        if (string.Equals(baseLevelId, topLevelId, StringComparison.Ordinal))
        {
            topLevelId = $"mesh-top-{resolvedTopZ.ToString("F2", CultureInfo.InvariantCulture)}";
        }

        diagnostics.Add(new VerticalDiagnostic(
            VerticalDiagnosticSeverity.Info,
            "MESH_SLOPED_FALLBACK_USED",
            $"Reconstructed sloped non-parametric stair '{groupId}' from {inclinedTris.Count} inclined mesh triangles ({runs.Count} run(s), {landings.Count} landing(s)).",
            groupId));

        StairSpec spec = new StairSpec(
            groupId: groupId,
            baseLevelId: baseLevelId,
            baseElevationMeters: resolvedBaseZ,
            topLevelId: topLevelId,
            topElevationMeters: resolvedTopZ,
            runs: runs,
            landings: landings,
            stairKind: null,
            multistoryKey: multistoryKey);

        return new MeshStairAnalysisResult(spec, diagnostics, totalTriCount, walkableTriCount, 0, landings.Count);
    }

    private readonly struct InclinedTriItem
    {
        public InclinedTriItem(MeshTriangle3D triangle, NetTopologySuite.Geometries.Geometry ntsGeometry, VerticalPoint2D climbUnit)
        {
            Triangle = triangle;
            NtsGeometry = ntsGeometry;
            ClimbUnit = climbUnit;
        }

        public MeshTriangle3D Triangle { get; }

        public NetTopologySuite.Geometries.Geometry NtsGeometry { get; }

        public VerticalPoint2D ClimbUnit { get; }
    }

    private static StairLandingSpec? FindNearestLanding(
        List<StairLandingSpec> landings,
        double referenceZ,
        bool below,
        double maxDz)
    {
        StairLandingSpec? best = null;
        double bestDz = double.PositiveInfinity;
        for (int i = 0; i < landings.Count; i++)
        {
            double dz = below ? (referenceZ - landings[i].ElevationMeters) : (landings[i].ElevationMeters - referenceZ);
            if (dz >= -0.04d && dz <= maxDz && Math.Abs(dz) < bestDz)
            {
                bestDz = Math.Abs(dz);
                best = landings[i];
            }
        }

        return best;
    }

    private static (string LevelId, double ElevationMeters) ResolveLevelBinding(
        double elevationMeters,
        IReadOnlyList<KnownLevelElevation>? knownLevels,
        double snapToleranceMeters,
        string fallbackPrefix)
    {
        if (knownLevels != null && knownLevels.Count > 0)
        {
            KnownLevelElevation? nearest = null;
            double bestDiff = double.PositiveInfinity;
            for (int i = 0; i < knownLevels.Count; i++)
            {
                double diff = Math.Abs(knownLevels[i].ElevationMeters - elevationMeters);
                if (diff < bestDiff)
                {
                    bestDiff = diff;
                    nearest = knownLevels[i];
                }
            }

            if (nearest.HasValue && bestDiff <= snapToleranceMeters)
            {
                return (nearest.Value.LevelId, nearest.Value.ElevationMeters);
            }
        }

        return ($"{fallbackPrefix}-{elevationMeters.ToString("F2", CultureInfo.InvariantCulture)}", elevationMeters);
    }

    private static bool TrySnapElevationToKnownLevel(
        double elevationMeters,
        IReadOnlyList<KnownLevelElevation> knownLevels,
        double toleranceMeters,
        out double snappedElevation)
    {
        snappedElevation = elevationMeters;
        double bestDiff = double.PositiveInfinity;
        for (int i = 0; i < knownLevels.Count; i++)
        {
            double diff = Math.Abs(knownLevels[i].ElevationMeters - elevationMeters);
            if (diff <= toleranceMeters && diff < bestDiff)
            {
                bestDiff = diff;
                snappedElevation = knownLevels[i].ElevationMeters;
            }
        }

        return bestDiff <= toleranceMeters;
    }

    private static VerticalPoint2D GetLocalDirection(
        List<HorizontalPatch> treads,
        int index,
        VerticalPolyline2D fallbackPolyline)
    {
        if (treads.Count >= 2)
        {
            VerticalPoint2D vec = index == 0
                ? treads[1].Centroid - treads[0].Centroid
                : index == treads.Count - 1
                    ? treads[index].Centroid - treads[index - 1].Centroid
                    : treads[index + 1].Centroid - treads[index - 1].Centroid;
            if (vec.Length > 1e-6d)
            {
                return vec.Normalized();
            }
        }

        return fallbackPolyline.SampleAtDistance(0d).TangentUnit;
    }

    private static (double Major, double Minor) ComputePrincipalExtents(VerticalPolygon2D polygon)
    {
        VerticalPoint2D majorAxis = ComputeMajorAxis(polygon);
        VerticalPoint2D minorAxis = majorAxis.PerpendicularLeft().Normalized();
        double e1 = MeasureExtentAlongAxis(polygon, majorAxis);
        double e2 = MeasureExtentAlongAxis(polygon, minorAxis);
        return e1 >= e2 ? (e1, e2) : (e2, e1);
    }

    private static VerticalPoint2D ComputeMajorAxis(VerticalPolygon2D polygon)
    {
        IReadOnlyList<VerticalPoint2D> ring = polygon.ExteriorRing;
        double bestLenSq = 0d;
        VerticalPoint2D bestAxis = new VerticalPoint2D(1d, 0d);

        for (int i = 0; i < ring.Count - 1; i++)
        {
            VerticalPoint2D edge = ring[i + 1] - ring[i];
            if (edge.LengthSquared > bestLenSq)
            {
                bestLenSq = edge.LengthSquared;
                bestAxis = edge.Normalized();
            }
        }

        return bestAxis.LengthSquared > 0.5d ? bestAxis : new VerticalPoint2D(1d, 0d);
    }

    private static double MeasureExtentAlongAxis(VerticalPolygon2D polygon, VerticalPoint2D axisUnit)
    {
        double minP = double.PositiveInfinity;
        double maxP = double.NegativeInfinity;
        IReadOnlyList<VerticalPoint2D> ring = polygon.ExteriorRing;
        for (int i = 0; i < ring.Count; i++)
        {
            double p = VerticalPoint2D.Dot(ring[i], axisUnit);
            if (p < minP) minP = p;
            if (p > maxP) maxP = p;
        }

        return maxP > minP ? maxP - minP : 0d;
    }

    private static (double MinProj, double MaxProj) ProjectRangeAlongAxis(
        VerticalPolygon2D polygon,
        VerticalPoint2D origin,
        VerticalPoint2D axisUnit)
    {
        double minP = double.PositiveInfinity;
        double maxP = double.NegativeInfinity;
        IReadOnlyList<VerticalPoint2D> ring = polygon.ExteriorRing;
        for (int i = 0; i < ring.Count; i++)
        {
            double p = VerticalPoint2D.Dot(ring[i] - origin, axisUnit);
            if (p < minP) minP = p;
            if (p > maxP) maxP = p;
        }

        return maxP >= minP ? (minP, maxP) : (0d, 0d);
    }

    private static List<VerticalPoint2D> SimplifyPolyline(List<VerticalPoint2D> points, double toleranceMeters)
    {
        if (points.Count <= 2)
        {
            return points;
        }

        // Remove near-duplicate consecutive vertices first.
        List<VerticalPoint2D> dedup = new List<VerticalPoint2D>(points.Count);
        for (int i = 0; i < points.Count; i++)
        {
            if (dedup.Count == 0 || dedup[dedup.Count - 1].DistanceTo(points[i]) > 1e-4d)
            {
                dedup.Add(points[i]);
            }
        }

        if (dedup.Count <= 2)
        {
            return dedup;
        }

        // Douglas-Peucker simplification so straight runs collapse cleanly to [start, end].
        bool[] keep = new bool[dedup.Count];
        keep[0] = true;
        keep[dedup.Count - 1] = true;
        DouglasPeucker(dedup, 0, dedup.Count - 1, toleranceMeters, keep);

        List<VerticalPoint2D> simplified = new List<VerticalPoint2D>();
        for (int i = 0; i < dedup.Count; i++)
        {
            if (keep[i])
            {
                simplified.Add(dedup[i]);
            }
        }

        return simplified;
    }

    private static void DouglasPeucker(
        List<VerticalPoint2D> points,
        int startIndex,
        int endIndex,
        double tolerance,
        bool[] keep)
    {
        if (endIndex <= startIndex + 1)
        {
            return;
        }

        VerticalPoint2D a = points[startIndex];
        VerticalPoint2D b = points[endIndex];
        double maxDist = -1d;
        int maxIdx = -1;

        for (int i = startIndex + 1; i < endIndex; i++)
        {
            double d = PerpendicularDistance(points[i], a, b);
            if (d > maxDist)
            {
                maxDist = d;
                maxIdx = i;
            }
        }

        if (maxDist > tolerance && maxIdx > startIndex && maxIdx < endIndex)
        {
            keep[maxIdx] = true;
            DouglasPeucker(points, startIndex, maxIdx, tolerance, keep);
            DouglasPeucker(points, maxIdx, endIndex, tolerance, keep);
        }
    }

    private static double PerpendicularDistance(VerticalPoint2D p, VerticalPoint2D a, VerticalPoint2D b)
    {
        VerticalPoint2D ab = b - a;
        double len = ab.Length;
        if (len <= 1e-12d)
        {
            return p.DistanceTo(a);
        }

        return Math.Abs(VerticalPoint2D.Cross(p - a, ab)) / len;
    }

    private static NetTopologySuite.Geometries.Geometry? TryTriangleToNtsPolygon(MeshTriangle3D tri)
    {
        try
        {
            VerticalPolygon2D poly = new VerticalPolygon2D(new[]
            {
                tri.A.XY,
                tri.B.XY,
                tri.C.XY,
                tri.A.XY,
            });
            return NtsGeometryHelper.ToNtsGeometry(poly);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static double Median(List<double> values)
    {
        List<double> sorted = values.OrderBy(v => v).ToList();
        int mid = sorted.Count / 2;
        return (sorted.Count & 1) == 1
            ? sorted[mid]
            : (sorted[mid - 1] + sorted[mid]) * 0.5d;
    }

    private sealed class HorizontalPatch
    {
        public HorizontalPatch(
            double elevationMeters,
            VerticalPolygon2D footprint,
            NetTopologySuite.Geometries.Geometry ntsGeometry,
            VerticalPoint2D centroid,
            double areaSquareMeters,
            double majorExtentMeters,
            double minorExtentMeters)
        {
            ElevationMeters = elevationMeters;
            Footprint = footprint;
            NtsGeometry = ntsGeometry;
            Centroid = centroid;
            AreaSquareMeters = areaSquareMeters;
            MajorExtentMeters = majorExtentMeters;
            MinorExtentMeters = minorExtentMeters;
        }

        public double ElevationMeters { get; }

        public VerticalPolygon2D Footprint { get; }

        public NetTopologySuite.Geometries.Geometry NtsGeometry { get; }

        public VerticalPoint2D Centroid { get; }

        public double AreaSquareMeters { get; }

        public double MajorExtentMeters { get; }

        public double MinorExtentMeters { get; }
    }
}
