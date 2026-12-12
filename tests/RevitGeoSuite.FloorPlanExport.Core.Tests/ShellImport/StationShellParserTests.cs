using System;
using System.IO;
using RevitGeoSuite.FloorPlanExport.Core.ShellImport;
using Xunit;

namespace RevitGeoSuite.FloorPlanExport.Core.Tests.ShellImport;

public sealed class StationShellParserTests
{
    private const string SampleDocumentJson = """
        {
          "schema": "kanizu.station-shell",
          "schema_version": 1,
          "station_name": "Sample Station",
          "crs": "EPSG:4326",
          "local_frame": "enu_meters",
          "origin_wgs84": { "lon": 139.7671, "lat": 35.6812, "height_m": 0.0 },
          "origin_tp_m": 12.0,
          "levels": [
            {
              "level_id": "1f",
              "building_key": "main",
              "ordinal": 0,
              "name": "1F",
              "z_m": 0.0,
              "tp_m": 12.0,
              "height_basis": "set"
            }
          ],
          "walls": [
            {
              "id": "wall:1f:partition:concourse-1|shop-1",
              "building_key": "main",
              "level_id": "1f",
              "wall_class": "partition",
              "start_xy": [0.0, 4.0],
              "end_xy": [10.0, 4.0],
              "start_wgs84": [139.7671, 35.681236056],
              "end_wgs84": [139.767210467, 35.681236056],
              "length_m": 10.0,
              "thickness_m": 0.15,
              "height_m": 2.4,
              "z0_m": 0.0,
              "z1_m": 2.4,
              "source_unit_ids": ["concourse-1", "shop-1"],
              "source_revit_keys": ["station|u-shop-1|0"]
            }
          ],
          "openings": [
            {
              "id": "opening:1f:op-door-1",
              "building_key": "main",
              "level_id": "1f",
              "host_wall_id": "wall:1f:partition:concourse-1|shop-1",
              "host_wall_offset_m": 3.5,
              "center_xy": [3.5, 4.0],
              "center_wgs84": [139.767138663, 35.681236056],
              "start_xy": [2.75, 4.0],
              "end_xy": [4.25, 4.0],
              "start_wgs84": [139.767130378, 35.681236056],
              "end_wgs84": [139.767146948, 35.681236056],
              "width_m": 1.5,
              "height_m": 2.1,
              "sill_height_m": 0.0,
              "category": "pedestrian",
              "door_kind": "swing",
              "name": "Shop Entrance",
              "source_opening_id": "op-door-1",
              "source_revit_key": "station|d-shop-1|0"
            },
            {
              "id": "opening:1f:op-gate-1",
              "building_key": "main",
              "level_id": "1f",
              "host_wall_id": null,
              "host_wall_offset_m": null,
              "center_xy": [5.0, 1.5],
              "center_wgs84": [139.767155233, 35.681213521],
              "start_xy": [2.6, 1.5],
              "end_xy": [7.4, 1.5],
              "start_wgs84": [139.767128721, 35.681213521],
              "end_wgs84": [139.767181746, 35.681213521],
              "width_m": 4.8,
              "height_m": 2.1,
              "sill_height_m": 0.0,
              "category": "pedestrian.transit",
              "door_kind": "transit_gate",
              "name": "North Fareline",
              "source_opening_id": "op-gate-1",
              "source_revit_key": null
            }
          ],
          "ticket_gates": [
            {
              "id": "gate:1f:fix-gate-1",
              "building_key": "main",
              "level_id": "1f",
              "obb": {
                "center_xy": [5.0, 1.5],
                "center_wgs84": [139.767155233, 35.681213521],
                "u_axis": [1.0, 0.0],
                "v_axis": [0.0, 1.0],
                "half_len_m": 2.4,
                "half_width_m": 0.7
              },
              "width_m": 4.8,
              "depth_m": 1.4,
              "height_m": 1.02,
              "lane_count": 5,
              "name": "North Ticket Gate",
              "source_fixture_ids": ["fix-gate-1", "fix-gate-2"],
              "source_opening_id": "op-gate-1",
              "source_revit_keys": ["station|g-north-1|0"]
            }
          ]
        }
        """;

    [Fact]
    public void ParseJson_ValidSampleDocument_ParsesAllSectionsExact()
    {
        StationShellDocument doc = StationShellParser.ParseJson(SampleDocumentJson);

        Assert.Equal("kanizu.station-shell", doc.Schema);
        Assert.Equal(1, doc.SchemaVersion);
        Assert.Equal("Sample Station", doc.StationName);
        Assert.Equal("EPSG:4326", doc.Crs);
        Assert.Equal("enu_meters", doc.LocalFrame);
        Assert.Equal(139.7671, doc.OriginWgs84.Lon, 6);
        Assert.Equal(35.6812, doc.OriginWgs84.Lat, 6);
        Assert.Equal(12.0, doc.OriginTpMeters, 6);

        var level = Assert.Single(doc.Levels);
        Assert.Equal("1f", level.LevelId);
        Assert.Equal("main", level.BuildingKey);
        Assert.Equal(0L, level.Ordinal);
        Assert.Equal("1F", level.Name);
        Assert.Equal(0.0, level.ZMeters, 6);
        Assert.Equal(12.0, level.TpMeters, 6);
        Assert.Equal("set", level.HeightBasis);

        StationShellWall wall = Assert.Single(doc.Walls);
        Assert.Equal("wall:1f:partition:concourse-1|shop-1", wall.Id);
        Assert.Equal(StationWallClass.Partition, wall.WallClass);
        Assert.Equal(0.0, wall.StartXy.X, 6);
        Assert.Equal(10.0, wall.EndXy.X, 6);
        Assert.NotNull(wall.StartWgs84);
        Assert.NotNull(wall.EndWgs84);
        Assert.Equal(10.0, wall.LengthMeters, 6);
        Assert.Equal(0.15, wall.ThicknessMeters, 6);
        Assert.Equal(2.4, wall.HeightMeters, 6);
        Assert.Equal(new[] { "concourse-1", "shop-1" }, wall.SourceUnitIds);
        Assert.Equal(new[] { "station|u-shop-1|0" }, wall.SourceRevitKeys);

        Assert.Equal(2, doc.Openings.Count);
        StationShellOpening hosted = doc.Openings[0];
        Assert.Equal("wall:1f:partition:concourse-1|shop-1", hosted.HostWallId);
        Assert.Equal(3.5, hosted.HostWallOffsetMeters);
        Assert.Equal(StationOpeningDoorKind.Swing, hosted.DoorKind);
        Assert.Equal("pedestrian", hosted.Category);
        Assert.Equal("op-door-1", hosted.SourceOpeningId);
        Assert.Equal("station|d-shop-1|0", hosted.SourceRevitKey);

        StationShellOpening unhosted = doc.Openings[1];
        Assert.Null(unhosted.HostWallId);
        Assert.Null(unhosted.HostWallOffsetMeters);
        Assert.Equal(StationOpeningDoorKind.TransitGate, unhosted.DoorKind);
        Assert.Equal("pedestrian.transit", unhosted.Category);
        Assert.Null(unhosted.SourceRevitKey);

        StationShellTicketGate gate = Assert.Single(doc.TicketGates);
        Assert.Equal("gate:1f:fix-gate-1", gate.Id);
        Assert.Equal(4.8, gate.WidthMeters, 6);
        Assert.Equal(1.4, gate.DepthMeters, 6);
        Assert.Equal(1.02, gate.HeightMeters, 6);
        Assert.Equal(5, gate.LaneCount);
        Assert.Equal(1.0, gate.Obb.UAxis.X, 6);
        Assert.Equal(1.0, gate.Obb.VAxis.Y, 6);
        Assert.Equal(new[] { "fix-gate-1", "fix-gate-2" }, gate.SourceFixtureIds);
        Assert.Equal("op-gate-1", gate.SourceOpeningId);
    }

    [Theory]
    [InlineData("network")]
    [InlineData("ground")]
    [InlineData("default")]
    public void ParseJson_PreservesLevelHeightAndBasis(string basis)
    {
        string json = SampleDocumentJson.Replace("\"height_basis\": \"set\"", $"\"height_basis\": \"{basis}\"");
        var level = Assert.Single(StationShellParser.ParseJson(json).Levels);

        Assert.Equal(basis, level.HeightBasis);
        Assert.Equal(12.0, level.TpMeters);
        Assert.Equal(0.0, level.ZMeters);
    }

    [Fact]
    public void ParseJson_RejectsUnknownHeightBasis()
    {
        string json = SampleDocumentJson.Replace("\"height_basis\": \"set\"", "\"height_basis\": \"other\"");
        var error = Assert.Throws<InvalidDataException>(() => StationShellParser.ParseJson(json));
        Assert.Contains("unsupported height_basis 'other'", error.Message);
    }

    [Fact]
    public void ParseJson_AcceptsOmittedNullableFields()
    {
        const string json = """
            {
              "schema": "kanizu.station-shell",
              "schema_version": 1,
              "station_name": "Minimal",
              "origin_wgs84": { "lon": 139.7, "lat": 35.6 },
              "levels": [{ "level_id": "1f", "name": "1F", "z_m": 0.0 }],
              "walls": [
                {
                  "id": "w1",
                  "level_id": "1f",
                  "wall_class": "perimeter",
                  "start_xy": [0.0, 0.0],
                  "end_xy": [5.0, 0.0],
                  "thickness_m": 0.25,
                  "height_m": 2.4,
                  "z0_m": 0.0
                }
              ],
              "openings": [
                {
                  "id": "o1",
                  "level_id": "1f",
                  "center_xy": [2.5, 0.0],
                  "start_xy": [2.0, 0.0],
                  "end_xy": [3.0, 0.0],
                  "width_m": 1.0,
                  "height_m": 2.1,
                  "door_kind": "opening"
                }
              ],
              "ticket_gates": [
                {
                  "id": "g1",
                  "level_id": "1f",
                  "obb": {
                    "center_xy": [2.5, 2.0],
                    "u_axis": [1.0, 0.0],
                    "half_len_m": 1.5,
                    "half_width_m": 0.8
                  },
                  "width_m": 3.0,
                  "depth_m": 1.6,
                  "height_m": 1.02,
                  "lane_count": 3
                }
              ]
            }
            """;

        StationShellDocument doc = StationShellParser.ParseJson(json);
        Assert.Single(doc.Walls);
        Assert.Null(doc.Walls[0].StartWgs84);
        Assert.Equal(5.0, doc.Walls[0].LengthMeters, 6);
        Assert.Null(doc.Openings[0].HostWallId);
        Assert.Null(doc.Openings[0].HostWallOffsetMeters);
        Assert.Null(doc.Openings[0].SourceRevitKey);
        Assert.Null(doc.TicketGates[0].SourceOpeningId);
        Assert.Equal(1.0, doc.TicketGates[0].Obb.VAxis.Y, 6);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{ not valid json")]
    [InlineData("""{"schema":"kanizu.vertical-circulation","schema_version":1,"origin_wgs84":{"lon":139.7,"lat":35.6}}""")]
    [InlineData("""{"schema":"kanizu.station-shell","schema_version":2,"origin_wgs84":{"lon":139.7,"lat":35.6}}""")]
    [InlineData("""{"schema":"kanizu.station-shell","schema_version":1,"origin_wgs84":{"lon":200.0,"lat":35.6}}""")]
    [InlineData("""{"schema":"kanizu.station-shell","schema_version":1,"origin_wgs84":{"lon":139.7,"lat":95.0}}""")]
    public void ParseJson_RejectsInvalidHeaderOrOrigin(string invalidJson)
    {
        Assert.Throws<InvalidDataException>(() => StationShellParser.ParseJson(invalidJson));
    }

    [Fact]
    public void ParseJson_RejectsUnsupportedWallClass()
    {
        string badJson = SampleDocumentJson.Replace("\"partition\"", "\"seam\"");
        InvalidDataException ex = Assert.Throws<InvalidDataException>(() => StationShellParser.ParseJson(badJson));
        Assert.Contains("wall_class", ex.Message);
    }

    [Fact]
    public void ParseJson_RejectsUnsupportedDoorKind()
    {
        string badJson = SampleDocumentJson.Replace("\"swing\"", "\"revolving\"");
        InvalidDataException ex = Assert.Throws<InvalidDataException>(() => StationShellParser.ParseJson(badJson));
        Assert.Contains("door_kind", ex.Message);
    }

    [Fact]
    public void ParseJson_RejectsZeroLaneCount()
    {
        string badJson = SampleDocumentJson.Replace("\"lane_count\": 5", "\"lane_count\": 0");
        InvalidDataException ex = Assert.Throws<InvalidDataException>(() => StationShellParser.ParseJson(badJson));
        Assert.Contains("lane_count", ex.Message);
    }

    [Fact]
    public void ParseJson_RejectsDuplicateWallId()
    {
        const string dupJson = """
            {
              "schema": "kanizu.station-shell",
              "schema_version": 1,
              "origin_wgs84": { "lon": 139.7, "lat": 35.6 },
              "levels": [{ "level_id": "1f", "name": "1F", "z_m": 0.0 }],
              "walls": [
                { "id": "w1", "level_id": "1f", "wall_class": "perimeter", "start_xy": [0, 0], "end_xy": [2, 0], "thickness_m": 0.25, "height_m": 2.4, "z0_m": 0.0 },
                { "id": "w1", "level_id": "1f", "wall_class": "partition", "start_xy": [2, 0], "end_xy": [4, 0], "thickness_m": 0.15, "height_m": 2.4, "z0_m": 0.0 }
              ]
            }
            """;

        InvalidDataException ex = Assert.Throws<InvalidDataException>(() => StationShellParser.ParseJson(dupJson));
        Assert.Contains("duplicate wall id", ex.Message);
    }

    [Fact]
    public void Load_ReadsFromDiskAndThrowsOnMissingFile()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "rgs-shell-parser-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string filePath = Path.Combine(tempDir, "station_shell.json");
            File.WriteAllText(filePath, SampleDocumentJson);

            StationShellDocument loaded = StationShellParser.Load(filePath);
            Assert.Equal("Sample Station", loaded.StationName);
            Assert.Single(loaded.Walls);
            Assert.Equal(2, loaded.Openings.Count);
            Assert.Single(loaded.TicketGates);

            Assert.Throws<FileNotFoundException>(() => StationShellParser.Load(Path.Combine(tempDir, "missing.json")));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }
}
