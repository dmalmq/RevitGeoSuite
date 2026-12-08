using System;
using System.Collections.Generic;
using RevitGeoSuite.CesiumHandoff;
using Xunit;

namespace RevitGeoSuite.CesiumHandoff.Tests;

public sealed class CesiumPackageManifestTests
{
    private static CesiumPackageManifest CreateSample()
    {
        return new CesiumPackageManifest
        {
            PackageId = "0f8fad5b-d9cb-469f-a165-70867728950e",
            CreatedUtc = new DateTime(2026, 7, 7, 9, 0, 0, DateTimeKind.Utc),
            Generator = new CesiumPackageGenerator { Name = "RevitGeoSuite", Version = "1.0.0" },
            Source = new CesiumPackageSource { Model = "Tower.rvt", DocumentKey = "doc-key" },
            Building = new CesiumPackageBuilding
            {
                Id = "tower",
                Name = "Shinjuku Tower",
                Aliases = new List<string> { "新宿タワー" },
            },
            Crs = new CesiumPackageCrs { ProjectEpsg = 6677, CoordinateMode = "SharedCoordinates", GisEpsg = 6677 },
            Anchor = new CesiumPackageAnchor
            {
                Lat = 35.690123,
                Lon = 139.700456,
                ElevationMeters = 40.2,
                GeoidOffsetMeters = 36.7,
            },
            Tiles = new CesiumPackageTiles { Tileset = "tiles/tileset.json", Levels = "tiles/levels.json" },
            Gis = new CesiumPackageGis
            {
                Format = "geopackage",
                Artifacts = new List<CesiumPackageGisArtifact>
                {
                    new() { Path = "gis/tower.gpkg", Layers = new List<string> { "unit", "level" } },
                },
            },
            LevelMap = new List<CesiumPackageLevelMapEntry>
            {
                new() { GisLevelId = "lvl-guid-1", TilesLevelKey = "1f", Name = "1F" },
            },
        };
    }

    [Fact]
    public void RoundTrip_PreservesAllFields()
    {
        CesiumPackageManifest original = CreateSample();
        string json = CesiumPackageManifestSerializer.Serialize(original);
        CesiumPackageManifest parsed = CesiumPackageManifestSerializer.Deserialize(json);

        Assert.Equal("revitgeosuite.cesium-package", parsed.Schema);
        Assert.Equal(1, parsed.Version);
        Assert.Equal(original.PackageId, parsed.PackageId);
        Assert.Equal(original.CreatedUtc, parsed.CreatedUtc);
        Assert.Equal("Shinjuku Tower", parsed.Building!.Name);
        Assert.Equal("新宿タワー", Assert.Single(parsed.Building!.Aliases!));
        Assert.Equal(6677, parsed.Crs!.ProjectEpsg);
        Assert.Equal(35.690123, parsed.Anchor!.Lat, 9);
        Assert.Equal("tiles/tileset.json", parsed.Tiles!.Tileset);
        Assert.Equal("gis/tower.gpkg", Assert.Single(parsed.Gis!.Artifacts!).Path);
        CesiumPackageLevelMapEntry entry = Assert.Single(parsed.LevelMap!);
        Assert.Equal("lvl-guid-1", entry.GisLevelId);
        Assert.Equal("1f", entry.TilesLevelKey);
    }

    [Fact]
    public void GisRules_AreWrittenUnderGisAndReadBack()
    {
        CesiumPackageManifest manifest = CreateSample();
        manifest.Gis!.Rules = new CesiumPackageGisRules { Source = "station", Profile = "Station", Hash = "ab12" };

        string json = CesiumPackageManifestSerializer.Serialize(manifest);
        CesiumPackageGisRules parsed = CesiumPackageManifestSerializer.Deserialize(json).Gis!.Rules!;

        Assert.Contains("\"rules\": {", json);
        Assert.Equal(("station", "Station", "ab12"), (parsed.Source, parsed.Profile, parsed.Hash));
        Assert.DoesNotContain("\"rules\"", CesiumPackageManifestSerializer.Serialize(CreateSample()));
    }

    [Fact]
    public void Serialize_UsesCamelCasePropertyNames()
    {
        string json = CesiumPackageManifestSerializer.Serialize(CreateSample());
        Assert.Contains("\"packageId\"", json);
        Assert.Contains("\"levelMap\"", json);
        Assert.Contains("\"gisLevelId\"", json);
        Assert.DoesNotContain("\"PackageId\"", json);
    }

    [Fact]
    public void TilesAndGisSections_AreIndependentlyOptional()
    {
        CesiumPackageManifest tilesOnly = CreateSample();
        tilesOnly.Gis = null;
        CesiumPackageManifest parsed = CesiumPackageManifestSerializer.Deserialize(
            CesiumPackageManifestSerializer.Serialize(tilesOnly));
        Assert.Null(parsed.Gis);
        Assert.NotNull(parsed.Tiles);

        CesiumPackageManifest gisOnly = CreateSample();
        gisOnly.Tiles = null;
        parsed = CesiumPackageManifestSerializer.Deserialize(
            CesiumPackageManifestSerializer.Serialize(gisOnly));
        Assert.Null(parsed.Tiles);
        Assert.NotNull(parsed.Gis);
    }

    [Fact]
    public void Deserialize_RejectsWrongSchema()
    {
        Assert.Throws<InvalidOperationException>(
            () => CesiumPackageManifestSerializer.Deserialize("{\"schema\":\"something-else\",\"version\":1}"));
    }

    [Fact]
    public void Deserialize_RejectsNewerVersion()
    {
        Assert.Throws<InvalidOperationException>(
            () => CesiumPackageManifestSerializer.Deserialize(
                "{\"schema\":\"revitgeosuite.cesium-package\",\"version\":99}"));
    }

    [Theory]
    [InlineData("authoring")]
    [InlineData("showcase")]
    public void SourceModelRole_RoundTripsWhenSetAndOmitsWhenNull(string modelRole)
    {
        CesiumPackageManifest legacy = CreateSample();
        legacy.Source!.ModelRole = null;
        string legacyJson = CesiumPackageManifestSerializer.Serialize(legacy);
        Assert.DoesNotContain("\"modelRole\"", legacyJson);
        Assert.Null(CesiumPackageManifestSerializer.Deserialize(legacyJson).Source!.ModelRole);

        CesiumPackageManifest tagged = CreateSample();
        tagged.Source!.ModelRole = modelRole;
        string taggedJson = CesiumPackageManifestSerializer.Serialize(tagged);
        Assert.Contains($"\"modelRole\": \"{modelRole}\"", taggedJson);
        Assert.Equal(modelRole, CesiumPackageManifestSerializer.Deserialize(taggedJson).Source!.ModelRole);
    }

    [Theory]
    [InlineData("authoring", "authoring", false)]
    [InlineData("AUTHORING", "authoring", false)]
    [InlineData("showcase", "showcase", true)]
    [InlineData(" SHOWCASE ", "showcase", true)]
    [InlineData(null, null, false)]
    [InlineData("", null, false)]
    [InlineData("unknown", null, false)]
    public void CesiumModelRoles_NormalizeAndDetectShowcase(string? input, string? expected, bool expectedShowcase)
    {
        Assert.Equal(expected, CesiumModelRoles.Normalize(input));
        Assert.Equal(expectedShowcase, CesiumModelRoles.IsShowcase(input));
    }

    [Fact]
    public void GeodeticFields_RoundTripWhenSetAndOmitWhenNull()
    {
        CesiumPackageManifest legacy = CreateSample();
        string legacyJson = CesiumPackageManifestSerializer.Serialize(legacy);
        Assert.DoesNotContain("\"verticalDatumEpsg\"", legacyJson);
        Assert.DoesNotContain("\"northReference\"", legacyJson);
        Assert.DoesNotContain("\"combinedScaleFactor\"", legacyJson);
        Assert.DoesNotContain("\"meridianConvergenceRad\"", legacyJson);
        Assert.DoesNotContain("\"controlPointEastingM\"", legacyJson);
        Assert.DoesNotContain("\"controlPointNorthingM\"", legacyJson);

        CesiumPackageManifest parsedLegacy = CesiumPackageManifestSerializer.Deserialize(legacyJson);
        Assert.Null(parsedLegacy.Crs!.VerticalDatumEpsg);
        Assert.Null(parsedLegacy.Crs.NorthReference);
        Assert.Null(parsedLegacy.Anchor!.CombinedScaleFactor);
        Assert.Null(parsedLegacy.Anchor.MeridianConvergenceRad);
        Assert.Null(parsedLegacy.Anchor.ControlPointEastingM);
        Assert.Null(parsedLegacy.Anchor.ControlPointNorthingM);

        CesiumPackageManifest geodetic = CreateSample();
        geodetic.Crs!.VerticalDatumEpsg = CesiumVerticalDatums.Jgd2024Epsg;
        geodetic.Crs.NorthReference = CesiumNorthReferences.GridNorth;
        geodetic.Anchor!.CombinedScaleFactor = 0.99989413d;
        geodetic.Anchor.MeridianConvergenceRad = -0.00067425d;
        geodetic.Anchor.ControlPointEastingM = -5995.185d;
        geodetic.Anchor.ControlPointNorthingM = -35367.230d;

        string json = CesiumPackageManifestSerializer.Serialize(geodetic);
        Assert.Contains("\"verticalDatumEpsg\": 11317", json);
        Assert.Contains("\"northReference\": \"gridNorth\"", json);
        Assert.Contains("\"combinedScaleFactor\": 0.99989413", json);
        Assert.Contains("\"meridianConvergenceRad\": -0.00067425", json);
        Assert.Contains("\"controlPointEastingM\": -5995.185", json);
        Assert.Contains("\"controlPointNorthingM\": -35367.23", json);

        CesiumPackageManifest parsed = CesiumPackageManifestSerializer.Deserialize(json);
        Assert.Equal(11317, parsed.Crs!.VerticalDatumEpsg);
        Assert.Equal("gridNorth", parsed.Crs.NorthReference);
        Assert.Equal(0.99989413d, parsed.Anchor!.CombinedScaleFactor!.Value, 9);
        Assert.Equal(-0.00067425d, parsed.Anchor.MeridianConvergenceRad!.Value, 9);
        Assert.Equal(-5995.185d, parsed.Anchor.ControlPointEastingM!.Value, 6);
        Assert.Equal(-35367.230d, parsed.Anchor.ControlPointNorthingM!.Value, 6);
    }

    [Theory]
    [InlineData("gridNorth", "gridNorth")]
    [InlineData("GridNorth", "gridNorth")]
    [InlineData("grid_north", "gridNorth")]
    [InlineData("trueNorth", "trueNorth")]
    [InlineData("TrueNorth", "trueNorth")]
    [InlineData("true_north", "trueNorth")]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("magnetic", null)]
    public void CesiumNorthReferences_NormalizeAcceptsAliases(string? input, string? expected)
    {
        Assert.Equal(expected, CesiumNorthReferences.Normalize(input));
    }

    [Fact]
    public void LayoutBuilder_WriteManifest_PropagatesGeodeticInputsToManifestAndJson()
    {
        string tempRoot = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "rgs-geodesy-manifest-" + Guid.NewGuid().ToString("N"));
        try
        {
            var builder = new CesiumPackageLayoutBuilder();
            CesiumPackageLayout layout = builder.CreateLayout(tempRoot);
            System.IO.File.WriteAllText(System.IO.Path.Combine(layout.TilesDirectory, "tileset.json"), "{}");

            var inputs = new CesiumPackageBuildInputs
            {
                BuildingId = "tokyo-station",
                BuildingName = "Tokyo Station",
                SourceModel = "Tokyo.rvt",
                DocumentKey = "doc-key",
                GeneratorVersion = "1.7.0",
                ProjectEpsg = 6677,
                CoordinateMode = "SharedCoordinates",
                GisEpsg = 6677,
                VerticalDatumEpsg = CesiumVerticalDatums.Jgd2011Epsg,
                NorthReference = "TrueNorth",
                AnchorLat = 35.6812d,
                AnchorLon = 139.7671d,
                AnchorElevationMeters = 40.2d,
                GeoidOffsetMeters = 36.7d,
                GeoidModel = "GSIGEO2011",
                HeightDatum = "TP",
                AnchorEasting = -5995.185d,
                AnchorNorthing = -35367.230d,
                CombinedScaleFactor = 0.99989413d,
                MeridianConvergenceRad = -0.00067425d,
                ControlPointEastingM = -5995.185d,
                ControlPointNorthingM = -35367.230d,
            };

            CesiumPackageManifest manifest = builder.WriteManifest(layout, inputs);
            CesiumPackageManifest reloaded = CesiumPackageManifestSerializer.Deserialize(
                System.IO.File.ReadAllText(layout.ManifestPath));

            Assert.NotNull(manifest.Crs);
            Assert.Equal(6695, reloaded.Crs!.VerticalDatumEpsg);
            Assert.Equal("trueNorth", reloaded.Crs.NorthReference);

            Assert.NotNull(manifest.Anchor);
            Assert.Equal(0.99989413d, reloaded.Anchor!.CombinedScaleFactor!.Value, 9);
            Assert.Equal(-0.00067425d, reloaded.Anchor.MeridianConvergenceRad!.Value, 9);
            Assert.Equal(-5995.185d, reloaded.Anchor.ControlPointEastingM!.Value, 6);
            Assert.Equal(-35367.230d, reloaded.Anchor.ControlPointNorthingM!.Value, 6);
        }
        finally
        {
            if (System.IO.Directory.Exists(tempRoot))
            {
                System.IO.Directory.Delete(tempRoot, recursive: true);
            }
        }
    }
}
