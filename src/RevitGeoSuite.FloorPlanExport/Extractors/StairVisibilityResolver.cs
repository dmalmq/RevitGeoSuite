using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using NetTopologySuite.Geometries;
using NetTopologySuite.Operation.Polygonize;
using NetTopologySuite.Operation.Union;
using NetTopologySuite.Precision;
using RevitGeoSuite.FloorPlanExport.Core.Models;
using RevitGeoSuite.Verticals.Mesh;
using RevitGeoSuite.Verticals.Projection;
using RevitGeoSuite.Verticals.Specs;
using DocumentComparer = RevitGeoSuite.FloorPlanExport.Export.DocumentComparer;

namespace RevitGeoSuite.FloorPlanExport.Extractors;

internal sealed class StairVisibilityResolver
{
    private const double MinPolygonAreaSquareMeters = 0.05d;
    private const double StairCutPlaneToleranceFeet = 0.10d;
    private const double EvidenceBufferDistanceMeters = 0.20d;
    private const double EvidenceCoverageBoundaryToleranceMeters = 0.02d;
    private const double ProjectedTriangleMinAreaSquareMeters = 1e-8d;

    private static readonly GeometryFactory GeometryFactory =
        new(new PrecisionModel(1_000_000d));
    private static readonly HashSet<BuiltInCategory> StairVisiblePolygonCategories = new()
    {
        BuiltInCategory.OST_StairsOutlines,
        BuiltInCategory.OST_StairsCutMarks,
    };
    private static readonly HashSet<BuiltInCategory> StairEvidenceCategories = new()
    {
        BuiltInCategory.OST_StairsOutlines,
        BuiltInCategory.OST_StairsCutMarks,
        BuiltInCategory.OST_StairsRiserLines,
        BuiltInCategory.OST_StairsNosingLines,
    };

    private readonly Document _document;
    private readonly Func<XYZ, Point2D> _projectPoint;
    private readonly Func<XYZ, XYZ> _transformPointToHost;

    private View3D? _explicitGeometryView;
    private Func<View3D?>? _verticalFallbackGeometryViewProvider;

    /// <summary>
    /// Active 3D geometry view (explicitly assigned for 3D section-box mode, or temporarily scoped
    /// during a single legacy vertical fallback call). Never triggers lazy creation on read.
    /// </summary>
    internal View3D? CurrentGeometryView
    {
        get => _explicitGeometryView;
        set
        {
            _explicitGeometryView = value;
            _verticalFallbackGeometryViewProvider = null;
        }
    }

    internal void SetGeometryViewContext(
        View3D? explicitGeometryView,
        Func<View3D?>? verticalFallbackGeometryViewProvider = null)
    {
        _explicitGeometryView = explicitGeometryView;
        _verticalFallbackGeometryViewProvider = verticalFallbackGeometryViewProvider;
    }

    /// <summary>
    /// The stair drawing rule's settings. On the stair's base and top levels the rule decides the
    /// polygon; on other levels, and when this is null, the view's own visibility does.
    /// </summary>
    internal StairDrawingSettings? DrawingSettings { get; set; } = StairDrawingSettings.Default;

    /// <summary>
    /// Selects <see cref="StairProjectionProfile.ReferenceGdb"/> (default) or opt-in
    /// <see cref="StairProjectionProfile.CutPlane"/> for parametric and mesh-fallback stair projection.
    /// </summary>
    internal StairProjectionProfile ProjectionProfile { get; set; } = StairProjectionProfile.ReferenceGdb;

    public StairVisibilityResolver(
        Document document,
        Func<XYZ, Point2D> projectPoint,
        Func<XYZ, XYZ>? transformPointToHost = null)
    {
        _document = document ?? throw new ArgumentNullException(nameof(document));
        _projectPoint = projectPoint ?? throw new ArgumentNullException(nameof(projectPoint));
        _transformPointToHost = transformPointToHost ?? (point => point);
    }

    public bool TryExtractVisibleStairPolygons(
        Stairs stairs,
        ViewPlan? view,
        ICollection<string> warnings,
        out IReadOnlyList<Polygon2D> polygons)
    {
        polygons = Array.Empty<Polygon2D>();
        if (!TryResolveVisibleStair(stairs, view, warnings, out VerticalCirculationVisibilityResult? result))
        {
            return false;
        }

        polygons = result.VisiblePolygons;
        return polygons.Count > 0;
    }

    public bool TryResolveVisibleStair(
        Stairs stairs,
        ViewPlan? view,
        ICollection<string> warnings,
        out VerticalCirculationVisibilityResult result)
    {
        return TryResolveVisibleStairForSide(stairs, view, forcedDrawingRuleSide: null, warnings, out result);
    }

    public bool TryResolveVisibleStairForSide(
        Stairs stairs,
        ViewPlan? view,
        StairFloorSide? forcedDrawingRuleSide,
        ICollection<string> warnings,
        out VerticalCirculationVisibilityResult result)
    {
        result = null!;
        if (stairs == null)
        {
            return false;
        }

        // Run the parametric stair projector FIRST for native Stairs regardless of whether 3D
        // section-box mode (CurrentGeometryView != null) is active; fall back to MeshStairAnalyzer
        // when parametric runs are unavailable, and finally to section-box / view-based extraction.
        if (TryResolveByDrawingRule(stairs, view, forcedDrawingRuleSide, out result))
        {
            return true;
        }

        if (view?.GenLevel != null &&
            TryResolveSingleElementByMeshFallback(
                stairs,
                view,
                RevitMeshStairCollector.CollectKnownLevels(view.Document),
                out result,
                out _,
                out _))
        {
            return true;
        }

        // Only materialize a lazy temporary 3D view when both parametric stair projection AND
        // MeshStairAnalyzer fallback could not resolve this element and legacy view-based
        // section-box extraction is needed. Scope the fallback view to THIS call only so
        // CurrentGeometryView is never mutated for subsequent extractions on the same floor.
        View3D? fallbackGeometryView = _explicitGeometryView ?? _verticalFallbackGeometryViewProvider?.Invoke();
        View3D? previousGeometryView = _explicitGeometryView;
        _explicitGeometryView = fallbackGeometryView;
        try
        {
            bool useSectionBoxClipOnly = fallbackGeometryView != null;
            VerticalCirculationVisibilityEvidence evidence = useSectionBoxClipOnly
                ? VerticalCirculationVisibilityEvidence.Empty
                : ExtractEvidence(stairs, view);
            List<StairVisibilityCandidate> candidates = BuildCandidates(stairs, view, warnings, evidence, useSectionBoxClipOnly);
            if (candidates.Count == 0)
            {
                return false;
            }

            StairVisibilityCandidate best = candidates
                .OrderByDescending(candidate => candidate, StairVisibilityCandidateComparer.ForEvidence(evidence.HasEvidence))
                .First();

            StairVisibilityCandidate? footprintCutPlane = candidates
                .FirstOrDefault(candidate => candidate.SourceKind == VerticalCirculationVisibilitySourceKind.FootprintCutPlane);
            if (!useSectionBoxClipOnly &&
                footprintCutPlane != null &&
                best.SourceKind != VerticalCirculationVisibilitySourceKind.FootprintCutPlane &&
                best.Area > footprintCutPlane.Area + MinPolygonAreaSquareMeters)
            {
                StairVisibilityCandidate? clipped = TryClipCandidateToCutPlaneBound(best, footprintCutPlane, evidence);
                if (clipped != null)
                {
                    best = clipped;
                }
            }

            string? disagreementWarning = useSectionBoxClipOnly
                ? null
                : BuildDisagreementWarning(stairs, candidates, best, evidence.HasEvidence);
            if (!string.IsNullOrWhiteSpace(disagreementWarning))
            {
                warnings.Add(disagreementWarning!);
            }

            result = new VerticalCirculationVisibilityResult(
                best.Polygons,
                best.SourceKind,
                best.Area,
                best.EvidenceCount,
                best.CoveredEvidenceCount,
                best.EvidenceCoverageRatio,
                candidates.Count,
                maskApplied: false,
                disagreementWarning,
                best.Geometry,
                evidence,
                best.OverCoverageArea);
            return true;
        }
        finally
        {
            _explicitGeometryView = previousGeometryView;
        }
    }

    /// <summary>The floor of the stair a view shows under the drawing rule, or null where the rule does not apply.</summary>
    internal StairFloorSide? ResolveDrawingRuleSide(Stairs stairs, ViewPlan? view)
    {
        return DrawingSettings == null
            ? null
            : StairDrawingPieces.ResolveSide(stairs, view, _transformPointToHost);
    }

    /// <summary>
    /// Resolves ALL parametric <see cref="Stairs"/> active on <paramref name="view"/>'s level
    /// (single-storey stairs, unpinned <see cref="MultistoryStairs"/> members, and expanded pinned
    /// <see cref="MultistoryStairs"/> storeys) in ONE unified <see cref="StairPlanProjector.ProjectStack"/>
    /// batch so stacked flights obey strict non-overlap regardless of pinning or <c>STAIRS_BASE_OFFSET</c>.
    /// </summary>
    internal Dictionary<StairStoreySlotKey, VerticalCirculationVisibilityResult> ResolveAllParametricStairsBatchByVerticals(
        IReadOnlyList<Stairs> stairsList,
        IReadOnlyDictionary<long, IReadOnlyList<(MultistoryStairStorey Storey, StairFloorSide Side)>> activeMultistoryStoreysByStairId,
        ViewPlan? view)
    {
        Dictionary<StairStoreySlotKey, VerticalCirculationVisibilityResult> results = new();
        if (DrawingSettings == null || view == null || stairsList == null || stairsList.Count == 0)
        {
            return results;
        }

        Dictionary<StairStoreySlotKey, (StairFloorProjection Projection, IReadOnlyList<Polygon2D> Polygons, StairSpec Spec)> projected =
            RevitStairsAdapter.ProjectAllStairsBatchForLevel(
                stairsList,
                activeMultistoryStoreysByStairId,
                view,
                DrawingSettings,
                ProjectionProfile,
                _projectPoint,
                _transformPointToHost);

        foreach (KeyValuePair<StairStoreySlotKey, (StairFloorProjection Projection, IReadOnlyList<Polygon2D> Polygons, StairSpec Spec)> kvp in projected)
        {
            if (TryBuildProjectionVisibilityResult(
                    kvp.Value.Polygons,
                    VerticalCirculationVisibilitySourceKind.DrawingRule,
                    kvp.Value.Projection,
                    out VerticalCirculationVisibilityResult? built,
                    kvp.Value.Spec) &&
                built != null)
            {
                results[kvp.Key] = built;
            }
        }

        return results;
    }

    /// <summary>
    /// Analyzes non-parametric stair elements (<c>DirectShape</c>, <c>GenericModel</c>, or linked
    /// mesh stairs) through <see cref="RevitMeshStairCollector"/> + <see cref="MeshStairAnalyzer"/>
    /// and projects them as a stack via <see cref="StairPlanProjector.ProjectStack"/> so stacked
    /// non-parametric stairwells also obey the stacked-stairwell non-overlap invariant.
    /// </summary>
    internal IReadOnlyList<NonParametricStairVisibilityResult> ResolveNonParametricStairsForLevel(
        IReadOnlyList<Element> elements,
        ViewPlan? view,
        IReadOnlyList<KnownLevelElevation> knownLevels,
        ICollection<string> warnings,
        long sourceCacheKey = 0L,
        IDictionary<(long SourceKey, long ElementId), MeshStairAnalysisResult>? analysisCache = null)
    {
        List<NonParametricStairVisibilityResult> resolved = new();
        if (elements == null || elements.Count == 0 || view?.GenLevel == null)
        {
            return resolved;
        }

        double viewLevelMeters = view.GenLevel.ProjectElevation * 0.3048d;
        const double preFilterToleranceMeters = 0.85d;

        List<(Element Element, StairSpec Spec)> analyzed = new();
        for (int i = 0; i < elements.Count; i++)
        {
            Element element = elements[i];
            if (element == null)
            {
                continue;
            }

            // Fast bbox Z-span pre-filter before expensive tessellation when element cannot reach viewLevel.
            if (TryGetElementHostZSpanMeters(element, out double bboxMinMeters, out double bboxMaxMeters) &&
                (viewLevelMeters < bboxMinMeters - preFilterToleranceMeters ||
                 viewLevelMeters > bboxMaxMeters + preFilterToleranceMeters))
            {
                continue;
            }

            (long SourceKey, long ElementId) cacheKey = (sourceCacheKey, element.Id.Value);
            MeshStairAnalysisResult? analysis = null;
            bool hadCached = analysisCache != null && analysisCache.TryGetValue(cacheKey, out analysis);
            if (!hadCached)
            {
                RevitMeshStairCollector.TryAnalyzeElement(
                    element,
                    _projectPoint,
                    _transformPointToHost,
                    knownLevels,
                    out analysis);
                if (analysisCache != null && analysis != null)
                {
                    analysisCache[cacheKey] = analysis;
                }
            }

            if (analysis == null || !analysis.Success || analysis.Spec == null)
            {
                if (!hadCached)
                {
                    string reason = analysis?.Diagnostics.FirstOrDefault()?.Message ?? "no walkable stair faces found";
                    warnings.Add($"Non-parametric stair {element.Id.Value} mesh fallback skipped ({reason}).");
                }

                continue;
            }

            if (viewLevelMeters < analysis.Spec.BaseElevationMeters - preFilterToleranceMeters ||
                viewLevelMeters > analysis.Spec.TopElevationMeters + preFilterToleranceMeters)
            {
                continue;
            }

            analyzed.Add((element, analysis.Spec));
        }

        if (analyzed.Count == 0)
        {
            return resolved;
        }

        StairProjectionOptions options = RevitStairsAdapter.ToProjectionOptions(
            DrawingSettings,
            ProjectionProfile,
            emitCombinedUnitPolygon: true);
        IReadOnlyList<StairFloorProjection> stackedFloors = StairPlanProjector.ProjectStack(
            analyzed.Select(entry => entry.Spec).ToList(),
            options);

        StairFloorProjection? matchingFloor = FindClosestFloorProjection(stackedFloors, viewLevelMeters, toleranceMeters: 0.45d);
        if (matchingFloor == null || matchingFloor.Units.Count == 0)
        {
            return resolved;
        }

        foreach ((Element element, StairSpec spec) in analyzed)
        {
            List<ProjectedStairUnit> elementUnits = matchingFloor.Units
                .Where(u => string.Equals(u.GroupId, spec.GroupId, StringComparison.Ordinal))
                .ToList();
            if (elementUnits.Count == 0)
            {
                continue;
            }

            List<Polygon2D> polygons = RevitStairsAdapter.ConvertUnitsToPolygons(elementUnits);
            if (polygons.Count == 0)
            {
                continue;
            }

            HashSet<string> runIds = new(spec.Runs.Select(r => r.RunId), StringComparer.Ordinal);
            List<RevitGeoSuite.Verticals.Topology.MouthSegment> elementMouths = matchingFloor.Mouths
                .Where(m => runIds.Contains(m.RunId))
                .ToList();

            StairFloorProjection elementProjection = new(
                matchingFloor.LevelId,
                matchingFloor.LevelElevationMeters,
                matchingFloor.Profile,
                elementUnits,
                elementMouths,
                RevitGeoSuite.Verticals.Adapters.StairExportFeaturePlanner.FilterSegmentsIntersectingUnits(matchingFloor.RiserLines, elementUnits),
                RevitGeoSuite.Verticals.Adapters.StairExportFeaturePlanner.FilterSegmentsIntersectingUnits(matchingFloor.BreakLines, elementUnits),
                matchingFloor.UpDirectionArrows,
                matchingFloor.Diagnostics);

            if (TryBuildProjectionVisibilityResult(
                    polygons,
                    VerticalCirculationVisibilitySourceKind.MeshFallback,
                    elementProjection,
                    out VerticalCirculationVisibilityResult? visibility,
                    spec) &&
                visibility != null)
            {
                resolved.Add(new NonParametricStairVisibilityResult(
                    element,
                    visibility,
                    spec.BaseElevationMeters,
                    spec.TopElevationMeters));
            }
        }

        return resolved;
    }

    private bool TryGetElementHostZSpanMeters(Element element, out double minZMeters, out double maxZMeters)
    {
        minZMeters = 0d;
        maxZMeters = 0d;
        BoundingBoxXYZ? box;
        try
        {
            box = element.get_BoundingBox(null);
        }
        catch (Exception)
        {
            return false;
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
            XYZ corner = boxTransform.OfPoint(new XYZ(
                (i & 1) != 0 ? box.Max.X : box.Min.X,
                (i & 2) != 0 ? box.Max.Y : box.Min.Y,
                (i & 4) != 0 ? box.Max.Z : box.Min.Z));
            XYZ host = _transformPointToHost(corner);
            if (host.Z < minZ) minZ = host.Z;
            if (host.Z > maxZ) maxZ = host.Z;
        }

        if (maxZ < minZ)
        {
            return false;
        }

        minZMeters = minZ * 0.3048d;
        maxZMeters = maxZ * 0.3048d;
        return true;
    }

    private bool TryResolveSingleElementByMeshFallback(
        Element element,
        ViewPlan view,
        IReadOnlyList<KnownLevelElevation> knownLevels,
        out VerticalCirculationVisibilityResult result,
        out double minZMeters,
        out double maxZMeters)
    {
        result = null!;
        minZMeters = 0d;
        maxZMeters = 0d;
        if (view?.GenLevel == null)
        {
            return false;
        }

        if (!RevitMeshStairCollector.TryAnalyzeElement(
                element,
                _projectPoint,
                _transformPointToHost,
                knownLevels,
                out MeshStairAnalysisResult analysis) ||
            analysis.Spec == null)
        {
            return false;
        }

        StairProjectionOptions options = RevitStairsAdapter.ToProjectionOptions(
            DrawingSettings,
            ProjectionProfile,
            emitCombinedUnitPolygon: true);
        IReadOnlyList<StairFloorProjection> floors = StairPlanProjector.Project(analysis.Spec, options);
        double viewLevelMeters = view.GenLevel.ProjectElevation * 0.3048d;
        StairFloorProjection? matching = FindClosestFloorProjection(floors, viewLevelMeters, toleranceMeters: 0.45d);
        if (matching == null || matching.Units.Count == 0)
        {
            return false;
        }

        List<Polygon2D> polygons = RevitStairsAdapter.ConvertUnitsToPolygons(matching.Units);
        if (!TryBuildProjectionVisibilityResult(
                polygons,
                VerticalCirculationVisibilitySourceKind.MeshFallback,
                matching,
                out VerticalCirculationVisibilityResult? built,
                analysis.Spec) ||
            built == null)
        {
            return false;
        }

        result = built;
        minZMeters = analysis.Spec.BaseElevationMeters;
        maxZMeters = analysis.Spec.TopElevationMeters;
        return true;
    }

    private bool TryResolveByDrawingRule(
        Stairs stairs,
        ViewPlan? view,
        StairFloorSide? forcedSide,
        out VerticalCirculationVisibilityResult result)
    {
        result = null!;
        if (DrawingSettings == null)
        {
            return false;
        }

        StairFloorSide? side = forcedSide ?? ResolveDrawingRuleSide(stairs, view);
        if (side == null)
        {
            return false;
        }

        // Primary parametric path: RevitStairsAdapter -> StairTopologyBuilder -> StairPlanProjector
        // (supports straight, L, U, T, Y, curved, spiral, winder, flared runs in ReferenceGdb & CutPlane).
        if (RevitStairsAdapter.TryProjectSingleSide(
                stairs,
                side.Value,
                DrawingSettings,
                ProjectionProfile,
                _projectPoint,
                _transformPointToHost,
                out StairFloorProjection? projection,
                out IReadOnlyList<Polygon2D> projectedPolygons,
                out StairSpec? stairSpec) &&
            TryBuildProjectionVisibilityResult(
                projectedPolygons,
                VerticalCirculationVisibilitySourceKind.DrawingRule,
                projection,
                out VerticalCirculationVisibilityResult? built,
                stairSpec) &&
            built != null)
        {
            result = built;
            return true;
        }

        if (ProjectionProfile != StairProjectionProfile.ReferenceGdb ||
            !StairDrawingPieces.TryRead(stairs, _projectPoint, out IReadOnlyList<StairPathPiece> pieces))
        {
            return false;
        }

        StairDrawingRule rule = new(pieces);
        IReadOnlyList<Polygon2D> polygons = rule.BuildFloorPolygons(side.Value, DrawingSettings);
        return TryBuildProjectionVisibilityResult(
            polygons,
            VerticalCirculationVisibilitySourceKind.DrawingRule,
            stairProjection: null,
            out result!);
    }

    private bool TryBuildProjectionVisibilityResult(
        IReadOnlyList<Polygon2D> polygons,
        VerticalCirculationVisibilitySourceKind sourceKind,
        StairFloorProjection? stairProjection,
        out VerticalCirculationVisibilityResult? result,
        StairSpec? stairSpec = null)
    {
        result = null;
        if (polygons == null || polygons.Count == 0)
        {
            return false;
        }

        List<Geometry> geometries = polygons
            .Select(ToNtsGeometry)
            .Where(geometry => geometry != null && !geometry.IsEmpty)
            .Cast<Geometry>()
            .ToList();
        if (geometries.Count == 0)
        {
            return false;
        }

        Geometry geometry = geometries.Count == 1
            ? geometries[0]
            : GeometryFactory.BuildGeometry(geometries);
        result = new VerticalCirculationVisibilityResult(
            polygons,
            sourceKind,
            geometry.Area,
            0,
            0,
            0d,
            1,
            maskApplied: false,
            null,
            geometry,
            VerticalCirculationVisibilityEvidence.Empty,
            0d,
            exportFeature: null,
            stairProjection: stairProjection,
            escalatorProjection: null,
            stairSpec: stairSpec);
        return true;
    }

    private static StairFloorProjection? FindClosestFloorProjection(
        IReadOnlyList<StairFloorProjection> floors,
        double targetElevationMeters,
        double toleranceMeters)
    {
        StairFloorProjection? best = null;
        double bestDiff = double.PositiveInfinity;
        for (int i = 0; i < floors.Count; i++)
        {
            double diff = Math.Abs(floors[i].LevelElevationMeters - targetElevationMeters);
            if (diff < bestDiff)
            {
                bestDiff = diff;
                best = floors[i];
            }
        }

        return best != null && bestDiff <= toleranceMeters ? best : null;
    }

    public VerticalCirculationVisibilityResult? ApplyOcclusionMask(
        Stairs stairs,
        VerticalCirculationVisibilityResult baseResult,
        Geometry? stairOcclusionMask,
        ICollection<string> warnings)
    {
        if (baseResult == null)
        {
            throw new ArgumentNullException(nameof(baseResult));
        }

        if (stairOcclusionMask == null || stairOcclusionMask.IsEmpty)
        {
            return baseResult;
        }

        Geometry visible = SafeDifferenceOrOriginal(baseResult.Geometry, stairOcclusionMask);
        if (visible.IsEmpty)
        {
            return HandleCollapsedOcclusion(stairs, warnings, "removed the entire stair footprint");
        }

        List<Polygon2D> visiblePolygons = ExtractPolygons(visible);
        if (visiblePolygons.Count == 0)
        {
            return HandleCollapsedOcclusion(stairs, warnings, "produced no valid stair polygons");
        }

        StairVisibilityCandidate refined = CreateCandidate(
            baseResult.SourceKind,
            visiblePolygons,
            visible,
            baseResult.Evidence,
            "occlusion-refined");
        if (refined.Area < MinPolygonAreaSquareMeters)
        {
            return HandleCollapsedOcclusion(stairs, warnings, "collapsed below the minimum visible stair area");
        }

        if (Math.Abs(refined.Area - baseResult.Area) <= 1e-6d)
        {
            return baseResult;
        }

        return baseResult.WithMaskApplied(
            visiblePolygons,
            visible,
            refined.Area,
            refined.CoveredEvidenceCount,
            refined.EvidenceCoverageRatio,
            refined.OverCoverageArea,
            null);
    }

    private List<StairVisibilityCandidate> BuildCandidates(
        Stairs stairs,
        ViewPlan? view,
        ICollection<string> warnings,
        VerticalCirculationVisibilityEvidence evidence,
        bool useSectionBoxClipOnly)
    {
        List<StairVisibilityCandidate> candidates = new();
        if (!useSectionBoxClipOnly &&
            view != null &&
            DocumentComparer.IsSameDocument(view.Document, _document) &&
            TryExtractViewGraphicsPolygons(stairs, view, out List<Polygon2D> graphicsPolygons) &&
            TryCreateCandidate(VerticalCirculationVisibilitySourceKind.ViewGraphics, graphicsPolygons, evidence, out StairVisibilityCandidate? graphicsCandidate))
        {
            candidates.Add(graphicsCandidate);
        }

        if (!useSectionBoxClipOnly &&
            TryExtractFootprintPolygons(stairs, view, warnings, out List<Polygon2D> footprintPolygons) &&
            TryCreateCandidate(VerticalCirculationVisibilitySourceKind.FootprintCutPlane, footprintPolygons, evidence, out StairVisibilityCandidate? footprintCandidate))
        {
            candidates.Add(footprintCandidate);
        }

        if (view != null &&
            DocumentComparer.IsSameDocument(view.Document, _document) &&
            TryExtractElementPolygonsInView(stairs, view, out List<Polygon2D> viewPolygons) &&
            TryCreateCandidate(VerticalCirculationVisibilitySourceKind.ViewGeometry, viewPolygons, evidence, out StairVisibilityCandidate? viewCandidate))
        {
            candidates.Add(viewCandidate);
        }

        if (TryExtractElementPolygons(stairs, out List<Polygon2D> rawPolygons) &&
            TryCreateCandidate(VerticalCirculationVisibilitySourceKind.RawGeometry, rawPolygons, evidence, out StairVisibilityCandidate? rawCandidate))
        {
            candidates.Add(rawCandidate);
        }

        return candidates;
    }

    private bool TryExtractViewGraphicsPolygons(
        Stairs stairs,
        ViewPlan view,
        out List<Polygon2D> polygons)
    {
        polygons = new List<Polygon2D>();
        List<Geometry> linework = CollectDependentCurveLinework(stairs, view, StairVisiblePolygonCategories);
        if (linework.Count == 0)
        {
            return false;
        }

        Polygonizer polygonizer = new();
        polygonizer.Add(linework);
        var createdPolygons = polygonizer.GetPolygons();
        if (createdPolygons == null)
        {
            return false;
        }

        foreach (Geometry geometry in createdPolygons)
        {
            polygons.AddRange(ExtractPolygons(geometry));
        }

        return polygons.Count > 0;
    }

    private VerticalCirculationVisibilityEvidence ExtractEvidence(Stairs stairs, ViewPlan? view)
    {
        if (view == null || !DocumentComparer.IsSameDocument(view.Document, _document))
        {
            return VerticalCirculationVisibilityEvidence.Empty;
        }

        List<Geometry> linework = CollectDependentCurveLinework(stairs, view, StairEvidenceCategories);
        if (linework.Count == 0)
        {
            return VerticalCirculationVisibilityEvidence.Empty;
        }

        double totalLength = linework.Sum(geometry => geometry.Length);
        Geometry? bufferedEvidence = null;
        if (totalLength > 1e-9d)
        {
            Geometry unioned = UnaryUnionOp.Union(linework);
            bufferedEvidence = unioned.IsEmpty ? null : unioned.Buffer(EvidenceBufferDistanceMeters).Buffer(0d);
        }

        return new VerticalCirculationVisibilityEvidence(linework, totalLength, bufferedEvidence);
    }

    private List<Geometry> CollectDependentCurveLinework(
        Stairs stairs,
        ViewPlan view,
        ISet<BuiltInCategory> supportedCategories)
    {
        ICollection<ElementId> dependentIds;
        try
        {
            dependentIds = stairs.GetDependentElements(null);
        }
        catch (Exception)
        {
            return new List<Geometry>();
        }

        if (dependentIds == null || dependentIds.Count == 0)
        {
            return new List<Geometry>();
        }

        List<Geometry> linework = new();
        foreach (ElementId dependentId in dependentIds)
        {
            Element? dependent = _document.GetElement(dependentId);
            if (dependent is not CurveElement curveElement)
            {
                continue;
            }

            if (curveElement.OwnerViewId != ElementId.InvalidElementId &&
                curveElement.OwnerViewId != view.Id)
            {
                continue;
            }

            if (!TryGetBuiltInCategory(curveElement, out BuiltInCategory category) ||
                !supportedCategories.Contains(category))
            {
                continue;
            }

            if (!TryCreateLineGeometry(curveElement.GeometryCurve, out Geometry? geometry) ||
                geometry == null ||
                geometry.IsEmpty)
            {
                continue;
            }

            linework.Add(geometry);
        }

        return linework;
    }

    private bool TryCreateCandidate(
        VerticalCirculationVisibilitySourceKind sourceKind,
        IReadOnlyList<Polygon2D> polygons,
        VerticalCirculationVisibilityEvidence evidence,
        out StairVisibilityCandidate candidate)
    {
        candidate = null!;
        if (polygons == null || polygons.Count == 0)
        {
            return false;
        }

        List<Geometry> polygonGeometries = new();
        for (int i = 0; i < polygons.Count; i++)
        {
            Geometry? polygonGeometry = ToNtsGeometry(polygons[i]);
            if (polygonGeometry != null && !polygonGeometry.IsEmpty)
            {
                AddPolygonGeometryParts(polygonGeometries, polygonGeometry);
            }
        }

        if (polygonGeometries.Count == 0)
        {
            return false;
        }

        Geometry unioned = UnaryUnionOp.Union(polygonGeometries).Buffer(0d);
        if (unioned.IsEmpty)
        {
            return false;
        }

        candidate = CreateCandidate(sourceKind, polygons, unioned, evidence, sourceKind.ToString());
        return true;
    }

    private StairVisibilityCandidate CreateCandidate(
        VerticalCirculationVisibilitySourceKind sourceKind,
        IReadOnlyList<Polygon2D> polygons,
        Geometry geometry,
        VerticalCirculationVisibilityEvidence evidence,
        string note)
    {
        int coveredEvidenceCount = 0;
        double coveredLength = 0d;
        if (evidence.HasEvidence)
        {
            Geometry candidateBoundaryBuffer = geometry.Buffer(EvidenceCoverageBoundaryToleranceMeters);
            for (int i = 0; i < evidence.Lines.Count; i++)
            {
                Geometry evidenceLine = evidence.Lines[i];
                double evidenceLength = evidenceLine.Length;
                if (evidenceLength <= 1e-9d)
                {
                    continue;
                }

                Geometry coveredGeometry = SafeOverlayOrEmpty(evidenceLine, candidateBoundaryBuffer, (a, b) => a.Intersection(b));
                double covered = Math.Min(evidenceLength, coveredGeometry.Length);
                coveredLength += covered;
                if (covered >= evidenceLength * 0.80d)
                {
                    coveredEvidenceCount++;
                }
            }
        }

        double evidenceCoverageRatio = evidence.HasEvidence && evidence.TotalLength > 1e-9d
            ? Math.Max(0d, Math.Min(1d, coveredLength / evidence.TotalLength))
            : 0d;
        double overlapArea = 0d;
        if (evidence.BufferedGeometry != null && !evidence.BufferedGeometry.IsEmpty)
        {
            overlapArea = SafeOverlayOrEmpty(geometry, evidence.BufferedGeometry, (a, b) => a.Intersection(b).Buffer(0d)).Area;
        }

        return new StairVisibilityCandidate(
            sourceKind,
            polygons,
            geometry,
            geometry.Area,
            evidence.Lines.Count,
            coveredEvidenceCount,
            evidenceCoverageRatio,
            Math.Max(0d, geometry.Area - overlapArea),
            GetPriority(sourceKind),
            note);
    }

    private static string? BuildDisagreementWarning(
        Stairs stairs,
        IReadOnlyList<StairVisibilityCandidate> candidates,
        StairVisibilityCandidate best,
        bool hasEvidence)
    {
        if (candidates.Count < 2)
        {
            return null;
        }

        StairVisibilityCandidate secondBest = candidates
            .Where(candidate => !ReferenceEquals(candidate, best))
            .OrderByDescending(candidate => candidate, StairVisibilityCandidateComparer.ForEvidence(hasEvidence))
            .First();

        if (secondBest.SourceKind == best.SourceKind)
        {
            return null;
        }

        bool coverageClose = Math.Abs(best.EvidenceCoverageRatio - secondBest.EvidenceCoverageRatio) <= 0.05d;
        bool areaDisagrees = secondBest.Area > best.Area * 1.25d || best.Area > secondBest.Area * 1.25d;
        if (hasEvidence && coverageClose && areaDisagrees)
        {
            return $"Stairs {stairs.Id.Value} visibility candidates disagreed; selected {best.Source} over {secondBest.Source} based on plan-view stair graphics.";
        }

        if (!hasEvidence && Math.Abs(best.Area - secondBest.Area) > MinPolygonAreaSquareMeters * 2d)
        {
            return $"Stairs {stairs.Id.Value} used {best.Source} because multiple stair visibility candidates disagreed and no decisive plan-view stair graphics were available.";
        }

        return null;
    }

    private StairVisibilityCandidate? TryClipCandidateToCutPlaneBound(
        StairVisibilityCandidate candidate,
        StairVisibilityCandidate cutPlaneBound,
        VerticalCirculationVisibilityEvidence evidence)
    {
        Geometry clipped = SafeOverlayOrEmpty(
            candidate.Geometry,
            cutPlaneBound.Geometry,
            (a, b) => a.Intersection(b).Buffer(0d));
        if (clipped.IsEmpty)
        {
            return null;
        }

        List<Polygon2D> clippedPolygons = ExtractPolygons(clipped);
        if (clippedPolygons.Count == 0)
        {
            return null;
        }

        StairVisibilityCandidate refined = CreateCandidate(
            candidate.SourceKind,
            clippedPolygons,
            clipped,
            evidence,
            "cut-plane-clipped");
        return refined.Area >= MinPolygonAreaSquareMeters ? refined : null;
    }

    private static int GetPriority(VerticalCirculationVisibilitySourceKind sourceKind)
    {
        return sourceKind switch
        {
            VerticalCirculationVisibilitySourceKind.ViewGraphics => 4,
            VerticalCirculationVisibilitySourceKind.FootprintCutPlane => 3,
            VerticalCirculationVisibilitySourceKind.ViewGeometry => 2,
            VerticalCirculationVisibilitySourceKind.RawGeometry => 1,
            _ => 0,
        };
    }

    private bool TryExtractFootprintPolygons(
        Stairs stairs,
        ViewPlan? view,
        ICollection<string> warnings,
        out List<Polygon2D> polygons)
    {
        polygons = new List<Polygon2D>();
        double cutElevationFeet = 0d;
        bool hasCutElevation =
            view != null &&
            TryGetViewCutElevationFeet(view, out cutElevationFeet);
        double stairBaseElevationFeet = GetStairBaseElevationFeet(stairs);

        List<Geometry> geometries = new();
        foreach (ElementId runId in stairs.GetStairsRuns())
        {
            if (_document.GetElement(runId) is not StairsRun run)
            {
                continue;
            }

            try
            {
                CurveLoop runBoundary = run.GetFootprintBoundary();
                if (TryCreatePolygonFromCurveLoop(runBoundary, out Polygon2D runPolygon))
                {
                    IReadOnlyList<Polygon2D> visibleRunPolygons;
                    if (hasCutElevation)
                    {
                        if (!TryGetVisibleRunPolygons(run, runPolygon, cutElevationFeet, stairBaseElevationFeet, warnings, out visibleRunPolygons))
                        {
                            visibleRunPolygons = new[] { runPolygon };
                        }
                    }
                    else
                    {
                        visibleRunPolygons = new[] { runPolygon };
                    }

                    for (int i = 0; i < visibleRunPolygons.Count; i++)
                    {
                        Geometry? geometry = ToNtsGeometry(visibleRunPolygons[i]);
                        if (geometry != null && !geometry.IsEmpty)
                        {
                            AddPolygonGeometryParts(geometries, geometry);
                        }
                    }
                }
            }
            catch (Exception)
            {
                warnings.Add($"Stairs run {run.Id.Value} footprint boundary could not be read.");
            }
        }

        foreach (ElementId landingId in stairs.GetStairsLandings())
        {
            if (_document.GetElement(landingId) is not StairsLanding landing)
            {
                continue;
            }

            try
            {
                CurveLoop landingBoundary = landing.GetFootprintBoundary();
                if (TryCreatePolygonFromCurveLoop(landingBoundary, out Polygon2D landingPolygon))
                {
                    if (hasCutElevation &&
                        !IsLandingVisibleAtOrBelowCutPlane(
                            landing,
                            view,
                            cutElevationFeet,
                            stairBaseElevationFeet))
                    {
                        continue;
                    }

                    Geometry? geometry = ToNtsGeometry(landingPolygon);
                    if (geometry != null && !geometry.IsEmpty)
                    {
                        AddPolygonGeometryParts(geometries, geometry);
                    }
                }
            }
            catch (Exception)
            {
                warnings.Add($"Stairs landing {landing.Id.Value} footprint boundary could not be read.");
            }
        }

        if (geometries.Count == 0)
        {
            return false;
        }

        Geometry unioned = UnaryUnionOp.Union(geometries);
        if (unioned.IsEmpty)
        {
            return false;
        }

        polygons = ExtractPolygons(unioned.Buffer(0d));
        return polygons.Count > 0;
    }

    private bool TryGetVisibleRunPolygons(
        StairsRun run,
        Polygon2D runPolygon,
        double cutElevationFeet,
        double stairBaseElevationFeet,
        ICollection<string> warnings,
        out IReadOnlyList<Polygon2D> polygons)
    {
        polygons = Array.Empty<Polygon2D>();

        double runBaseFeet = stairBaseElevationFeet + run.BaseElevation;
        double runTopFeet = stairBaseElevationFeet + run.TopElevation;
        runBaseFeet = ToHostElevationFeet(runBaseFeet);
        runTopFeet = ToHostElevationFeet(runTopFeet);
        double runRiseFeet = runTopFeet - runBaseFeet;
        if (runRiseFeet <= 1e-6d)
        {
            polygons = new[] { runPolygon };
            return true;
        }

        if (cutElevationFeet <= runBaseFeet + StairCutPlaneToleranceFeet)
        {
            return true;
        }

        if (cutElevationFeet >= runTopFeet - StairCutPlaneToleranceFeet)
        {
            polygons = new[] { runPolygon };
            return true;
        }

        double visibleFraction = (cutElevationFeet - runBaseFeet) / runRiseFeet;
        visibleFraction = Math.Max(0d, Math.Min(1d, visibleFraction));

        if (TryClipRunPolygonByVisibleFraction(run, runPolygon, visibleFraction, out List<Polygon2D> clippedPolygons) &&
            clippedPolygons.Count > 0)
        {
            polygons = clippedPolygons;
            return true;
        }

        warnings.Add($"Stairs run {run.Id.Value} visible clipping failed; full run footprint was used.");
        return false;
    }

    private bool TryClipRunPolygonByVisibleFraction(
        StairsRun run,
        Polygon2D runPolygon,
        double visibleFraction,
        out List<Polygon2D> clippedPolygons)
    {
        clippedPolygons = new List<Polygon2D>();

        CurveLoop pathLoop;
        try
        {
            pathLoop = run.GetStairsPath();
        }
        catch (Exception)
        {
            return false;
        }

        List<Point2D> pathPoints = ProjectCurveLoop(pathLoop, closeLoop: false);
        if (pathPoints.Count < 2)
        {
            return false;
        }

        if (!TryInterpolateOnPolyline(pathPoints, visibleFraction, out Point2D cutPoint, out Point2D tangent))
        {
            return false;
        }

        Geometry? runGeometry = ToNtsGeometry(runPolygon);
        if (runGeometry == null || runGeometry.IsEmpty)
        {
            return false;
        }

        double span = Math.Max(10d, GetPolylineLength(pathPoints) * 4d);
        Point2D normal = new(-tangent.Y, tangent.X);
        Point2D p1 = new(cutPoint.X + (normal.X * span), cutPoint.Y + (normal.Y * span));
        Point2D p2 = new(cutPoint.X - (normal.X * span), cutPoint.Y - (normal.Y * span));
        Point2D p3 = new(p2.X - (tangent.X * span), p2.Y - (tangent.Y * span));
        Point2D p4 = new(p1.X - (tangent.X * span), p1.Y - (tangent.Y * span));

        Polygon2D clipPolygon = new(new[] { p1, p2, p3, p4, p1 });
        Geometry? clipGeometry = ToNtsGeometry(clipPolygon);
        if (clipGeometry == null || clipGeometry.IsEmpty)
        {
            return false;
        }

        Geometry clipped;
        try
        {
            clipped = runGeometry.Intersection(clipGeometry).Buffer(0d);
        }
        catch (TopologyException)
        {
            try
            {
                GeometryPrecisionReducer reducer = new(new PrecisionModel(100_000d));
                Geometry reducedRun = reducer.Reduce(runGeometry);
                Geometry reducedClip = reducer.Reduce(clipGeometry);
                clipped = reducedRun.Intersection(reducedClip).Buffer(0d);
            }
            catch (TopologyException)
            {
                return false;
            }
        }

        if (clipped.IsEmpty)
        {
            return true;
        }

        clippedPolygons = ExtractPolygons(clipped);
        return clippedPolygons.Count > 0;
    }

    private double GetStairBaseElevationFeet(Stairs stairs)
    {
        try
        {
            Parameter? baseLevelParam = stairs.get_Parameter(BuiltInParameter.STAIRS_BASE_LEVEL_PARAM);
            if (baseLevelParam != null &&
                _document.GetElement(baseLevelParam.AsElementId()) is Level baseLevel)
            {
                Parameter? baseOffsetParam = stairs.get_Parameter(BuiltInParameter.STAIRS_BASE_OFFSET);
                double baseOffset = baseOffsetParam?.AsDouble() ?? 0d;
                return baseLevel.ProjectElevation + baseOffset;
            }
        }
        catch (Exception)
        {
            // Ignored - fall through to bounding box fallback.
        }

        try
        {
            BoundingBoxXYZ? box = stairs.get_BoundingBox(null);
            if (box != null)
            {
                return box.Min.Z;
            }
        }
        catch (Exception)
        {
            // Ignored.
        }

        return 0d;
    }

    private bool TryGetViewCutElevationFeet(ViewPlan view, out double cutElevationFeet)
    {
        cutElevationFeet = view.GenLevel?.ProjectElevation ?? 0d;
        try
        {
            PlanViewRange viewRange = view.GetViewRange();
            ElementId levelId = viewRange.GetLevelId(PlanViewPlane.CutPlane);
            double offset = viewRange.GetOffset(PlanViewPlane.CutPlane);
            Level? cutLevel = view.Document.GetElement(levelId) as Level ?? view.GenLevel;
            if (cutLevel == null)
            {
                return false;
            }

            cutElevationFeet = cutLevel.ProjectElevation + offset;
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private double ToHostElevationFeet(double sourceElevationFeet)
    {
        return _transformPointToHost(new XYZ(0d, 0d, sourceElevationFeet)).Z;
    }

    private bool IsLandingVisibleAtOrBelowCutPlane(
        StairsLanding landing,
        ViewPlan? view,
        double cutElevationFeet,
        double stairBaseElevationFeet)
    {
        if (TryGetLandingRelativeBaseElevationFeet(landing, out double landingBaseElevationFeet))
        {
            double landingBaseHostFeet = ToHostElevationFeet(stairBaseElevationFeet + landingBaseElevationFeet);
            return landingBaseHostFeet <= cutElevationFeet + StairCutPlaneToleranceFeet;
        }

        return view == null || IsElementVisibleAtOrBelowCutPlane(landing, view, cutElevationFeet);
    }

    private static bool TryGetLandingRelativeBaseElevationFeet(
        StairsLanding landing,
        out double baseElevationFeet)
    {
        baseElevationFeet = 0d;
        try
        {
            Parameter? baseElevationParam = landing.get_Parameter(BuiltInParameter.STAIRS_LANDING_BASE_ELEVATION);
            if (baseElevationParam == null || !baseElevationParam.HasValue)
            {
                return false;
            }

            baseElevationFeet = baseElevationParam.AsDouble();
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private bool TryGetElementHostZBounds(
        Element element,
        View? view,
        out double minZ,
        out double maxZ)
    {
        minZ = double.MaxValue;
        maxZ = double.MinValue;

        BoundingBoxXYZ? box = GetElementBoundingBox(element, view);
        if (box == null)
        {
            minZ = 0d;
            maxZ = 0d;
            return false;
        }

        Transform? boxTransform = box.Transform;
        foreach (XYZ corner in GetBoundingBoxCorners(box))
        {
            XYZ sourcePoint = boxTransform == null ? corner : boxTransform.OfPoint(corner);
            XYZ hostPoint = _transformPointToHost(sourcePoint);
            if (hostPoint.Z < minZ)
            {
                minZ = hostPoint.Z;
            }

            if (hostPoint.Z > maxZ)
            {
                maxZ = hostPoint.Z;
            }
        }

        return minZ <= maxZ;
    }

    private static BoundingBoxXYZ? GetElementBoundingBox(Element element, View? view)
    {
        if (element == null)
        {
            return null;
        }

        if (view != null && DocumentComparer.IsSameDocument(view.Document, element.Document))
        {
            try
            {
                BoundingBoxXYZ? viewBox = element.get_BoundingBox(view);
                if (viewBox != null)
                {
                    return viewBox;
                }
            }
            catch (Exception)
            {
                // Fall through to the model-space bounding box.
            }
        }

        try
        {
            return element.get_BoundingBox(null);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static List<XYZ> GetBoundingBoxCorners(BoundingBoxXYZ box)
    {
        return new List<XYZ>
        {
            new(box.Min.X, box.Min.Y, box.Min.Z),
            new(box.Max.X, box.Min.Y, box.Min.Z),
            new(box.Max.X, box.Max.Y, box.Min.Z),
            new(box.Min.X, box.Max.Y, box.Min.Z),
            new(box.Min.X, box.Min.Y, box.Max.Z),
            new(box.Max.X, box.Min.Y, box.Max.Z),
            new(box.Max.X, box.Max.Y, box.Max.Z),
            new(box.Min.X, box.Max.Y, box.Max.Z),
        };
    }

    private bool IsElementVisibleAtOrBelowCutPlane(Element element, View view, double cutElevationFeet)
    {
        if (!TryGetElementHostZBounds(element, view, out double minZ, out _))
        {
            return true;
        }

        return minZ <= cutElevationFeet + StairCutPlaneToleranceFeet;
    }

    private bool TryExtractElementPolygonsInView(Element element, View view, out List<Polygon2D> polygons)
    {
        polygons = null!;
        if (element == null || view == null)
        {
            return false;
        }

        if (CurrentGeometryView != null &&
            TryExtractProjectedSolidFootprint(element, includeNonVisibleObjects: false, view, out polygons))
        {
            return true;
        }

        if (CurrentGeometryView != null &&
            TryExtractProjectedSolidFootprint(element, includeNonVisibleObjects: true, view, out polygons))
        {
            return true;
        }

        List<List<XYZ>> loops = ExtractLoopsFromSolidGeometry(
            element,
            includeNonVisibleObjects: false,
            view: view);

        if (loops.Count == 0)
        {
            loops = ExtractLoopsFromSolidGeometry(
                element,
                includeNonVisibleObjects: true,
                view: view);
        }

        if (loops.Count == 0)
        {
            return false;
        }

        return BuildPolygonsFromLoops(loops, out polygons);
    }

    private bool TryExtractElementPolygons(Element element, out List<Polygon2D> polygons)
    {
        polygons = null!;

        // RawGeometry fallback always reads true model-space geometry (never clipped to
        // CurrentGeometryView's section box Z-range), so an arriving flight that stops slightly
        // below floorTopZ still produces a valid fallback footprint.
        if (TryExtractProjectedModelSpaceSolidFootprint(element, includeNonVisibleObjects: false, out polygons))
        {
            return true;
        }

        if (TryExtractProjectedModelSpaceSolidFootprint(element, includeNonVisibleObjects: true, out polygons))
        {
            return true;
        }

        List<List<XYZ>> loops = ExtractLoopsFromSolidGeometry(element, includeNonVisibleObjects: false, view: null, ignoreCurrentGeometryView: true);
        if (loops.Count == 0)
        {
            loops = ExtractLoopsFromSolidGeometry(element, includeNonVisibleObjects: true, view: null, ignoreCurrentGeometryView: true);
        }

        if (loops.Count == 0)
        {
            return false;
        }

        return BuildPolygonsFromLoops(loops, out polygons);
    }

    private bool TryExtractProjectedModelSpaceSolidFootprint(
        Element element,
        bool includeNonVisibleObjects,
        out List<Polygon2D> polygons)
    {
        polygons = null!;
        if (element == null)
        {
            return false;
        }

        Options options = new()
        {
            ComputeReferences = false,
            IncludeNonVisibleObjects = includeNonVisibleObjects,
            DetailLevel = ViewDetailLevel.Fine,
        };

        GeometryElement? geometry;
        try
        {
            geometry = element.get_Geometry(options);
        }
        catch (Exception)
        {
            return false;
        }

        if (geometry == null)
        {
            return false;
        }

        List<Solid> solids = CollectSolids(geometry);
        if (solids.Count == 0)
        {
            return false;
        }

        List<Geometry> triangles = new();
        foreach (Solid solid in solids)
        {
            if (solid.Volume <= 0d)
            {
                continue;
            }

            foreach (Face face in solid.Faces)
            {
                Mesh mesh;
                try
                {
                    mesh = face.Triangulate();
                }
                catch (Exception)
                {
                    continue;
                }

                for (int i = 0; i < mesh.NumTriangles; i++)
                {
                    MeshTriangle triangle = mesh.get_Triangle(i);
                    XYZ v0 = triangle.get_Vertex(0);
                    XYZ v1 = triangle.get_Vertex(1);
                    XYZ v2 = triangle.get_Vertex(2);
                    if (TryCreateProjectedTriangleGeometry(v0, v1, v2, out Geometry? triangleGeometry) &&
                        triangleGeometry != null)
                    {
                        triangles.Add(triangleGeometry);
                    }
                }
            }
        }

        Geometry? unioned = UnionProjectedTriangles(triangles);
        if (unioned == null || unioned.IsEmpty)
        {
            return false;
        }

        polygons = ExtractPolygons(unioned);
        return polygons.Count > 0;
    }

    private bool BuildPolygonsFromLoops(List<List<XYZ>> loops, out List<Polygon2D> polygons)
    {
        polygons = null!;

        List<List<Point2D>> projectedLoops = new();
        foreach (List<XYZ> loop in loops)
        {
            List<Point2D> ring = ProjectLoop(loop);
            if (ring.Count >= 4)
            {
                projectedLoops.Add(ring);
            }
        }

        if (projectedLoops.Count == 0)
        {
            return false;
        }

        polygons = ClassifyLoopsIntoPolygons(projectedLoops);
        return polygons.Count > 0;
    }

    private bool TryExtractProjectedSolidFootprint(
        Element element,
        bool includeNonVisibleObjects,
        View? view,
        out List<Polygon2D> polygons)
    {
        polygons = null!;
        View? effectiveView = (View?)CurrentGeometryView ?? view;
        if (element == null || effectiveView == null)
        {
            return false;
        }

        Options options = new()
        {
            ComputeReferences = false,
            IncludeNonVisibleObjects = includeNonVisibleObjects,
            View = effectiveView,
        };

        GeometryElement? geometry;
        try
        {
            geometry = element.get_Geometry(options);
        }
        catch (Exception)
        {
            return false;
        }

        if (geometry == null)
        {
            return false;
        }

        List<Solid> solids = CollectSolids(geometry);
        if (solids.Count == 0)
        {
            return false;
        }

        SectionBoxClipping.ZRange? zRange = SectionBoxClipping.TryGetZRange(effectiveView);

        List<Geometry> triangles = new();
        foreach (Solid solid in solids)
        {
            if (solid.Volume <= 0d)
            {
                continue;
            }

            foreach (Face face in solid.Faces)
            {
                Mesh mesh;
                try
                {
                    mesh = face.Triangulate();
                }
                catch (Exception)
                {
                    continue;
                }

                for (int i = 0; i < mesh.NumTriangles; i++)
                {
                    MeshTriangle triangle = mesh.get_Triangle(i);
                    XYZ v0 = triangle.get_Vertex(0);
                    XYZ v1 = triangle.get_Vertex(1);
                    XYZ v2 = triangle.get_Vertex(2);

                    if (zRange.HasValue)
                    {
                        List<XYZ[]> clippedTriangles = SectionBoxClipping.ClipTriangleToZRange(v0, v1, v2, zRange.Value);
                        foreach (XYZ[] clipped in clippedTriangles)
                        {
                            if (TryCreateProjectedTriangleGeometry(clipped[0], clipped[1], clipped[2], out Geometry? cg) && cg != null)
                            {
                                triangles.Add(cg);
                            }
                        }
                    }
                    else if (TryCreateProjectedTriangleGeometry(v0, v1, v2, out Geometry? triangleGeometry) &&
                             triangleGeometry != null)
                    {
                        triangles.Add(triangleGeometry);
                    }
                }
            }
        }

        Geometry? unioned = UnionProjectedTriangles(triangles);
        if (unioned == null || unioned.IsEmpty)
        {
            return false;
        }

        polygons = ExtractPolygons(unioned);
        return polygons.Count > 0;
    }

    private bool TryCreateProjectedTriangleGeometry(
        XYZ first,
        XYZ second,
        XYZ third,
        out Geometry? geometry)
    {
        geometry = null;
        Point2D a = _projectPoint(first);
        Point2D b = _projectPoint(second);
        Point2D c = _projectPoint(third);
        if (ComputeTriangleArea(a, b, c) < ProjectedTriangleMinAreaSquareMeters)
        {
            return false;
        }

        Coordinate[] coordinates =
        {
            new(a.X, a.Y),
            new(b.X, b.Y),
            new(c.X, c.Y),
            new(a.X, a.Y),
        };

        try
        {
            Polygon triangle = GeometryFactory.CreatePolygon(coordinates);
            geometry = triangle.IsValid ? triangle : triangle.Buffer(0d);
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (TopologyException)
        {
            return false;
        }

        return geometry != null &&
            !geometry.IsEmpty &&
            geometry.Area >= ProjectedTriangleMinAreaSquareMeters;
    }

    private static double ComputeTriangleArea(Point2D a, Point2D b, Point2D c)
    {
        return Math.Abs(((b.X - a.X) * (c.Y - a.Y)) - ((c.X - a.X) * (b.Y - a.Y))) * 0.5d;
    }

    private static Geometry? UnionProjectedTriangles(IReadOnlyList<Geometry> triangles)
    {
        if (triangles == null || triangles.Count == 0)
        {
            return null;
        }

        try
        {
            return triangles.Count == 1
                ? triangles[0].Buffer(0d)
                : UnaryUnionOp.Union(triangles).Buffer(0d);
        }
        catch (Exception ex) when (ex is TopologyException || ex is ArgumentException)
        {
            try
            {
                GeometryPrecisionReducer reducer = new(new PrecisionModel(100_000d));
                List<Geometry> reduced = triangles.Select(reducer.Reduce).ToList();
                return reduced.Count == 1
                    ? reduced[0].Buffer(0d)
                    : UnaryUnionOp.Union(reduced).Buffer(0d);
            }
            catch (Exception reducedEx) when (reducedEx is TopologyException || reducedEx is ArgumentException)
            {
                return null;
            }
        }
    }

    private List<List<XYZ>> ExtractLoopsFromSolidGeometry(
        Element element,
        bool includeNonVisibleObjects,
        View? view = null,
        bool ignoreCurrentGeometryView = false)
    {
        View? effectiveView = ignoreCurrentGeometryView ? view : ((View?)CurrentGeometryView ?? view);
        Options options = new()
        {
            ComputeReferences = false,
            IncludeNonVisibleObjects = includeNonVisibleObjects,
        };
        if (effectiveView != null)
        {
            options.View = effectiveView;
        }
        else
        {
            options.DetailLevel = ViewDetailLevel.Fine;
        }

        GeometryElement? geometry = element.get_Geometry(options);
        if (geometry == null)
        {
            return new List<List<XYZ>>();
        }

        List<Solid> solids = CollectSolids(geometry);
        if (solids.Count == 0)
        {
            return new List<List<XYZ>>();
        }

        PlanarFace? lowestFace = null;
        double lowestZ = double.MaxValue;
        foreach (Solid solid in solids)
        {
            if (solid.Volume <= 0d)
            {
                continue;
            }

            foreach (Face face in solid.Faces)
            {
                if (face is not PlanarFace planarFace)
                {
                    continue;
                }

                if (planarFace.FaceNormal.Z >= -0.9d)
                {
                    continue;
                }

                if (planarFace.Origin.Z < lowestZ)
                {
                    lowestZ = planarFace.Origin.Z;
                    lowestFace = planarFace;
                }
            }
        }

        return lowestFace == null ? new List<List<XYZ>>() : ExtractLoopsFromFace(lowestFace);
    }

    private static List<Solid> CollectSolids(GeometryElement geometry)
    {
        List<Solid> solids = new();
        foreach (GeometryObject geometryObject in geometry)
        {
            switch (geometryObject)
            {
                case Solid solid when solid.Volume > 0d:
                    solids.Add(solid);
                    break;
                case GeometryInstance instance:
                    solids.AddRange(CollectSolids(instance.GetInstanceGeometry()));
                    break;
            }
        }

        return solids;
    }

    private static List<List<XYZ>> ExtractLoopsFromFace(Face face)
    {
        List<List<XYZ>> loops = new();
        foreach (EdgeArray edgeArray in face.EdgeLoops)
        {
            List<XYZ> loop = new();
            foreach (Edge edge in edgeArray)
            {
                IList<XYZ> tessellated = edge.AsCurve().Tessellate();
                foreach (XYZ point in tessellated)
                {
                    if (loop.Count == 0 || !IsSamePoint(loop[loop.Count - 1], point))
                    {
                        loop.Add(point);
                    }
                }
            }

            if (loop.Count < 3)
            {
                continue;
            }

            if (!IsSamePoint(loop[0], loop[loop.Count - 1]))
            {
                loop.Add(loop[0]);
            }

            loops.Add(loop);
        }

        return loops;
    }

    private bool TryCreatePolygonFromCurveLoop(CurveLoop loop, out Polygon2D polygon)
    {
        polygon = null!;
        if (loop == null)
        {
            return false;
        }

        List<Point2D> points = ProjectCurveLoop(loop, closeLoop: true);
        if (points.Count < 4)
        {
            return false;
        }

        polygon = new Polygon2D(points);
        return true;
    }

    private List<Point2D> ProjectLoop(IReadOnlyList<XYZ> loop)
    {
        List<Point2D> result = new(loop.Count);
        foreach (XYZ point in loop)
        {
            Point2D projected = _projectPoint(point);
            if (result.Count == 0 || !IsSamePoint(result[result.Count - 1], projected))
            {
                result.Add(projected);
            }
        }

        if (result.Count >= 3 && !IsSamePoint(result[0], result[result.Count - 1]))
        {
            result.Add(result[0]);
        }

        return result;
    }

    private List<Point2D> ProjectCurveLoop(CurveLoop loop, bool closeLoop)
    {
        List<Point2D> points = new();
        foreach (Curve curve in loop)
        {
            List<Point2D> curvePoints = ProjectCurve(curve);
            for (int i = 0; i < curvePoints.Count; i++)
            {
                Point2D point = curvePoints[i];
                if (points.Count == 0 || !IsSamePoint(points[points.Count - 1], point))
                {
                    points.Add(point);
                }
            }
        }

        if (closeLoop && points.Count >= 3 && !IsSamePoint(points[0], points[points.Count - 1]))
        {
            points.Add(points[0]);
        }

        return points;
    }

    private List<Point2D> ProjectCurve(Curve curve)
    {
        IList<XYZ> sampled = curve.Tessellate();
        if (sampled.Count == 0)
        {
            sampled = new List<XYZ>
            {
                curve.GetEndPoint(0),
                curve.GetEndPoint(1),
            };
        }

        List<Point2D> points = new(sampled.Count);
        for (int i = 0; i < sampled.Count; i++)
        {
            Point2D projected = _projectPoint(sampled[i]);
            if (points.Count == 0 || !IsSamePoint(points[points.Count - 1], projected))
            {
                points.Add(projected);
            }
        }

        return points;
    }

    private bool TryCreateLineGeometry(Curve? curve, out Geometry? geometry)
    {
        geometry = null;
        if (curve == null)
        {
            return false;
        }

        List<Point2D> points = ProjectCurve(curve);
        if (points.Count < 2)
        {
            return false;
        }

        Coordinate[] coordinates = points
            .Select(point => new Coordinate(point.X, point.Y))
            .ToArray();
        LineString lineString = GeometryFactory.CreateLineString(coordinates);
        if (lineString.IsEmpty || lineString.Length <= 1e-9d)
        {
            return false;
        }

        geometry = lineString;
        return true;
    }

    private static bool TryGetBuiltInCategory(Element element, out BuiltInCategory category)
    {
        category = default;
        Category? revitCategory = element.Category;
        if (revitCategory == null)
        {
            return false;
        }

        long categoryValue = revitCategory.Id.Value;
        if (categoryValue < int.MinValue || categoryValue > int.MaxValue)
        {
            return false;
        }

        int categoryId = (int)categoryValue;
        if (!Enum.IsDefined(typeof(BuiltInCategory), categoryId))
        {
            return false;
        }

        category = (BuiltInCategory)categoryId;
        return true;
    }

    private static Geometry? ToNtsGeometry(Polygon2D polygon)
    {
        if (!TryCreateLinearRing(polygon.ExteriorRing, out LinearRing? shell))
        {
            return null;
        }

        List<LinearRing> holes = new();
        for (int i = 0; i < polygon.InteriorRings.Count; i++)
        {
            if (TryCreateLinearRing(polygon.InteriorRings[i], out LinearRing? hole) && hole != null)
            {
                holes.Add(hole);
            }
        }

        Polygon created = GeometryFactory.CreatePolygon(shell, holes.ToArray());
        return created.IsValid ? created : created.Buffer(0d);
    }

    private static void AddPolygonGeometryParts(ICollection<Geometry> target, Geometry geometry)
    {
        if (geometry == null || geometry.IsEmpty)
        {
            return;
        }

        switch (geometry)
        {
            case Polygon polygon:
                target.Add(polygon);
                break;
            case MultiPolygon multiPolygon:
                for (int i = 0; i < multiPolygon.NumGeometries; i++)
                {
                    AddPolygonGeometryParts(target, multiPolygon.GetGeometryN(i));
                }

                break;
            case GeometryCollection collection:
                for (int i = 0; i < collection.NumGeometries; i++)
                {
                    AddPolygonGeometryParts(target, collection.GetGeometryN(i));
                }

                break;
        }
    }

    private static bool TryCreateLinearRing(IReadOnlyList<Point2D> ringPoints, out LinearRing? ring)
    {
        ring = null;
        if (ringPoints == null || ringPoints.Count < 4)
        {
            return false;
        }

        List<Coordinate> coords = new(ringPoints.Count + 1);
        for (int i = 0; i < ringPoints.Count; i++)
        {
            coords.Add(new Coordinate(ringPoints[i].X, ringPoints[i].Y));
        }

        Coordinate first = coords[0];
        Coordinate last = coords[coords.Count - 1];
        if (!first.Equals2D(last))
        {
            coords.Add(new Coordinate(first.X, first.Y));
        }

        if (coords.Count < 4)
        {
            return false;
        }

        ring = GeometryFactory.CreateLinearRing(coords.ToArray());
        return !ring.IsEmpty;
    }

    private static List<Polygon2D> ExtractPolygons(Geometry geometry)
    {
        List<Polygon2D> polygons = new();
        switch (geometry)
        {
            case Polygon polygon:
                AddPolygonIfValid(polygons, polygon);
                break;
            case MultiPolygon multiPolygon:
                for (int i = 0; i < multiPolygon.NumGeometries; i++)
                {
                    if (multiPolygon.GetGeometryN(i) is Polygon child)
                    {
                        AddPolygonIfValid(polygons, child);
                    }
                }

                break;
            case GeometryCollection collection:
                for (int i = 0; i < collection.NumGeometries; i++)
                {
                    polygons.AddRange(ExtractPolygons(collection.GetGeometryN(i)));
                }

                break;
        }

        return polygons;
    }

    private static void AddPolygonIfValid(ICollection<Polygon2D> target, Polygon polygon)
    {
        if (polygon.IsEmpty || polygon.Area < MinPolygonAreaSquareMeters)
        {
            return;
        }

        Polygon2D? converted = ToPolygon2D(polygon);
        if (converted != null)
        {
            target.Add(converted);
        }
    }

    private static Polygon2D? ToPolygon2D(Polygon polygon)
    {
        IReadOnlyList<Point2D>? exterior = ToPointList(polygon.ExteriorRing.Coordinates);
        if (exterior == null)
        {
            return null;
        }

        List<IReadOnlyList<Point2D>> interior = new();
        for (int i = 0; i < polygon.NumInteriorRings; i++)
        {
            IReadOnlyList<Point2D>? ring = ToPointList(polygon.GetInteriorRingN(i).Coordinates);
            if (ring != null)
            {
                interior.Add(ring);
            }
        }

        return new Polygon2D(exterior, interior);
    }

    private static IReadOnlyList<Point2D>? ToPointList(Coordinate[] coordinates)
    {
        if (coordinates == null || coordinates.Length < 4)
        {
            return null;
        }

        List<Point2D> points = new(coordinates.Length);
        for (int i = 0; i < coordinates.Length; i++)
        {
            points.Add(new Point2D(coordinates[i].X, coordinates[i].Y));
        }

        return points;
    }

    private static List<Polygon2D> ClassifyLoopsIntoPolygons(List<List<Point2D>> projectedLoops)
    {
        List<(List<Point2D> Points, Polygon NtsPolygon, double Area)> loopPolygons = new();
        foreach (List<Point2D> loop in projectedLoops)
        {
            if (!TryCreateLinearRing(loop, out LinearRing? ring) || ring == null)
            {
                continue;
            }

            Polygon ntsPoly = GeometryFactory.CreatePolygon(ring);
            if (ntsPoly.IsEmpty)
            {
                continue;
            }

            loopPolygons.Add((loop, ntsPoly, ntsPoly.Area));
        }

        if (loopPolygons.Count == 0)
        {
            return new List<Polygon2D>();
        }

        int count = loopPolygons.Count;
        bool[] isExterior = new bool[count];
        int[] parentIndex = new int[count];
        for (int i = 0; i < count; i++)
        {
            parentIndex[i] = -1;
        }

        for (int i = 0; i < count; i++)
        {
            NetTopologySuite.Geometries.Point interiorPoint = loopPolygons[i].NtsPolygon.InteriorPoint;
            bool contained = false;
            for (int j = 0; j < count; j++)
            {
                if (j == i)
                {
                    continue;
                }

                if (loopPolygons[j].Area > loopPolygons[i].Area &&
                    loopPolygons[j].NtsPolygon.Contains(interiorPoint))
                {
                    contained = true;
                    if (parentIndex[i] == -1 || loopPolygons[j].Area < loopPolygons[parentIndex[i]].Area)
                    {
                        parentIndex[i] = j;
                    }
                }
            }

            if (!contained)
            {
                isExterior[i] = true;
            }
        }

        if (!isExterior.Any(x => x))
        {
            int largestIndex = 0;
            for (int i = 1; i < count; i++)
            {
                if (loopPolygons[i].Area > loopPolygons[largestIndex].Area)
                {
                    largestIndex = i;
                }
            }

            isExterior[largestIndex] = true;
        }

        List<Polygon2D> result = new();
        for (int i = 0; i < count; i++)
        {
            if (!isExterior[i])
            {
                continue;
            }

            List<IReadOnlyList<Point2D>> holes = new();
            for (int j = 0; j < count; j++)
            {
                if (j == i || isExterior[j])
                {
                    continue;
                }

                if (parentIndex[j] == i)
                {
                    holes.Add(loopPolygons[j].Points);
                }
            }

            result.Add(new Polygon2D(loopPolygons[i].Points, holes));
        }

        return result;
    }

    private static bool IsSamePoint(XYZ left, XYZ right)
    {
        return left.DistanceTo(right) <= 1e-8d;
    }

    private static bool IsSamePoint(Point2D left, Point2D right)
    {
        return Math.Abs(left.X - right.X) <= 1e-8d &&
               Math.Abs(left.Y - right.Y) <= 1e-8d;
    }

    private static bool TryInterpolateOnPolyline(
        IReadOnlyList<Point2D> points,
        double fraction,
        out Point2D point,
        out Point2D tangent)
    {
        point = default;
        tangent = default;
        if (points == null || points.Count < 2)
        {
            return false;
        }

        double totalLength = GetPolylineLength(points);
        if (totalLength <= 1e-9d)
        {
            return false;
        }

        double clamped = Math.Max(0d, Math.Min(1d, fraction));
        double target = totalLength * clamped;
        double traversed = 0d;

        for (int i = 0; i < points.Count - 1; i++)
        {
            Point2D a = points[i];
            Point2D b = points[i + 1];
            double dx = b.X - a.X;
            double dy = b.Y - a.Y;
            double segmentLength = Math.Sqrt((dx * dx) + (dy * dy));
            if (segmentLength <= 1e-9d)
            {
                continue;
            }

            double next = traversed + segmentLength;
            if (target <= next || i == points.Count - 2)
            {
                double local = Math.Max(0d, Math.Min(1d, (target - traversed) / segmentLength));
                point = new Point2D(a.X + (dx * local), a.Y + (dy * local));
                tangent = new Point2D(dx / segmentLength, dy / segmentLength);
                return true;
            }

            traversed = next;
        }

        return false;
    }

    private static double GetPolylineLength(IReadOnlyList<Point2D> points)
    {
        if (points == null || points.Count < 2)
        {
            return 0d;
        }

        double length = 0d;
        for (int i = 0; i < points.Count - 1; i++)
        {
            double dx = points[i + 1].X - points[i].X;
            double dy = points[i + 1].Y - points[i].Y;
            length += Math.Sqrt((dx * dx) + (dy * dy));
        }

        return length;
    }

    private static VerticalCirculationVisibilityResult? HandleCollapsedOcclusion(
        Stairs stairs,
        ICollection<string> warnings,
        string collapseReason)
    {
        string omitWarning =
            $"Stairs {stairs.Id.Value} is fully occluded by an upper floor slab ({collapseReason}); omitting from this floor.";
        warnings.Add(omitWarning);
        return null;
    }

    private static StairVisibilityCandidate CreateCandidate(VerticalCirculationVisibilityResult result)
    {
        return new StairVisibilityCandidate(
            result.SourceKind,
            result.VisiblePolygons,
            result.Geometry,
            result.Area,
            result.EvidenceCount,
            result.CoveredEvidenceCount,
            result.EvidenceCoverageRatio,
            result.OverCoverageArea,
            GetPriority(result.SourceKind),
            "selected");
    }

    private static Geometry SafeDifferenceOrOriginal(Geometry source, Geometry mask)
    {
        return SafeOperation(source, mask, (a, b) => a.Difference(b).Buffer(0d), source);
    }

    private static Geometry SafeOverlayOrEmpty(
        Geometry first,
        Geometry second,
        Func<Geometry, Geometry, Geometry> operation)
    {
        return SafeOperation(first, second, operation, GeometryFactory.CreateGeometryCollection(Array.Empty<Geometry>()));
    }

    private static Geometry SafeOperation(
        Geometry first,
        Geometry second,
        Func<Geometry, Geometry, Geometry> operation,
        Geometry fallback)
    {
        try
        {
            return operation(first, second);
        }
        catch (TopologyException)
        {
            try
            {
                GeometryPrecisionReducer reducer = new(new PrecisionModel(100_000d));
                Geometry reducedFirst = reducer.Reduce(first);
                Geometry reducedSecond = reducer.Reduce(second);
                return operation(reducedFirst, reducedSecond);
            }
            catch (TopologyException)
            {
                return fallback;
            }
        }
    }

    private sealed class StairVisibilityCandidate
    {
        public StairVisibilityCandidate(
            VerticalCirculationVisibilitySourceKind sourceKind,
            IReadOnlyList<Polygon2D> polygons,
            Geometry geometry,
            double area,
            int evidenceCount,
            int coveredEvidenceCount,
            double evidenceCoverageRatio,
            double overCoverageArea,
            int priority,
            string note)
        {
            SourceKind = sourceKind;
            Polygons = polygons;
            Geometry = geometry;
            Area = area;
            EvidenceCount = evidenceCount;
            CoveredEvidenceCount = coveredEvidenceCount;
            EvidenceCoverageRatio = evidenceCoverageRatio;
            OverCoverageArea = overCoverageArea;
            Priority = priority;
            Note = note;
        }

        public VerticalCirculationVisibilitySourceKind SourceKind { get; }

        public string Source => SourceKind switch
        {
            VerticalCirculationVisibilitySourceKind.ViewGraphics => "view-graphics",
            VerticalCirculationVisibilitySourceKind.FootprintCutPlane => "footprint-cut-plane",
            VerticalCirculationVisibilitySourceKind.ViewGeometry => "view-geometry",
            VerticalCirculationVisibilitySourceKind.CutPlaneClip => "cut-plane-clip",
            VerticalCirculationVisibilitySourceKind.RawGeometry => "raw-fallback",
            _ => "unknown",
        };

        public IReadOnlyList<Polygon2D> Polygons { get; }

        public Geometry Geometry { get; }

        public double Area { get; }

        public int EvidenceCount { get; }

        public int CoveredEvidenceCount { get; }

        public double EvidenceCoverageRatio { get; }

        public double OverCoverageArea { get; }

        public int Priority { get; }

        public string Note { get; }
    }

    private sealed class StairVisibilityCandidateComparer : IComparer<StairVisibilityCandidate>
    {
        private readonly bool _hasEvidence;

        private StairVisibilityCandidateComparer(bool hasEvidence)
        {
            _hasEvidence = hasEvidence;
        }

        public static StairVisibilityCandidateComparer ForEvidence(bool hasEvidence)
        {
            return new StairVisibilityCandidateComparer(hasEvidence);
        }

        public int Compare(StairVisibilityCandidate? left, StairVisibilityCandidate? right)
        {
            if (ReferenceEquals(left, right))
            {
                return 0;
            }

            if (left == null)
            {
                return -1;
            }

            if (right == null)
            {
                return 1;
            }

            if (_hasEvidence)
            {
                int coverage = CompareDescending(left.EvidenceCoverageRatio, right.EvidenceCoverageRatio, 0.01d);
                if (coverage != 0)
                {
                    return coverage;
                }

                int coveredCount = left.CoveredEvidenceCount.CompareTo(right.CoveredEvidenceCount);
                if (coveredCount != 0)
                {
                    return coveredCount;
                }

                int overCoverage = CompareAscending(left.OverCoverageArea, right.OverCoverageArea, 0.02d);
                if (overCoverage != 0)
                {
                    return overCoverage;
                }

                int area = CompareAscending(left.Area, right.Area, 0.02d);
                if (area != 0)
                {
                    return area;
                }
            }

            int priority = left.Priority.CompareTo(right.Priority);
            if (priority != 0)
            {
                return priority;
            }

            return CompareAscending(left.Area, right.Area, 0.02d);
        }

        private static int CompareDescending(double left, double right, double tolerance)
        {
            if (Math.Abs(left - right) <= tolerance)
            {
                return 0;
            }

            return left > right ? 1 : -1;
        }

        private static int CompareAscending(double left, double right, double tolerance)
        {
            if (Math.Abs(left - right) <= tolerance)
            {
                return 0;
            }

            return left < right ? 1 : -1;
        }
    }
}
