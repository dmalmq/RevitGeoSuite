using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace RevitGeoSuite.FloorPlanExport.Core.StarterKit;

/// <summary>
/// Pure-C# seed <c>.rft</c> template resolver for Kanizu Starter Kit families supporting both English and
/// Japanese Revit Family Templates directories (with Generic Model fallbacks for procedural categories,
/// since <c>FamilyBuilder</c> assigns the target <c>FamilyCategory</c> in-document), metric locale
/// subdirectories (<c>English</c>, <c>US Metric</c>, <c>Metric</c>, <c>Japanese</c>, <c>Japan</c>,
/// <c>Generic</c>), and explicit Imperial directory exclusion (<c>English_I</c>, <c>US Imperial</c>,
/// <c>*Imperial*</c>).
/// </summary>
public static class StarterKitSeedTemplateResolver
{
    private const int MaxRecursiveSearchDepth = 2;

    private static readonly string[] DoorTemplateCandidatesEn =
    {
        "Metric Door.rft",
        "Door.rft",
        "ドア(メートル単位).rft",
    };

    private static readonly string[] DoorTemplateCandidatesJa =
    {
        "ドア(メートル単位).rft",
        "Metric Door.rft",
        "Door.rft",
    };

    private static readonly string[] SpecialtyEquipmentTemplateCandidatesEn =
    {
        "Metric Specialty Equipment.rft",
        "Specialty Equipment.rft",
        "特殊設備(メートル単位).rft",
        "Metric Generic Model.rft",
        "Generic Model.rft",
        "一般モデル(メートル単位).rft",
    };

    private static readonly string[] SpecialtyEquipmentTemplateCandidatesJa =
    {
        "特殊設備(メートル単位).rft",
        "一般モデル(メートル単位).rft",
        "Metric Specialty Equipment.rft",
        "Specialty Equipment.rft",
        "Metric Generic Model.rft",
        "Generic Model.rft",
    };

    private static readonly string[] MechanicalEquipmentTemplateCandidatesEn =
    {
        "Metric Mechanical Equipment.rft",
        "Mechanical Equipment.rft",
        "機械設備(メートル単位).rft",
        "Metric Generic Model.rft",
        "Generic Model.rft",
        "一般モデル(メートル単位).rft",
    };

    private static readonly string[] MechanicalEquipmentTemplateCandidatesJa =
    {
        "機械設備(メートル単位).rft",
        "一般モデル(メートル単位).rft",
        "Metric Mechanical Equipment.rft",
        "Mechanical Equipment.rft",
        "Metric Generic Model.rft",
        "Generic Model.rft",
    };

    private static readonly string[] ColumnTemplateCandidatesEn =
    {
        "Metric Column.rft",
        "Column.rft",
        "柱(メートル単位).rft",
        "Metric Generic Model.rft",
        "Generic Model.rft",
        "一般モデル(メートル単位).rft",
    };

    private static readonly string[] ColumnTemplateCandidatesJa =
    {
        "柱(メートル単位).rft",
        "一般モデル(メートル単位).rft",
        "Metric Column.rft",
        "Column.rft",
        "Metric Generic Model.rft",
        "Generic Model.rft",
    };

    private static readonly string[] GenericModelTemplateCandidatesEn =
    {
        "Metric Generic Model.rft",
        "Generic Model.rft",
        "一般モデル(メートル単位).rft",
    };

    private static readonly string[] GenericModelTemplateCandidatesJa =
    {
        "一般モデル(メートル単位).rft",
        "Metric Generic Model.rft",
        "Generic Model.rft",
    };

    private static readonly string[] EnglishPreferredSubdirectories =
    {
        string.Empty,
        "English",
        "US Metric",
        "Metric",
        "Japanese",
        "Japan",
        "Generic",
    };

    private static readonly string[] JapanesePreferredSubdirectories =
    {
        string.Empty,
        "Japanese",
        "Japan",
        "English",
        "US Metric",
        "Metric",
        "Generic",
    };

    /// <summary>Returns ordered candidate <c>.rft</c> filenames for a Starter Kit family spec.</summary>
    public static IReadOnlyList<string> GetCandidateTemplateFileNames(FamilyGeometrySpec familySpec) =>
        GetCandidateTemplateFileNames(familySpec, preferJapanese: false);

    /// <summary>Returns ordered candidate <c>.rft</c> filenames for a Starter Kit family spec with optional Japanese preference.</summary>
    public static IReadOnlyList<string> GetCandidateTemplateFileNames(FamilyGeometrySpec familySpec, bool preferJapanese)
    {
        if (familySpec is null)
        {
            throw new ArgumentNullException(nameof(familySpec));
        }

        return GetCandidateTemplateFileNames(familySpec.Category, familySpec.SeedKind, preferJapanese);
    }

    /// <summary>Returns ordered candidate <c>.rft</c> filenames for a Revit BuiltInCategory name and seed kind.</summary>
    public static IReadOnlyList<string> GetCandidateTemplateFileNames(string category, string seedKind) =>
        GetCandidateTemplateFileNames(category, seedKind, preferJapanese: false);

    /// <summary>Returns ordered candidate <c>.rft</c> filenames for a Revit BuiltInCategory name and seed kind with optional Japanese preference.</summary>
    public static IReadOnlyList<string> GetCandidateTemplateFileNames(string category, string seedKind, bool preferJapanese)
    {
        if (string.Equals(seedKind, FamilyGeometrySpec.SeedWallHostedDoor, StringComparison.Ordinal) ||
            string.Equals(category, "OST_Doors", StringComparison.Ordinal))
        {
            return Array.AsReadOnly(preferJapanese ? DoorTemplateCandidatesJa : DoorTemplateCandidatesEn);
        }

        if (string.Equals(category, "OST_SpecialityEquipment", StringComparison.Ordinal))
        {
            return Array.AsReadOnly(preferJapanese ? SpecialtyEquipmentTemplateCandidatesJa : SpecialtyEquipmentTemplateCandidatesEn);
        }

        if (string.Equals(category, "OST_MechanicalEquipment", StringComparison.Ordinal))
        {
            return Array.AsReadOnly(preferJapanese ? MechanicalEquipmentTemplateCandidatesJa : MechanicalEquipmentTemplateCandidatesEn);
        }

        if (string.Equals(category, "OST_Columns", StringComparison.Ordinal))
        {
            return Array.AsReadOnly(preferJapanese ? ColumnTemplateCandidatesJa : ColumnTemplateCandidatesEn);
        }

        return Array.AsReadOnly(preferJapanese ? GenericModelTemplateCandidatesJa : GenericModelTemplateCandidatesEn);
    }

    /// <summary>
    /// Resolves the on-disk <c>.rft</c> seed template path for <paramref name="familySpec"/> by checking
    /// optional per-ID / per-category overrides first, then scanning <paramref name="seedTemplatesDirectory"/>
    /// (and standard metric locale subdirectories when a Revit <c>Family Templates</c> root is passed,
    /// strictly skipping Imperial directories such as <c>English_I</c> or <c>US Imperial</c>).
    /// </summary>
    public static string ResolveSeedTemplatePath(
        FamilyGeometrySpec familySpec,
        string seedTemplatesDirectory,
        IReadOnlyDictionary<string, string>? customSeedPaths = null,
        bool preferJapanese = false)
    {
        if (familySpec is null)
        {
            throw new ArgumentNullException(nameof(familySpec));
        }

        if (string.IsNullOrWhiteSpace(seedTemplatesDirectory))
        {
            throw new ArgumentException("Seed templates directory is required.", nameof(seedTemplatesDirectory));
        }

        if (customSeedPaths != null)
        {
            if (customSeedPaths.TryGetValue(familySpec.Id, out string? byId) && !string.IsNullOrWhiteSpace(byId))
            {
                return VerifySeedExists(byId!, familySpec.Id);
            }

            if (customSeedPaths.TryGetValue(familySpec.Category, out string? byCategory) && !string.IsNullOrWhiteSpace(byCategory))
            {
                return VerifySeedExists(byCategory!, familySpec.Id);
            }
        }

        string rootDir = Path.GetFullPath(seedTemplatesDirectory.Trim());
        IReadOnlyList<string> candidateNames = GetCandidateTemplateFileNames(familySpec, preferJapanese);

        foreach (string searchDir in EnumerateCandidateSearchDirectories(rootDir, preferJapanese, includeRootEvenIfImperial: true))
        {
            string? match = ProbeDirectoryForCandidates(searchDir, candidateNames);
            if (match != null)
            {
                return match;
            }
        }

        throw new FileNotFoundException(
            $"Could not find a seed .rft template for '{familySpec.Id}' ({familySpec.Category}) in '{seedTemplatesDirectory}'. Tried: {string.Join(", ", candidateNames)}.");
    }

    /// <summary>
    /// Resolves a metric family templates directory containing both Door and Generic Model <c>.rft</c>
    /// seeds across one or more candidate roots (such as Revit's <c>Application.FamilyTemplatePath</c> and
    /// <c>ProgramData\Autodesk\RVT &lt;year&gt;\Family Templates</c>), strictly excluding Imperial folders
    /// (<c>English_I</c>, <c>US Imperial</c>, <c>*Imperial*</c>).
    /// </summary>
    public static string? TryResolveMetricFamilyTemplatesDirectory(
        IEnumerable<string?> candidateDirectories,
        bool preferJapanese = false)
    {
        if (candidateDirectories is null)
        {
            return null;
        }

        IReadOnlyList<string> doorCandidates = GetCandidateTemplateFileNames("OST_Doors", FamilyGeometrySpec.SeedWallHostedDoor, preferJapanese);
        IReadOnlyList<string> genericCandidates = GetCandidateTemplateFileNames("OST_GenericModel", FamilyGeometrySpec.SeedProcedural, preferJapanese);

        HashSet<string> visited = new(StringComparer.OrdinalIgnoreCase);
        foreach (string? rawCandidate in candidateDirectories)
        {
            if (string.IsNullOrWhiteSpace(rawCandidate))
            {
                continue;
            }

            string fullCandidate;
            try
            {
                fullCandidate = Path.GetFullPath(rawCandidate!.Trim());
            }
            catch (Exception)
            {
                continue;
            }

            if (!Directory.Exists(fullCandidate))
            {
                continue;
            }

            foreach (string searchDir in EnumerateCandidateSearchDirectories(fullCandidate, preferJapanese, includeRootEvenIfImperial: false))
            {
                if (!visited.Add(searchDir))
                {
                    continue;
                }

                if (ContainsRequiredMetricFamilySeeds(searchDir, doorCandidates, genericCandidates))
                {
                    return searchDir;
                }
            }
        }

        return null;
    }

    private static bool ContainsRequiredMetricFamilySeeds(
        string directory,
        IReadOnlyList<string> doorCandidates,
        IReadOnlyList<string> genericCandidates)
    {
        if (IsImperialDirectoryPath(directory))
        {
            return false;
        }

        string? doorSeed = ProbeDirectoryForCandidates(directory, doorCandidates);
        string? genericSeed = ProbeDirectoryForCandidates(directory, genericCandidates);
        return doorSeed != null && genericSeed != null;
    }

    private static string? ProbeDirectoryForCandidates(string directory, IReadOnlyList<string> candidateNames)
    {
        foreach (string fileName in candidateNames)
        {
            string candidate = Path.Combine(directory, fileName);
            if (File.Exists(candidate))
            {
                return Path.GetFullPath(candidate);
            }
        }

        return null;
    }

    private static IEnumerable<string> EnumerateCandidateSearchDirectories(
        string rootDir,
        bool preferJapanese,
        bool includeRootEvenIfImperial)
    {
        HashSet<string> yielded = new(StringComparer.OrdinalIgnoreCase);
        string[] preferredSubdirs = preferJapanese
            ? JapanesePreferredSubdirectories
            : EnglishPreferredSubdirectories;

        foreach (string subdir in preferredSubdirs)
        {
            string searchDir = string.IsNullOrEmpty(subdir) ? rootDir : Path.Combine(rootDir, subdir);
            if (!Directory.Exists(searchDir))
            {
                continue;
            }

            if (string.IsNullOrEmpty(subdir) && !includeRootEvenIfImperial && IsImperialDirectoryPath(searchDir))
            {
                continue;
            }

            if (yielded.Add(searchDir))
            {
                yield return searchDir;
            }
        }

        foreach (string nestedDir in EnumerateNonImperialSubdirectories(rootDir, MaxRecursiveSearchDepth))
        {
            if (yielded.Add(nestedDir))
            {
                yield return nestedDir;
            }
        }
    }

    private static IEnumerable<string> EnumerateNonImperialSubdirectories(string rootDir, int maxDepth)
    {
        if (!Directory.Exists(rootDir))
        {
            yield break;
        }

        Queue<(string Path, int Depth)> queue = new();
        queue.Enqueue((rootDir, 0));

        while (queue.Count > 0)
        {
            (string current, int depth) = queue.Dequeue();
            if (depth >= maxDepth)
            {
                continue;
            }

            string[] children;
            try
            {
                children = Directory.GetDirectories(current);
            }
            catch (Exception)
            {
                continue;
            }

            Array.Sort(children, StringComparer.OrdinalIgnoreCase);
            foreach (string child in children)
            {
                string dirName = Path.GetFileName(child);
                if (StarterKitProjectTemplateResolver.IsImperialTemplateDirectoryName(dirName))
                {
                    continue;
                }

                yield return child;
                queue.Enqueue((child, depth + 1));
            }
        }
    }

    internal static bool IsImperialDirectoryPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        string[] segments = path.Trim().Split(
            new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
            StringSplitOptions.RemoveEmptyEntries);

        foreach (string segment in segments)
        {
            if (StarterKitProjectTemplateResolver.IsImperialTemplateDirectoryName(segment))
            {
                return true;
            }
        }

        return false;
    }

    private static string VerifySeedExists(string path, string familyId)
    {
        string full = Path.GetFullPath(path);
        if (!File.Exists(full))
        {
            throw new FileNotFoundException($"Configured seed .rft for '{familyId}' was not found at '{full}'.", full);
        }

        return full;
    }
}
