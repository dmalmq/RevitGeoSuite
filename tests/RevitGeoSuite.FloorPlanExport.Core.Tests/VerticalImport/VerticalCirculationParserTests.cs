using System;
using System.IO;
using RevitGeoSuite.FloorPlanExport.Core.VerticalImport;
using Xunit;

namespace RevitGeoSuite.FloorPlanExport.Core.Tests.VerticalImport;

public sealed class VerticalCirculationParserTests
{
    private const string SampleV1Json = """
    {
      "schema": "kanizu.vertical-circulation",
      "schema_version": 1,
      "station_name": "Sample Station",
      "crs": "EPSG:4326",
      "local_frame": "enu_meters",
      "origin_wgs84": { "lon": 139.7671, "lat": 35.6812, "height_m": 0.0 },
      "origin_tp_m": 10.0,
      "levels": [
        { "level_id": "b1f", "building_key": "main", "ordinal": -1, "name": "B1F", "z_m": -4.0, "tp_m": 6.0, "height_basis": "set" },
        { "level_id": "1f", "building_key": "main", "ordinal": 0, "name": "1F", "z_m": 0.0, "tp_m": 10.0, "height_basis": "set" }
      ],
      "flights": [
        {
          "id": "flight:stairs:b1f:st_lo:to:1f",
          "building_key": "main",
          "name": "Stair A",
          "recipe": "stairs",
          "shape": "straight",
          "lower_level_id": "b1f",
          "upper_level_id": "1f",
          "z0_m": -4.0,
          "z1_m": 0.0,
          "obb": {
            "center_xy": [5.0, 2.0],
            "center_wgs84": [139.76715524, 35.68121803],
            "u_axis": [1.0, 0.0],
            "v_axis": [0.0, 1.0],
            "half_len_m": 3.5,
            "half_width_m": 1.2
          },
          "outline_ring_xy": [[1.5, 0.8], [8.5, 0.8], [8.5, 3.2], [1.5, 3.2], [1.5, 0.8]],
          "outline_ring_wgs84": [[139.76711657, 35.68120721], [139.76719391, 35.68120721], [139.76719391, 35.68122884], [139.76711657, 35.68122884], [139.76711657, 35.68120721]],
          "direction": "bidirectional",
          "upper_bridge_s_m": 0.5,
          "top_down_stub": false,
          "source_unit_ids": ["st_lo", "st_hi"],
          "source_revit_keys": ["rk_st_1"],
          "orientation_source": "network",
          "complex": false
        }
      ],
      "shafts": [
        {
          "id": "shaft:elevator:b1f:ev_lo",
          "building_key": "main",
          "name": "EV 1",
          "stop_level_ids": ["b1f", "1f"],
          "min_z_m": -4.0,
          "max_z_m": 0.0,
          "obb": {
            "center_xy": [12.0, 2.0],
            "center_wgs84": [139.76723258, 35.68121803],
            "u_axis": [1.0, 0.0],
            "v_axis": [0.0, 1.0],
            "half_len_m": 1.2,
            "half_width_m": 1.1
          },
          "outline_ring_xy": [[10.8, 0.9], [13.2, 0.9], [13.2, 3.1], [10.8, 3.1], [10.8, 0.9]],
          "outline_ring_wgs84": [[139.76721932, 35.68120811], [139.76724584, 35.68120811], [139.76724584, 35.68122794], [139.76721932, 35.68122794], [139.76721932, 35.68120811]],
          "door_facing_xy": [-1.0, 0.0],
          "stop_doors": [
            { "level_id": "b1f", "door_facing_xy": [-1.0, 0.0] },
            { "level_id": "1f", "door_facing_xy": [1.0, 0.0] }
          ],
          "source_unit_ids": ["ev_lo", "ev_hi"],
          "source_revit_keys": []
        }
      ],
      "voided_openings": [
        {
          "id": "void:1f:st_hi",
          "building_key": "main",
          "level_id": "1f",
          "ring_xy": [[1.5, 0.8], [8.5, 0.8], [8.5, 3.2], [1.5, 3.2], [1.5, 0.8]],
          "ring_wgs84": [[139.76711657, 35.68120721], [139.76719391, 35.68120721], [139.76719391, 35.68122884], [139.76711657, 35.68122884], [139.76711657, 35.68120721]],
          "area_m2": 16.8,
          "reason": "flight_upper",
          "source_unit_id": "st_hi",
          "source_flight_id": "flight:stairs:b1f:st_lo:to:1f"
        }
      ]
    }
    """;

    [Theory]
    [InlineData("network")]
    [InlineData("ground")]
    public void ParseJson_PreservesLevelHeightAndBasis(string basis)
    {
        string json = SampleV1Json.Replace("\"height_basis\": \"set\"", $"\"height_basis\": \"{basis}\"");
        var doc = VerticalCirculationParser.ParseJson(json);

        Assert.All(doc.Levels, level => Assert.Equal(basis, level.HeightBasis));
        Assert.Equal(6.0, doc.Levels[0].TpMeters);
        Assert.Equal(-4.0, doc.Levels[0].ZMeters);
        Assert.Equal(10.0, doc.Levels[1].TpMeters);
        Assert.Equal(0.0, doc.Levels[1].ZMeters);
    }

    [Fact]
    public void ParseJson_ParsesCanonicalV1Document()
    {
        VerticalCirculationDocument doc = VerticalCirculationParser.ParseJson(SampleV1Json);

        Assert.Equal("kanizu.vertical-circulation", doc.Schema);
        Assert.Equal(1, doc.SchemaVersion);
        Assert.Equal("Sample Station", doc.StationName);
        Assert.Equal(139.7671, doc.OriginWgs84.Lon, 6);
        Assert.Equal(35.6812, doc.OriginWgs84.Lat, 6);
        Assert.Equal(10.0, doc.OriginTpMeters, 6);

        Assert.Equal(2, doc.Levels.Count);
        Assert.Equal("b1f", doc.Levels[0].LevelId);
        Assert.Equal(-1, doc.Levels[0].Ordinal);
        Assert.Equal(-4.0, doc.Levels[0].ZMeters, 6);

        VerticalCirculationFlight flight = Assert.Single(doc.Flights);
        Assert.Equal("flight:stairs:b1f:st_lo:to:1f", flight.Id);
        Assert.Equal(VerticalFlightRecipe.Stairs, flight.Recipe);
        Assert.Equal(VerticalFlightShape.Straight, flight.Shape);
        Assert.Equal(VerticalTravelDirection.Bidirectional, flight.Direction);
        Assert.Equal(0.5, flight.UpperBridgeSMeters, 6);
        Assert.Equal(new[] { "st_lo", "st_hi" }, flight.SourceUnitIds);
        Assert.Equal(new[] { "rk_st_1" }, flight.SourceRevitKeys);

        VerticalCirculationShaft shaft = Assert.Single(doc.Shafts);
        Assert.Equal(new[] { "b1f", "1f" }, shaft.StopLevelIds);
        Assert.True(shaft.DoorFacingXy.HasValue);
        Assert.Equal(-1.0, shaft.DoorFacingXy!.Value.X, 6);
        Assert.Equal(2, shaft.StopDoors.Count);
        Assert.Equal(1.0, shaft.StopDoors[1].DoorFacingXy.X, 6);

        VerticalCirculationVoid voidOpening = Assert.Single(doc.VoidedOpenings);
        Assert.Equal("void:1f:st_hi", voidOpening.Id);
        Assert.Equal("flight_upper", voidOpening.Reason);
        Assert.Equal("flight:stairs:b1f:st_lo:to:1f", voidOpening.SourceFlightId);
        Assert.Null(voidOpening.SourceShaftId);
    }

    [Fact]
    public void ParseJson_ParsesLSpecAndUSpec()
    {
        string json = """
        {
          "schema": "kanizu.vertical-circulation",
          "schema_version": 1,
          "station_name": "Spec Test",
          "origin_wgs84": { "lon": 139.75, "lat": 35.68, "height_m": 0.0 },
          "levels": [],
          "flights": [
            {
              "id": "f_l",
              "recipe": "stairs",
              "shape": "l_shaped",
              "lower_level_id": "b1f",
              "upper_level_id": "1f",
              "z0_m": -4.0,
              "z1_m": 0.0,
              "obb": { "center_xy": [0, 0], "u_axis": [1, 0], "v_axis": [0, 1], "half_len_m": 3.0, "half_width_m": 2.0 },
              "l_spec": {
                "corner_center": [5.0, 5.0],
                "u1": [1.0, 0.0],
                "len1_m": 3.5,
                "w1_m": 1.5,
                "u2": [0.0, 1.0],
                "len2_m": 3.5,
                "w2_m": 1.5
              },
              "direction": "bidirectional"
            },
            {
              "id": "f_u",
              "recipe": "stairs",
              "shape": "u_turn",
              "lower_level_id": "b1f",
              "upper_level_id": "1f",
              "z0_m": -4.0,
              "z1_m": 0.0,
              "obb": { "center_xy": [10, 0], "u_axis": [0, 1], "v_axis": [-1, 0], "half_len_m": 3.0, "half_width_m": 1.6 },
              "u_spec": {
                "obb": { "center_xy": [10, 0], "u_axis": [0, 1], "v_axis": [-1, 0], "half_len_m": 3.0, "half_width_m": 1.6 },
                "s_landing_start_m": 1.4,
                "t_slot_lo_m": -0.1,
                "t_slot_hi_m": 0.1
              },
              "direction": "bidirectional"
            }
          ],
          "shafts": [],
          "voided_openings": []
        }
        """;

        VerticalCirculationDocument doc = VerticalCirculationParser.ParseJson(json);

        Assert.Equal(2, doc.Flights.Count);
        Assert.NotNull(doc.Flights[0].LSpec);
        Assert.Equal(3.5, doc.Flights[0].LSpec!.Len1Meters, 6);
        Assert.NotNull(doc.Flights[1].USpec);
        Assert.Equal(1.4, doc.Flights[1].USpec!.SLandingStartMeters, 6);
        Assert.Equal(-0.1, doc.Flights[1].USpec!.TSlotLoMeters, 6);
        Assert.Equal(0.1, doc.Flights[1].USpec!.TSlotHiMeters, 6);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{ \"schema\": \"other\", \"schema_version\": 1, \"origin_wgs84\": { \"lon\": 0, \"lat\": 0 } }")]
    [InlineData("{ \"schema\": \"kanizu.vertical-circulation\", \"schema_version\": 2, \"origin_wgs84\": { \"lon\": 0, \"lat\": 0 } }")]
    [InlineData("{ \"schema\": \"kanizu.vertical-circulation\", \"schema_version\": 1 }")]
    public void ParseJson_RejectsInvalidSchemaOrVersion(string invalidJson)
    {
        Assert.Throws<InvalidDataException>(() => VerticalCirculationParser.ParseJson(invalidJson));
    }

    [Fact]
    public void Load_ReadsFromDiskAndThrowsOnMissingFile()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), $"vc_test_{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(tempPath, SampleV1Json);
            VerticalCirculationDocument doc = VerticalCirculationParser.Load(tempPath);
            Assert.Equal("Sample Station", doc.StationName);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }

        Assert.Throws<FileNotFoundException>(() => VerticalCirculationParser.Load(tempPath));
    }
}
