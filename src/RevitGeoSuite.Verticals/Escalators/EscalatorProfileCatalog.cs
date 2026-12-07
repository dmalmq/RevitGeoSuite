using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json;

namespace RevitGeoSuite.Verticals.Escalators;

/// <summary>
/// Origin alignment of a family's local placement origin relative to its rectangular plan envelope.
/// </summary>
public enum EscalatorOriginAlignment
{
    /// <summary>Origin at bottom-center of the lower comb edge (<c>u in [0, L], v in [-W/2, +W/2]</c>).</summary>
    LowerCenter = 0,

    /// <summary>
    /// Starter Kit convention (<c>KNZ_CIRC_Escalator</c> / <c>KNZ_CIRC_MovingWalkway</c>):
    /// origin at lower-right corner (<c>local +X = width [0..W], local +Y = run [0..L]</c>).
    /// </summary>
    LowerRightCorner = 1,

    /// <summary>Origin at lower-left corner (<c>local -X = width, local +Y = run</c>).</summary>
    LowerLeftCorner = 2,

    /// <summary>Origin at plan geometric center (<c>u in [-L/2, +L/2], v in [-W/2, +W/2]</c>).</summary>
    Center = 3,
}

/// <summary>
/// Local axis along which an escalator/moving-walkway family climbs or travels.
/// </summary>
public enum EscalatorLocalAxis
{
    PositiveY = 0,
    NegativeY = 1,
    PositiveX = 2,
    NegativeX = 3,
}

/// <summary>
/// One entry in a lightweight <c>escalator-profiles.json</c> file providing fast-path parametric
/// dimensions and axis/origin conventions for a known escalator or moving-walkway family.
/// </summary>
public sealed class EscalatorFamilyProfile
{
    [JsonProperty("familyNamePattern")]
    public string FamilyNamePattern { get; set; } = string.Empty;

    [JsonProperty("typeNamePattern")]
    public string? TypeNamePattern { get; set; }

    /// <summary><c>escalator</c> or <c>movingwalkway</c> / <c>moving_walkway</c>.</summary>
    [JsonProperty("kind")]
    public string? Kind { get; set; }

    [JsonProperty("widthMeters")]
    public double? WidthMeters { get; set; }

    [JsonProperty("lengthMeters")]
    public double? LengthMeters { get; set; }

    [JsonProperty("riseMeters")]
    public double? RiseMeters { get; set; }

    [JsonProperty("widthParameterNames")]
    public List<string>? WidthParameterNames { get; set; }

    [JsonProperty("lengthParameterNames")]
    public List<string>? LengthParameterNames { get; set; }

    [JsonProperty("riseParameterNames")]
    public List<string>? RiseParameterNames { get; set; }

    [JsonProperty("bottomCombLengthMeters")]
    public double BottomCombLengthMeters { get; set; } = 1.0d;

    [JsonProperty("topCombLengthMeters")]
    public double TopCombLengthMeters { get; set; } = 1.0d;

    [JsonProperty("trussDepthMeters")]
    public double TrussDepthMeters { get; set; } = EscalatorAnalysisOptions.DefaultTrussDepthMeters;

    /// <summary><c>+Y</c> (default), <c>-Y</c>, <c>+X</c>, or <c>-X</c>.</summary>
    [JsonProperty("localLongitudinalAxis")]
    public string? LocalLongitudinalAxis { get; set; }

    /// <summary><c>lowerCenter</c> (default), <c>lowerRight</c>, <c>lowerLeft</c>, or <c>center</c>.</summary>
    [JsonProperty("originAlignment")]
    public string? OriginAlignment { get; set; }

    [JsonProperty("defaultDirection")]
    public string? DefaultDirection { get; set; }

    public MovingCirculationKind? ResolveKind()
    {
        string raw = (Kind ?? string.Empty).Trim();
        if (raw.Length == 0)
        {
            return null;
        }

        if (string.Equals(raw, "movingwalkway", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(raw, "moving_walkway", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(raw, "moving-walkway", StringComparison.OrdinalIgnoreCase))
        {
            return MovingCirculationKind.MovingWalkway;
        }

        if (string.Equals(raw, "escalator", StringComparison.OrdinalIgnoreCase))
        {
            return MovingCirculationKind.Escalator;
        }

        return null;
    }

    public EscalatorLocalAxis ResolveLocalAxis()
    {
        string raw = (LocalLongitudinalAxis ?? string.Empty).Trim();
        if (string.Equals(raw, "-Y", StringComparison.OrdinalIgnoreCase)) return EscalatorLocalAxis.NegativeY;
        if (string.Equals(raw, "+X", StringComparison.OrdinalIgnoreCase) || string.Equals(raw, "X", StringComparison.OrdinalIgnoreCase)) return EscalatorLocalAxis.PositiveX;
        if (string.Equals(raw, "-X", StringComparison.OrdinalIgnoreCase)) return EscalatorLocalAxis.NegativeX;
        return EscalatorLocalAxis.PositiveY;
    }

    public EscalatorOriginAlignment ResolveOriginAlignment()
    {
        string raw = (OriginAlignment ?? string.Empty).Trim();
        if (string.Equals(raw, "lowerRight", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(raw, "lowerRightCorner", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(raw, "starterKit", StringComparison.OrdinalIgnoreCase))
        {
            return EscalatorOriginAlignment.LowerRightCorner;
        }

        if (string.Equals(raw, "lowerLeft", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(raw, "lowerLeftCorner", StringComparison.OrdinalIgnoreCase))
        {
            return EscalatorOriginAlignment.LowerLeftCorner;
        }

        if (string.Equals(raw, "center", StringComparison.OrdinalIgnoreCase))
        {
            return EscalatorOriginAlignment.Center;
        }

        return EscalatorOriginAlignment.LowerCenter;
    }

    /// <summary>
    /// Computes the local-space center offset <c>(localX, localY)</c> from the family placement origin
    /// given resolved <paramref name="widthMeters"/> and <paramref name="lengthMeters"/>.
    /// </summary>
    public static (double LocalX, double LocalY) ComputeLocalCenterOffset(
        EscalatorLocalAxis axis,
        EscalatorOriginAlignment alignment,
        double widthMeters,
        double lengthMeters)
    {
        double halfL = lengthMeters * 0.5d;
        double halfW = widthMeters * 0.5d;
        (double ux, double uy) = axis switch
        {
            EscalatorLocalAxis.PositiveY => (0d, 1d),
            EscalatorLocalAxis.NegativeY => (0d, -1d),
            EscalatorLocalAxis.PositiveX => (1d, 0d),
            EscalatorLocalAxis.NegativeX => (-1d, 0d),
            _ => (0d, 1d),
        };
        // Transverse left axis v = (-uy, ux); right is -v = (uy, -ux).
        double vx = -uy;
        double vy = ux;

        return alignment switch
        {
            EscalatorOriginAlignment.Center => (0d, 0d),
            EscalatorOriginAlignment.LowerCenter => (ux * halfL, uy * halfL),
            // Starter Kit: origin is at lower-right corner; center is +halfL along u and +halfW along -v (Wait: +X = width in Starter Kit when u = +Y -> right is +X = -v! So +halfW along -v moves from X=0 to X=+W/2).
            EscalatorOriginAlignment.LowerRightCorner => ((ux * halfL) - (vx * halfW), (uy * halfL) - (vy * halfW)),
            EscalatorOriginAlignment.LowerLeftCorner => ((ux * halfL) + (vx * halfW), (uy * halfL) + (vy * halfW)),
            _ => (ux * halfL, uy * halfL),
        };
    }
}

/// <summary>
/// Lightweight catalog loaded from <c>escalator-profiles.json</c> for fast-path parametric
/// escalator and moving-walkway resolution before falling back to 3D mesh analysis.
/// </summary>
public sealed class EscalatorProfileCatalog
{
    public const string DefaultFileName = "escalator-profiles.json";

    public static EscalatorProfileCatalog Empty { get; } = new EscalatorProfileCatalog(Array.Empty<EscalatorFamilyProfile>());

    private readonly IReadOnlyList<EscalatorFamilyProfile> _profiles;

    public EscalatorProfileCatalog(IReadOnlyList<EscalatorFamilyProfile> profiles)
    {
        _profiles = profiles ?? Array.Empty<EscalatorFamilyProfile>();
    }

    public IReadOnlyList<EscalatorFamilyProfile> Profiles => _profiles;

    public int Count => _profiles.Count;

    public EscalatorFamilyProfile? Match(string? familyName, string? typeName = null)
    {
        string normalizedFamily = (familyName ?? string.Empty).Trim();
        if (normalizedFamily.Length == 0 || _profiles.Count == 0)
        {
            return null;
        }

        string normalizedType = (typeName ?? string.Empty).Trim();
        for (int i = 0; i < _profiles.Count; i++)
        {
            EscalatorFamilyProfile profile = _profiles[i];
            if (string.IsNullOrWhiteSpace(profile.FamilyNamePattern))
            {
                continue;
            }

            if (!MatchesWildcard(normalizedFamily, profile.FamilyNamePattern.Trim()))
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(profile.TypeNamePattern) &&
                !MatchesWildcard(normalizedType, profile.TypeNamePattern!.Trim()))
            {
                continue;
            }

            return profile;
        }

        return null;
    }

    public static bool TryParseJson(string json, out EscalatorProfileCatalog catalog, out string? error)
    {
        catalog = Empty;
        error = null;
        if (string.IsNullOrWhiteSpace(json))
        {
            error = "Profile JSON was empty.";
            return false;
        }

        try
        {
            EscalatorProfilesDocument? doc = JsonConvert.DeserializeObject<EscalatorProfilesDocument>(json);
            if (doc?.Profiles == null)
            {
                catalog = Empty;
                return true;
            }

            List<EscalatorFamilyProfile> valid = doc.Profiles
                .Where(p => p != null && !string.IsNullOrWhiteSpace(p.FamilyNamePattern))
                .ToList();
            catalog = new EscalatorProfileCatalog(valid);
            return true;
        }
        catch (JsonException ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public static bool TryLoadFile(string path, out EscalatorProfileCatalog catalog, out string? error)
    {
        catalog = Empty;
        error = null;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return false;
        }

        try
        {
            string json = File.ReadAllText(path);
            return TryParseJson(json, out catalog, out error);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            error = ex.Message;
            return false;
        }
    }

    internal static bool MatchesWildcard(string input, string pattern)
    {
        if (string.Equals(pattern, "*", StringComparison.Ordinal))
        {
            return true;
        }

        if (pattern.IndexOf('*') < 0 && pattern.IndexOf('?') < 0)
        {
            return string.Equals(input, pattern, StringComparison.OrdinalIgnoreCase);
        }

        string regexPattern = "^" + Regex.Escape(pattern)
            .Replace("\\*", ".*")
            .Replace("\\?", ".") + "$";
        return Regex.IsMatch(input, regexPattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    private sealed class EscalatorProfilesDocument
    {
        [JsonProperty("schemaVersion")]
        public int SchemaVersion { get; set; } = 1;

        [JsonProperty("profiles")]
        public List<EscalatorFamilyProfile>? Profiles { get; set; }
    }
}
