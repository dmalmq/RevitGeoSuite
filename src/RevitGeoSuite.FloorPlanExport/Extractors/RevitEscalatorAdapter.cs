using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using RevitGeoSuite.FloorPlanExport.Core.Models;
using RevitGeoSuite.FloorPlanExport.Export;
using RevitGeoSuite.Verticals.Diagnostics;
using RevitGeoSuite.Verticals.Escalators;
using RevitGeoSuite.Verticals.Geometry;
using RevitGeoSuite.Verticals.Mesh;

namespace RevitGeoSuite.FloorPlanExport.Extractors;

internal sealed class ResolvedRevitEscalatorTarget
{
    public ResolvedRevitEscalatorTarget(
        FamilyInstance instance,
        string familyName,
        string category,
        string? effectiveDirection,
        long? disaggregatedFromParentId,
        int bankIndex,
        int bankCount)
    {
        Instance = instance ?? throw new ArgumentNullException(nameof(instance));
        FamilyName = familyName ?? string.Empty;
        Category = category ?? VerticalCirculation.EscalatorCategory;
        EffectiveDirection = effectiveDirection;
        DisaggregatedFromParentId = disaggregatedFromParentId;
        BankIndex = bankIndex;
        BankCount = Math.Max(1, bankCount);
    }

    public FamilyInstance Instance { get; }

    public string FamilyName { get; }

    public string Category { get; }

    public string? EffectiveDirection { get; }

    public long? DisaggregatedFromParentId { get; }

    public int BankIndex { get; }

    public int BankCount { get; }
}

/// <summary>
/// Thin Revit-API adapter for escalators and moving walkways:
/// <list type="number">
/// <item><description>Disaggregates nested twin/multi-bank <see cref="FamilyInstance"/>s via <see cref="FamilyInstance.GetSubComponentIds"/>.</description></item>
/// <item><description>Honors Starter Kit <c>K_Footprint</c> geometry/parameters as Tier 1 fast-path.</description></item>
/// <item><description>Honors lightweight <c>escalator-profiles.json</c> definitions as Tier 2 fast-path.</description></item>
/// <item><description>Falls back to visible (<c>IncludeNonVisibleObjects = false</c>) upward-face 3D mesh triangulation via <see cref="RevitMeshStairCollector"/> and <see cref="EscalatorEnvelopeSolver"/>.</description></item>
/// </list>
/// </summary>
internal static class RevitEscalatorAdapter
{
    private const double FeetToMeters = 0.3048d;
    private const string FootprintSubcategoryName = "K_Footprint";
    private const string StarterKitEscalatorFamilyName = "KNZ_CIRC_Escalator";
    private const string StarterKitMovingWalkwayFamilyName = "KNZ_CIRC_MovingWalkway";

    private static readonly string[] DefaultWidthParameterNames = { "Width", "幅" };
    private static readonly string[] DefaultLengthParameterNames = { "Length", "長さ" };
    private static readonly string[] DefaultRiseParameterNames = { "Rise", "Height", "階高", "高さ" };

    /// <summary>
    /// Loads <c>escalator-profiles.json</c> from an explicit path, station folder, or model folder when present.
    /// Never throws; parse errors are logged to <paramref name="warnings"/> and return <see cref="EscalatorProfileCatalog.Empty"/>.
    /// </summary>
    public static EscalatorProfileCatalog LoadProfileCatalog(
        Document hostDocument,
        string? explicitPath,
        ICollection<string>? warnings)
    {
        List<string> candidates = new();
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            candidates.Add(explicitPath!.Trim());
        }

        if (hostDocument != null)
        {
            (string stationFolder, _) = GisModelSettings.ReadStation(hostDocument);
            if (!string.IsNullOrWhiteSpace(stationFolder))
            {
                candidates.Add(Path.Combine(stationFolder, EscalatorProfileCatalog.DefaultFileName));
            }

            if (!string.IsNullOrWhiteSpace(hostDocument.PathName))
            {
                string? docDir = Path.GetDirectoryName(hostDocument.PathName);
                if (!string.IsNullOrWhiteSpace(docDir))
                {
                    candidates.Add(Path.Combine(docDir!, EscalatorProfileCatalog.DefaultFileName));
                }
            }
        }

        foreach (string path in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!File.Exists(path))
            {
                continue;
            }

            if (EscalatorProfileCatalog.TryLoadFile(path, out EscalatorProfileCatalog catalog, out string? error))
            {
                return catalog;
            }

            warnings?.Add($"Could not read escalator profiles file '{path}' ({error ?? "unknown error"}). Falling back to geometry analysis.");
            return EscalatorProfileCatalog.Empty;
        }

        return EscalatorProfileCatalog.Empty;
    }

    /// <summary>
    /// Expands moving-circulation <see cref="FamilyInstance"/>s, disaggregating nested twin/multi-bank
    /// escalators via <see cref="FamilyInstance.GetSubComponentIds"/> so side-by-side up/down banks
    /// emit distinct individual units, openings, and directions without double-counting shared nested children.
    /// </summary>
    public static IReadOnlyList<ResolvedRevitEscalatorTarget> ExpandMovingCirculationTargets(
        IReadOnlyList<FamilyInstance> familyUnits,
        Document document,
        UnitExtractor extractor,
        ISet<long> handledMovingCirculationIds)
    {
        if (familyUnits == null || familyUnits.Count == 0 || document == null || extractor == null)
        {
            return Array.Empty<ResolvedRevitEscalatorTarget>();
        }

        List<EscalatorComponentDescriptor> topDescriptors = new();
        Dictionary<long, EscalatorComponentDescriptor> subDescriptors = new();
        Dictionary<long, (FamilyInstance Instance, string FamilyName, string? Category)> instanceById = new();

        for (int i = 0; i < familyUnits.Count; i++)
        {
            FamilyInstance instance = familyUnits[i];
            if (instance == null)
            {
                continue;
            }

            if (!extractor.TryResolveFamilyUnitZoneInfo(instance, out string familyName, out ZoneInfo zoneInfo) ||
                !VerticalCirculation.IsMovingCirculation(zoneInfo.Category))
            {
                continue;
            }

            long elementId = instance.Id.Value;
            handledMovingCirculationIds.Add(elementId);
            instanceById[elementId] = (instance, familyName, zoneInfo.Category);

            List<long> subIds = new();
            try
            {
                ICollection<ElementId>? rawSubIds = instance.GetSubComponentIds();
                if (rawSubIds != null && rawSubIds.Count > 0)
                {
                    foreach (ElementId subId in rawSubIds)
                    {
                        if (subId == null || subId == ElementId.InvalidElementId || subId.Value == elementId)
                        {
                            continue;
                        }

                        if (document.GetElement(subId) is not FamilyInstance subInstance)
                        {
                            continue;
                        }

                        long subLongId = subInstance.Id.Value;
                        subIds.Add(subLongId);

                        bool subIsMoving = extractor.TryResolveFamilyUnitZoneInfo(subInstance, out string subFamilyName, out ZoneInfo subZone) &&
                                           VerticalCirculation.IsMovingCirculation(subZone.Category);
                        string? subCategory = subIsMoving ? subZone.Category : null;
                        if (string.IsNullOrWhiteSpace(subFamilyName))
                        {
                            subFamilyName = UnitExtractor.GetFamilyName(subInstance);
                        }

                        instanceById[subLongId] = (subInstance, subFamilyName, subCategory);
                        if (!subDescriptors.ContainsKey(subLongId))
                        {
                            (double widthM, double areaM2, bool hasGeom) = EstimateInstancePlanFootprint(subInstance);
                            subDescriptors[subLongId] = new EscalatorComponentDescriptor(
                                elementId: subLongId,
                                familyName: subFamilyName,
                                category: subCategory,
                                direction: ReadDirectionParameter(subInstance),
                                isExplicitMovingCirculation: subIsMoving,
                                estimatedWidthMeters: widthM,
                                estimatedFootprintAreaSquareMeters: areaM2,
                                hasWalkableGeometry: hasGeom,
                                parentElementId: elementId);
                        }
                    }
                }
            }
            catch (Exception)
            {
            }

            (double parentWidthM, double parentAreaM2, bool parentHasGeom) = EstimateInstancePlanFootprint(instance);
            long? superId = instance.SuperComponent?.Id?.Value;
            topDescriptors.Add(new EscalatorComponentDescriptor(
                elementId: elementId,
                familyName: familyName,
                category: zoneInfo.Category,
                direction: ReadDirectionParameter(instance),
                isExplicitMovingCirculation: true,
                estimatedWidthMeters: parentWidthM,
                estimatedFootprintAreaSquareMeters: parentAreaM2,
                hasWalkableGeometry: parentHasGeom,
                parentElementId: superId,
                subComponentIds: subIds));
        }

        if (topDescriptors.Count == 0)
        {
            return Array.Empty<ResolvedRevitEscalatorTarget>();
        }

        EscalatorDisaggregationResult disaggregation = EscalatorBankDisaggregator.Disaggregate(topDescriptors, subDescriptors);
        foreach (long consumedId in disaggregation.ConsumedElementIds)
        {
            handledMovingCirculationIds.Add(consumedId);
        }

        List<ResolvedRevitEscalatorTarget> resolved = new(disaggregation.Targets.Count);
        for (int i = 0; i < disaggregation.Targets.Count; i++)
        {
            DisaggregatedEscalatorTarget target = disaggregation.Targets[i];
            if (!instanceById.TryGetValue(target.ElementId, out var entry))
            {
                continue;
            }

            resolved.Add(new ResolvedRevitEscalatorTarget(
                instance: entry.Instance,
                familyName: entry.FamilyName,
                category: target.EffectiveCategory,
                effectiveDirection: target.EffectiveDirection,
                disaggregatedFromParentId: target.DisaggregatedFromParentId,
                bankIndex: target.BankIndex,
                bankCount: target.BankCount));
        }

        return resolved;
    }

    /// <summary>
    /// Solves (or retrieves from session cache) the <see cref="EscalatorEnvelopeResult"/> for
    /// <paramref name="target"/> using Tier 1 Starter Kit <c>K_Footprint</c>, Tier 2
    /// <c>escalator-profiles.json</c>, and Tier 3 visible upward-face 3D mesh analysis.
    /// </summary>
    public static bool TrySolveEnvelope(
        ResolvedRevitEscalatorTarget target,
        Func<XYZ, Point2D> projectPoint,
        Func<XYZ, XYZ> toHost,
        IReadOnlyList<KnownLevelElevation> knownHostLevels,
        EscalatorProfileCatalog profileCatalog,
        EscalatorAnalysisOptions options,
        ICollection<string> warnings,
        long sourceCacheKey,
        IDictionary<(long SourceKey, long ElementId), EscalatorEnvelopeResult>? cache,
        out EscalatorEnvelopeResult result)
    {
        result = null!;
        if (target == null || projectPoint == null || toHost == null)
        {
            return false;
        }

        FamilyInstance instance = target.Instance;
        (long SourceKey, long ElementId) cacheKey = (sourceCacheKey, instance.Id.Value);
        if (cache != null && cache.TryGetValue(cacheKey, out EscalatorEnvelopeResult? cached) && cached != null)
        {
            result = cached;
            return result.Success;
        }

        string elementKey = string.IsNullOrWhiteSpace(instance.UniqueId)
            ? $"esc-{instance.Id.Value.ToString(CultureInfo.InvariantCulture)}"
            : instance.UniqueId;
        MovingCirculationKind declaredKind = string.Equals(
            target.Category,
            VerticalCirculation.MovingWalkwayCategory,
            StringComparison.OrdinalIgnoreCase)
            ? MovingCirculationKind.MovingWalkway
            : MovingCirculationKind.Escalator;
        double? baseLevelHintMeters = TryGetBaseLevelHintHostMeters(instance, toHost);

        // Tier 1: Starter Kit K_Footprint fast-path.
        if (TryBuildStarterKitEnvelopeSpec(
                instance,
                elementKey,
                target.FamilyName,
                declaredKind,
                target.EffectiveDirection,
                baseLevelHintMeters,
                projectPoint,
                toHost,
                out EscalatorEnvelopeSpec? starterKitSpec) &&
            starterKitSpec != null)
        {
            result = EscalatorEnvelopeSolver.SolveFromEnvelopeSpec(
                starterKitSpec,
                knownHostLevels,
                upperSlabPolygons: null,
                options: options);
        }
        // Tier 2: Lightweight escalator-profiles.json fast-path.
        else if (TryBuildProfileEnvelopeSpec(
                     instance,
                     elementKey,
                     target.FamilyName,
                     declaredKind,
                     target.EffectiveDirection,
                     baseLevelHintMeters,
                     profileCatalog,
                     projectPoint,
                     toHost,
                     out EscalatorEnvelopeSpec? profileSpec) &&
                 profileSpec != null)
        {
            result = EscalatorEnvelopeSolver.SolveFromEnvelopeSpec(
                profileSpec,
                knownHostLevels,
                upperSlabPolygons: null,
                options: options);
        }
        // Tier 3: Upward-face 3D mesh envelope solver with IncludeNonVisibleObjects = false.
        else
        {
            EscalatorAnalysisOptions effective = (options ?? EscalatorAnalysisOptions.Default).GetEffective();
            IReadOnlyList<MeshTriangle3D> triangles = RevitMeshStairCollector.CollectMetricTrianglesWithDetailFallback(
                instance,
                projectPoint,
                toHost,
                effective.MaxTriangleCount,
                out bool exceededBudget);

            if (exceededBudget)
            {
                warnings.Add($"Escalator {instance.Id.Value} ({target.FamilyName}) exceeded the {effective.MaxTriangleCount} triangle budget even at coarse detail.");
            }

            result = EscalatorEnvelopeSolver.SolveFromMesh(
                elementKey: elementKey,
                triangles: triangles,
                knownLevels: knownHostLevels,
                baseLevelElevationHintMeters: baseLevelHintMeters,
                declaredKind: declaredKind,
                direction: target.EffectiveDirection,
                upperSlabPolygons: null,
                options: effective);
        }

        if (cache != null)
        {
            cache[cacheKey] = result;
        }

        for (int i = 0; i < result.Diagnostics.Count; i++)
        {
            VerticalDiagnostic diag = result.Diagnostics[i];
            if (diag.Severity == VerticalDiagnosticSeverity.Warning ||
                diag.Severity == VerticalDiagnosticSeverity.Error)
            {
                warnings.Add($"[{diag.Code}] {diag.Message}");
            }
        }

        return result.Success;
    }

    public static Polygon2D? ToPolygon2D(VerticalPolygon2D? polygon)
    {
        if (polygon == null || polygon.ExteriorRing.Count < 4)
        {
            return null;
        }

        List<Point2D> exterior = polygon.ExteriorRing.Select(p => new Point2D(p.X, p.Y)).ToList();
        List<IReadOnlyList<Point2D>> holes = new(polygon.InteriorRings.Count);
        for (int i = 0; i < polygon.InteriorRings.Count; i++)
        {
            holes.Add(polygon.InteriorRings[i].Select(p => new Point2D(p.X, p.Y)).ToList());
        }

        return new Polygon2D(exterior, holes);
    }

    public static bool TryParseKnownHostLevelId(string? knownLevelId, out long hostLevelElementId)
    {
        hostLevelElementId = 0L;
        if (string.IsNullOrWhiteSpace(knownLevelId))
        {
            return false;
        }

        string trimmed = knownLevelId!.Trim();
        if (!trimmed.StartsWith("L:", StringComparison.Ordinal))
        {
            return false;
        }

        return long.TryParse(trimmed.Substring(2), NumberStyles.Integer, CultureInfo.InvariantCulture, out hostLevelElementId);
    }

    private static bool TryBuildStarterKitEnvelopeSpec(
        FamilyInstance instance,
        string elementKey,
        string familyName,
        MovingCirculationKind declaredKind,
        string? effectiveDirection,
        double? baseLevelHintMeters,
        Func<XYZ, Point2D> projectPoint,
        Func<XYZ, XYZ> toHost,
        out EscalatorEnvelopeSpec? spec)
    {
        spec = null;
        bool isStarterKitEscalator = string.Equals(familyName, StarterKitEscalatorFamilyName, StringComparison.OrdinalIgnoreCase);
        bool isStarterKitWalkway = string.Equals(familyName, StarterKitMovingWalkwayFamilyName, StringComparison.OrdinalIgnoreCase);

        List<XYZ> footprintPoints = CollectCoarseFootprintVertices(instance);
        bool hasKFootprintSolid = footprintPoints.Count >= 3;
        if (!hasKFootprintSolid && !isStarterKitEscalator && !isStarterKitWalkway)
        {
            return false;
        }

        MovingCirculationKind kind = isStarterKitWalkway
            ? MovingCirculationKind.MovingWalkway
            : isStarterKitEscalator
                ? MovingCirculationKind.Escalator
                : declaredKind;

        Transform transform;
        try
        {
            transform = instance.GetTransform() ?? Transform.Identity;
        }
        catch (Exception)
        {
            return false;
        }

        // Starter Kit convention: local +Y = longitudinal climb/travel axis, local +X = width.
        Point2D pOrigin = projectPoint(transform.Origin);
        Point2D pY = projectPoint(transform.OfPoint(XYZ.BasisY));
        VerticalPoint2D uAxis = new VerticalPoint2D(pY.X - pOrigin.X, pY.Y - pOrigin.Y).Normalized();
        if (uAxis.LengthSquared < 0.5d)
        {
            return false;
        }

        VerticalPoint2D vAxis = uAxis.PerpendicularLeft().Normalized();

        double lengthMeters;
        double widthMeters;
        VerticalPoint2D center;

        if (hasKFootprintSolid)
        {
            double minU = double.PositiveInfinity, maxU = double.NegativeInfinity;
            double minV = double.PositiveInfinity, maxV = double.NegativeInfinity;
            for (int i = 0; i < footprintPoints.Count; i++)
            {
                Point2D projected = projectPoint(footprintPoints[i]);
                VerticalPoint2D pt = new VerticalPoint2D(projected.X, projected.Y);
                double u = VerticalPoint2D.Dot(pt, uAxis);
                double v = VerticalPoint2D.Dot(pt, vAxis);
                if (u < minU) minU = u;
                if (u > maxU) maxU = u;
                if (v < minV) minV = v;
                if (v > maxV) maxV = v;
            }

            lengthMeters = maxU - minU;
            widthMeters = maxV - minV;
            if (lengthMeters < 0.25d || widthMeters < 0.20d)
            {
                return false;
            }

            center = (uAxis * ((minU + maxU) * 0.5d)) + (vAxis * ((minV + maxV) * 0.5d));
        }
        else
        {
            double? paramW = TryReadLengthParameterMeters(instance, DefaultWidthParameterNames);
            double? paramL = TryReadLengthParameterMeters(instance, DefaultLengthParameterNames);
            if (!paramW.HasValue || !paramL.HasValue || paramW.Value < 0.20d || paramL.Value < 0.25d)
            {
                return false;
            }

            widthMeters = paramW.Value;
            lengthMeters = paramL.Value;
            (double lx, double ly) = EscalatorFamilyProfile.ComputeLocalCenterOffset(
                EscalatorLocalAxis.PositiveY,
                EscalatorOriginAlignment.LowerRightCorner,
                widthMeters,
                lengthMeters);
            XYZ worldCenter = transform.OfPoint(new XYZ(lx / FeetToMeters, ly / FeetToMeters, 0d));
            Point2D projCenter = projectPoint(worldCenter);
            center = new VerticalPoint2D(projCenter.X, projCenter.Y);
        }

        double baseZ = baseLevelHintMeters ?? (toHost(transform.Origin).Z * FeetToMeters);
        double riseMeters;
        if (kind == MovingCirculationKind.MovingWalkway)
        {
            riseMeters = 0d;
        }
        else
        {
            double? paramRise = TryReadLengthParameterMeters(instance, new[] { "Rise" }) ??
                                (isStarterKitEscalator ? TryReadLengthParameterMeters(instance, new[] { "Height" }) : null);
            if (!paramRise.HasValue || paramRise.Value < 0.25d)
            {
                // Custom K_Footprint family without explicit Rise parameter -> let profile/mesh solver measure exact rise.
                return false;
            }

            riseMeters = paramRise.Value;
        }

        spec = new EscalatorEnvelopeSpec(
            elementKey: elementKey,
            center: center,
            longitudinalAxis: uAxis,
            lengthMeters: lengthMeters,
            widthMeters: widthMeters,
            baseElevationMeters: baseZ,
            topElevationMeters: baseZ + riseMeters,
            kind: kind,
            direction: effectiveDirection,
            bottomCombLengthMeters: kind == MovingCirculationKind.MovingWalkway ? 0.40d : 1.20d,
            topCombLengthMeters: kind == MovingCirculationKind.MovingWalkway ? 0.40d : 1.20d,
            trussDepthMeters: EscalatorAnalysisOptions.DefaultTrussDepthMeters,
            sourceKind: EscalatorSolverSourceKind.StarterKitFootprint);
        return true;
    }

    private static bool TryBuildProfileEnvelopeSpec(
        FamilyInstance instance,
        string elementKey,
        string familyName,
        MovingCirculationKind declaredKind,
        string? effectiveDirection,
        double? baseLevelHintMeters,
        EscalatorProfileCatalog profileCatalog,
        Func<XYZ, Point2D> projectPoint,
        Func<XYZ, XYZ> toHost,
        out EscalatorEnvelopeSpec? spec)
    {
        spec = null;
        if (profileCatalog == null || profileCatalog.Count == 0)
        {
            return false;
        }

        string typeName = instance.Symbol?.Name ?? string.Empty;
        EscalatorFamilyProfile? profile = profileCatalog.Match(familyName, typeName);
        if (profile == null)
        {
            return false;
        }

        MovingCirculationKind kind = profile.ResolveKind() ?? declaredKind;
        IReadOnlyList<string> widthNames = profile.WidthParameterNames != null && profile.WidthParameterNames.Count > 0
            ? profile.WidthParameterNames
            : DefaultWidthParameterNames;
        IReadOnlyList<string> lengthNames = profile.LengthParameterNames != null && profile.LengthParameterNames.Count > 0
            ? profile.LengthParameterNames
            : DefaultLengthParameterNames;
        IReadOnlyList<string> riseNames = profile.RiseParameterNames != null && profile.RiseParameterNames.Count > 0
            ? profile.RiseParameterNames
            : DefaultRiseParameterNames;

        double? widthM = TryReadLengthParameterMeters(instance, widthNames) ?? profile.WidthMeters;
        double? lengthM = TryReadLengthParameterMeters(instance, lengthNames) ?? profile.LengthMeters;
        double? riseM = kind == MovingCirculationKind.MovingWalkway
            ? (TryReadLengthParameterMeters(instance, riseNames) ?? profile.RiseMeters ?? 0d)
            : (TryReadLengthParameterMeters(instance, riseNames) ?? profile.RiseMeters);

        if (!widthM.HasValue || widthM.Value < 0.20d ||
            !lengthM.HasValue || lengthM.Value < 0.25d ||
            !riseM.HasValue || riseM.Value < 0d)
        {
            return false;
        }

        Transform transform;
        try
        {
            transform = instance.GetTransform() ?? Transform.Identity;
        }
        catch (Exception)
        {
            return false;
        }

        EscalatorLocalAxis localAxis = profile.ResolveLocalAxis();
        XYZ localAxisVec = localAxis switch
        {
            EscalatorLocalAxis.PositiveY => XYZ.BasisY,
            EscalatorLocalAxis.NegativeY => -XYZ.BasisY,
            EscalatorLocalAxis.PositiveX => XYZ.BasisX,
            EscalatorLocalAxis.NegativeX => -XYZ.BasisX,
            _ => XYZ.BasisY,
        };

        Point2D pOrigin = projectPoint(transform.Origin);
        Point2D pAxis = projectPoint(transform.OfPoint(localAxisVec));
        VerticalPoint2D uAxis = new VerticalPoint2D(pAxis.X - pOrigin.X, pAxis.Y - pOrigin.Y).Normalized();
        if (uAxis.LengthSquared < 0.5d)
        {
            return false;
        }

        (double localCx, double localCy) = EscalatorFamilyProfile.ComputeLocalCenterOffset(
            localAxis,
            profile.ResolveOriginAlignment(),
            widthM.Value,
            lengthM.Value);
        XYZ worldCenter = transform.OfPoint(new XYZ(localCx / FeetToMeters, localCy / FeetToMeters, 0d));
        Point2D projCenter = projectPoint(worldCenter);
        VerticalPoint2D center = new VerticalPoint2D(projCenter.X, projCenter.Y);

        double baseZ = baseLevelHintMeters ?? (toHost(transform.Origin).Z * FeetToMeters);
        string? direction = effectiveDirection ?? EscalatorEnvelopeSolver.NormalizeDirection(profile.DefaultDirection);

        spec = new EscalatorEnvelopeSpec(
            elementKey: elementKey,
            center: center,
            longitudinalAxis: uAxis,
            lengthMeters: lengthM.Value,
            widthMeters: widthM.Value,
            baseElevationMeters: baseZ,
            topElevationMeters: baseZ + riseM.Value,
            kind: kind,
            direction: direction,
            bottomCombLengthMeters: profile.BottomCombLengthMeters,
            topCombLengthMeters: profile.TopCombLengthMeters,
            trussDepthMeters: profile.TrussDepthMeters,
            sourceKind: EscalatorSolverSourceKind.FamilyProfile);
        return true;
    }

    private static List<XYZ> CollectCoarseFootprintVertices(FamilyInstance instance)
    {
        List<XYZ> vertices = new();
        Document? doc = instance.Document;
        if (doc == null)
        {
            return vertices;
        }

        Options coarseOptions = new()
        {
            DetailLevel = ViewDetailLevel.Coarse,
            IncludeNonVisibleObjects = false,
            ComputeReferences = false,
        };

        GeometryElement? geom;
        try
        {
            geom = instance.get_Geometry(coarseOptions);
        }
        catch (Exception)
        {
            return vertices;
        }

        if (geom == null)
        {
            return vertices;
        }

        CollectSubcategorySolidVertices(geom, doc, FootprintSubcategoryName, vertices);
        return vertices;
    }

    private static void CollectSubcategorySolidVertices(
        GeometryElement geometryElement,
        Document document,
        string targetSubcategoryName,
        List<XYZ> targetVertices)
    {
        foreach (GeometryObject obj in geometryElement)
        {
            switch (obj)
            {
                case Solid solid when solid.Volume > 1e-9d:
                    if (IsOnSubcategory(solid, document, targetSubcategoryName))
                    {
                        foreach (Edge edge in solid.Edges)
                        {
                            IList<XYZ>? pts = edge.Tessellate();
                            if (pts != null)
                            {
                                targetVertices.AddRange(pts);
                            }
                        }
                    }

                    break;
                case GeometryInstance geomInst:
                    GeometryElement? instGeom = null;
                    try
                    {
                        instGeom = geomInst.GetInstanceGeometry();
                    }
                    catch (Exception)
                    {
                    }

                    if (instGeom != null)
                    {
                        CollectSubcategorySolidVertices(instGeom, document, targetSubcategoryName, targetVertices);
                    }

                    break;
            }
        }
    }

    private static bool IsOnSubcategory(Solid solid, Document document, string targetSubcategoryName)
    {
        try
        {
            if (solid.GraphicsStyleId != ElementId.InvalidElementId &&
                document.GetElement(solid.GraphicsStyleId) is GraphicsStyle style &&
                string.Equals(style.GraphicsStyleCategory?.Name, targetSubcategoryName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            foreach (Face face in solid.Faces)
            {
                if (face.GraphicsStyleId != ElementId.InvalidElementId &&
                    document.GetElement(face.GraphicsStyleId) is GraphicsStyle faceStyle &&
                    string.Equals(faceStyle.GraphicsStyleCategory?.Name, targetSubcategoryName, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }
        catch (Exception)
        {
        }

        return false;
    }

    private static double? TryGetBaseLevelHintHostMeters(FamilyInstance instance, Func<XYZ, XYZ> toHost)
    {
        double? sourceMinZ = null;
        double? sourceMaxZ = null;
        try
        {
            BoundingBoxXYZ? box = instance.get_BoundingBox(null);
            if (box != null)
            {
                Transform t = box.Transform ?? Transform.Identity;
                double minZ = double.PositiveInfinity;
                double maxZ = double.NegativeInfinity;
                for (int i = 0; i < 8; i++)
                {
                    XYZ c = t.OfPoint(new XYZ(
                        (i & 1) != 0 ? box.Max.X : box.Min.X,
                        (i & 2) != 0 ? box.Max.Y : box.Min.Y,
                        (i & 4) != 0 ? box.Max.Z : box.Min.Z));
                    if (c.Z < minZ) minZ = c.Z;
                    if (c.Z > maxZ) maxZ = c.Z;
                }

                if (maxZ >= minZ)
                {
                    sourceMinZ = minZ;
                    sourceMaxZ = maxZ;
                }
            }
        }
        catch (Exception)
        {
        }

        double? lowerLandingSourceFeet = UnitExtractor.TryResolveEscalatorLowerLandingFeet(instance, sourceMinZ, sourceMaxZ);
        if (!lowerLandingSourceFeet.HasValue)
        {
            return null;
        }

        XYZ hostPoint = toHost(new XYZ(0d, 0d, lowerLandingSourceFeet.Value));
        return hostPoint.Z * FeetToMeters;
    }

    private static double? TryReadLengthParameterMeters(FamilyInstance instance, IReadOnlyList<string> parameterNames)
    {
        for (int i = 0; i < parameterNames.Count; i++)
        {
            string name = parameterNames[i];
            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            Parameter? p = instance.LookupParameter(name) ?? instance.Symbol?.LookupParameter(name);
            if (p == null || !p.HasValue)
            {
                continue;
            }

            if (p.StorageType == StorageType.Double)
            {
                double feet = p.AsDouble();
                if (!double.IsNaN(feet) && !double.IsInfinity(feet))
                {
                    return feet * FeetToMeters;
                }
            }
        }

        return null;
    }

    private static string? ReadDirectionParameter(FamilyInstance instance)
    {
        string? raw = TryReadStringParameter(instance, VerticalCirculation.GisDirectionParameterName);
        return EscalatorEnvelopeSolver.NormalizeDirection(raw);
    }

    private static string? TryReadStringParameter(FamilyInstance instance, string parameterName)
    {
        Parameter? p = instance.LookupParameter(parameterName) ?? instance.Symbol?.LookupParameter(parameterName);
        if (p == null || !p.HasValue)
        {
            return null;
        }

        string? value = p.StorageType == StorageType.String ? p.AsString() : p.AsValueString();
        string trimmed = value?.Trim() ?? string.Empty;
        return trimmed.Length > 0 ? trimmed : null;
    }

    private static (double WidthMeters, double FootprintAreaSquareMeters, bool HasGeometry) EstimateInstancePlanFootprint(FamilyInstance instance)
    {
        try
        {
            BoundingBoxXYZ? box = instance.get_BoundingBox(null);
            if (box == null)
            {
                return (0d, 0d, false);
            }

            double dx = Math.Abs(box.Max.X - box.Min.X) * FeetToMeters;
            double dy = Math.Abs(box.Max.Y - box.Min.Y) * FeetToMeters;
            double dz = Math.Abs(box.Max.Z - box.Min.Z) * FeetToMeters;
            double minSide = Math.Min(dx, dy);
            double area = dx * dy;
            bool hasGeom = area > 0.05d || dz > 0.05d;
            return (minSide, area, hasGeom);
        }
        catch (Exception)
        {
            return (0d, 0d, false);
        }
    }
}
