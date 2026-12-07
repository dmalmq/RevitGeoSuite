using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using RevitGeoSuite.Verticals.Geometry;
using RevitGeoSuite.Verticals.Projection;
using RevitGeoSuite.Verticals.Specs;

namespace RevitGeoSuite.Verticals.Adapters;

/// <summary>
/// Pure, Revit-API-free mapper converting raw metric Revit <c>Stairs</c> / <c>StairsRun</c> /
/// <c>StairsLanding</c> / <c>MultistoryStairs</c> data into validated <see cref="StairSpec"/>
/// assemblies ready for <see cref="Topology.StairTopologyBuilder"/> and <see cref="StairPlanProjector"/>.
/// </summary>
public static class ParametricStairSpecMapper
{
    /// <summary>
    /// <c>RevitKey</c>-safe multistory qualifier (<c>UniqueId:ms&lt;BaseLevelId&gt;</c>), matching
    /// <c>RevitGeoSuite.FloorPlanExport.Core.Models.RevitKey.MultistoryPrefix</c>.
    /// </summary>
    public const string MultistorySuffixPrefix = ":ms";

    private const double MinimumRiseMeters = 0.05d;
    private const double MinimumPolygonAreaSquareMeters = 0.01d;
    private const double DuplicatePointEpsilonMeters = 1e-6d;

    /// <summary>
    /// Qualifies a stair element's unique id for a specific <c>MultistoryStairs</c> storey using
    /// <c>:ms&lt;BaseLevelId&gt;</c> (idempotent if already qualified). Never uses <c>@</c>.
    /// </summary>
    public static string FormatMultistoryGroupId(string elementUniqueId, long baseLevelId)
    {
        if (string.IsNullOrWhiteSpace(elementUniqueId))
        {
            throw new ArgumentException("ElementUniqueId is required.", nameof(elementUniqueId));
        }

        string trimmed = elementUniqueId.Trim();
        if (TryParseMultistoryGroupId(trimmed, out string baseId, out _))
        {
            trimmed = baseId;
        }

        return string.Concat(trimmed, MultistorySuffixPrefix, baseLevelId.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// Splits a multistory-qualified group id (<c>UniqueId:ms&lt;BaseLevelId&gt;</c>) back into its
    /// underlying element unique id and base level id.
    /// </summary>
    public static bool TryParseMultistoryGroupId(string? groupId, out string baseUniqueId, out long baseLevelId)
    {
        baseUniqueId = string.Empty;
        baseLevelId = 0L;
        if (string.IsNullOrWhiteSpace(groupId))
        {
            return false;
        }

        string trimmed = groupId!.Trim();
        int idx = trimmed.LastIndexOf(MultistorySuffixPrefix, StringComparison.Ordinal);
        if (idx <= 0)
        {
            return false;
        }

        string token = trimmed.Substring(idx + MultistorySuffixPrefix.Length);
        if (token.Length == 0 ||
            !long.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed))
        {
            return false;
        }

        baseUniqueId = trimmed.Substring(0, idx);
        baseLevelId = parsed;
        return baseUniqueId.Length > 0;
    }

    /// <summary>
    /// Maps a <see cref="RawStairAssemblyInput"/> into one <see cref="StairSpec"/> for a single-storey
    /// stair, or one <see cref="StairSpec"/> per expanded storey for a <c>MultistoryStairs</c> assembly.
    /// All storeys of a multistory stair share <see cref="StairSpec.MultistoryKey"/> so
    /// <see cref="StairPlanProjector.ProjectStack"/> enforces the stacked-stairwell non-overlap invariant.
    /// </summary>
    public static IReadOnlyList<StairSpec> MapToStairSpecs(RawStairAssemblyInput input)
    {
        if (input is null)
        {
            throw new ArgumentNullException(nameof(input));
        }

        List<StairRunSpec> baseRuns = BuildValidRuns(input.Runs);
        if (baseRuns.Count == 0)
        {
            return Array.Empty<StairSpec>();
        }

        List<StairLandingSpec> baseLandings = BuildValidLandings(input.Landings);

        double protoBaseZ = ResolvePrototypeBaseZ(input.BaseElevationMeters, baseRuns, baseLandings);
        double protoTopZ = ResolvePrototypeTopZ(input.TopElevationMeters, protoBaseZ, baseRuns, baseLandings);
        if (protoTopZ - protoBaseZ <= MinimumRiseMeters)
        {
            return Array.Empty<StairSpec>();
        }

        if (input.MultistoryStoreys.Count <= 1)
        {
            return new[]
            {
                new StairSpec(
                    groupId: input.ElementUniqueId,
                    baseLevelId: input.BaseLevelKey,
                    baseElevationMeters: protoBaseZ,
                    topLevelId: input.TopLevelKey,
                    topElevationMeters: protoTopZ,
                    runs: baseRuns,
                    landings: baseLandings,
                    stairKind: null,
                    multistoryKey: input.MultistoryKey),
            };
        }

        List<RawMultistoryStoreyInput> orderedStoreys = input.MultistoryStoreys
            .OrderBy(s => s.BaseElevationMeters)
            .ThenBy(s => s.BaseLevelId)
            .ToList();

        double protoRise = protoTopZ - protoBaseZ;
        List<StairSpec> specs = new List<StairSpec>(orderedStoreys.Count);
        for (int i = 0; i < orderedStoreys.Count; i++)
        {
            RawMultistoryStoreyInput storey = orderedStoreys[i];
            double storeyRise = storey.TopElevationMeters - storey.BaseElevationMeters;
            if (storeyRise <= MinimumRiseMeters)
            {
                continue;
            }

            double scale = storeyRise / protoRise;
            double MapElevation(double z)
            {
                double offsetFromProtoBase = z - protoBaseZ;
                return storey.BaseElevationMeters + (offsetFromProtoBase * scale);
            }

            string storeyGroupId = FormatMultistoryGroupId(input.ElementUniqueId, storey.BaseLevelId);
            List<StairRunSpec> shiftedRuns = new List<StairRunSpec>(baseRuns.Count);
            for (int r = 0; r < baseRuns.Count; r++)
            {
                StairRunSpec run = baseRuns[r];
                double runZ0 = MapElevation(run.BaseElevationMeters);
                double runZ1 = MapElevation(run.TopElevationMeters);
                if (runZ1 <= runZ0 + MinimumRiseMeters)
                {
                    runZ0 = storey.BaseElevationMeters;
                    runZ1 = storey.TopElevationMeters;
                }

                shiftedRuns.Add(new StairRunSpec(
                    runId: FormatMultistoryGroupId(run.RunId, storey.BaseLevelId),
                    runPath: run.RunPath,
                    footprint: run.Footprint,
                    actualRunWidthMeters: run.ActualRunWidthMeters,
                    baseElevationMeters: runZ0,
                    topElevationMeters: runZ1,
                    riserCount: run.RiserCount,
                    treadDepthMeters: run.TreadDepthMeters,
                    isMonolithic: run.IsMonolithic,
                    isWinder: run.IsWinder,
                    isCurved: run.IsCurved,
                    beginsWithRiser: run.BeginsWithRiser,
                    endsWithRiser: run.EndsWithRiser));
            }

            List<StairLandingSpec> shiftedLandings = new List<StairLandingSpec>(baseLandings.Count);
            for (int l = 0; l < baseLandings.Count; l++)
            {
                StairLandingSpec landing = baseLandings[l];
                shiftedLandings.Add(new StairLandingSpec(
                    landingId: FormatMultistoryGroupId(landing.LandingId, storey.BaseLevelId),
                    footprint: landing.Footprint,
                    elevationMeters: MapElevation(landing.ElevationMeters),
                    thicknessMeters: landing.ThicknessMeters));
            }

            specs.Add(new StairSpec(
                groupId: storeyGroupId,
                baseLevelId: storey.BaseLevelKey,
                baseElevationMeters: storey.BaseElevationMeters,
                topLevelId: storey.TopLevelKey,
                topElevationMeters: storey.TopElevationMeters,
                runs: shiftedRuns,
                landings: shiftedLandings,
                stairKind: null,
                multistoryKey: input.MultistoryKey ?? input.ElementUniqueId));
        }

        return specs;
    }

    /// <summary>
    /// Builds <see cref="StairProjectionOptions"/> from standard stair drawing parameters and an
    /// optional <see cref="StairProjectionProfile"/> (<see cref="StairProjectionProfile.ReferenceGdb"/> default).
    /// </summary>
    public static StairProjectionOptions BuildProjectionOptions(
        StairProjectionProfile profile = StairProjectionProfile.ReferenceGdb,
        double stepSpacingMeters = StairProjectionOptions.DefaultReferenceStepSpacingMeters,
        double lineGapBeforeMiddleMeters = StairProjectionOptions.DefaultReferenceLineGapBeforeMiddleMeters,
        double floorOverlapMeters = StairProjectionOptions.DefaultReferenceOverlapMeters,
        bool emitCombinedUnitPolygon = true,
        double cutHeightMeters = StairProjectionOptions.DefaultCutHeightMeters,
        bool snapCutToRiser = true,
        double breakLineAngleDegrees = StairProjectionOptions.DefaultBreakLineAngleDegrees)
    {
        return new StairProjectionOptions
        {
            Profile = profile,
            ReferenceStepSpacingMeters = stepSpacingMeters,
            ReferenceLineGapBeforeMiddleMeters = lineGapBeforeMiddleMeters,
            ReferenceOverlapMeters = floorOverlapMeters,
            EmitCombinedUnitPolygon = emitCombinedUnitPolygon,
            CutHeightMeters = cutHeightMeters,
            SnapCutToRiser = snapCutToRiser,
            BreakLineAngleDegrees = breakLineAngleDegrees,
        }.GetEffective();
    }

    private static List<StairRunSpec> BuildValidRuns(IReadOnlyList<RawStairRunInput> rawRuns)
    {
        List<StairRunSpec> result = new List<StairRunSpec>(rawRuns.Count);
        for (int i = 0; i < rawRuns.Count; i++)
        {
            RawStairRunInput raw = rawRuns[i];
            if (raw is null)
            {
                continue;
            }

            List<VerticalPoint2D> cleanedPath = CleanPolyline(raw.PathPoints);
            if (cleanedPath.Count < 2)
            {
                continue;
            }

            VerticalPolyline2D polyline = new VerticalPolyline2D(cleanedPath);
            if (!polyline.IsValid)
            {
                continue;
            }

            if (!TryCreatePolygon(raw.FootprintExteriorRing, raw.FootprintInteriorRings, out VerticalPolygon2D? footprint) ||
                footprint is null)
            {
                continue;
            }

            double z0 = raw.BaseElevationMeters;
            double z1 = raw.TopElevationMeters;
            if (z1 < z0)
            {
                (z0, z1) = (z1, z0);
            }

            if (z1 - z0 <= MinimumRiseMeters)
            {
                continue;
            }

            double width = raw.ActualRunWidthMeters > 0.05d
                ? raw.ActualRunWidthMeters
                : InferRunWidthMeters(footprint, polyline);
            int risers = Math.Max(0, raw.ActualRisersNumber);
            int treadIntervals = StairRunSpec.ComputeTreadIntervalCount(risers, raw.BeginsWithRiser, raw.EndsWithRiser);
            double treadDepth = raw.TreadDepthMeters > 0.05d
                ? raw.TreadDepthMeters
                : (risers >= 2 ? polyline.LengthMeters / treadIntervals : 0.30d);

            result.Add(new StairRunSpec(
                runId: raw.RunId,
                runPath: cleanedPath,
                footprint: footprint,
                actualRunWidthMeters: width,
                baseElevationMeters: z0,
                topElevationMeters: z1,
                riserCount: risers,
                treadDepthMeters: treadDepth,
                isMonolithic: raw.IsMonolithic,
                isWinder: raw.IsWinder,
                isCurved: raw.IsCurved,
                beginsWithRiser: raw.BeginsWithRiser,
                endsWithRiser: raw.EndsWithRiser));
        }

        return result;
    }

    private static List<StairLandingSpec> BuildValidLandings(IReadOnlyList<RawStairLandingInput> rawLandings)
    {
        List<StairLandingSpec> result = new List<StairLandingSpec>(rawLandings.Count);
        for (int i = 0; i < rawLandings.Count; i++)
        {
            RawStairLandingInput raw = rawLandings[i];
            if (raw is null)
            {
                continue;
            }

            if (!TryCreatePolygon(raw.FootprintExteriorRing, raw.FootprintInteriorRings, out VerticalPolygon2D? footprint) ||
                footprint is null)
            {
                continue;
            }

            result.Add(new StairLandingSpec(
                landingId: raw.LandingId,
                footprint: footprint,
                elevationMeters: raw.ElevationMeters,
                thicknessMeters: raw.ThicknessMeters));
        }

        return result;
    }

    private static List<VerticalPoint2D> CleanPolyline(IReadOnlyList<VerticalPoint2D> points)
    {
        List<VerticalPoint2D> cleaned = new List<VerticalPoint2D>(points.Count);
        for (int i = 0; i < points.Count; i++)
        {
            VerticalPoint2D p = points[i];
            if (!p.IsFinite)
            {
                continue;
            }

            if (cleaned.Count == 0 || cleaned[cleaned.Count - 1].DistanceTo(p) > DuplicatePointEpsilonMeters)
            {
                cleaned.Add(p);
            }
        }

        return cleaned;
    }

    private static bool TryCreatePolygon(
        IReadOnlyList<VerticalPoint2D> exterior,
        IReadOnlyList<IReadOnlyList<VerticalPoint2D>>? interiors,
        out VerticalPolygon2D? polygon)
    {
        polygon = null;
        if (exterior is null || exterior.Count < 3)
        {
            return false;
        }

        try
        {
            List<IReadOnlyList<VerticalPoint2D>> validHoles = new List<IReadOnlyList<VerticalPoint2D>>();
            if (interiors != null)
            {
                for (int i = 0; i < interiors.Count; i++)
                {
                    if (interiors[i] != null && interiors[i].Count >= 3)
                    {
                        validHoles.Add(interiors[i]);
                    }
                }
            }

            VerticalPolygon2D candidate = new VerticalPolygon2D(exterior, validHoles.Count > 0 ? validHoles : null);
            if (candidate.AreaSquareMeters < MinimumPolygonAreaSquareMeters)
            {
                return false;
            }

            polygon = candidate;
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static double InferRunWidthMeters(VerticalPolygon2D footprint, VerticalPolyline2D polyline)
    {
        if (polyline.LengthMeters > 0.05d)
        {
            double avgWidth = footprint.AreaSquareMeters / polyline.LengthMeters;
            if (avgWidth >= 0.30d && avgWidth <= 20.0d)
            {
                return avgWidth;
            }
        }

        (double minX, double minY, double maxX, double maxY) = footprint.GetBounds();
        double minExtent = Math.Min(maxX - minX, maxY - minY);
        return minExtent > 0.10d ? minExtent : 1.20d;
    }

    private static double ResolvePrototypeBaseZ(
        double declaredBaseZ,
        IReadOnlyList<StairRunSpec> runs,
        IReadOnlyList<StairLandingSpec> landings)
    {
        double minRunZ = runs.Min(r => r.BaseElevationMeters);
        if (double.IsNaN(declaredBaseZ) || double.IsInfinity(declaredBaseZ))
        {
            return landings.Count > 0 ? Math.Min(minRunZ, landings.Min(l => l.ElevationMeters)) : minRunZ;
        }

        return Math.Min(declaredBaseZ, minRunZ);
    }

    private static double ResolvePrototypeTopZ(
        double declaredTopZ,
        double baseZ,
        IReadOnlyList<StairRunSpec> runs,
        IReadOnlyList<StairLandingSpec> landings)
    {
        double maxRunZ = runs.Max(r => r.TopElevationMeters);
        if (double.IsNaN(declaredTopZ) || double.IsInfinity(declaredTopZ) || declaredTopZ <= baseZ + MinimumRiseMeters)
        {
            return landings.Count > 0 ? Math.Max(maxRunZ, landings.Max(l => l.ElevationMeters)) : maxRunZ;
        }

        return Math.Max(declaredTopZ, maxRunZ);
    }
}
