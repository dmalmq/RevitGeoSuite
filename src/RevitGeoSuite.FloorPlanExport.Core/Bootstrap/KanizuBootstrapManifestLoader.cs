using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RevitGeoSuite.Core.Coordinates;

namespace RevitGeoSuite.FloorPlanExport.Core.Bootstrap;

/// <summary>
/// Loads, parses, validates, and safely resolves all relative paths inside a Kanizu
/// <c>kanizu-bootstrap.json</c> (<c>kanizu.revit-bootstrap</c> v1) manifest.
/// </summary>
public static class KanizuBootstrapManifestLoader
{
    private static readonly char[] PathSeparators = { '/', '\\' };
    private static readonly char[] ExtraWindowsInvalidFileNameChars = { '<', '>', ':', '"', '/', '\\', '|', '?', '*' };

    /// <summary>Loads and validates a <c>kanizu-bootstrap.json</c> file from disk.</summary>
    public static LoadedKanizuBootstrap Load(string manifestPath)
    {
        if (string.IsNullOrWhiteSpace(manifestPath))
        {
            throw new ArgumentException("A path to kanizu-bootstrap.json is required.", nameof(manifestPath));
        }

        string fullManifestPath = Path.GetFullPath(manifestPath.Trim());
        if (!File.Exists(fullManifestPath))
        {
            throw new FileNotFoundException(
                $"Kanizu bootstrap manifest not found at '{fullManifestPath}'.",
                fullManifestPath);
        }

        string bootstrapDirectory = Path.GetDirectoryName(fullManifestPath)
            ?? throw new InvalidOperationException($"Could not determine parent directory for '{fullManifestPath}'.");

        string json = File.ReadAllText(fullManifestPath, Encoding.UTF8);
        return ParseAndValidate(json, bootstrapDirectory, fullManifestPath, checkFilesExist: true);
    }

    /// <summary>
    /// Parses and validates <paramref name="json"/> against <paramref name="bootstrapDirectory"/>.
    /// Set <paramref name="checkFilesExist"/> to <c>false</c> for pure in-memory planning tests.
    /// </summary>
    public static LoadedKanizuBootstrap ParseAndValidate(
        string json,
        string bootstrapDirectory,
        string? manifestPath = null,
        bool checkFilesExist = true)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new InvalidOperationException("kanizu-bootstrap.json content is empty.");
        }

        if (string.IsNullOrWhiteSpace(bootstrapDirectory))
        {
            throw new ArgumentException("Bootstrap directory is required.", nameof(bootstrapDirectory));
        }

        string normalizedBaseDir = NormalizeDirectoryPath(bootstrapDirectory);
        string resolvedManifestPath = string.IsNullOrWhiteSpace(manifestPath)
            ? Path.Combine(normalizedBaseDir, KanizuBootstrapContract.ManifestFileName)
            : Path.GetFullPath(manifestPath!.Trim());

        JObject root;
        try
        {
            root = JObject.Parse(json);
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException($"Invalid JSON in '{resolvedManifestPath}': {ex.Message}", ex);
        }

        KanizuBootstrapManifest manifest;
        try
        {
            manifest = root.ToObject<KanizuBootstrapManifest>()
                ?? throw new InvalidOperationException("Could not deserialize kanizu-bootstrap.json.");
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException($"Invalid kanizu-bootstrap.json structure: {ex.Message}", ex);
        }

        List<string> errors = new();
        List<string> warnings = new();

        ValidateHeader(root, manifest, resolvedManifestPath, errors);
        ValidateCrs(manifest.Crs, errors);
        ValidateAnchor(manifest.Anchor, errors);
        ValidateLevels(manifest.Levels, errors);

        if (errors.Count > 0)
        {
            throw new InvalidOperationException(
                "Invalid kanizu-bootstrap.json manifest: " + string.Join(" ", errors));
        }

        // Resolve and validate all relative paths against path traversal.
        ResolvedBootstrapFile? siteMapGeoJson = null;
        string siteMapDxfFileName = KanizuBootstrapContract.DefaultSiteMapDxfFileName;
        if (manifest.SiteMap is not null)
        {
            if (manifest.SiteMap.ElevationTpM.HasValue && !IsFinite(manifest.SiteMap.ElevationTpM.Value))
            {
                errors.Add("siteMap.elevationTpM must be a finite number.");
            }

            if (!string.IsNullOrWhiteSpace(manifest.SiteMap.DxfFileName))
            {
                siteMapDxfFileName = ValidateDxfFileName(manifest.SiteMap.DxfFileName!, "siteMap.dxfFileName", errors);
            }

            if (!string.IsNullOrWhiteSpace(manifest.SiteMap.GeoJsonPath))
            {
                siteMapGeoJson = TryResolveOptionalPath(
                    normalizedBaseDir,
                    manifest.SiteMap.GeoJsonPath!,
                    "siteMap.geoJsonPath",
                    checkFilesExist,
                    errors,
                    warnings);
            }
        }

        Dictionary<string, ResolvedBootstrapFile> levelGeoJsons = new(StringComparer.OrdinalIgnoreCase);
        foreach (KanizuBootstrapLevel level in manifest.Levels)
        {
            if (string.IsNullOrWhiteSpace(level.Gdb2dGeoJsonPath))
            {
                continue;
            }

            ResolvedBootstrapFile? resolved = TryResolveOptionalPath(
                normalizedBaseDir,
                level.Gdb2dGeoJsonPath!,
                $"levels[{level.Name}].gdb2dGeoJsonPath",
                checkFilesExist,
                errors,
                warnings);
            if (resolved is not null)
            {
                levelGeoJsons[level.Id.Trim()] = resolved;
            }
        }

        ResolvedBootstrapFile? stationShell = null;
        ResolvedBootstrapFile? verticalCirculation = null;
        if (manifest.Handover is not null)
        {
            if (!string.IsNullOrWhiteSpace(manifest.Handover.StationShellPath))
            {
                stationShell = TryResolveOptionalPath(
                    normalizedBaseDir,
                    manifest.Handover.StationShellPath!,
                    "handover.stationShellPath",
                    checkFilesExist,
                    errors,
                    warnings);
            }

            if (!string.IsNullOrWhiteSpace(manifest.Handover.VerticalCirculationPath))
            {
                verticalCirculation = TryResolveOptionalPath(
                    normalizedBaseDir,
                    manifest.Handover.VerticalCirculationPath!,
                    "handover.verticalCirculationPath",
                    checkFilesExist,
                    errors,
                    warnings);
            }
        }

        if (errors.Count > 0)
        {
            throw new InvalidOperationException(
                "Invalid paths in kanizu-bootstrap.json manifest: " + string.Join(" ", errors));
        }

        KanizuBootstrapResolvedPaths resolvedPaths = new(
            resolvedManifestPath,
            normalizedBaseDir,
            siteMapGeoJson,
            siteMapDxfFileName,
            levelGeoJsons,
            stationShell,
            verticalCirculation);

        return new LoadedKanizuBootstrap(manifest, resolvedPaths, Array.AsReadOnly(warnings.ToArray()));
    }

    /// <summary>
    /// Safely resolves a relative path inside <paramref name="bootstrapDirectory"/>, rejecting
    /// rooted paths, drive-letter prefixes, and <c>..</c> traversal segments that escape the root.
    /// </summary>
    public static string ResolveSafeRelativePath(string bootstrapDirectory, string relativePath, string fieldName)
    {
        if (string.IsNullOrWhiteSpace(bootstrapDirectory))
        {
            throw new ArgumentException("Bootstrap directory is required.", nameof(bootstrapDirectory));
        }

        if (string.IsNullOrWhiteSpace(relativePath))
        {
            throw new InvalidOperationException($"{fieldName} cannot be empty.");
        }

        string trimmed = relativePath.Trim();
        if (IsRootedOrDriveQualified(trimmed))
        {
            throw new InvalidOperationException(
                $"{fieldName} ('{relativePath}') must be a relative path inside the bootstrap directory.");
        }

        string[] segments = trimmed.Split(PathSeparators, StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
        {
            throw new InvalidOperationException($"{fieldName} ('{relativePath}') is not a valid relative file path.");
        }

        foreach (string segment in segments)
        {
            if (string.Equals(segment, "..", StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"{fieldName} ('{relativePath}') contains a disallowed parent-directory traversal ('..').");
            }

            if (segment.IndexOf(':') >= 0)
            {
                throw new InvalidOperationException(
                    $"{fieldName} ('{relativePath}') contains a disallowed colon character (':').");
            }
        }

        string normalizedBase = NormalizeDirectoryPath(bootstrapDirectory);
        string combined = Path.Combine(new[] { normalizedBase }.Concat(segments).ToArray());
        string fullCandidate = Path.GetFullPath(combined);

        string baseWithSeparator = normalizedBase.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal)
            ? normalizedBase
            : normalizedBase + Path.DirectorySeparatorChar;

        if (!fullCandidate.StartsWith(baseWithSeparator, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"{fieldName} ('{relativePath}') escapes the bootstrap directory '{normalizedBase}'.");
        }

        return fullCandidate;
    }

    internal static bool IsFinite(double value)
    {
        return !double.IsNaN(value) && !double.IsInfinity(value);
    }

    private static void ValidateHeader(
        JObject root,
        KanizuBootstrapManifest manifest,
        string resolvedManifestPath,
        List<string> errors)
    {
        if (!string.Equals(manifest.Schema?.Trim(), KanizuBootstrapContract.ExpectedSchema, StringComparison.Ordinal))
        {
            errors.Add(
                $"Unsupported schema '{manifest.Schema}' in '{Path.GetFileName(resolvedManifestPath)}' " +
                $"(expected '{KanizuBootstrapContract.ExpectedSchema}').");
        }

        JToken? versionToken = root["schemaVersion"];
        if (versionToken is null || versionToken.Type != JTokenType.Integer)
        {
            errors.Add(
                $"schemaVersion must be integer {KanizuBootstrapContract.SupportedSchemaVersion}.");
        }
        else if (manifest.SchemaVersion != KanizuBootstrapContract.SupportedSchemaVersion)
        {
            errors.Add(
                $"Unsupported schemaVersion {manifest.SchemaVersion} in '{Path.GetFileName(resolvedManifestPath)}' " +
                $"(supported: {KanizuBootstrapContract.SupportedSchemaVersion}).");
        }

        if (string.IsNullOrWhiteSpace(manifest.StationId))
        {
            errors.Add("stationId is required.");
        }

        if (string.IsNullOrWhiteSpace(manifest.StationName))
        {
            errors.Add("stationName is required.");
        }
    }

    private static void ValidateCrs(KanizuBootstrapCrs? crs, List<string> errors)
    {
        if (crs is null)
        {
            errors.Add("crs section is required.");
            return;
        }

        if (crs.ProjectEpsg <= 0 || crs.ProjectEpsg > 999999)
        {
            errors.Add($"crs.projectEpsg must be a positive EPSG code (found {crs.ProjectEpsg}).");
        }

        if (crs.VerticalDatumEpsg.HasValue && (crs.VerticalDatumEpsg.Value <= 0 || crs.VerticalDatumEpsg.Value > 999999))
        {
            errors.Add($"crs.verticalDatumEpsg must be a positive EPSG code (found {crs.VerticalDatumEpsg.Value}).");
        }

        if (!string.IsNullOrWhiteSpace(crs.NorthReference)
            && !NorthReferenceExtensions.TryParse(crs.NorthReference, out _))
        {
            errors.Add(
                $"crs.northReference '{crs.NorthReference}' is not supported (expected 'gridNorth' or 'trueNorth').");
        }

        if (crs.CombinedScaleFactor.HasValue
            && (!IsFinite(crs.CombinedScaleFactor.Value) || crs.CombinedScaleFactor.Value <= 0.0d))
        {
            errors.Add("crs.combinedScaleFactor must be a finite positive number.");
        }

        if (crs.MeridianConvergenceRad.HasValue && !IsFinite(crs.MeridianConvergenceRad.Value))
        {
            errors.Add("crs.meridianConvergenceRad must be a finite number.");
        }
    }

    private static void ValidateAnchor(KanizuBootstrapAnchor? anchor, List<string> errors)
    {
        if (anchor is null)
        {
            errors.Add("anchor section is required.");
            return;
        }

        if (!IsFinite(anchor.Latitude) || anchor.Latitude < -90.0d || anchor.Latitude > 90.0d)
        {
            errors.Add(string.Format(
                CultureInfo.InvariantCulture,
                "anchor.latitude must be a finite value in [-90, 90] (found {0}).",
                anchor.Latitude));
        }

        if (!IsFinite(anchor.Longitude) || anchor.Longitude < -180.0d || anchor.Longitude > 180.0d)
        {
            errors.Add(string.Format(
                CultureInfo.InvariantCulture,
                "anchor.longitude must be a finite value in [-180, 180] (found {0}).",
                anchor.Longitude));
        }

        if (!IsFinite(anchor.EastingM))
        {
            errors.Add("anchor.eastingM must be a finite number.");
        }

        if (!IsFinite(anchor.NorthingM))
        {
            errors.Add("anchor.northingM must be a finite number.");
        }

        if (!IsFinite(anchor.ElevationTpM))
        {
            errors.Add("anchor.elevationTpM must be a finite number.");
        }

        if (!IsFinite(anchor.TrueNorthAngleDeg))
        {
            errors.Add("anchor.trueNorthAngleDeg must be a finite number.");
        }
    }

    private static void ValidateLevels(List<KanizuBootstrapLevel>? levels, List<string> errors)
    {
        if (levels is null || levels.Count == 0)
        {
            errors.Add("levels must contain at least one level entry.");
            return;
        }

        HashSet<string> seenIds = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> seenNames = new(StringComparer.OrdinalIgnoreCase);

        for (int index = 0; index < levels.Count; index++)
        {
            KanizuBootstrapLevel? level = levels[index];
            if (level is null)
            {
                errors.Add($"levels[{index}] cannot be null.");
                continue;
            }

            string id = level.Id?.Trim() ?? string.Empty;
            string name = level.Name?.Trim() ?? string.Empty;

            if (string.IsNullOrEmpty(id))
            {
                errors.Add($"levels[{index}].id is required.");
            }
            else if (!seenIds.Add(id))
            {
                errors.Add($"Duplicate level id '{id}' in levels[].");
            }

            if (string.IsNullOrEmpty(name))
            {
                errors.Add($"levels[{index}].name is required.");
            }
            else if (!seenNames.Add(name))
            {
                errors.Add($"Duplicate level name '{name}' in levels[].");
            }

            if (!IsFinite(level.ElevationTpM))
            {
                errors.Add($"levels[{index}].elevationTpM must be a finite number.");
            }

            if (level.FloorHeightM.HasValue
                && (!IsFinite(level.FloorHeightM.Value) || level.FloorHeightM.Value <= 0.0d))
            {
                errors.Add($"levels[{index}].floorHeightM must be a finite positive number when specified.");
            }
        }
    }

    private static ResolvedBootstrapFile? TryResolveOptionalPath(
        string bootstrapDirectory,
        string relativePath,
        string fieldName,
        bool checkFilesExist,
        List<string> errors,
        List<string> warnings)
    {
        try
        {
            string fullPath = ResolveSafeRelativePath(bootstrapDirectory, relativePath, fieldName);
            bool exists = !checkFilesExist || File.Exists(fullPath);
            if (checkFilesExist && !exists)
            {
                warnings.Add($"Optional bootstrap file '{relativePath}' ({fieldName}) was not found at '{fullPath}' and will be skipped.");
            }

            return new ResolvedBootstrapFile(relativePath.Trim(), fullPath, exists);
        }
        catch (InvalidOperationException ex)
        {
            errors.Add(ex.Message);
            return null;
        }
    }

    private static string ValidateDxfFileName(string fileName, string fieldName, List<string> errors)
    {
        string trimmed = fileName.Trim();
        if (trimmed.IndexOfAny(PathSeparators) >= 0
            || trimmed.Contains("..")
            || trimmed.IndexOf(':') >= 0
            || trimmed.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || trimmed.IndexOfAny(ExtraWindowsInvalidFileNameChars) >= 0
            || IsRootedOrDriveQualified(trimmed))
        {
            errors.Add($"{fieldName} ('{fileName}') must be a plain file name without directory separators, '..', ':', or invalid filename characters.");
            return KanizuBootstrapContract.DefaultSiteMapDxfFileName;
        }

        if (!trimmed.EndsWith(".dxf", StringComparison.OrdinalIgnoreCase))
        {
            trimmed += ".dxf";
        }

        return trimmed;
    }

    private static bool IsRootedOrDriveQualified(string path)
    {
        if (Path.IsPathRooted(path))
        {
            return true;
        }

        if (path.StartsWith("/", StringComparison.Ordinal) || path.StartsWith("\\", StringComparison.Ordinal))
        {
            return true;
        }

        if (path.Length >= 2 && char.IsLetter(path[0]) && path[1] == ':')
        {
            return true;
        }

        return false;
    }

    public static string NormalizeDirectoryPath(string directory)
    {
        string full = Path.GetFullPath(directory.Trim());
        string? root = Path.GetPathRoot(full);
        if (!string.IsNullOrEmpty(root)
            && string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
        {
            return full;
        }

        return full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }
}
