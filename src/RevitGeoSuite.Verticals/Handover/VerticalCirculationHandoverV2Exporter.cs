using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RevitGeoSuite.Verticals.Attributes;
using RevitGeoSuite.Verticals.Escalators;
using RevitGeoSuite.Verticals.Geometry;
using RevitGeoSuite.Verticals.Specs;
using RevitGeoSuite.Verticals.Topology;

namespace RevitGeoSuite.Verticals.Handover;

/// <summary>
/// Deterministic, pure-C# (<c>netstandard2.0</c>) emitter for Kanizu's symmetrical
/// <c>kanizu.vertical-circulation</c> v2 handover sidecar (<c>vertical_circulation.v2.json</c>).
/// Matches <c>kanizu-core/src/revit/sync/handover_v2.rs</c> and <c>canon.rs</c> 1:1.
/// </summary>
public static class VerticalCirculationHandoverV2Exporter
{
    public const string DefaultFileName = "vertical_circulation.v2.json";
    public const string SchemaName = "kanizu.vertical-circulation";
    public const uint SchemaVersionNumber = 2;
    public const string SourceRevit = "revit";

    public const string KindAssembly = "assembly";
    public const string KindEscalator = "escalator";
    public const string KindShaft = "shaft";
    public const string KindVoid = "void";

    public static readonly IReadOnlyList<string> CanonicalScopeKinds = new[]
    {
        KindAssembly,
        KindEscalator,
        KindShaft,
        KindVoid,
    };

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    public static VerticalHandoverV2Document Build(
        VerticalHandoverV2Options options,
        IReadOnlyList<VerticalHandoverStairInput>? stairs = null,
        IReadOnlyList<VerticalHandoverEscalatorInput>? escalators = null,
        IReadOnlyList<VerticalHandoverShaftInput>? shafts = null)
    {
        if (options is null)
        {
            throw new ArgumentNullException(nameof(options));
        }

        if (options.Epsg == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "A non-zero projected grid EPSG code is required.");
        }

        if (options.RevitFrame != null && options.RevitFrame.Epsg != 0 && options.RevitFrame.Epsg != options.Epsg)
        {
            throw new ArgumentException(
                $"Handover EPSG {options.Epsg} does not match revit_frame EPSG {options.RevitFrame.Epsg}.",
                nameof(options));
        }

        int decimals = Math.Max(3, Math.Min(9, options.CoordinateDecimals));
        Func<VerticalPoint2D, VerticalPoint2D> transform = options.PointTransform ?? (p => p);

        List<VerticalHandoverV2Element> elements = new List<VerticalHandoverV2Element>();
        HashSet<string> claimedKeys = new HashSet<string>(StringComparer.Ordinal);
        List<string> suppressed = (options.SuppressedKeys ?? Array.Empty<string>())
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim())
            .Distinct(StringComparer.Ordinal)
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToList();
        HashSet<string> suppressedSet = new HashSet<string>(suppressed, StringComparer.Ordinal);

        if (stairs != null)
        {
            foreach (VerticalHandoverStairInput stair in stairs
                .Where(s => s != null)
                .OrderBy(s => s.GroupKey, StringComparer.Ordinal))
            {
                VerticalHandoverV2Element? element = BuildStairAssemblyElement(stair, transform, decimals, suppressedSet, claimedKeys);
                if (element != null)
                {
                    elements.Add(element);
                }
            }
        }

        if (escalators != null)
        {
            foreach (VerticalHandoverEscalatorInput esc in escalators
                .Where(e => e != null)
                .OrderBy(e => e.GroupKey, StringComparer.Ordinal))
            {
                VerticalHandoverV2Element? element = BuildEscalatorElement(esc, transform, decimals, suppressedSet, claimedKeys);
                if (element != null)
                {
                    elements.Add(element);
                }
            }
        }

        if (shafts != null)
        {
            foreach (VerticalHandoverShaftInput shaft in shafts
                .Where(s => s != null)
                .OrderBy(s => s.GroupKey, StringComparer.Ordinal))
            {
                VerticalHandoverV2Element? element = BuildShaftElement(shaft, transform, decimals, suppressedSet, claimedKeys);
                if (element != null)
                {
                    elements.Add(element);
                }
            }
        }

        elements.Sort((a, b) =>
        {
            int cmp = CanonicalFacetHasher.CompareUtf8Ordinal(a.Kind, b.Kind);
            if (cmp != 0)
            {
                return cmp;
            }

            cmp = CanonicalFacetHasher.CompareUtf8Ordinal(a.Sync.Key, b.Sync.Key);
            if (cmp != 0)
            {
                return cmp;
            }

            return CanonicalFacetHasher.CompareUtf8Ordinal(a.Id, b.Id);
        });

        List<string> scopeKinds = options.Complete
            ? new List<string>(CanonicalScopeKinds)
            : elements
                .Select(e => e.Kind)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(k => k, StringComparer.Ordinal)
                .ToList();

        string model = options.Model?.Trim() ?? string.Empty;
        string stationName = options.StationName?.Trim() ?? string.Empty;
        ulong seq = options.Seq == 0 ? 1UL : options.Seq;
        string handoverId = CanonicalFacetHasher.ComputeHandoverId(
            SchemaName,
            model,
            seq,
            options.Epsg,
            elements,
            suppressed);

        return new VerticalHandoverV2Document
        {
            Schema = SchemaName,
            SchemaVersion = SchemaVersionNumber,
            Source = SourceRevit,
            StationName = stationName,
            Model = model,
            HandoverId = handoverId,
            ParentHandoverId = string.IsNullOrWhiteSpace(options.ParentHandoverId) ? null : options.ParentHandoverId!.Trim(),
            Seq = seq,
            Scope = new VerticalHandoverV2Scope
            {
                Complete = options.Complete,
                Kinds = scopeKinds,
            },
            Frame = new VerticalHandoverV2Frame
            {
                Kind = "grid",
                Epsg = options.Epsg,
                QuantumMeters = CanonicalFacetHasher.QuantumMeters,
                EqTolMeters = CanonicalFacetHasher.ConvergenceToleranceMeters,
                HeightBasis = "level",
                RevitFrame = options.RevitFrame,
            },
            Suppressed = suppressed,
            Elements = elements,
        };
    }

    public static string Serialize(VerticalHandoverV2Document document, bool indented = true)
    {
        if (document is null)
        {
            throw new ArgumentNullException(nameof(document));
        }

        JsonSerializerSettings settings = new JsonSerializerSettings
        {
            Formatting = indented ? Formatting.Indented : Formatting.None,
            Culture = CultureInfo.InvariantCulture,
        };

        string raw = JsonConvert.SerializeObject(document, settings);
        return raw.Replace("\r\n", "\n") + "\n";
    }

    public static VerticalHandoverV2Document Deserialize(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new ArgumentException("JSON content is required.", nameof(json));
        }

        VerticalHandoverV2Document? doc = JsonConvert.DeserializeObject<VerticalHandoverV2Document>(json);
        if (doc == null)
        {
            throw new InvalidDataException("Failed to deserialize kanizu.vertical-circulation v2 document.");
        }

        if (!string.Equals(doc.Schema, SchemaName, StringComparison.Ordinal))
        {
            throw new InvalidDataException($"Unexpected schema '{doc.Schema}'; expected '{SchemaName}'.");
        }

        if (doc.SchemaVersion != SchemaVersionNumber)
        {
            throw new InvalidDataException($"Unexpected schema_version '{doc.SchemaVersion}'; expected {SchemaVersionNumber}.");
        }

        return doc;
    }

    public static void WriteToFile(string filePath, VerticalHandoverV2Document document, bool indented = true)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            throw new ArgumentException("File path is required.", nameof(filePath));
        }

        if (document is null)
        {
            throw new ArgumentNullException(nameof(document));
        }

        string? directory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory!);
        }

        string json = Serialize(document, indented);
        File.WriteAllText(filePath, json, Utf8NoBom);
    }

    private static VerticalHandoverV2Element? BuildStairAssemblyElement(
        VerticalHandoverStairInput input,
        Func<VerticalPoint2D, VerticalPoint2D> transform,
        int decimals,
        ISet<string> suppressed,
        ISet<string> claimedKeys)
    {
        StairSpec spec = input.Spec;
        if (spec.Runs.Count == 0)
        {
            return null;
        }

        string syncKey = $"{KindAssembly}:{input.GroupKey}";
        if (suppressed.Contains(syncKey) || !claimedKeys.Add(syncKey))
        {
            return null;
        }

        StairTopology topology = input.Topology ?? StairTopologyBuilder.Build(spec);
        double baseZ = ValidateFinite(spec.BaseElevationMeters, $"{syncKey}.base_elevation_m");
        double topZ = ValidateFinite(spec.TopElevationMeters, $"{syncKey}.top_elevation_m");

        Dictionary<string, StairTopologyNode> nodesById = topology.Nodes.ToDictionary(n => n.NodeId, StringComparer.Ordinal);
        Dictionary<string, StairTopologyEdge> edgesByRunId = topology.Edges.ToDictionary(e => e.RunId, StringComparer.Ordinal);

        JObject geomLandings = new JObject();
        JObject attrsLandings = new JObject();
        foreach (StairLandingSpec landing in spec.Landings.OrderBy(l => l.LandingId, StringComparer.Ordinal))
        {
            JArray ring = BuildOpenRing3(
                landing.Footprint.ExteriorRing,
                landing.ElevationMeters - baseZ,
                transform,
                decimals,
                $"{syncKey}/landing/{landing.LandingId}");
            if (ring.Count < 3)
            {
                continue;
            }

            geomLandings[landing.LandingId] = new JObject
            {
                ["ring"] = ring,
            };

            string branchFloor = string.Empty;
            if (input.LandingBranchFloors != null &&
                input.LandingBranchFloors.TryGetValue(landing.LandingId, out string? mappedFloor) &&
                !string.IsNullOrWhiteSpace(mappedFloor))
            {
                branchFloor = mappedFloor.Trim();
            }

            attrsLandings[landing.LandingId] = new JObject
            {
                ["branch_floor"] = branchFloor,
            };
        }

        JObject geomFlights = new JObject();
        JObject attrsFlights = new JObject();
        JObject railsObj = new JObject();
        foreach (StairRunSpec run in spec.Runs.OrderBy(r => r.RunId, StringComparer.Ordinal))
        {
            if (run.RunPath.Count < 2)
            {
                continue;
            }

            VerticalPoint2D p0 = TransformChecked(run.RunPath[0], transform, $"{syncKey}/flight/{run.RunId}/p0");
            VerticalPoint2D p1 = TransformChecked(run.RunPath[run.RunPath.Count - 1], transform, $"{syncKey}/flight/{run.RunId}/p1");
            double h0 = Round(ValidateFinite(run.BaseElevationMeters - baseZ, $"{syncKey}/flight/{run.RunId}/h0"), decimals);
            double h1 = Round(ValidateFinite(run.TopElevationMeters - baseZ, $"{syncKey}/flight/{run.RunId}/h1"), decimals);

            double runRise = Math.Max(0d, run.TopElevationMeters - run.BaseElevationMeters);
            double riserM = run.RiserCount > 0 ? runRise / run.RiserCount : 0d;
            double treadM = run.TreadDepthMeters > 1e-4d ? run.TreadDepthMeters : 0.30d;

            JObject flightGeom = new JObject
            {
                ["path"] = new JArray
                {
                    Point3(p0, h0, decimals),
                    Point3(p1, h1, decimals),
                },
                ["riser_m"] = Round(ValidateFinite(riserM, $"{syncKey}/flight/{run.RunId}/riser_m"), decimals),
                ["tread_m"] = Round(ValidateFinite(treadM, $"{syncKey}/flight/{run.RunId}/tread_m"), decimals),
                ["width_m"] = Round(ValidateFinite(Math.Max(0d, run.ActualRunWidthMeters), $"{syncKey}/flight/{run.RunId}/width_m"), decimals),
            };

            if (run.RunPath.Count > 2)
            {
                JArray via = new JArray();
                int count = run.RunPath.Count;
                for (int k = 1; k < count - 1; k++)
                {
                    VerticalPoint2D pt = TransformChecked(run.RunPath[k], transform, $"{syncKey}/flight/{run.RunId}/via[{k}]");
                    double frac = k / (double)(count - 1);
                    double hk = Round(h0 + ((h1 - h0) * frac), decimals);
                    via.Add(Point3(pt, hk, decimals));
                }

                flightGeom["via"] = via;
            }

            geomFlights[run.RunId] = flightGeom;

            string fromEp = ResolveFlightEndpoint(run, isStart: true, edgesByRunId, nodesById, input.BaseLevelLabel, input.TopLevelLabel);
            string toEp = ResolveFlightEndpoint(run, isStart: false, edgesByRunId, nodesById, input.BaseLevelLabel, input.TopLevelLabel);
            attrsFlights[run.RunId] = new JObject
            {
                ["from"] = fromEp,
                ["risers"] = Math.Max(0, run.RiserCount),
                ["to"] = toEp,
            };

            VerticalHandoverRailState rail = input.RailOverrides != null &&
                                             input.RailOverrides.TryGetValue(run.RunId, out VerticalHandoverRailState rOverride)
                ? rOverride
                : new VerticalHandoverRailState(left: true, right: true);
            railsObj[run.RunId] = new JObject
            {
                ["left"] = rail.Left ? "on" : "off",
                ["right"] = rail.Right ? "on" : "off",
            };
        }

        if (geomFlights.Count == 0)
        {
            return null;
        }

        JArray mouthsArray = new JArray();
        foreach (MouthSegment mouth in topology.Mouths
            .Where(m => m.Role == MouthRole.Entry || m.Role == MouthRole.Exit)
            .OrderBy(m => m.Role == MouthRole.Entry ? 0 : 1)
            .ThenBy(m => m.RunId, StringComparer.Ordinal)
            .ThenBy(m => Math.Round(m.Midpoint.X, 4))
            .ThenBy(m => Math.Round(m.Midpoint.Y, 4)))
        {
            VerticalPoint2D s0 = TransformChecked(mouth.Segment.Start, transform, $"{syncKey}/mouth/start");
            VerticalPoint2D s1 = TransformChecked(mouth.Segment.End, transform, $"{syncKey}/mouth/end");
            double hm = Round(ValidateFinite(mouth.ElevationMeters - baseZ, $"{syncKey}/mouth/h"), decimals);
            double w = Round(s0.DistanceTo(s1), decimals);
            mouthsArray.Add(new JObject
            {
                ["pts"] = new JArray
                {
                    Point3(s0, hm, decimals),
                    Point3(s1, hm, decimals),
                },
                ["role"] = mouth.Role == MouthRole.Exit ? "exit" : "entry",
                ["run_id"] = mouth.RunId,
                ["width_m"] = w,
            });
        }

        string stairKindName = VerticalCirculationExportAttributes.FormatStairKind(topology.StairKind);

        JObject geometry = new JObject
        {
            ["flights"] = geomFlights,
            ["landings"] = geomLandings,
        };

        JObject typeFacet = new JObject
        {
            ["stair_kind"] = stairKindName,
            ["stairs_type"] = input.StairsTypeName,
        };

        JObject attrs = new JObject
        {
            ["base_elevation_m"] = Round(baseZ, decimals),
            ["base_level"] = input.BaseLevelLabel,
            ["flights"] = attrsFlights,
            ["landings"] = attrsLandings,
            ["mouths"] = mouthsArray,
            ["rise_m"] = Round(Math.Max(0d, topZ - baseZ), decimals),
            ["risers"] = Math.Max(0, topology.TotalRiserCount),
            ["stair_kind"] = stairKindName,
            ["top_elevation_m"] = Round(topZ, decimals),
            ["top_level"] = input.TopLevelLabel,
            ["width_m"] = Round(Math.Max(0d, topology.RepresentativeWidthMeters), decimals),
        };

        VerticalHandoverV2Sync sync = BuildSync(syncKey, input.AdoptsKey, geometry, typeFacet, attrs, railsObj);
        return new VerticalHandoverV2Element
        {
            Id = input.GroupKey,
            Kind = KindAssembly,
            Level = input.BaseLevelLabel,
            Sync = sync,
        };
    }

    private static VerticalHandoverV2Element? BuildEscalatorElement(
        VerticalHandoverEscalatorInput input,
        Func<VerticalPoint2D, VerticalPoint2D> transform,
        int decimals,
        ISet<string> suppressed,
        ISet<string> claimedKeys)
    {
        EscalatorEnvelopeResult env = input.Envelope;
        if (env.Obb == null)
        {
            return null;
        }

        string syncKey = $"{KindEscalator}:{input.GroupKey}";
        if (suppressed.Contains(syncKey) || !claimedKeys.Add(syncKey))
        {
            return null;
        }

        double baseZ = ValidateFinite(env.BaseElevationMeters, $"{syncKey}.base_elevation_m");
        double topZ = ValidateFinite(env.TopElevationMeters, $"{syncKey}.top_elevation_m");
        double riseM = Math.Max(0d, topZ - baseZ);

        VerticalPoint2D p0 = TransformChecked(env.Obb.BottomCenter, transform, $"{syncKey}/path[0]");
        VerticalPoint2D p1 = TransformChecked(env.Obb.TopCenter, transform, $"{syncKey}/path[1]");
        double lengthM = p0.DistanceTo(p1);
        double widthM = ValidateFinite(Math.Max(0d, env.Obb.WidthMeters), $"{syncKey}/width_m");

        JObject geometry = new JObject
        {
            ["length_m"] = Round(lengthM, decimals),
            ["path"] = new JArray
            {
                Point3(p0, 0d, decimals),
                Point3(p1, Round(riseM, decimals), decimals),
            },
            ["rise_m"] = Round(riseM, decimals),
            ["width_m"] = Round(widthM, decimals),
        };

        bool isWalkway = env.Kind == MovingCirculationKind.MovingWalkway || env.IsFlatMovingWalkway;
        JObject typeFacet = new JObject
        {
            ["family"] = input.FamilyName,
            ["kind"] = isWalkway ? "moving_walkway" : "escalator",
        };

        // Collect unique entry/exit mouths across floor projections in deterministic order.
        List<MouthSegment> collectedMouths = new List<MouthSegment>();
        HashSet<string> seenMouthKeys = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < env.FloorProjections.Count; i++)
        {
            EscalatorFloorProjection proj = env.FloorProjections[i];
            for (int m = 0; m < proj.Mouths.Count; m++)
            {
                MouthSegment mouth = proj.Mouths[m];
                if (mouth.Role != MouthRole.Entry && mouth.Role != MouthRole.Exit)
                {
                    continue;
                }

                string dedupKey = string.Format(
                    CultureInfo.InvariantCulture,
                    "{0}|{1:F3}|{2:F3}|{3:F3}",
                    mouth.Role == MouthRole.Exit ? "exit" : "entry",
                    mouth.Midpoint.X,
                    mouth.Midpoint.Y,
                    mouth.ElevationMeters);
                if (seenMouthKeys.Add(dedupKey))
                {
                    collectedMouths.Add(mouth);
                }
            }
        }

        JArray mouthsArray = new JArray();
        foreach (MouthSegment mouth in collectedMouths
            .OrderBy(m => m.Role == MouthRole.Entry ? 0 : 1)
            .ThenBy(m => Math.Round(m.ElevationMeters, 3))
            .ThenBy(m => Math.Round(m.Midpoint.X, 4))
            .ThenBy(m => Math.Round(m.Midpoint.Y, 4)))
        {
            VerticalPoint2D s0 = TransformChecked(mouth.Segment.Start, transform, $"{syncKey}/mouth/start");
            VerticalPoint2D s1 = TransformChecked(mouth.Segment.End, transform, $"{syncKey}/mouth/end");
            double hm = Round(ValidateFinite(mouth.ElevationMeters - baseZ, $"{syncKey}/mouth/h"), decimals);
            mouthsArray.Add(new JObject
            {
                ["pts"] = new JArray
                {
                    Point3(s0, hm, decimals),
                    Point3(s1, hm, decimals),
                },
                ["role"] = mouth.Role == MouthRole.Exit ? "exit" : "entry",
                ["width_m"] = Round(s0.DistanceTo(s1), decimals),
            });
        }

        JObject attrs = new JObject
        {
            ["base_elevation_m"] = Round(baseZ, decimals),
            ["direction"] = NormalizeHandoverDirection(env.Direction),
            ["is_flat_walkway"] = env.IsFlatMovingWalkway,
            ["mouths"] = mouthsArray,
            ["top_elevation_m"] = Round(topZ, decimals),
            ["upper_level"] = env.IsFlatMovingWalkway ? input.BaseLevelLabel : input.UpperLevelLabel,
        };

        VerticalHandoverV2Sync sync = BuildSync(syncKey, input.AdoptsKey, geometry, typeFacet, attrs, rails: null);
        return new VerticalHandoverV2Element
        {
            Id = input.GroupKey,
            Kind = KindEscalator,
            Level = input.BaseLevelLabel,
            Sync = sync,
        };
    }

    private static VerticalHandoverV2Element? BuildShaftElement(
        VerticalHandoverShaftInput input,
        Func<VerticalPoint2D, VerticalPoint2D> transform,
        int decimals,
        ISet<string> suppressed,
        ISet<string> claimedKeys)
    {
        if (input.Ring.Count < 3 || input.Stops.Count < 2)
        {
            return null;
        }

        string syncKey = $"{KindShaft}:{input.GroupKey}";
        if (suppressed.Contains(syncKey) || !claimedKeys.Add(syncKey))
        {
            return null;
        }

        JArray ring = BuildOpenRing3(input.Ring, 0d, transform, decimals, $"{syncKey}/ring");
        if (ring.Count < 3)
        {
            return null;
        }

        double baseZ = ValidateFinite(input.BaseElevationMeters, $"{syncKey}.base_elevation_m");
        double heightM = ValidateFinite(Math.Max(0d, input.HeightMeters), $"{syncKey}.height_m");

        JObject geometry = new JObject
        {
            ["height_m"] = Round(heightM, decimals),
            ["ring"] = ring,
        };

        JObject typeFacet = new JObject
        {
            ["door"] = input.Door,
            ["enclosure"] = input.Enclosure,
            ["glass"] = input.Glass,
        };

        JObject attrs = new JObject
        {
            ["base_elevation_m"] = Round(baseZ, decimals),
            ["door_facing"] = input.DoorFacing,
            ["stops"] = new JArray(input.Stops.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim())),
            ["top_elevation_m"] = Round(baseZ + heightM, decimals),
        };

        if (input.StopDoors != null && input.StopDoors.Count > 0)
        {
            JObject stopDoorsObj = new JObject();
            foreach (KeyValuePair<string, string> kvp in input.StopDoors.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                stopDoorsObj[kvp.Key] = kvp.Value;
            }

            attrs["stop_doors"] = stopDoorsObj;
        }

        VerticalHandoverV2Sync sync = BuildSync(syncKey, input.AdoptsKey, geometry, typeFacet, attrs, rails: null);
        return new VerticalHandoverV2Element
        {
            Id = input.GroupKey,
            Kind = KindShaft,
            Level = input.BaseLevelLabel,
            Sync = sync,
        };
    }

    private static VerticalHandoverV2Sync BuildSync(
        string key,
        string? adopts,
        JObject geometry,
        JObject? typeFacet,
        JObject? attrs,
        JObject? rails)
    {
        SortedDictionary<string, string> hashes = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["geometry"] = CanonicalFacetHasher.HashFacet(geometry),
        };

        if (typeFacet != null)
        {
            hashes["type"] = CanonicalFacetHasher.HashFacet(typeFacet);
        }

        if (attrs != null)
        {
            hashes["attrs"] = CanonicalFacetHasher.HashFacet(attrs);
        }

        if (rails != null)
        {
            hashes["rails"] = CanonicalFacetHasher.HashFacet(rails);
        }

        return new VerticalHandoverV2Sync
        {
            Key = key,
            Steward = SourceRevit,
            Adopts = adopts,
            Facets = new VerticalHandoverV2Facets
            {
                Geometry = geometry,
                Type = typeFacet,
                Attrs = attrs,
                Rails = rails,
            },
            Hashes = hashes,
        };
    }

    private static string ResolveFlightEndpoint(
        StairRunSpec run,
        bool isStart,
        IReadOnlyDictionary<string, StairTopologyEdge> edgesByRunId,
        IReadOnlyDictionary<string, StairTopologyNode> nodesById,
        string baseLevelLabel,
        string topLevelLabel)
    {
        if (edgesByRunId.TryGetValue(run.RunId, out StairTopologyEdge? edge))
        {
            string nodeId = isStart ? edge.FromNodeId : edge.ToNodeId;
            if (nodesById.TryGetValue(nodeId, out StairTopologyNode? node) &&
                !string.IsNullOrWhiteSpace(node.LandingId))
            {
                return "L:" + node.LandingId!.Trim();
            }
        }

        return "F:" + (isStart ? baseLevelLabel : topLevelLabel);
    }

    public static string NormalizeHandoverDirection(string? rawDirection)
    {
        if (string.IsNullOrWhiteSpace(rawDirection))
        {
            return "unknown";
        }

        switch (rawDirection!.Trim().ToLowerInvariant())
        {
            case "up":
                return "up";
            case "down":
                return "down";
            case "both":
            case "bidirectional":
                return "bidirectional";
            default:
                return "unknown";
        }
    }

    private static JArray BuildOpenRing3(
        IReadOnlyList<VerticalPoint2D> sourceRing,
        double relativeHeightMeters,
        Func<VerticalPoint2D, VerticalPoint2D> transform,
        int decimals,
        string context)
    {
        double h = Round(ValidateFinite(relativeHeightMeters, context + ".h"), decimals);
        int count = sourceRing.Count;
        if (count >= 4 && sourceRing[0].DistanceTo(sourceRing[count - 1]) <= 1e-6d)
        {
            count--;
        }

        JArray arr = new JArray();
        for (int i = 0; i < count; i++)
        {
            VerticalPoint2D pt = TransformChecked(sourceRing[i], transform, $"{context}[{i}]");
            arr.Add(Point3(pt, h, decimals));
        }

        return arr;
    }

    private static JArray Point3(VerticalPoint2D pt, double hMeters, int decimals)
    {
        return new JArray
        {
            Round(pt.X, decimals),
            Round(pt.Y, decimals),
            Round(hMeters, decimals),
        };
    }

    private static VerticalPoint2D TransformChecked(
        VerticalPoint2D point,
        Func<VerticalPoint2D, VerticalPoint2D> transform,
        string context)
    {
        if (!point.IsFinite)
        {
            throw new InvalidOperationException($"Non-finite source coordinate at '{context}'.");
        }

        VerticalPoint2D projected = transform(point);
        if (!projected.IsFinite)
        {
            throw new InvalidOperationException($"Non-finite projected coordinate at '{context}'.");
        }

        return projected;
    }

    private static double ValidateFinite(double value, string context)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            throw new InvalidOperationException($"Non-finite coordinate or dimension at '{context}'.");
        }

        return value;
    }

    private static double Round(double value, int decimals)
    {
        double r = Math.Round(value, decimals, MidpointRounding.AwayFromZero);
        return r == 0d ? 0d : r;
    }
}
