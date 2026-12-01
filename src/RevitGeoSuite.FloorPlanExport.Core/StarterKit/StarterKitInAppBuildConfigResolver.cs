using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

namespace RevitGeoSuite.FloorPlanExport.Core.StarterKit;

/// <summary>
/// Pure-C# inputs collected from the active Revit <c>Application</c> and user folder selection
/// to build a <see cref="StarterKitBuildConfig"/> for in-app 1-click Starter Kit generation
/// (using embedded specs, with zero git checkout or PowerShell script required).
/// </summary>
public sealed class StarterKitInAppBuildInputs
{
    public string RevitYear { get; set; } = "2024";

    public string OutputDirectory { get; set; } = string.Empty;

    /// <summary>Value of Revit's <c>Application.FamilyTemplatePath</c>, if configured.</summary>
    public string? RevitFamilyTemplatePath { get; set; }

    /// <summary>Value of Revit's <c>Application.DefaultProjectTemplate</c>, if configured.</summary>
    public string? RevitDefaultProjectTemplatePath { get; set; }

    /// <summary>Windows <c>%ProgramData%</c> root (injectable for unit tests).</summary>
    public string? ProgramDataDirectory { get; set; }

    public bool PreferJapaneseSeedTemplates { get; set; }

    public bool IncludeOptionalFamilies { get; set; } = true;
}

/// <summary>
/// Resolves installed EN/JA Revit metric family (<c>.rft</c>) and project (<c>.rte</c>) seed templates
/// and builds a self-contained <see cref="StarterKitBuildConfig"/> backed by the embedded Starter Kit
/// specifications (<see cref="StarterKitSpecLoader.LoadEmbedded"/>) and embedded Kanizu standards.
/// </summary>
public static class StarterKitInAppBuildConfigResolver
{
    private static readonly Regex RevitYearRegex = new(
        @"\b(20[2-9][0-9])\b",
        RegexOptions.CultureInvariant);

    private static readonly HashSet<string> KnownLocaleSubdirectoryNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "English",
        "English_I",
        "English-Imperial",
        "US Metric",
        "US Imperial",
        "Metric",
        "Japan",
        "Japanese",
        "Generic",
    };

    /// <summary>Extracts a normalized 4-digit Revit year (e.g. <c>"2024"</c>, <c>"2027"</c>).</summary>
    public static string NormalizeRevitYear(string? rawVersionNumber, string fallbackYear = "2024")
    {
        if (!string.IsNullOrWhiteSpace(rawVersionNumber))
        {
            Match match = RevitYearRegex.Match(rawVersionNumber!.Trim());
            if (match.Success)
            {
                return match.Groups[1].Value;
            }
        }

        if (!string.IsNullOrWhiteSpace(fallbackYear))
        {
            Match fallbackMatch = RevitYearRegex.Match(fallbackYear.Trim());
            if (fallbackMatch.Success)
            {
                return fallbackMatch.Groups[1].Value;
            }
        }

        return "2024";
    }

    /// <summary>
    /// Resolves Revit's installed metric family and project seed templates and constructs a
    /// <see cref="StarterKitBuildConfig"/> that executes purely from embedded Starter Kit specs
    /// and embedded Kanizu GIS standards (zero git repository required).
    /// </summary>
    public static StarterKitBuildConfig Resolve(StarterKitInAppBuildInputs inputs)
    {
        if (inputs is null)
        {
            throw new ArgumentNullException(nameof(inputs));
        }

        if (string.IsNullOrWhiteSpace(inputs.OutputDirectory))
        {
            throw new ArgumentException("Output directory is required.", nameof(inputs));
        }

        string revitYear = NormalizeRevitYear(inputs.RevitYear);
        string? programData = string.IsNullOrWhiteSpace(inputs.ProgramDataDirectory)
            ? null
            : inputs.ProgramDataDirectory!.Trim();

        List<string> familyCandidateRoots = BuildFamilyTemplateCandidateRoots(
            inputs.RevitFamilyTemplatePath,
            programData,
            revitYear);

        string? resolvedFamilyDir = StarterKitSeedTemplateResolver.TryResolveMetricFamilyTemplatesDirectory(
            familyCandidateRoots,
            inputs.PreferJapaneseSeedTemplates);

        if (string.IsNullOrWhiteSpace(resolvedFamilyDir))
        {
            string searched = familyCandidateRoots.Count > 0
                ? string.Join("; ", familyCandidateRoots)
                : "(no candidate directories configured)";
            throw new DirectoryNotFoundException(
                $"Could not find Revit {revitYear} metric family seed templates (e.g. Metric Door.rft / ドア(メートル単位).rft and Metric Generic Model.rft / 一般モデル(メートル単位).rft). Searched: {searched}.");
        }

        string resolvedProjectSeedPath = ResolveMetricProjectSeedTemplatePath(
            inputs.RevitDefaultProjectTemplatePath,
            inputs.RevitFamilyTemplatePath,
            programData,
            revitYear,
            inputs.PreferJapaneseSeedTemplates);

        return new StarterKitBuildConfig
        {
            RevitYear = revitYear,
            // Empty/null instructs StarterKitBuildEntryPoint and ScopedSharedParametersFile to load
            // kit.json, rte.json, materials-3d.json, families/*.family.json, and KanizuGIS.SharedParameters.txt
            // directly from embedded assembly resources (no git checkout required).
            StarterKitSpecDirectory = string.Empty,
            StandardsDirectory = null,
            SharedParametersFilePath = null,
            FamilySeedTemplatesDirectory = resolvedFamilyDir!,
            ProjectSeedTemplatePath = resolvedProjectSeedPath,
            ProjectSeedTemplatesDirectory = Path.GetDirectoryName(resolvedProjectSeedPath),
            OutputDirectory = Path.GetFullPath(inputs.OutputDirectory.Trim()),
            IncludeOptionalFamilies = inputs.IncludeOptionalFamilies,
            OverwriteExisting = true,
            PreferJapaneseSeedTemplates = inputs.PreferJapaneseSeedTemplates,
            TriangleComparisonMode = "WithinBudget",
        };
    }

    private static List<string> BuildFamilyTemplateCandidateRoots(
        string? revitFamilyTemplatePath,
        string? programData,
        string revitYear)
    {
        List<string> candidates = new();
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(revitFamilyTemplatePath))
        {
            string trimmed = revitFamilyTemplatePath!.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string leaf = Path.GetFileName(trimmed);
            string? parent = Path.GetDirectoryName(trimmed);

            // If Revit's configured FamilyTemplatePath points to (or inside) an Imperial folder or a standard
            // locale subfolder (e.g. English, Japanese, US Metric, English_I), prefer scanning the non-Imperial
            // parent "Family Templates" root first so EN/JA preference and Imperial exclusion work cleanly.
            bool isImperial = StarterKitSeedTemplateResolver.IsImperialDirectoryPath(trimmed);
            bool isKnownLocaleLeaf = KnownLocaleSubdirectoryNames.Contains(leaf);

            if (isImperial)
            {
                AddIfUnique(candidates, seen, FindNearestNonImperialAncestor(trimmed));
            }
            else if (isKnownLocaleLeaf)
            {
                AddIfUnique(candidates, seen, parent);
                AddIfUnique(candidates, seen, trimmed);
            }
            else
            {
                AddIfUnique(candidates, seen, trimmed);
                AddIfUnique(candidates, seen, parent);
            }
        }

        if (!string.IsNullOrWhiteSpace(programData))
        {
            string standardRoot = Path.Combine(programData!, "Autodesk", $"RVT {revitYear}", "Family Templates");
            AddIfUnique(candidates, seen, standardRoot);
        }

        return candidates;
    }

    private static string ResolveMetricProjectSeedTemplatePath(
        string? revitDefaultProjectTemplatePath,
        string? revitFamilyTemplatePath,
        string? programData,
        string revitYear,
        bool preferJapanese)
    {
        List<string> candidateRoots = new();
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(revitDefaultProjectTemplatePath))
        {
            string trimmedDefault = revitDefaultProjectTemplatePath!.Trim();
            string? defaultDir = Path.GetDirectoryName(trimmedDefault);
            if (!string.IsNullOrWhiteSpace(defaultDir))
            {
                string trimmedDir = defaultDir!.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string leaf = Path.GetFileName(trimmedDir);
                string? parent = Path.GetDirectoryName(trimmedDir);

                if (StarterKitSeedTemplateResolver.IsImperialDirectoryPath(trimmedDir))
                {
                    AddIfUnique(candidateRoots, seen, FindNearestNonImperialAncestor(trimmedDir));
                }
                else if (KnownLocaleSubdirectoryNames.Contains(leaf))
                {
                    AddIfUnique(candidateRoots, seen, parent);
                    AddIfUnique(candidateRoots, seen, trimmedDir);
                }
                else
                {
                    AddIfUnique(candidateRoots, seen, trimmedDir);
                    AddIfUnique(candidateRoots, seen, parent);
                }
            }
        }

        string? siblingTemplatesDir = TryFindSiblingProjectTemplatesDirectory(revitFamilyTemplatePath);
        AddIfUnique(candidateRoots, seen, siblingTemplatesDir);

        if (!string.IsNullOrWhiteSpace(programData))
        {
            string standardRoot = Path.Combine(programData!, "Autodesk", $"RVT {revitYear}", "Templates");
            AddIfUnique(candidateRoots, seen, standardRoot);
        }

        foreach (string root in candidateRoots)
        {
            if (!Directory.Exists(root))
            {
                continue;
            }

            try
            {
                return StarterKitProjectTemplateResolver.ResolveProjectTemplatePath(
                    root,
                    explicitSeedTemplatePath: null,
                    preferJapanese: preferJapanese);
            }
            catch (Exception)
            {
                // Continue probing remaining candidate directories.
            }
        }

        // Last-resort fallback: accept Revit's configured DefaultProjectTemplate directly ONLY if it exists,
        // is a .rte file, is NOT inside an Imperial directory, and its filename clearly indicates a metric seed.
        if (!string.IsNullOrWhiteSpace(revitDefaultProjectTemplatePath))
        {
            string trimmedDefault = revitDefaultProjectTemplatePath!.Trim();
            if (File.Exists(trimmedDefault) &&
                trimmedDefault.EndsWith(".rte", StringComparison.OrdinalIgnoreCase))
            {
                string? dir = Path.GetDirectoryName(trimmedDefault);
                string fileName = Path.GetFileName(trimmedDefault);
                bool isImperialFileName = fileName.IndexOf("_I_", StringComparison.OrdinalIgnoreCase) >= 0
                    || fileName.IndexOf("Imperial", StringComparison.OrdinalIgnoreCase) >= 0;
                bool looksMetric = !isImperialFileName
                    && (fileName.IndexOf("Metric", StringComparison.OrdinalIgnoreCase) >= 0
                        || fileName.IndexOf("_M_", StringComparison.OrdinalIgnoreCase) >= 0
                        || fileName.IndexOf("メートル", StringComparison.Ordinal) >= 0
                        || StarterKitProjectTemplateResolver.IsJapaneseProjectTemplateFileName(fileName));

                if (looksMetric && !StarterKitSeedTemplateResolver.IsImperialDirectoryPath(dir ?? string.Empty))
                {
                    return Path.GetFullPath(trimmedDefault);
                }
            }
        }

        string searched = candidateRoots.Count > 0
            ? string.Join("; ", candidateRoots)
            : "(no candidate directories configured)";
        throw new FileNotFoundException(
            $"Could not find a Revit {revitYear} metric project seed template (.rte, e.g. DefaultMetric.rte or 意匠(メートル単位).rte). Searched: {searched}.");
    }

    private static string? TryFindSiblingProjectTemplatesDirectory(string? revitFamilyTemplatePath)
    {
        if (string.IsNullOrWhiteSpace(revitFamilyTemplatePath))
        {
            return null;
        }

        try
        {
            string? current = Path.GetFullPath(revitFamilyTemplatePath!.Trim())
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            for (int depth = 0; depth < 3 && !string.IsNullOrWhiteSpace(current); depth++)
            {
                string name = Path.GetFileName(current);
                if (string.Equals(name, "Family Templates", StringComparison.OrdinalIgnoreCase))
                {
                    string? rvtRoot = Path.GetDirectoryName(current);
                    if (!string.IsNullOrWhiteSpace(rvtRoot))
                    {
                        return Path.Combine(rvtRoot!, "Templates");
                    }
                }

                current = Path.GetDirectoryName(current);
            }
        }
        catch (Exception)
        {
            return null;
        }

        return null;
    }

    private static string? FindNearestNonImperialAncestor(string path)
    {
        string? current = path;
        while (!string.IsNullOrWhiteSpace(current) && StarterKitSeedTemplateResolver.IsImperialDirectoryPath(current!))
        {
            string? parent = Path.GetDirectoryName(current);
            if (string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            current = parent;
        }

        return current;
    }

    private static void AddIfUnique(List<string> list, HashSet<string> seen, string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        string full;
        try
        {
            full = Path.GetFullPath(path!.Trim());
        }
        catch (Exception)
        {
            return;
        }

        if (seen.Add(full))
        {
            list.Add(full);
        }
    }
}
