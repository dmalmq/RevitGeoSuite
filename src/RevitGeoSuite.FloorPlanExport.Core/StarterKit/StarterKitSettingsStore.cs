using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RevitGeoSuite.FloorPlanExport.Core.StarterKit;

/// <summary>
/// Pure-C# result returned by the in-app Starter Kit generator callback supplied to
/// <c>NewKanizuProjectDialog</c>.
/// </summary>
public sealed class StarterKitGenerationResult
{
    private StarterKitGenerationResult(
        bool succeeded,
        string? templatePath,
        string? templateFileName,
        string? outputDirectory,
        int familyCount,
        string? errorMessage)
    {
        Succeeded = succeeded;
        TemplatePath = templatePath;
        TemplateFileName = templateFileName;
        OutputDirectory = outputDirectory;
        FamilyCount = familyCount;
        ErrorMessage = errorMessage;
    }

    public bool Succeeded { get; }

    public string? TemplatePath { get; }

    public string? TemplateFileName { get; }

    public string? OutputDirectory { get; }

    public int FamilyCount { get; }

    public string? ErrorMessage { get; }

    public static StarterKitGenerationResult Success(
        string templatePath,
        int familyCount,
        string? outputDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(templatePath))
        {
            throw new ArgumentException("Template path is required for a successful generation result.", nameof(templatePath));
        }

        string trimmedPath = templatePath.Trim();
        return new StarterKitGenerationResult(
            succeeded: true,
            templatePath: trimmedPath,
            templateFileName: Path.GetFileName(trimmedPath),
            outputDirectory: string.IsNullOrWhiteSpace(outputDirectory)
                ? Path.GetDirectoryName(trimmedPath)
                : outputDirectory!.Trim(),
            familyCount: Math.Max(0, familyCount),
            errorMessage: null);
    }

    public static StarterKitGenerationResult Failure(string errorMessage) =>
        new(
            succeeded: false,
            templatePath: null,
            templateFileName: null,
            outputDirectory: null,
            familyCount: 0,
            errorMessage: string.IsNullOrWhiteSpace(errorMessage)
                ? "Starter Kit generation failed."
                : errorMessage.Trim());
}

/// <summary>
/// Persistent per-Revit-year store for the last used or generated Kanizu Starter Kit <c>.rte</c>
/// template path under <c>%LocalAppData%\KanizuRevit\starter-kit-settings.json</c>, plus the default
/// Starter Kit output directory helper (<c>%LocalAppData%\KanizuRevit\StarterKit\v&lt;kitVersion&gt;\Revit&lt;year&gt;\</c>).
/// </summary>
public sealed class StarterKitSettingsStore
{
    public const string AppFolderName = "KanizuRevit";
    public const string SettingsFileName = "starter-kit-settings.json";
    public const string StarterKitSubfolderName = "StarterKit";
    public const string DefaultTemplateFileName = "KanizuStationStarter.rte";
    public const int CurrentSchemaVersion = 1;

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public StarterKitSettingsStore(string? baseDirectory = null)
    {
        BaseDirectory = string.IsNullOrWhiteSpace(baseDirectory)
            ? GetDefaultBaseDirectory()
            : Path.GetFullPath(baseDirectory!.Trim());
        SettingsFilePath = Path.Combine(BaseDirectory, SettingsFileName);
    }

    /// <summary>Root Kanizu Revit local app-data folder (default: <c>%LocalAppData%\KanizuRevit</c>).</summary>
    public string BaseDirectory { get; }

    /// <summary>Full path to <c>starter-kit-settings.json</c>.</summary>
    public string SettingsFilePath { get; }

    /// <summary>Returns the default local app-data directory: <c>%LocalAppData%\KanizuRevit</c>.</summary>
    public static string GetDefaultBaseDirectory()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localAppData))
        {
            localAppData = Path.GetTempPath();
        }

        return Path.Combine(localAppData, AppFolderName);
    }

    /// <summary>
    /// Returns the default Starter Kit output directory for a given kit version and Revit year:
    /// <c>&lt;baseDirectory&gt;\StarterKit\v&lt;kitVersion&gt;\Revit&lt;year&gt;</c>.
    /// </summary>
    public static string GetDefaultOutputDirectory(
        string kitVersion,
        string revitYear,
        string? baseDirectory = null)
    {
        string root = string.IsNullOrWhiteSpace(baseDirectory)
            ? GetDefaultBaseDirectory()
            : Path.GetFullPath(baseDirectory!.Trim());

        string normalizedVersion = NormalizeKitVersion(kitVersion);
        string normalizedYear = NormalizeYearKey(revitYear);
        return Path.Combine(root, StarterKitSubfolderName, "v" + normalizedVersion, "Revit" + normalizedYear);
    }

    /// <summary>
    /// Returns the default Starter Kit output directory inside this store's <see cref="BaseDirectory"/>.
    /// </summary>
    public string GetDefaultOutputDirectory(string kitVersion, string revitYear) =>
        GetDefaultOutputDirectory(kitVersion, revitYear, BaseDirectory);

    /// <summary>
    /// Returns the canonical default <c>.rte</c> file path inside the default Starter Kit output directory.
    /// </summary>
    public string GetDefaultTemplateFilePath(
        string kitVersion,
        string revitYear,
        string? templateFileName = null)
    {
        string fileName = NormalizeTemplateFileName(templateFileName);
        return Path.Combine(GetDefaultOutputDirectory(kitVersion, revitYear), fileName);
    }

    /// <summary>
    /// Reads the remembered Starter Kit <c>.rte</c> path for <paramref name="revitYear"/>.
    /// Returns <c>null</c> if unset, missing, or if the settings file is corrupt.
    /// </summary>
    public string? GetRememberedTemplatePath(string revitYear)
    {
        string yearKey = NormalizeYearKeyOrEmpty(revitYear);
        if (yearKey.Length == 0)
        {
            return null;
        }

        Dictionary<string, string> all = LoadTemplatePathsInternal();
        return all.TryGetValue(yearKey, out string? path) && !string.IsNullOrWhiteSpace(path)
            ? path.Trim()
            : null;
    }

    /// <summary>Returns all valid remembered template paths keyed by Revit year.</summary>
    public IReadOnlyDictionary<string, string> LoadAllTemplatePaths() =>
        LoadTemplatePathsInternal();

    /// <summary>
    /// Persists the remembered Starter Kit <c>.rte</c> path for <paramref name="revitYear"/> while
    /// preserving entries for other Revit years. Recovers cleanly if an existing file is corrupt.
    /// </summary>
    public void SaveRememberedTemplatePath(string revitYear, string templatePath)
    {
        string yearKey = NormalizeYearKeyOrEmpty(revitYear);
        if (yearKey.Length == 0)
        {
            throw new ArgumentException("Revit year is required.", nameof(revitYear));
        }

        if (string.IsNullOrWhiteSpace(templatePath))
        {
            throw new ArgumentException("Template path is required.", nameof(templatePath));
        }

        string trimmedPath = templatePath.Trim();
        Dictionary<string, string> map = LoadTemplatePathsInternal();
        map[yearKey] = trimmedPath;

        Directory.CreateDirectory(BaseDirectory);

        JObject pathsObj = new();
        foreach (KeyValuePair<string, string> kv in map.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            pathsObj[kv.Key] = kv.Value;
        }

        JObject root = new()
        {
            ["schemaVersion"] = CurrentSchemaVersion,
            ["templatePathsByRevitYear"] = pathsObj,
        };

        string json = root.ToString(Formatting.Indented).Replace("\r\n", "\n") + "\n";
        WriteFileAtomically(SettingsFilePath, json);
    }

    /// <summary>
    /// Resolves an existing Starter Kit <c>.rte</c> path to pre-fill in <c>NewKanizuProjectDialog</c>:
    /// checks the remembered path for <paramref name="revitYear"/> first, then falls back to the
    /// default output path (<c>StarterKit\v&lt;kitVersion&gt;\Revit&lt;year&gt;\&lt;templateFileName&gt;</c>).
    /// Returns <c>null</c> when neither file exists on disk.
    /// </summary>
    public string? ResolveExistingTemplatePath(
        string revitYear,
        string kitVersion,
        string? templateFileName = null,
        Func<string, bool>? fileExists = null)
    {
        Func<string, bool> exists = fileExists ?? File.Exists;

        string? remembered = GetRememberedTemplatePath(revitYear);
        if (!string.IsNullOrWhiteSpace(remembered) && SafeFileExists(remembered!, exists))
        {
            return remembered;
        }

        string defaultPath = GetDefaultTemplateFilePath(kitVersion, revitYear, templateFileName);
        if (SafeFileExists(defaultPath, exists))
        {
            return defaultPath;
        }

        return null;
    }

    /// <summary>
    /// Determines the initial radio selection for <c>NewKanizuProjectDialog</c>.
    /// Defaults to <see cref="NewKanizuProjectInitializationMode.CreateFromTemplate"/> when no editable
    /// active document is open OR when a valid Starter Kit <c>.rte</c> template path is already available;
    /// otherwise preserves <see cref="NewKanizuProjectInitializationMode.InitializeOpenDocument"/>.
    /// </summary>
    public static NewKanizuProjectInitializationMode ResolveDefaultInitializationMode(
        bool hasEditableActiveDocument,
        string? resolvedTemplatePath)
    {
        if (!hasEditableActiveDocument || !string.IsNullOrWhiteSpace(resolvedTemplatePath))
        {
            return NewKanizuProjectInitializationMode.CreateFromTemplate;
        }

        return NewKanizuProjectInitializationMode.InitializeOpenDocument;
    }

    /// <summary>
    /// Computes initial Station Name and Enable Worksharing field values for <c>NewKanizuProjectDialog</c>.
    /// Only seeds from the active open document when initializing that open document; when creating a new
    /// project from a Starter Kit <c>.rte</c>, keeps Station Name empty and Enable Worksharing unchecked so
    /// an unrelated open workshared project never leaks its title or forces worksharing on a fresh project.
    /// </summary>
    public static (string StationName, bool EnableWorksharing) ResolveInitialFieldDefaults(
        NewKanizuProjectInitializationMode initialMode,
        StaleIdentitySnapshot? activeDocumentStaleSnapshot)
    {
        if (initialMode == NewKanizuProjectInitializationMode.CreateFromTemplate || activeDocumentStaleSnapshot is null)
        {
            return (string.Empty, false);
        }

        return (activeDocumentStaleSnapshot.DocumentTitle ?? string.Empty, activeDocumentStaleSnapshot.IsWorkshared);
    }

    private Dictionary<string, string> LoadTemplatePathsInternal()
    {
        Dictionary<string, string> result = new(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(SettingsFilePath))
        {
            return result;
        }

        try
        {
            string json = File.ReadAllText(SettingsFilePath, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(json))
            {
                return result;
            }

            JToken parsed = JToken.Parse(json);
            if (parsed is not JObject root)
            {
                return result;
            }

            if (root["templatePathsByRevitYear"] is not JObject pathsObj)
            {
                return result;
            }

            foreach (JProperty prop in pathsObj.Properties())
            {
                string key = NormalizeYearKeyOrEmpty(prop.Name);
                string? val = prop.Value.Type == JTokenType.String ? (string?)prop.Value : null;
                if (key.Length > 0 && !string.IsNullOrWhiteSpace(val))
                {
                    result[key] = val!.Trim();
                }
            }
        }
        catch (Exception)
        {
            // Safe corrupt-file recovery: ignore malformed JSON or transient I/O errors.
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        return result;
    }

    private static void WriteFileAtomically(string targetPath, string content)
    {
        string tempPath = targetPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(tempPath, content, Utf8NoBom);
            if (File.Exists(targetPath))
            {
                try
                {
                    File.Replace(tempPath, targetPath, destinationBackupFileName: null);
                    return;
                }
                catch (Exception)
                {
                    // Fallback when File.Replace is unavailable on the underlying filesystem.
                }
            }

            File.Copy(tempPath, targetPath, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch (Exception)
            {
                // Best-effort temp cleanup.
            }
        }
    }

    private static bool SafeFileExists(string path, Func<string, bool> exists)
    {
        try
        {
            return exists(path);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static string NormalizeKitVersion(string? kitVersion)
    {
        string trimmed = (kitVersion ?? string.Empty).Trim().TrimStart('v', 'V');
        return trimmed.Length > 0 ? trimmed : "1.0.0";
    }

    private static string NormalizeYearKey(string? revitYear)
    {
        string normalized = NormalizeYearKeyOrEmpty(revitYear);
        return normalized.Length > 0 ? normalized : "2024";
    }

    private static string NormalizeYearKeyOrEmpty(string? revitYear) =>
        (revitYear ?? string.Empty).Trim();

    private static string NormalizeTemplateFileName(string? templateFileName)
    {
        string trimmed = (templateFileName ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return DefaultTemplateFileName;
        }

        return trimmed.EndsWith(".rte", StringComparison.OrdinalIgnoreCase)
            ? trimmed
            : trimmed + ".rte";
    }
}
