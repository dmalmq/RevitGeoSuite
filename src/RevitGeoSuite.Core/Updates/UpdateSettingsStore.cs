using System;
using System.IO;
using Newtonsoft.Json;

namespace RevitGeoSuite.Core.Updates;

/// <summary>The per-user update settings: which release "Skip this version" was chosen for.</summary>
public sealed class UpdateSettingsStore
{
    private readonly string _path;

    public UpdateSettingsStore()
        : this(Path.Combine(UpdateFolder.KanizuLocalAppData, "update-settings.json"))
    {
    }

    public UpdateSettingsStore(string path)
    {
        _path = path;
    }

    /// <summary>The skipped release, or null when none was skipped or the file cannot be read.</summary>
    public ReleaseVersion? LoadSkipped()
    {
        try
        {
            if (!File.Exists(_path))
            {
                return null;
            }

            Document? document = JsonConvert.DeserializeObject<Document>(File.ReadAllText(_path));
            return ReleaseVersion.Parse(document?.SkippedVersion);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public void SaveSkipped(ReleaseVersion version)
    {
        string? directory = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(_path, JsonConvert.SerializeObject(new Document { SkippedVersion = version.ToString() }, Formatting.Indented));
    }

    private sealed class Document
    {
        public string? SkippedVersion { get; set; }
    }
}
