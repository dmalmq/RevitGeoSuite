using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using RevitGeoSuite.Verticals.Attributes;
using RevitGeoSuite.Verticals.Escalators;
using RevitGeoSuite.Verticals.Geometry;
using RevitGeoSuite.Verticals.Handover;
using RevitGeoSuite.Verticals.Mesh;
using RevitGeoSuite.Verticals.Specs;
using RevitGeoSuite.Verticals.Topology;
using Xunit;

namespace RevitGeoSuite.Verticals.Tests;

public sealed class VerticalCirculationHandoverV2Tests
{
    [Fact]
    public void CanonicalFacetHasher_MatchesCrossLanguageGoldenVectors()
    {
        // Cross-language golden vectors matching kanizu-core/src/revit/sync/canon.rs 1:1.
        JObject wallFacet = JObject.Parse("""
            {
                "pts": [[-12072.5311, -44367.0042, 0.0], [-11952.5436, -44367.0042, 0.0]],
                "height_m": 4.5,
                "thickness_m": 0.25
            }
            """);
        Assert.Equal(
            """{"height_m":45000,"pts":[[-120725311,-443670042,0],[-119525436,-443670042,0]],"thickness_m":2500}""",
            CanonicalFacetHasher.Canonicalize(wallFacet));
        Assert.Equal("2d8342b620e96549", CanonicalFacetHasher.HashFacet(wallFacet));

        JObject asmTAttrs = JObject.Parse("""
            {
                "flights": {
                    "u-hi": {"from": "L:mid", "to": "F:2"},
                    "u-lo-a": {"from": "F:0", "to": "L:mid"},
                    "u-lo-b": {"from": "F:0", "to": "L:mid"}
                },
                "landings": {"mid": {"branch_floor": ""}}
            }
            """);
        Assert.Equal("4915c82078c07729", CanonicalFacetHasher.HashFacet(asmTAttrs));

        JObject asmTGeom = JObject.Parse("""
            {
                "flights": {
                    "u-hi": {
                        "path": [
                            [-12054.811445828995, -44349.5361011205, 2.25],
                            [-12050.611888472104, -44349.54179013491, 4.5]
                        ],
                        "riser_m": 0.15,
                        "tread_m": 0.3,
                        "width_m": 2.0
                    },
                    "u-lo-a": {
                        "path": [
                            [-12061.010792410698, -44349.52770305166, 0.0],
                            [-12056.811235048399, -44349.53339206677, 2.25]
                        ],
                        "riser_m": 0.15,
                        "tread_m": 0.3,
                        "width_m": 2.0
                    },
                    "u-lo-b": {
                        "path": [
                            [-12055.81671790976, -44353.50432808192, 0.0],
                            [-12055.812694962417, -44350.53464117391, 2.25]
                        ],
                        "riser_m": 0.1875,
                        "tread_m": 0.27,
                        "width_m": 1.6
                    }
                },
                "landings": {
                    "mid": {
                        "ring": [
                            [-12056.812589576022, -44350.53328664775, 2.25],
                            [-12054.812800356032, -44350.535995702194, 2.25],
                            [-12054.810091301664, -44348.53620653882, 2.25],
                            [-12056.809880518173, -44348.533497483666, 2.25]
                        ]
                    }
                }
            }
            """);
        Assert.Equal("ac4e43945abb9257", CanonicalFacetHasher.HashFacet(asmTGeom));

        JObject asmTRails = JObject.Parse("""
            {
                "u-hi": {"left": "on", "right": "on"},
                "u-lo-a": {"left": "off", "right": "on"},
                "u-lo-b": {"left": "on", "right": "on"}
            }
            """);
        Assert.Equal("6d25165582f1554a", CanonicalFacetHasher.HashFacet(asmTRails));

        JObject escAttrs = JObject.Parse("""{"direction": "up", "upper_level": "2F"}""");
        Assert.Equal("2969bdd097f438aa", CanonicalFacetHasher.HashFacet(escAttrs));

        JObject escGeom = JObject.Parse("""
            {
                "path": [
                    [-12031.013954220492, -44349.56833887114, 0.0],
                    [-12019.755141020687, -44349.58359084817, 4.5]
                ],
                "width_m": 1.2
            }
            """);
        Assert.Equal("fbd188d30c57dae8", CanonicalFacetHasher.HashFacet(escGeom));

        JObject shaftAttrs = JObject.Parse("""{"door_facing": "south", "stops": ["B1F", "1F", "2F"]}""");
        Assert.Equal("8fd4b80940c44873", CanonicalFacetHasher.HashFacet(shaftAttrs));
    }

    [Fact]
    public void CanonicalFacetHasher_RejectsNonIntegerNonLengthAndNonFiniteNumbers()
    {
        Assert.Throws<InvalidOperationException>(() =>
            CanonicalFacetHasher.HashFacet(JObject.Parse("""{"count": 1.5}""")));
        Assert.Throws<InvalidOperationException>(() =>
            CanonicalFacetHasher.QuantizeLengthMeters(double.NaN, "width_m"));
        Assert.Throws<InvalidOperationException>(() =>
            CanonicalFacetHasher.QuantizeLengthMeters(double.PositiveInfinity, "width_m"));
    }

    [Fact]
    public void BuildAndSerialize_FullMultiFloorVerticalCirculationDocument_MatchesV2ContractAndRoundTrips()
    {
        StairSpec tStair = StairTestFixtures.CreateTShapedBranchingStair("stair-t-01");
        StairSpec uStair = StairTestFixtures.CreateUShapedStair("stair-u-01", baseZ: -4.0d, topZ: 0d);

        EscalatorEnvelopeResult escUp = SolveSampleEscalator(
            key: "esc-up-01",
            center: new VerticalPoint2D(20d, 10d),
            axis: new VerticalPoint2D(1d, 0d),
            lengthM: 10.0d,
            widthM: 1.2d,
            baseZ: 0d,
            topZ: 4.0d,
            kind: MovingCirculationKind.Escalator,
            direction: "up");
        EscalatorEnvelopeResult walkwayFlat = SolveSampleEscalator(
            key: "mw-flat-01",
            center: new VerticalPoint2D(40d, 10d),
            axis: new VerticalPoint2D(0d, 1d),
            lengthM: 18.0d,
            widthM: 1.4d,
            baseZ: 0d,
            topZ: 0d,
            kind: MovingCirculationKind.MovingWalkway,
            direction: "both");

        VerticalHandoverShaftInput shaft = new VerticalHandoverShaftInput(
            groupKey: "ev-shaft-01",
            baseLevelLabel: "B1F",
            baseElevationMeters: -4.0d,
            heightMeters: 8.0d,
            ring: new[]
            {
                new VerticalPoint2D(50d, 0d),
                new VerticalPoint2D(52.5d, 0d),
                new VerticalPoint2D(52.5d, 2.5d),
                new VerticalPoint2D(50d, 2.5d),
                new VerticalPoint2D(50d, 0d),
            },
            stops: new[] { "B1F", "1F", "2F" },
            doorFacing: "south",
            stopDoors: new Dictionary<string, string>
            {
                ["B1F"] = "south",
                ["1F"] = "south",
                ["2F"] = "north",
            });

        VerticalHandoverV2Options options = new VerticalHandoverV2Options
        {
            Epsg = 6677,
            StationName = "SampleStation",
            Model = "model-001",
            Seq = 3,
            Complete = true,
        };

        VerticalHandoverV2Document doc = VerticalCirculationHandoverV2Exporter.Build(
            options,
            stairs: new[]
            {
                new VerticalHandoverStairInput(
                    "stair-t-01",
                    tStair,
                    "1F",
                    "2F",
                    railOverrides: new Dictionary<string, VerticalHandoverRailState>
                    {
                        ["run-lower"] = new VerticalHandoverRailState(left: false, right: true),
                    }),
                new VerticalHandoverStairInput("stair-u-01", uStair, "B1F", "1F"),
            },
            escalators: new[]
            {
                new VerticalHandoverEscalatorInput("esc-up-01", escUp, "1F", "2F"),
                new VerticalHandoverEscalatorInput("mw-flat-01", walkwayFlat, "1F", "1F"),
            },
            shafts: new[] { shaft });

        // Top-level contract assertions matching kanizu-core handover_v2.rs
        Assert.Equal("kanizu.vertical-circulation", doc.Schema);
        Assert.Equal(2u, doc.SchemaVersion);
        Assert.Equal("revit", doc.Source);
        Assert.Equal("SampleStation", doc.StationName);
        Assert.Equal("model-001", doc.Model);
        Assert.Equal(3UL, doc.Seq);
        Assert.StartsWith("h:", doc.HandoverId);
        Assert.Equal(18, doc.HandoverId.Length);
        Assert.True(doc.Scope.Complete);
        Assert.Equal(new[] { "assembly", "escalator", "shaft", "void" }, doc.Scope.Kinds);
        Assert.Equal("grid", doc.Frame.Kind);
        Assert.Equal(6677u, doc.Frame.Epsg);
        Assert.Equal(0.0001d, doc.Frame.QuantumMeters);
        Assert.Equal(0.0005d, doc.Frame.EqTolMeters);
        Assert.Equal("level", doc.Frame.HeightBasis);
        Assert.Null(doc.Frame.RevitFrame);
        Assert.Equal(5, doc.Elements.Count);

        // Elements must be sorted by (kind, sync.key, id)
        Assert.Equal(
            new[]
            {
                "assembly:stair-t-01",
                "assembly:stair-u-01",
                "escalator:esc-up-01",
                "escalator:mw-flat-01",
                "shaft:ev-shaft-01",
            },
            doc.Elements.Select(e => e.Sync.Key).ToArray());

        // Validate T-stair assembly facets and hash reproduction
        VerticalHandoverV2Element tElem = doc.Elements[0];
        Assert.Equal("assembly", tElem.Kind);
        Assert.Equal("1F", tElem.Level);
        Assert.Equal("revit", tElem.Sync.Steward);
        Assert.Equal("T", tElem.Sync.Facets.Type!["stair_kind"]!.Value<string>());
        Assert.Equal("T", tElem.Sync.Facets.Attrs!["stair_kind"]!.Value<string>());
        Assert.Equal(3, ((JObject)tElem.Sync.Facets.Geometry["flights"]!).Count);
        Assert.Single((JObject)tElem.Sync.Facets.Geometry["landings"]!);
        Assert.Equal("off", tElem.Sync.Facets.Rails!["run-lower"]!["left"]!.Value<string>());
        Assert.Equal("on", tElem.Sync.Facets.Rails!["run-lower"]!["right"]!.Value<string>());
        Assert.Equal("F:1F", tElem.Sync.Facets.Attrs!["flights"]!["run-lower"]!["from"]!.Value<string>());
        Assert.Equal("L:landing-mid", tElem.Sync.Facets.Attrs!["flights"]!["run-lower"]!["to"]!.Value<string>());
        Assert.Equal(3, ((JArray)tElem.Sync.Facets.Attrs!["mouths"]!).Count);

        // Validate escalator & flat moving walkway
        VerticalHandoverV2Element escElem = doc.Elements[2];
        Assert.Equal("escalator", escElem.Kind);
        Assert.Equal("escalator", escElem.Sync.Facets.Type!["kind"]!.Value<string>());
        Assert.Equal("up", escElem.Sync.Facets.Attrs!["direction"]!.Value<string>());
        Assert.Equal("2F", escElem.Sync.Facets.Attrs!["upper_level"]!.Value<string>());
        Assert.Equal(4.0d, escElem.Sync.Facets.Geometry["rise_m"]!.Value<double>(), 3);
        Assert.Equal(1.2d, escElem.Sync.Facets.Geometry["width_m"]!.Value<double>(), 3);
        Assert.Equal(2, ((JArray)escElem.Sync.Facets.Attrs!["mouths"]!).Count);

        VerticalHandoverV2Element mwElem = doc.Elements[3];
        Assert.Equal("escalator", mwElem.Kind);
        Assert.Equal("moving_walkway", mwElem.Sync.Facets.Type!["kind"]!.Value<string>());
        Assert.Equal("bidirectional", mwElem.Sync.Facets.Attrs!["direction"]!.Value<string>());
        Assert.True(mwElem.Sync.Facets.Attrs!["is_flat_walkway"]!.Value<bool>());
        Assert.Equal(0.0d, mwElem.Sync.Facets.Geometry["rise_m"]!.Value<double>(), 3);

        // Validate elevator shaft
        VerticalHandoverV2Element shaftElem = doc.Elements[4];
        Assert.Equal("shaft", shaftElem.Kind);
        Assert.Equal("B1F", shaftElem.Level);
        Assert.Equal(4, ((JArray)shaftElem.Sync.Facets.Geometry["ring"]!).Count); // Open ring (no closing duplicate)
        Assert.Equal(8.0d, shaftElem.Sync.Facets.Geometry["height_m"]!.Value<double>(), 3);
        Assert.Equal("matte_white", shaftElem.Sync.Facets.Type!["enclosure"]!.Value<string>());
        Assert.False(shaftElem.Sync.Facets.Type!["glass"]!.Value<bool>());
        Assert.Equal(new[] { "B1F", "1F", "2F" }, shaftElem.Sync.Facets.Attrs!["stops"]!.Values<string>().ToArray());
        Assert.Equal("north", shaftElem.Sync.Facets.Attrs!["stop_doors"]!["2F"]!.Value<string>());

        // Verify every facet hash reproduces via CanonicalFacetHasher
        foreach (VerticalHandoverV2Element el in doc.Elements)
        {
            Assert.Equal(CanonicalFacetHasher.HashFacet(el.Sync.Facets.Geometry), el.Sync.Hashes["geometry"]);
            if (el.Sync.Facets.Type != null)
            {
                Assert.Equal(CanonicalFacetHasher.HashFacet(el.Sync.Facets.Type), el.Sync.Hashes["type"]);
            }

            if (el.Sync.Facets.Attrs != null)
            {
                Assert.Equal(CanonicalFacetHasher.HashFacet(el.Sync.Facets.Attrs), el.Sync.Hashes["attrs"]);
            }

            if (el.Sync.Facets.Rails != null)
            {
                Assert.Equal(CanonicalFacetHasher.HashFacet(el.Sync.Facets.Rails), el.Sync.Hashes["rails"]);
            }
        }

        // Round-trip serialization and file write (UTF-8 without BOM)
        string json = VerticalCirculationHandoverV2Exporter.Serialize(doc);
        VerticalHandoverV2Document reparsed = VerticalCirculationHandoverV2Exporter.Deserialize(json);
        string reserialized = VerticalCirculationHandoverV2Exporter.Serialize(reparsed);
        Assert.Equal(json, reserialized);

        string tempDir = Path.Combine(Path.GetTempPath(), $"rgs-v2-test-{Guid.NewGuid():N}");
        try
        {
            string outFile = Path.Combine(tempDir, VerticalCirculationHandoverV2Exporter.DefaultFileName);
            VerticalCirculationHandoverV2Exporter.WriteToFile(outFile, doc);
            byte[] bytes = File.ReadAllBytes(outFile);
            Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
            Assert.Equal(json, Encoding.UTF8.GetString(bytes));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void Build_AllSixStairKinds_MapOneToOneAndRemainDeterministicUnderPermutedOrder()
    {
        StairSpec straight = StairTestFixtures.CreateStraightStair("s-straight");
        StairSpec lStair = StairTestFixtures.CreateLShapedStair("s-l");
        StairSpec uStair = StairTestFixtures.CreateUShapedStair("s-u");
        StairSpec tStair = StairTestFixtures.CreateTShapedBranchingStair("s-t");
        StairSpec irregular = StairTestFixtures.CreateSpiralStair("s-irregular");
        StairSpec assembly3 = new StairSpec(
            "s-assembly",
            "1F",
            0d,
            "2F",
            4.5d,
            new[]
            {
                new StairRunSpec("r1", new[] { new VerticalPoint2D(0, 0.75), new VerticalPoint2D(3, 0.75) }, StairTestFixtures.Rect(0, 0, 3, 1.5), 1.5, 0, 1.5, 8, 0.30),
                new StairRunSpec("r2", new[] { new VerticalPoint2D(3.75, 1.5), new VerticalPoint2D(3.75, 4.5) }, StairTestFixtures.Rect(3, 1.5, 4.5, 4.5), 1.5, 1.5, 3.0, 8, 0.30),
                new StairRunSpec("r3", new[] { new VerticalPoint2D(3, 5.25), new VerticalPoint2D(0, 5.25) }, StairTestFixtures.Rect(0, 4.5, 3, 6.0), 1.5, 3.0, 4.5, 8, 0.30),
            },
            new[]
            {
                new StairLandingSpec("l1", StairTestFixtures.Rect(3, 0, 4.5, 1.5), 1.5),
                new StairLandingSpec("l2", StairTestFixtures.Rect(3, 4.5, 4.5, 6.0), 3.0),
            });

        VerticalHandoverStairInput[] forward =
        {
            new VerticalHandoverStairInput("s-straight", straight, "1F", "2F"),
            new VerticalHandoverStairInput("s-l", lStair, "1F", "2F"),
            new VerticalHandoverStairInput("s-u", uStair, "1F", "2F"),
            new VerticalHandoverStairInput("s-t", tStair, "1F", "2F"),
            new VerticalHandoverStairInput("s-assembly", assembly3, "1F", "2F"),
            new VerticalHandoverStairInput("s-irregular", irregular, "1F", "2F"),
        };

        VerticalHandoverV2Options opts = new VerticalHandoverV2Options { Epsg = 6677, Model = "model-002", Complete = false };
        VerticalHandoverV2Document docA = VerticalCirculationHandoverV2Exporter.Build(opts, stairs: forward);
        VerticalHandoverV2Document docB = VerticalCirculationHandoverV2Exporter.Build(opts, stairs: forward.Reverse().ToArray());

        Assert.Equal(VerticalCirculationHandoverV2Exporter.Serialize(docA), VerticalCirculationHandoverV2Exporter.Serialize(docB));
        Assert.Equal(docA.HandoverId, docB.HandoverId);
        Assert.Equal(new[] { "assembly" }, docA.Scope.Kinds);

        Dictionary<string, string> kindsById = docA.Elements.ToDictionary(
            e => e.Id,
            e => e.Sync.Facets.Type!["stair_kind"]!.Value<string>()!,
            StringComparer.Ordinal);
        Assert.Equal("Straight", kindsById["s-straight"]);
        Assert.Equal("L", kindsById["s-l"]);
        Assert.Equal("U", kindsById["s-u"]);
        Assert.Equal("T", kindsById["s-t"]);
        Assert.Equal("Assembly", kindsById["s-assembly"]);
        Assert.Equal("Irregular", kindsById["s-irregular"]);

        // Spiral curved run preserves intermediate waypoints under `via` while keeping 2-point `path`
        VerticalHandoverV2Element spiralElem = docA.Elements.Single(e => e.Id == "s-irregular");
        JObject spiralFlights = (JObject)spiralElem.Sync.Facets.Geometry["flights"]!;
        JObject spiralFlight = (JObject)spiralFlights.Properties().First().Value;
        Assert.Equal(2, ((JArray)spiralFlight["path"]!).Count);
        Assert.True(((JArray)spiralFlight["via"]!).Count > 0);
    }

    [Fact]
    public void Build_AppliesProjectedCrsPointTransformAndRejectsInvalidEpsg()
    {
        StairSpec straight = StairTestFixtures.CreateStraightStair("s-shift", length: 6d, width: 2d);
        VerticalHandoverV2Document doc = VerticalCirculationHandoverV2Exporter.Build(
            new VerticalHandoverV2Options
            {
                Epsg = 6676,
                PointTransform = p => new VerticalPoint2D(p.X + 1000.0d, p.Y - 2000.0d),
            },
            stairs: new[] { new VerticalHandoverStairInput("s-shift", straight, "1F", "2F") });

        Assert.Equal(6676u, doc.Frame.Epsg);
        JArray path = (JArray)doc.Elements[0].Sync.Facets.Geometry["flights"]!["s-shift-run1"]!["path"]!;
        Assert.Equal(1000.0d, path[0]![0]!.Value<double>(), 6);
        Assert.Equal(-1999.0d, path[0]![1]!.Value<double>(), 6);
        Assert.Equal(1006.0d, path[1]![0]!.Value<double>(), 6);

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            VerticalCirculationHandoverV2Exporter.Build(new VerticalHandoverV2Options { Epsg = 0 }));
    }

    private static EscalatorEnvelopeResult SolveSampleEscalator(
        string key,
        VerticalPoint2D center,
        VerticalPoint2D axis,
        double lengthM,
        double widthM,
        double baseZ,
        double topZ,
        MovingCirculationKind kind,
        string? direction)
    {
        EscalatorEnvelopeSpec spec = new EscalatorEnvelopeSpec(
            elementKey: key,
            center: center,
            longitudinalAxis: axis,
            lengthMeters: lengthM,
            widthMeters: widthM,
            baseElevationMeters: baseZ,
            topElevationMeters: topZ,
            kind: kind,
            direction: direction,
            sourceKind: EscalatorSolverSourceKind.StarterKitFootprint);
        KnownLevelElevation[] levels =
        {
            new KnownLevelElevation("L:1F", 0d),
            new KnownLevelElevation("L:2F", 4.0d),
        };
        return EscalatorEnvelopeSolver.SolveFromEnvelopeSpec(spec, levels);
    }

    [Fact]
    public void Build_EmptyModelForUnprovisionedDocument_SerializesEmptyStringAndDeterministicHandoverId()
    {
        StairSpec stair = StairTestFixtures.CreateStraightStair("m|st-unprov|0", length: 6d, width: 2d);

        VerticalHandoverV2Document emptyModelDoc = VerticalCirculationHandoverV2Exporter.Build(
            new VerticalHandoverV2Options
            {
                Model = string.Empty,
                Epsg = 6677,
                Complete = false,
            },
            stairs: new[] { new VerticalHandoverStairInput("m|st-unprov|0", stair, "1F", "2F") });

        VerticalHandoverV2Document guidModelDoc = VerticalCirculationHandoverV2Exporter.Build(
            new VerticalHandoverV2Options
            {
                Model = "8d7f3c1e-2b4a-4f1e-9a51-0d3c2e1f4b6a",
                Epsg = 6677,
                Complete = false,
            },
            stairs: new[] { new VerticalHandoverStairInput("m|st-unprov|0", stair, "1F", "2F") });

        string json = VerticalCirculationHandoverV2Exporter.Serialize(emptyModelDoc);
        Assert.Equal(string.Empty, emptyModelDoc.Model);
        Assert.Contains("\"model\": \"\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain("doc:", json, StringComparison.Ordinal);
        Assert.StartsWith("h:", emptyModelDoc.HandoverId, StringComparison.Ordinal);
        Assert.NotEqual(emptyModelDoc.HandoverId, guidModelDoc.HandoverId);
    }
}
