using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using RevitGeoSuite.FloorPlanExport.Core.Federation;
using RevitGeoSuite.FloorPlanExport.Core.GisTools;
using RevitGeoSuite.FloorPlanExport.Core.Models;

namespace RevitGeoSuite.FloorPlanExport.Core.Standards;

/// <summary>Evaluation mode for the Kanizu readiness checklist.</summary>
public enum ReadinessMode
{
    Project,
    Template,
}

/// <summary>Status of one readiness checklist item or group.</summary>
public enum ReadinessCheckStatus
{
    Pass,
    Warn,
    Fail,
    NotApplicable,
}

/// <summary>Which automated action can remediate a readiness item.</summary>
public enum ReadinessActionKind
{
    None,
    PrepareTemplate,
    SetupModel,
    FixFloorTypes,
}

/// <summary>Shared-parameter GUID and type/instance binding metadata read from an .rfa family parameter.</summary>
public sealed class FamilyParameterBindingInfo
{
    public FamilyParameterBindingInfo(string name, bool isShared, Guid? guid, bool isInstance)
    {
        Name = name ?? string.Empty;
        IsShared = isShared;
        Guid = guid;
        IsInstance = isInstance;
    }

    public string Name { get; }

    public bool IsShared { get; }

    public Guid? Guid { get; }

    public bool IsInstance { get; }
}

/// <summary>A loaded family type (in a model/template) or an external .rfa family type inspected against standards/families.json and door rules.</summary>
public sealed class LoadedFamilyCheckInfo
{
    public LoadedFamilyCheckInfo(
        long elementId,
        string familyName,
        string typeName,
        string categoryName,
        string? gisKind = null,
        string? gisCategory = null,
        string? gisDoor = null,
        string? gisAccessCon = null,
        bool hasGisKindParameter = false,
        bool hasGisDoorParameter = false,
        bool hasGisAccessConParameter = false,
        IReadOnlyDictionary<string, string>? typeParameters = null,
        IEnumerable<long>? instanceIds = null,
        string? sourcePath = null,
        IReadOnlyDictionary<string, FamilyParameterBindingInfo>? parameterBindings = null,
        string? gisOpeningCategory = null,
        string? gisFixtureType = null,
        bool hasGisOpeningCategoryParameter = false,
        bool hasGisFixtureTypeParameter = false)
    {
        ElementId = elementId;
        FamilyName = familyName ?? string.Empty;
        TypeName = typeName ?? string.Empty;
        CategoryName = categoryName ?? string.Empty;
        GisKind = gisKind ?? string.Empty;
        GisCategory = gisCategory ?? string.Empty;
        GisDoor = gisDoor ?? string.Empty;
        GisAccessCon = gisAccessCon ?? string.Empty;
        GisOpeningCategory = gisOpeningCategory ?? string.Empty;
        GisFixtureType = gisFixtureType ?? string.Empty;
        HasGisKindParameter = hasGisKindParameter;
        HasGisDoorParameter = hasGisDoorParameter;
        HasGisAccessConParameter = hasGisAccessConParameter;
        HasGisOpeningCategoryParameter = hasGisOpeningCategoryParameter;
        HasGisFixtureTypeParameter = hasGisFixtureTypeParameter;
        TypeParameters = typeParameters ?? new Dictionary<string, string>(StringComparer.Ordinal);
        InstanceIds = (instanceIds ?? Array.Empty<long>()).ToList();
        SourcePath = sourcePath ?? string.Empty;
        ParameterBindings = parameterBindings ?? new Dictionary<string, FamilyParameterBindingInfo>(StringComparer.Ordinal);
    }

    public long ElementId { get; }

    public string FamilyName { get; }

    public string TypeName { get; }

    public string CategoryName { get; }

    public string GisKind { get; }

    public string GisCategory { get; }

    public string GisDoor { get; }

    public string GisAccessCon { get; }

    public string GisOpeningCategory { get; }

    public string GisFixtureType { get; }

    public bool HasGisKindParameter { get; }

    public bool HasGisDoorParameter { get; }

    public bool HasGisAccessConParameter { get; }

    public bool HasGisOpeningCategoryParameter { get; }

    public bool HasGisFixtureTypeParameter { get; }

    public IReadOnlyDictionary<string, string> TypeParameters { get; }

    public IReadOnlyList<long> InstanceIds { get; }

    public string SourcePath { get; }

    public IReadOnlyDictionary<string, FamilyParameterBindingInfo> ParameterBindings { get; }
}

/// <summary>Validation result for a single family or .rfa file.</summary>
public sealed class FamilyValidationItem
{
    public FamilyValidationItem(
        string familyName,
        string category,
        ReadinessCheckStatus status,
        string detail,
        string filePath = "",
        IEnumerable<long>? elementIds = null)
    {
        FamilyName = familyName ?? string.Empty;
        Category = category ?? string.Empty;
        Status = status;
        Detail = detail ?? string.Empty;
        FilePath = filePath ?? string.Empty;
        ElementIds = (elementIds ?? Array.Empty<long>()).ToList();
    }

    public string FamilyName { get; }

    public string Category { get; }

    public ReadinessCheckStatus Status { get; }

    public string Detail { get; }

    public string FilePath { get; }

    public IReadOnlyList<long> ElementIds { get; }
}

/// <summary>Result of scanning a folder of external .rfa files, including truncation metadata.</summary>
public sealed class RfaFolderValidationResult
{
    public RfaFolderValidationResult(
        IReadOnlyList<FamilyValidationItem> items,
        int totalFilesFound,
        int inspectedFileCount,
        bool truncated)
    {
        Items = items ?? throw new ArgumentNullException(nameof(items));
        TotalFilesFound = totalFilesFound;
        InspectedFileCount = inspectedFileCount;
        Truncated = truncated;
    }

    public IReadOnlyList<FamilyValidationItem> Items { get; }

    public int TotalFilesFound { get; }

    public int InspectedFileCount { get; }

    public bool Truncated { get; }
}

/// <summary>One linked Revit model inspected for stable ModelId and model-role readiness.</summary>
public sealed class LinkedModelReadinessInfo
{
    public LinkedModelReadinessInfo(string name, bool isLoaded, string? modelId = null, string? modelRole = null)
    {
        Name = name ?? string.Empty;
        IsLoaded = isLoaded;
        ModelId = modelId ?? string.Empty;
        ModelRole = modelRole ?? string.Empty;
    }

    public string Name { get; }

    public bool IsLoaded { get; }

    public string ModelId { get; }

    /// <summary>Raw <c>gis_model_role</c> read from the linked document's Project Information, or empty when unset.</summary>
    public string ModelRole { get; }
}

/// <summary>Pure-data snapshot of a Revit project or .rte template evaluated by <see cref="ProjectReadinessEvaluator"/>.</summary>
public sealed class ReadinessCheckSnapshot
{
    public string DocumentTitle { get; set; } = string.Empty;

    public string DocumentPath { get; set; } = string.Empty;

    public bool IsEmptyModel { get; set; }

    public string StandardVersionText { get; set; } = string.Empty;

    public IReadOnlyList<BoundParameterInfo> BoundParameters { get; set; } = Array.Empty<BoundParameterInfo>();

    public IReadOnlyList<FloorTypeInfo> FloorTypes { get; set; } = Array.Empty<FloorTypeInfo>();

    public IReadOnlyList<FloorInfo> Floors { get; set; } = Array.Empty<FloorInfo>();

    public IReadOnlyList<MaterialInfo> Materials { get; set; } = Array.Empty<MaterialInfo>();

    public IReadOnlyList<LevelInfo> Levels { get; set; } = Array.Empty<LevelInfo>();

    public IReadOnlyList<LoadedFamilyCheckInfo> LoadedFamilies { get; set; } = Array.Empty<LoadedFamilyCheckInfo>();

    public IReadOnlyList<QaScheduleInfo> Schedules { get; set; } = Array.Empty<QaScheduleInfo>();

    public IReadOnlyList<string> ViewTemplateNames { get; set; } = Array.Empty<string>();

    public IReadOnlyList<string> ExportPlanTemplateIssues { get; set; } = Array.Empty<string>();

    public int? ProjectCrsEpsgCode { get; set; }

    public string ProjectCrsName { get; set; } = string.Empty;

    public bool IsGeoreferenceVerified { get; set; }

    public string HostModelId { get; set; } = string.Empty;

    /// <summary>GeoProjectInfo.GisStationFolder baked into the document, or empty. Must be empty in Template mode.</summary>
    public string HostStationFolder { get; set; } = string.Empty;

    /// <summary>Number of levels carrying a non-empty <c>level_id</c>. Must be zero in Template mode (KZ-TPL-002).</summary>
    public int LevelsWithBakedInIdCount { get; set; }

    /// <summary>Element ids (first few) of levels carrying a non-empty <c>level_id</c>, for jumping to.</summary>
    public IReadOnlyList<long> LevelsWithBakedInIdSample { get; set; } = Array.Empty<long>();

    /// <summary>Number of placed elements carrying a baked-in <c>id</c> or <c>gis_key</c>. Must be zero in Template mode (KZ-TPL-002).</summary>
    public int ElementsWithBakedInIdCount { get; set; }

    /// <summary>Element ids (first few) of placed elements carrying baked-in <c>id</c>/<c>gis_key</c>.</summary>
    public IReadOnlyList<long> ElementsWithBakedInIdSample { get; set; } = Array.Empty<long>();

    /// <summary>
    /// Names of <c>ParameterFilterElement</c>s attached to the <c>GIS Export</c> template or any
    /// <c>GIS_*</c> export plan view with visibility set to <c>false</c>. Not including any
    /// <c>[KANIZU_FORMA_RO]</c> or showcase-prefix filters (reserved for future use). Any entry
    /// fails readiness (KZ-VIEW-004) because the export collects elements per view.
    /// </summary>
    public IReadOnlyList<string> ExportViewHideFilterNames { get; set; } = Array.Empty<string>();

    public IReadOnlyList<LinkedModelReadinessInfo> LinkedModels { get; set; } = Array.Empty<LinkedModelReadinessInfo>();

    /// <summary>Raw <c>gis_model_role</c> read from the active document's Project Information, or empty when unset.</summary>
    public string HostModelRole { get; set; } = string.Empty;

    /// <summary>Showcase elements detected inside the active model (evaluated by <c>KZ-ELEM-005</c>).</summary>
    public IReadOnlyList<ShowcaseElementFinding> ShowcaseElements { get; set; } = Array.Empty<ShowcaseElementFinding>();

    /// <summary>
    /// Optional full multi-model federation snapshot (host + linked Revit models + station folder).
    /// When populated in Project mode, <see cref="ProjectReadinessEvaluator"/> evaluates all
    /// <c>KZ-FED-001..009</c> rules via <see cref="FederationChecker"/> without duplicating rule IDs.
    /// </summary>
    public FederationCheckSnapshot? Federation { get; set; }

    /// <summary>Why <see cref="Federation"/> could not be collected; empty when it was or was not attempted.</summary>
    public string FederationUnavailableReason { get; set; } = string.Empty;

    public ReadinessMode SuggestedMode => SuggestMode(DocumentPath, DocumentTitle, IsEmptyModel);

    public static ReadinessMode SuggestMode(string? documentPath, string? documentTitle, bool isEmptyModel)
    {
        string path = (documentPath ?? string.Empty).Trim();
        string title = (documentTitle ?? string.Empty).Trim();
        if (path.EndsWith(".rte", StringComparison.OrdinalIgnoreCase)
            || title.EndsWith(".rte", StringComparison.OrdinalIgnoreCase))
        {
            return ReadinessMode.Template;
        }

        if (path.EndsWith(".rvt", StringComparison.OrdinalIgnoreCase)
            || title.EndsWith(".rvt", StringComparison.OrdinalIgnoreCase))
        {
            return ReadinessMode.Project;
        }

        return isEmptyModel ? ReadinessMode.Template : ReadinessMode.Project;
    }
}

public sealed class ReadinessCheckItem
{
    public ReadinessCheckItem(
        string id,
        string title,
        ReadinessCheckStatus status,
        string detail,
        ReadinessActionKind action = ReadinessActionKind.None,
        IEnumerable<long>? elementIds = null,
        string? titleJa = null,
        string? detailJa = null)
    {
        Id = id ?? throw new ArgumentNullException(nameof(id));
        Title = title ?? throw new ArgumentNullException(nameof(title));
        Status = status;
        Detail = detail ?? string.Empty;
        TitleJa = string.IsNullOrEmpty(titleJa) ? Title : titleJa!;
        DetailJa = string.IsNullOrEmpty(detailJa) ? Detail : detailJa!;
        Action = action;
        ElementIds = (elementIds ?? Array.Empty<long>()).ToList();
        RuleId = RuleCatalog.TryLookupByLegacyItemId(id, out RuleCatalogEntry rule)
            || RuleCatalog.TryLookup(id, out rule)
            ? rule.RuleId
            : throw new ArgumentException($"Readiness item '{id}' has no catalog rule.", nameof(id));
    }

    /// <summary>Legacy Phase 4B ItemId used by the UI (backward-compatible).</summary>
    public string Id { get; }

    public string ItemId => Id;

    /// <summary>Canonical stable <see cref="RuleCatalog"/> <c>KZ-*</c> id.</summary>
    public string RuleId { get; }

    public string Title { get; }

    public ReadinessCheckStatus Status { get; }

    public string Detail { get; }

    /// <summary>Japanese title, or <see cref="Title"/> when the check has no Japanese text.</summary>
    public string TitleJa { get; }

    /// <summary>Japanese detail, or <see cref="Detail"/> when the check has no Japanese text.</summary>
    public string DetailJa { get; }

    public ReadinessActionKind Action { get; }

    public IReadOnlyList<long> ElementIds { get; }
}

public sealed class ReadinessCheckGroup
{
    public ReadinessCheckGroup(string id, string title, IReadOnlyList<ReadinessCheckItem> items, string? titleJa = null)
    {
        Id = id ?? throw new ArgumentNullException(nameof(id));
        Title = title ?? throw new ArgumentNullException(nameof(title));
        TitleJa = string.IsNullOrEmpty(titleJa) ? Title : titleJa!;
        Items = items ?? throw new ArgumentNullException(nameof(items));
        PassCount = items.Count(item => item.Status == ReadinessCheckStatus.Pass);
        WarnCount = items.Count(item => item.Status == ReadinessCheckStatus.Warn);
        FailCount = items.Count(item => item.Status == ReadinessCheckStatus.Fail);
        NotApplicableCount = items.Count(item => item.Status == ReadinessCheckStatus.NotApplicable);
        Status = FailCount > 0
            ? ReadinessCheckStatus.Fail
            : WarnCount > 0
                ? ReadinessCheckStatus.Warn
                : PassCount > 0
                    ? ReadinessCheckStatus.Pass
                    : ReadinessCheckStatus.NotApplicable;
    }

    public string Id { get; }

    public string Title { get; }

    /// <summary>Japanese title, or <see cref="Title"/> when the group has no Japanese text.</summary>
    public string TitleJa { get; }

    public IReadOnlyList<ReadinessCheckItem> Items { get; }

    public ReadinessCheckStatus Status { get; }

    public int PassCount { get; }

    public int WarnCount { get; }

    public int FailCount { get; }

    public int NotApplicableCount { get; }
}

public sealed class ProjectReadinessReport
{
    private static readonly string[] MandatoryProjectItems =
    {
        "standard-version", "shared-parameters",
        "gis-materials", "standard-floor-types", "circulation-families", "door-families",
        "qa-schedule-floors", "qa-schedule-circulation", "qa-schedule-doors",
        "view-template-export-plan", "view-template-hide-filter",
        "project-crs", "model-ids", "level-metadata",
        ShowcaseReadinessEvaluator.FederationItemId,
        ShowcaseReadinessEvaluator.ElementsItemId,
    };

    public ProjectReadinessReport(
        ReadinessMode mode,
        ReadinessMode suggestedMode,
        IReadOnlyList<ReadinessCheckGroup> groups,
        TemplatePreparationPlan templatePlan,
        bool canSetupModel,
        bool canFixFloorTypes,
        FederationCheckReport? federationReport = null)
    {
        Mode = mode;
        SuggestedMode = suggestedMode;
        Groups = groups ?? throw new ArgumentNullException(nameof(groups));
        TemplatePlan = templatePlan ?? throw new ArgumentNullException(nameof(templatePlan));
        CanSetupModel = canSetupModel;
        CanFixFloorTypes = canFixFloorTypes;
        FederationReport = federationReport;

        List<ReadinessCheckItem> allItems = groups.SelectMany(group => group.Items).ToList();
        PassCount = allItems.Count(item => item.Status == ReadinessCheckStatus.Pass);
        WarnCount = allItems.Count(item => item.Status == ReadinessCheckStatus.Warn);
        FailCount = allItems.Count(item => item.Status == ReadinessCheckStatus.Fail);
        NotApplicableCount = allItems.Count(item => item.Status == ReadinessCheckStatus.NotApplicable);
        ApplicableCount = PassCount + WarnCount + FailCount;

        HashSet<string> completedIds = new(
            allItems.Where(item => item.Status != ReadinessCheckStatus.NotApplicable).Select(item => item.Id),
            StringComparer.Ordinal);
        HasRunMandatoryChecks = ApplicableCount > 0
            && (Mode != ReadinessMode.Project || MandatoryProjectItems.All(completedIds.Contains));
        IsReady = HasRunMandatoryChecks && FailCount == 0 && WarnCount == 0;
        int score = ApplicableCount == 0
            ? 0
            : (int)Math.Round((100.0 * PassCount) / ApplicableCount, MidpointRounding.AwayFromZero);
        ScorePercent = IsReady ? score : Math.Min(99, score);
        CanPrepareTemplate = canSetupModel || templatePlan.HasActionableSteps;
    }

    public ReadinessMode Mode { get; }

    public ReadinessMode SuggestedMode { get; }

    public IReadOnlyList<ReadinessCheckGroup> Groups { get; }

    public TemplatePreparationPlan TemplatePlan { get; }

    public int ApplicableCount { get; }

    public int PassCount { get; }

    public int WarnCount { get; }

    public int FailCount { get; }

    public int NotApplicableCount { get; }

    public int ScorePercent { get; }

    public bool HasRunMandatoryChecks { get; }

    public bool IsReady { get; }

    public bool CanPrepareTemplate { get; }

    public bool CanSetupModel { get; }

    public bool CanFixFloorTypes { get; }

    /// <summary>Optional full <see cref="FederationCheckReport"/> when evaluated with a <see cref="FederationCheckSnapshot"/>.</summary>
    public FederationCheckReport? FederationReport { get; }
}

/// <summary>
/// Validates loaded family types or external .rfa family definitions against <c>standards/families.json</c>
/// (elevator, escalator, moving_walkway, ticket_gate) and door opening parameters (<c>gis_door</c>, <c>gis_access_con</c>).
/// </summary>
public static class FamilyStandardValidator
{
    public const string DoorsCategory = "OST_Doors";
    public const string WindowsCategory = "OST_Windows";

    public static IReadOnlyList<string> CirculationCategories { get; } = new[]
    {
        "OST_GenericModel",
        "OST_SpecialityEquipment",
        "OST_MechanicalEquipment",
    };

    private static readonly string[] ValidatedCirculationParameters =
    {
        GisSharedParameters.GisKind,
        GisSharedParameters.GisCategory,
        GisSharedParameters.GisRestriction,
        GisSharedParameters.GisDirection,
        GisSharedParameters.GisLevelsServed,
        GisSharedParameters.GisFixtureType,
    };

    private static readonly string[] ValidatedDoorParameters =
    {
        GisSharedParameters.GisDoor,
        GisSharedParameters.GisAccessCon,
        GisSharedParameters.GisOpeningCategory,
    };

    private static readonly string[] ValidatedWindowParameters =
    {
        GisSharedParameters.GisOpeningCategory,
    };

    public static IReadOnlyList<FamilyValidationItem> ValidateFamilies(
        IEnumerable<LoadedFamilyCheckInfo> familyTypes,
        GisToolStandard? standard = null)
    {
        GisToolStandard effective = standard ?? GisToolStandard.LoadEmbedded();
        List<FamilyValidationItem> results = new();
        foreach (LoadedFamilyCheckInfo familyType in familyTypes ?? Array.Empty<LoadedFamilyCheckInfo>())
        {
            if (familyType is null)
            {
                continue;
            }

            if (string.Equals(familyType.CategoryName, DoorsCategory, StringComparison.OrdinalIgnoreCase))
            {
                results.Add(ValidateDoorFamily(familyType, effective));
                continue;
            }

            if (string.Equals(familyType.CategoryName, WindowsCategory, StringComparison.OrdinalIgnoreCase))
            {
                results.Add(ValidateWindowFamily(familyType, effective));
                continue;
            }

            if (CirculationCategories.Contains(familyType.CategoryName, StringComparer.OrdinalIgnoreCase)
                || effective.Families.KindOf(familyType.FamilyName) != null
                || !string.IsNullOrWhiteSpace(familyType.GisKind)
                || GisStandardDomains.HasValue(familyType.GisFixtureType)
                || familyType.ParameterBindings.ContainsKey(GisSharedParameters.GisKind)
                || familyType.ParameterBindings.ContainsKey(GisSharedParameters.GisFixtureType))
            {
                results.Add(ValidateCirculationFamily(familyType, effective));
            }
        }

        return results;
    }

    private static FamilyValidationItem ValidateDoorFamily(LoadedFamilyCheckInfo familyType, GisToolStandard standard)
    {
        string displayName = DisplayName(familyType);
        List<string> bindingErrors = CollectBindingErrors(
            familyType,
            ValidatedDoorParameters,
            standard);
        if (bindingErrors.Count > 0)
        {
            return new FamilyValidationItem(
                displayName,
                DoorsCategory,
                ReadinessCheckStatus.Fail,
                string.Join(" ", bindingErrors),
                familyType.SourcePath,
                familyType.InstanceIds);
        }

        List<string> domainErrors = CollectOpeningDomainErrors(familyType, includeDoorAndAccessCon: true);
        if (domainErrors.Count > 0)
        {
            return new FamilyValidationItem(
                displayName,
                DoorsCategory,
                ReadinessCheckStatus.Fail,
                string.Join(" ", domainErrors),
                familyType.SourcePath,
                familyType.InstanceIds);
        }

        bool isExternalRfa = !string.IsNullOrWhiteSpace(familyType.SourcePath);
        if (isExternalRfa)
        {
            bool bothEmbedded = familyType.HasGisDoorParameter && familyType.HasGisAccessConParameter;
            string detail = bothEmbedded
                ? "Door .rfa carries standard shared type parameters gis_door and gis_access_con."
                : "No conflicting embedded door parameters; project OST_Doors bindings supply gis_door and gis_access_con on load.";
            return new FamilyValidationItem(
                displayName,
                DoorsCategory,
                ReadinessCheckStatus.Pass,
                detail,
                familyType.SourcePath,
                familyType.InstanceIds);
        }

        List<string> missingParams = new();
        if (!familyType.HasGisDoorParameter)
        {
            missingParams.Add(GisSharedParameters.GisDoor);
        }

        if (!familyType.HasGisAccessConParameter)
        {
            missingParams.Add(GisSharedParameters.GisAccessCon);
        }

        if (missingParams.Count > 0)
        {
            return new FamilyValidationItem(
                displayName,
                DoorsCategory,
                ReadinessCheckStatus.Fail,
                $"Missing door type parameter(s): {string.Join(", ", missingParams)}.",
                familyType.SourcePath,
                familyType.InstanceIds);
        }

        return new FamilyValidationItem(
            displayName,
            DoorsCategory,
            ReadinessCheckStatus.Pass,
            "Door type carries gis_door and gis_access_con parameters.",
            familyType.SourcePath,
            familyType.InstanceIds);
    }

    private static FamilyValidationItem ValidateWindowFamily(LoadedFamilyCheckInfo familyType, GisToolStandard standard)
    {
        string displayName = DisplayName(familyType);
        List<string> bindingErrors = CollectBindingErrors(
            familyType,
            ValidatedWindowParameters,
            standard);
        if (bindingErrors.Count > 0)
        {
            return new FamilyValidationItem(
                displayName,
                WindowsCategory,
                ReadinessCheckStatus.Fail,
                string.Join(" ", bindingErrors),
                familyType.SourcePath,
                familyType.InstanceIds);
        }

        List<string> domainErrors = CollectOpeningDomainErrors(familyType, includeDoorAndAccessCon: false);
        if (domainErrors.Count > 0)
        {
            return new FamilyValidationItem(
                displayName,
                WindowsCategory,
                ReadinessCheckStatus.Fail,
                string.Join(" ", domainErrors),
                familyType.SourcePath,
                familyType.InstanceIds);
        }

        return new FamilyValidationItem(
            displayName,
            WindowsCategory,
            ReadinessCheckStatus.Pass,
            "No window opening parameter issues.",
            familyType.SourcePath,
            familyType.InstanceIds);
    }

    private static List<string> CollectOpeningDomainErrors(LoadedFamilyCheckInfo familyType, bool includeDoorAndAccessCon)
    {
        List<string> errors = new();
        if (includeDoorAndAccessCon)
        {
            string? doorError = GisStandardDomains.ValidateOptionalValue(GisSharedParameters.GisDoor, familyType.GisDoor);
            if (doorError != null)
            {
                errors.Add(doorError);
            }

            string? accessError = GisStandardDomains.ValidateOptionalValue(GisSharedParameters.GisAccessCon, familyType.GisAccessCon);
            if (accessError != null)
            {
                errors.Add(accessError);
            }
        }

        string? openingCategoryError = GisStandardDomains.ValidateOptionalValue(
            GisSharedParameters.GisOpeningCategory,
            familyType.GisOpeningCategory);
        if (openingCategoryError != null)
        {
            errors.Add(openingCategoryError);
        }

        return errors;
    }

    private static FamilyValidationItem ValidateCirculationFamily(LoadedFamilyCheckInfo familyType, GisToolStandard standard)
    {
        string displayName = DisplayName(familyType);
        List<string> bindingErrors = CollectBindingErrors(familyType, ValidatedCirculationParameters, standard);
        if (bindingErrors.Count > 0)
        {
            return new FamilyValidationItem(
                displayName,
                familyType.CategoryName,
                ReadinessCheckStatus.Fail,
                string.Join(" ", bindingErrors),
                familyType.SourcePath,
                familyType.InstanceIds);
        }

        string? fixtureTypeError = GisStandardDomains.ValidateOptionalValue(
            GisSharedParameters.GisFixtureType,
            familyType.GisFixtureType);
        if (fixtureTypeError != null)
        {
            return new FamilyValidationItem(
                displayName,
                familyType.CategoryName,
                ReadinessCheckStatus.Fail,
                fixtureTypeError,
                familyType.SourcePath,
                familyType.InstanceIds);
        }

        string kind = GisToolStandard.Normalize(familyType.GisKind).ToLowerInvariant();
        if (kind.Length > 0 && !GisAudit.GisKinds.Contains(kind))
        {
            return new FamilyValidationItem(
                displayName,
                familyType.CategoryName,
                ReadinessCheckStatus.Fail,
                $"Invalid gis_kind '{familyType.GisKind}'. Use one of: elevator, escalator, moving_walkway, ticket_gate.",
                familyType.SourcePath,
                familyType.InstanceIds);
        }

        StandardFamilyKind? listed = standard.Families.KindOf(familyType.FamilyName);
        if (listed != null)
        {
            if (kind.Length > 0 && !SameKind(kind, listed.Kind))
            {
                return new FamilyValidationItem(
                    displayName,
                    familyType.CategoryName,
                    ReadinessCheckStatus.Fail,
                    $"Standard {listed.Kind} family has mismatched gis_kind '{familyType.GisKind}'. Set gis_kind = {listed.Kind}.",
                    familyType.SourcePath,
                    familyType.InstanceIds);
            }

            List<string> missing = listed.RequiredTypeParameters
                .Where(param => param == GisSharedParameters.GisKind
                    ? kind.Length == 0
                    : !familyType.TypeParameters.TryGetValue(param, out string? value) || string.IsNullOrWhiteSpace(value))
                .ToList();
            if (missing.Count > 0)
            {
                return new FamilyValidationItem(
                    displayName,
                    familyType.CategoryName,
                    ReadinessCheckStatus.Warn,
                    $"Standard {listed.Kind} family is missing type parameter value(s): {string.Join(", ", missing)}.",
                    familyType.SourcePath,
                    familyType.InstanceIds);
            }

            return new FamilyValidationItem(
                displayName,
                familyType.CategoryName,
                ReadinessCheckStatus.Pass,
                $"Matches standard {listed.Kind} family with gis_kind = {listed.Kind}.",
                familyType.SourcePath,
                familyType.InstanceIds);
        }

        if (kind.Length > 0)
        {
            return new FamilyValidationItem(
                displayName,
                familyType.CategoryName,
                ReadinessCheckStatus.Warn,
                $"Carries gis_kind '{kind}', but '{familyType.FamilyName}' is not listed in standards/families.json.",
                familyType.SourcePath,
                familyType.InstanceIds);
        }

        if (standard.IsKnownCategory(familyType.GisCategory))
        {
            return new FamilyValidationItem(
                displayName,
                familyType.CategoryName,
                ReadinessCheckStatus.Pass,
                $"Mapped by gis_category '{familyType.GisCategory}'.",
                familyType.SourcePath,
                familyType.InstanceIds);
        }

        string? suggested = GisAudit.SuggestKind(familyType.FamilyName + " " + familyType.TypeName);
        if (suggested != null)
        {
            return new FamilyValidationItem(
                displayName,
                familyType.CategoryName,
                ReadinessCheckStatus.Warn,
                $"Looks like a {suggested} family but has no gis_kind and is not listed in standards/families.json.",
                familyType.SourcePath,
                familyType.InstanceIds);
        }

        return new FamilyValidationItem(
            displayName,
            familyType.CategoryName,
            ReadinessCheckStatus.Pass,
            "No circulation standard issues.",
            familyType.SourcePath,
            familyType.InstanceIds);
    }

    private static List<string> CollectBindingErrors(
        LoadedFamilyCheckInfo familyType,
        IEnumerable<string> parameterNames,
        GisToolStandard standard)
    {
        List<string> errors = new();
        if (familyType.ParameterBindings.Count == 0)
        {
            return errors;
        }

        foreach (string paramName in parameterNames)
        {
            if (!familyType.ParameterBindings.TryGetValue(paramName, out FamilyParameterBindingInfo? info))
            {
                continue;
            }

            GisParameterDefinition? expected = standard.Parameter(paramName);
            if (expected is null)
            {
                continue;
            }

            if (!info.IsShared)
            {
                errors.Add($"Parameter {paramName} is a non-shared family parameter; use the shipped shared parameter ({expected.Guid:D}).");
            }
            else if (info.Guid != expected.Guid)
            {
                string actualGuid = info.Guid.HasValue ? info.Guid.Value.ToString("D") : "(none)";
                errors.Add($"Parameter {paramName} has shared GUID {actualGuid}, expected {expected.Guid:D}.");
            }

            bool expectedInstance = expected.Binding == GisParameterBinding.Instance;
            if (info.IsInstance != expectedInstance)
            {
                string actualKind = info.IsInstance ? "instance" : "type";
                string expectedKind = expectedInstance ? "instance" : "type";
                errors.Add($"Parameter {paramName} is bound as an {actualKind} parameter; the standard requires a {expectedKind} parameter.");
            }
        }

        return errors;
    }

    private static bool SameKind(string a, string b) =>
        VerticalCirculation.TryMapGisKind(a, out string first)
        && VerticalCirculation.TryMapGisKind(b, out string second)
        && first == second;

    private static string DisplayName(LoadedFamilyCheckInfo familyType) =>
        string.IsNullOrWhiteSpace(familyType.TypeName) || string.Equals(familyType.FamilyName, familyType.TypeName, StringComparison.Ordinal)
            ? familyType.FamilyName
            : $"{familyType.FamilyName} : {familyType.TypeName}";
}

/// <summary>
/// Evaluates a Revit project or reusable .rte template against the Kanizu GIS standard, QA schedules,
/// export view template, family rules, and (in Project mode) CRS, ModelId, and level metadata.
/// </summary>
public static class ProjectReadinessEvaluator
{
    public const int JapanPlaneRectangularMinEpsg = 6669;
    public const int JapanPlaneRectangularMaxEpsg = 6687;

    public static ProjectReadinessReport Evaluate(
        ReadinessCheckSnapshot snapshot,
        ReadinessMode? modeOverride = null,
        GisToolStandard? standard = null)
    {
        if (snapshot is null)
        {
            throw new ArgumentNullException(nameof(snapshot));
        }

        GisToolStandard effective = standard ?? GisToolStandard.LoadEmbedded();
        ReadinessMode suggestedMode = snapshot.SuggestedMode;
        ReadinessMode mode = modeOverride ?? suggestedMode;

        ModelSnapshot modelSnapshot = new(
            snapshot.BoundParameters,
            snapshot.FloorTypes,
            snapshot.Floors,
            snapshot.Materials,
            snapshot.Levels,
            Array.Empty<FamilyTypeInfo>(),
            snapshot.StandardVersionText);
        SetupPlan setupPlan = SetupPlanner.Plan(modelSnapshot, effective);
        TemplatePreparationPlan templatePlan = TemplateStandardPlanner.Plan(
            snapshot.Schedules,
            snapshot.ViewTemplateNames,
            snapshot.ExportPlanTemplateIssues);

        IReadOnlyList<FloorTypeProposal> proposals = FloorTypeMatcher.Propose(modelSnapshot, effective);
        bool canFixFloorTypes = FloorTypeMatcher.WriteBlocker(modelSnapshot).Length == 0 && proposals.Count > 0;

        FederationCheckReport? federationReport = mode == ReadinessMode.Project && snapshot.Federation != null
            ? FederationChecker.Evaluate(snapshot.Federation)
            : null;

        List<ReadinessCheckGroup> groups = new()
        {
            EvaluateParametersGroup(modelSnapshot, effective),
            EvaluateFloorsAndMaterialsGroup(modelSnapshot, effective, proposals),
            EvaluateFamiliesGroup(snapshot, modelSnapshot, effective, mode),
            EvaluateTemplateHygieneGroup(snapshot, mode),
            EvaluateTemplateViewsGroup(templatePlan, snapshot),
            EvaluateProjectOnlyGroup(snapshot, mode, federationReport),
            EvaluateShowcaseIsolationGroup(snapshot, federationReport),
        };

        if (federationReport != null)
        {
            groups.Add(EvaluateFederationGroup(federationReport));
        }
        else if (mode == ReadinessMode.Project && !string.IsNullOrWhiteSpace(snapshot.FederationUnavailableReason))
        {
            groups.Add(new ReadinessCheckGroup(
                "federation",
                "Multi-building federation checks",
                new[]
                {
                    new ReadinessCheckItem(
                        FederationChecker.ItemLinkAndRoleHygiene,
                        "Federation checks could not run",
                        ReadinessCheckStatus.Warn,
                        $"The federation checks (KZ-FED-001..009) could not read this model and its links ({snapshot.FederationUnavailableReason}). Only the basic CRS, ModelId and level checks ran.",
                        titleJa: "フェデレーションチェックを実行できません",
                        detailJa: $"フェデレーションチェック（KZ-FED-001..009）でこのモデルとリンクを読み取れませんでした（{snapshot.FederationUnavailableReason}）。CRS、ModelId、レベルの基本チェックだけを実行しました。"),
                }, FederationTitleJa));
        }

        return new ProjectReadinessReport(
            mode,
            suggestedMode,
            groups,
            templatePlan,
            canSetupModel: !setupPlan.IsEmpty,
            canFixFloorTypes: canFixFloorTypes,
            federationReport: federationReport);
    }

    private const string FederationTitleJa = "複数建物のフェデレーションチェック";
    private const string TemplateHygieneTitleJa = "テンプレートに識別情報がないこと";
    private const string ProjectSetupTitleJa = "プロジェクトのジオリファレンス、Model ID、レベル";

    public static bool IsJapanPlaneRectangularEpsg(int? epsgCode) =>
        epsgCode.HasValue
        && epsgCode.Value >= JapanPlaneRectangularMinEpsg
        && epsgCode.Value <= JapanPlaneRectangularMaxEpsg;

    private static ReadinessCheckGroup EvaluateParametersGroup(ModelSnapshot snapshot, GisToolStandard standard)
    {
        List<ReadinessCheckItem> items = new();

        string versionText = (snapshot.StandardVersion ?? string.Empty).Trim();
        if (versionText.Length == 0)
        {
            items.Add(new ReadinessCheckItem(
                "standard-version",
                "Kanizu GIS standard version",
                ReadinessCheckStatus.Fail,
                $"gis_standard_version is not stamped. Run Prepare Template or Set up model to apply v{standard.Version}.",
                ReadinessActionKind.PrepareTemplate,
                titleJa: "Kanizu GIS 標準バージョン",
                detailJa: $"gis_standard_version が記録されていません。「テンプレートを準備」か「モデルの設定」を実行して v{standard.Version} を適用してください。"));
        }
        else if (!int.TryParse(versionText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
        {
            items.Add(new ReadinessCheckItem(
                "standard-version",
                "Kanizu GIS standard version",
                ReadinessCheckStatus.Fail,
                $"gis_standard_version '{versionText}' is not a valid version number.",
                ReadinessActionKind.SetupModel,
                titleJa: "Kanizu GIS 標準バージョン",
                detailJa: $"gis_standard_version '{versionText}' は有効なバージョン番号ではありません。"));
        }
        else if (parsed < GisStandard.OldestSupportedVersion)
        {
            items.Add(new ReadinessCheckItem(
                "standard-version",
                "Kanizu GIS standard version",
                ReadinessCheckStatus.Fail,
                $"Model is on standard v{parsed}, below oldest supported v{GisStandard.OldestSupportedVersion}. Run Set up model.",
                ReadinessActionKind.SetupModel,
                titleJa: "Kanizu GIS 標準バージョン",
                detailJa: $"モデルは標準 v{parsed} で、対応する最も古い v{GisStandard.OldestSupportedVersion} より前です。「モデルの設定」を実行してください。"));
        }
        else if (parsed < standard.Version)
        {
            items.Add(new ReadinessCheckItem(
                "standard-version",
                "Kanizu GIS standard version",
                ReadinessCheckStatus.Warn,
                $"Model is on standard v{parsed}; v{standard.Version} is available. Run Set up model.",
                ReadinessActionKind.SetupModel,
                titleJa: "Kanizu GIS 標準バージョン",
                detailJa: $"モデルは標準 v{parsed} です。v{standard.Version} を適用できます。「モデルの設定」を実行してください。"));
        }
        else if (parsed > standard.Version)
        {
            items.Add(new ReadinessCheckItem(
                "standard-version",
                "Kanizu GIS standard version",
                ReadinessCheckStatus.Warn,
                $"Model is on standard v{parsed}, newer than this Kanizu Revit (v{standard.Version}).",
                titleJa: "Kanizu GIS 標準バージョン",
                detailJa: $"モデルは標準 v{parsed} で、この Kanizu Revit（v{standard.Version}）より新しいバージョンです。"));
        }
        else
        {
            items.Add(new ReadinessCheckItem(
                "standard-version",
                "Kanizu GIS standard version",
                ReadinessCheckStatus.Pass,
                $"Stamped at current Kanizu GIS standard v{standard.Version}.",
                titleJa: "Kanizu GIS 標準バージョン",
                detailJa: $"現在の Kanizu GIS 標準 v{standard.Version} が記録されています。"));
        }

        List<string> missingParams = new();
        List<string> wrongGuidGisParams = new();
        List<string> wrongBindingParams = new();
        List<string> missingCategoryParams = new();
        List<string> legacyGuidParams = new();

        foreach (GisParameterDefinition def in standard.Parameters)
        {
            if (!snapshot.BoundParameters.TryGetValue(def.Name, out BoundParameterInfo? bound))
            {
                missingParams.Add(def.Name);
                continue;
            }

            if (bound.Binding != def.Binding)
            {
                wrongBindingParams.Add(def.Name);
            }

            if (bound.Guid != def.Guid)
            {
                if (GisStandardCheck.LegacyParameterNames.Contains(def.Name))
                {
                    legacyGuidParams.Add(def.Name);
                }
                else
                {
                    wrongGuidGisParams.Add(def.Name);
                }
            }

            if (def.Categories.Except(bound.Categories, StringComparer.Ordinal).Any())
            {
                missingCategoryParams.Add(def.Name);
            }
        }

        if (wrongGuidGisParams.Count > 0 || wrongBindingParams.Count > 0)
        {
            List<string> parts = new();
            List<string> partsJa = new();
            if (wrongGuidGisParams.Count > 0)
            {
                parts.Add($"non-standard GUID on {string.Join(", ", wrongGuidGisParams)}");
                partsJa.Add($"{string.Join("、", wrongGuidGisParams)} の GUID が標準と異なります");
            }

            if (wrongBindingParams.Count > 0)
            {
                parts.Add($"wrong type/instance binding on {string.Join(", ", wrongBindingParams)}");
                partsJa.Add($"{string.Join("、", wrongBindingParams)} のタイプ／インスタンスのバインドが違います");
            }

            items.Add(new ReadinessCheckItem(
                "shared-parameters",
                $"Shared parameters ({standard.Parameters.Count} frozen GUIDs)",
                ReadinessCheckStatus.Fail,
                $"Parameter conflict: {string.Join("; ", parts)}. Remove conflicting definitions and run Set up model.",
                titleJa: $"共有パラメータ（固定 GUID {standard.Parameters.Count} 個）",
                detailJa: $"パラメータが競合しています。{string.Join("。", partsJa)}。競合する定義を削除して「モデルの設定」を実行してください。"));
        }
        else if (missingParams.Count > 0 || missingCategoryParams.Count > 0)
        {
            List<string> parts = new();
            List<string> partsJa = new();
            if (missingParams.Count > 0)
            {
                parts.Add($"{missingParams.Count} missing ({DescribeList(missingParams)})");
                partsJa.Add($"共有パラメータが {missingParams.Count} 個ありません（{DescribeListJa(missingParams)}）");
            }

            if (missingCategoryParams.Count > 0)
            {
                parts.Add($"{missingCategoryParams.Count} missing categories ({DescribeList(missingCategoryParams)})");
                partsJa.Add($"{missingCategoryParams.Count} 個のパラメータでカテゴリが足りません（{DescribeListJa(missingCategoryParams)}）");
            }

            items.Add(new ReadinessCheckItem(
                "shared-parameters",
                $"Shared parameters ({standard.Parameters.Count} frozen GUIDs)",
                ReadinessCheckStatus.Fail,
                $"{string.Join("; ", parts)}. Run Prepare Template or Set up model.",
                ReadinessActionKind.PrepareTemplate,
                titleJa: $"共有パラメータ（固定 GUID {standard.Parameters.Count} 個）",
                detailJa: $"{string.Join("。", partsJa)}。「テンプレートを準備」か「モデルの設定」を実行してください。"));
        }
        else if (legacyGuidParams.Count > 0)
        {
            items.Add(new ReadinessCheckItem(
                "shared-parameters",
                $"Shared parameters ({standard.Parameters.Count} frozen GUIDs)",
                ReadinessCheckStatus.Warn,
                $"All {standard.Parameters.Count} parameters are bound, but {string.Join(", ", legacyGuidParams)} keep legacy GUIDs from an older setup.",
                titleJa: $"共有パラメータ（固定 GUID {standard.Parameters.Count} 個）",
                detailJa: $"{standard.Parameters.Count} 個のパラメータはすべてバインドされていますが、{string.Join("、", legacyGuidParams)} は以前の設定の古い GUID のままです。"));
        }
        else
        {
            items.Add(new ReadinessCheckItem(
                "shared-parameters",
                $"Shared parameters ({standard.Parameters.Count} frozen GUIDs)",
                ReadinessCheckStatus.Pass,
                $"All {standard.Parameters.Count} shared parameters match the shipped GUIDs, bindings, and categories.",
                titleJa: $"共有パラメータ（固定 GUID {standard.Parameters.Count} 個）",
                detailJa: $"{standard.Parameters.Count} 個の共有パラメータがすべて標準の GUID、バインド、カテゴリと一致しています。"));
        }

        return new ReadinessCheckGroup("parameters", "Shared parameters & standard", items, "共有パラメータと標準");
    }

    private static ReadinessCheckGroup EvaluateFloorsAndMaterialsGroup(
        ModelSnapshot snapshot,
        GisToolStandard standard,
        IReadOnlyList<FloorTypeProposal> proposals)
    {
        List<ReadinessCheckItem> items = new();

        int missingMaterials = 0;
        int driftedMaterials = 0;
        foreach (StandardMaterial material in standard.Materials)
        {
            string expectedHex = material.FillHex.ToUpperInvariant();
            if (!snapshot.Materials.TryGetValue(material.Name, out MaterialInfo? existing))
            {
                missingMaterials++;
            }
            else if (!string.Equals(existing.Color, expectedHex, StringComparison.OrdinalIgnoreCase))
            {
                driftedMaterials++;
            }
        }

        if (missingMaterials > 0)
        {
            items.Add(new ReadinessCheckItem(
                "gis-materials",
                $"GIS materials ({standard.Materials.Count} theme colors)",
                ReadinessCheckStatus.Fail,
                $"{missingMaterials} GIS_* material(s) missing" + (driftedMaterials > 0 ? $" and {driftedMaterials} with drifted color." : "."),
                ReadinessActionKind.PrepareTemplate,
                titleJa: $"GIS マテリアル（テーマ色 {standard.Materials.Count} 色）",
                detailJa: $"GIS_* マテリアルが {missingMaterials} 個ありません" + (driftedMaterials > 0 ? $"。{driftedMaterials} 個は色がテーマ色と異なります。" : "。")));
        }
        else if (driftedMaterials > 0)
        {
            items.Add(new ReadinessCheckItem(
                "gis-materials",
                $"GIS materials ({standard.Materials.Count} theme colors)",
                ReadinessCheckStatus.Warn,
                $"{driftedMaterials} GIS_* material(s) differ from the Kanizu theme color.",
                ReadinessActionKind.SetupModel,
                titleJa: $"GIS マテリアル（テーマ色 {standard.Materials.Count} 色）",
                detailJa: $"{driftedMaterials} 個の GIS_* マテリアルの色が Kanizu のテーマ色と異なります。"));
        }
        else
        {
            items.Add(new ReadinessCheckItem(
                "gis-materials",
                $"GIS materials ({standard.Materials.Count} theme colors)",
                ReadinessCheckStatus.Pass,
                $"All {standard.Materials.Count} GIS_* materials match the Kanizu theme colors.",
                titleJa: $"GIS マテリアル（テーマ色 {standard.Materials.Count} 色）",
                detailJa: $"{standard.Materials.Count} 個の GIS_* マテリアルがすべて Kanizu のテーマ色と一致しています。"));
        }

        List<string> missingFloorTypes = new();
        List<string> driftedFloorTypes = new();
        foreach (StandardFloorType floorType in standard.FloorTypes)
        {
            FloorTypeInfo? existing = snapshot.FloorTypeByName(floorType.Name);
            if (existing is null)
            {
                missingFloorTypes.Add(floorType.Name);
            }
            else if (SetupPlanner.StandardTypeChanges(existing, floorType).Count > 0)
            {
                driftedFloorTypes.Add(floorType.Name);
            }
        }

        if (missingFloorTypes.Count > 0)
        {
            items.Add(new ReadinessCheckItem(
                "standard-floor-types",
                $"Standard floor types ({standard.FloorTypes.Count})",
                ReadinessCheckStatus.Fail,
                $"{missingFloorTypes.Count} standard floor type(s) missing ({DescribeList(missingFloorTypes)})" +
                (driftedFloorTypes.Count > 0 ? $"; {driftedFloorTypes.Count} differ from standard." : "."),
                ReadinessActionKind.PrepareTemplate,
                titleJa: $"標準の床タイプ（{standard.FloorTypes.Count} 種類）",
                detailJa: $"標準の床タイプが {missingFloorTypes.Count} 個ありません（{DescribeListJa(missingFloorTypes)}）" + (driftedFloorTypes.Count > 0 ? $"。{driftedFloorTypes.Count} 個は標準と異なります。" : "。")));
        }
        else if (driftedFloorTypes.Count > 0)
        {
            items.Add(new ReadinessCheckItem(
                "standard-floor-types",
                $"Standard floor types ({standard.FloorTypes.Count})",
                ReadinessCheckStatus.Fail,
                $"{driftedFloorTypes.Count} standard floor type(s) differ from standard gis_category/gis_restriction/material ({DescribeList(driftedFloorTypes)}).",
                ReadinessActionKind.SetupModel,
                titleJa: $"標準の床タイプ（{standard.FloorTypes.Count} 種類）",
                detailJa: $"{driftedFloorTypes.Count} 個の標準の床タイプが gis_category、gis_restriction、マテリアルの標準と異なります（{DescribeListJa(driftedFloorTypes)}）。"));
        }
        else
        {
            items.Add(new ReadinessCheckItem(
                "standard-floor-types",
                $"Standard floor types ({standard.FloorTypes.Count})",
                ReadinessCheckStatus.Pass,
                $"All {standard.FloorTypes.Count} standard floor types are present and match their category, restriction, and material.",
                titleJa: $"標準の床タイプ（{standard.FloorTypes.Count} 種類）",
                detailJa: $"{standard.FloorTypes.Count} 個の標準の床タイプがすべてあり、カテゴリ、制限、マテリアルが一致しています。"));
        }

        List<FloorTypeInfo> untypedInUse = snapshot.FloorTypes
            .Where(type => type.FloorIds.Count > 0 && FloorTypeMatcher.NeedsFix(type, snapshot, standard))
            .ToList();
        if (untypedInUse.Count > 0)
        {
            items.Add(new ReadinessCheckItem(
                "untyped-floor-types",
                "In-use floor type categories",
                ReadinessCheckStatus.Warn,
                $"{untypedInUse.Count} in-use floor type(s) need gis_category ({DescribeList(untypedInUse.Select(t => t.Name).ToList())}).",
                proposals.Count > 0 ? ReadinessActionKind.FixFloorTypes : ReadinessActionKind.None,
                untypedInUse.SelectMany(type => type.FloorIds),
                titleJa: "使用中の床タイプのカテゴリ",
                detailJa: $"使用中の床タイプ {untypedInUse.Count} 個に gis_category が必要です（{DescribeListJa(untypedInUse.Select(t => t.Name).ToList())}）。"));
        }
        else
        {
            items.Add(new ReadinessCheckItem(
                "untyped-floor-types",
                "In-use floor type categories",
                ReadinessCheckStatus.Pass,
                "All in-use floor types have a valid gis_category (or no floors placed yet).",
                titleJa: "使用中の床タイプのカテゴリ",
                detailJa: "使用中の床タイプはすべて有効な gis_category を持っています（または床がまだ配置されていません）。"));
        }

        return new ReadinessCheckGroup("floors-materials", "Floor types & GIS materials", items, "床タイプと GIS マテリアル");
    }

    private static ReadinessCheckGroup EvaluateFamiliesGroup(
        ReadinessCheckSnapshot snapshot,
        ModelSnapshot modelSnapshot,
        GisToolStandard standard,
        ReadinessMode mode)
    {
        List<ReadinessCheckItem> items = new();
        IReadOnlyList<FamilyValidationItem> validated = FamilyStandardValidator.ValidateFamilies(snapshot.LoadedFamilies, standard);

        List<FamilyValidationItem> circulation = validated
            .Where(item => !string.Equals(item.Category, FamilyStandardValidator.DoorsCategory, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(item.Category, FamilyStandardValidator.WindowsCategory, StringComparison.OrdinalIgnoreCase))
            .ToList();
        List<FamilyValidationItem> circulationFails = circulation.Where(item => item.Status == ReadinessCheckStatus.Fail).ToList();
        List<FamilyValidationItem> circulationWarns = circulation.Where(item => item.Status == ReadinessCheckStatus.Warn).ToList();

        if (circulationFails.Count > 0)
        {
            items.Add(new ReadinessCheckItem(
                "circulation-families",
                "Circulation families (families.json)",
                ReadinessCheckStatus.Fail,
                $"{circulationFails.Count} family type(s) have invalid or mismatched gis_kind / gis_fixture_type: {DescribeList(circulationFails.Select(f => f.FamilyName).ToList())}.",
                ReadinessActionKind.None,
                circulationFails.SelectMany(f => f.ElementIds),
                titleJa: "縦動線ファミリ（families.json）",
                detailJa: $"{circulationFails.Count} 個のファミリタイプの gis_kind / gis_fixture_type が無効か一致しません：{DescribeListJa(circulationFails.Select(f => f.FamilyName).ToList())}。"));
        }
        else if (circulationWarns.Count > 0)
        {
            items.Add(new ReadinessCheckItem(
                "circulation-families",
                "Circulation families (families.json)",
                ReadinessCheckStatus.Warn,
                $"{circulationWarns.Count} family type(s) need gis_kind or families.json review: {DescribeList(circulationWarns.Select(f => f.FamilyName).ToList())}.",
                ReadinessActionKind.None,
                circulationWarns.SelectMany(f => f.ElementIds),
                titleJa: "縦動線ファミリ（families.json）",
                detailJa: $"{circulationWarns.Count} 個のファミリタイプで gis_kind または families.json の確認が必要です：{DescribeListJa(circulationWarns.Select(f => f.FamilyName).ToList())}。"));
        }
        else
        {
            string detail = circulation.Count == 0
                ? "No non-conforming circulation families loaded (checked against elevator, escalator, moving_walkway, ticket_gate)."
                : $"{circulation.Count} loaded circulation family type(s) conform to standards/families.json.";
            string detailJa = circulation.Count == 0
                ? "標準に合わない縦動線ファミリはロードされていません（elevator、escalator、moving_walkway、ticket_gate と照合）。"
                : $"ロードされた縦動線ファミリタイプ {circulation.Count} 個が standards/families.json に合っています。";
            items.Add(new ReadinessCheckItem(
                "circulation-families",
                "Circulation families (families.json)",
                ReadinessCheckStatus.Pass,
                detail,
                titleJa: "縦動線ファミリ（families.json）",
                detailJa: detailJa));
        }

        List<FamilyValidationItem> doors = validated
            .Where(item => string.Equals(item.Category, FamilyStandardValidator.DoorsCategory, StringComparison.OrdinalIgnoreCase))
            .ToList();
        List<FamilyValidationItem> openingFails = validated
            .Where(item => (string.Equals(item.Category, FamilyStandardValidator.DoorsCategory, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(item.Category, FamilyStandardValidator.WindowsCategory, StringComparison.OrdinalIgnoreCase))
                && item.Status == ReadinessCheckStatus.Fail)
            .ToList();
        bool doorParamsBound =
            modelSnapshot.BoundParameters.TryGetValue(GisSharedParameters.GisDoor, out BoundParameterInfo? doorParam)
            && doorParam.Categories.Contains(FamilyStandardValidator.DoorsCategory)
            && modelSnapshot.BoundParameters.TryGetValue(GisSharedParameters.GisAccessCon, out BoundParameterInfo? accessParam)
            && accessParam.Categories.Contains(FamilyStandardValidator.DoorsCategory);

        if (!doorParamsBound)
        {
            items.Add(new ReadinessCheckItem(
                "door-families",
                "Door opening parameters (gis_door / gis_access_con)",
                ReadinessCheckStatus.Fail,
                "gis_door and/or gis_access_con are not bound to Doors. Run Prepare Template or Set up model.",
                ReadinessActionKind.PrepareTemplate,
                titleJa: "ドアの開口パラメータ（gis_door / gis_access_con）",
                detailJa: "gis_door または gis_access_con がドアにバインドされていません。「テンプレートを準備」か「モデルの設定」を実行してください。"));
        }
        else if (openingFails.Count > 0)
        {
            items.Add(new ReadinessCheckItem(
                "door-families",
                "Door opening parameters (gis_door / gis_access_con)",
                ReadinessCheckStatus.Fail,
                $"{openingFails.Count} loaded opening family type(s) failed opening parameter validation: {DescribeList(openingFails.Select(d => d.FamilyName).ToList())}.",
                ReadinessActionKind.None,
                openingFails.SelectMany(d => d.ElementIds),
                titleJa: "ドアの開口パラメータ（gis_door / gis_access_con）",
                detailJa: $"ロードされた開口ファミリタイプ {openingFails.Count} 個が開口パラメータの検証に通りませんでした：{DescribeListJa(openingFails.Select(d => d.FamilyName).ToList())}。"));
        }
        else
        {
            string detail = doors.Count == 0
                ? "gis_door and gis_access_con are bound to Doors (no door families loaded yet)."
                : $"All {doors.Count} loaded door family type(s) expose gis_door and gis_access_con.";
            string detailJa = doors.Count == 0
                ? "gis_door と gis_access_con はドアにバインドされています（ドアファミリはまだロードされていません）。"
                : $"ロードされたドアファミリタイプ {AllJa(doors.Count)}に gis_door と gis_access_con があります。";
            items.Add(new ReadinessCheckItem(
                "door-families",
                "Door opening parameters (gis_door / gis_access_con)",
                ReadinessCheckStatus.Pass,
                detail,
                titleJa: "ドアの開口パラメータ（gis_door / gis_access_con）",
                detailJa: detailJa));
        }

        if (mode == ReadinessMode.Project)
        {
            List<LoadedFamilyCheckInfo> placedDoors = snapshot.LoadedFamilies
                .Where(family => family != null
                    && string.Equals(family.CategoryName, FamilyStandardValidator.DoorsCategory, StringComparison.OrdinalIgnoreCase)
                    && family.InstanceIds.Count > 0)
                .ToList();
            List<LoadedFamilyCheckInfo> placedWindows = snapshot.LoadedFamilies
                .Where(family => family != null
                    && string.Equals(family.CategoryName, FamilyStandardValidator.WindowsCategory, StringComparison.OrdinalIgnoreCase)
                    && family.InstanceIds.Count > 0)
                .ToList();

            bool anyDoorHasValue = placedDoors.Any(door => GisStandardDomains.HasValue(door.GisDoor));
            List<LoadedFamilyCheckInfo> invalidOpenings = new();
            foreach (LoadedFamilyCheckInfo door in placedDoors)
            {
                bool invalidDoor = anyDoorHasValue && (!door.HasGisDoorParameter || !GisStandardDomains.IsValidDoorType(door.GisDoor));
                bool invalidAccess = GisStandardDomains.ValidateOptionalValue(GisSharedParameters.GisAccessCon, door.GisAccessCon) != null;
                bool invalidCategory = GisStandardDomains.ValidateOptionalValue(GisSharedParameters.GisOpeningCategory, door.GisOpeningCategory) != null;
                if (invalidDoor || invalidAccess || invalidCategory)
                {
                    invalidOpenings.Add(door);
                }
            }

            foreach (LoadedFamilyCheckInfo window in placedWindows)
            {
                if (GisStandardDomains.ValidateOptionalValue(GisSharedParameters.GisOpeningCategory, window.GisOpeningCategory) != null)
                {
                    invalidOpenings.Add(window);
                }
            }

            if (anyDoorHasValue || invalidOpenings.Count > 0)
            {
                bool passed = invalidOpenings.Count == 0;
                items.Add(new ReadinessCheckItem(
                    "door-values",
                    "Door gis_door values",
                    passed ? ReadinessCheckStatus.Pass : ReadinessCheckStatus.Fail,
                    passed
                        ? $"All {placedDoors.Count} placed door type(s) carry valid closed-domain opening values."
                        : $"{invalidOpenings.Count} placed opening type(s) have missing or out-of-domain gis_door / gis_access_con / gis_opening_category values: "
                            + DescribeList(invalidOpenings.Select(opening => $"{opening.FamilyName} / {opening.TypeName}").ToList()) + ".",
                    elementIds: invalidOpenings.SelectMany(opening => opening.InstanceIds),
                    titleJa: "ドアの gis_door の値",
                    detailJa: passed
                        ? $"配置されたドアタイプ {AllJa(placedDoors.Count)}に定義域内の開口値があります。"
                        : $"配置された開口タイプ {invalidOpenings.Count} 個で gis_door / gis_access_con / gis_opening_category の値がないか定義域外です："
                            + DescribeListJa(invalidOpenings.Select(opening => $"{opening.FamilyName} / {opening.TypeName}").ToList()) + "。"));
            }
        }

        return new ReadinessCheckGroup("families", "Families & .rfa standard", items, "ファミリと .rfa の標準");
    }

    private static ReadinessCheckGroup EvaluateTemplateHygieneGroup(ReadinessCheckSnapshot snapshot, ReadinessMode mode)
    {
        if (mode != ReadinessMode.Template)
        {
            return new ReadinessCheckGroup(
                "template-hygiene",
                "Template zero-identity hygiene",
                new[]
                {
                    new ReadinessCheckItem(
                        "template-identity",
                        "No baked-in project identity",
                        ReadinessCheckStatus.NotApplicable,
                        "Not applicable in Project mode — identities belong on a per-project .rvt.",
                        titleJa: "プロジェクトの識別情報が埋め込まれていないこと",
                        detailJa: "プロジェクトモードでは対象外です。識別情報はプロジェクトごとの .rvt に入れます。"),
                    new ReadinessCheckItem(
                        "template-element-ids",
                        "No baked-in element or level identity",
                        ReadinessCheckStatus.NotApplicable,
                        "Not applicable in Project mode — elements and levels carry per-project ids.",
                        titleJa: "要素とレベルの識別情報が埋め込まれていないこと",
                        detailJa: "プロジェクトモードでは対象外です。要素とレベルはプロジェクトごとの ID を持ちます。"),
                }, TemplateHygieneTitleJa);
        }

        List<ReadinessCheckItem> items = new();

        List<string> identityProblems = new();
        List<string> identityProblemsJa = new();
        if (!string.IsNullOrWhiteSpace(snapshot.HostModelId))
        {
            identityProblems.Add("GeoProjectInfo.ModelId is baked into the template");
            identityProblemsJa.Add("GeoProjectInfo.ModelId がテンプレートに埋め込まれています");
        }

        if (!string.IsNullOrWhiteSpace(snapshot.HostStationFolder))
        {
            identityProblems.Add("GisStationFolder is baked into the template");
            identityProblemsJa.Add("GisStationFolder がテンプレートに埋め込まれています");
        }

        if (identityProblems.Count > 0)
        {
            items.Add(new ReadinessCheckItem(
                "template-identity",
                "No baked-in project identity",
                ReadinessCheckStatus.Fail,
                string.Join("; ", identityProblems) + ". Clear GeoProjectInfo on the .rte before shipping it as a template.",
                titleJa: "プロジェクトの識別情報が埋め込まれていないこと",
                detailJa: string.Join("。", identityProblemsJa) + "。テンプレートとして配る前に .rte の GeoProjectInfo を消去してください。"));
        }
        else
        {
            items.Add(new ReadinessCheckItem(
                "template-identity",
                "No baked-in project identity",
                ReadinessCheckStatus.Pass,
                "Template has no baked-in GeoProjectInfo.ModelId or GisStationFolder.",
                titleJa: "プロジェクトの識別情報が埋め込まれていないこと",
                detailJa: "テンプレートに GeoProjectInfo.ModelId と GisStationFolder は埋め込まれていません。"));
        }

        int levelBaked = Math.Max(0, snapshot.LevelsWithBakedInIdCount);
        int elementBaked = Math.Max(0, snapshot.ElementsWithBakedInIdCount);
        if (levelBaked > 0 || elementBaked > 0)
        {
            List<string> parts = new();
            List<string> partsJa = new();
            if (levelBaked > 0)
            {
                parts.Add($"{levelBaked} level(s) carry a non-empty level_id");
                partsJa.Add($"{levelBaked} 個のレベルに level_id が入っています");
            }

            if (elementBaked > 0)
            {
                parts.Add($"{elementBaked} placed element(s) carry baked-in id or gis_key");
                partsJa.Add($"配置された要素 {elementBaked} 個に id か gis_key が埋め込まれています");
            }

            List<long> ids = new();
            ids.AddRange(snapshot.LevelsWithBakedInIdSample ?? Array.Empty<long>());
            ids.AddRange(snapshot.ElementsWithBakedInIdSample ?? Array.Empty<long>());

            items.Add(new ReadinessCheckItem(
                "template-element-ids",
                "No baked-in element or level identity",
                ReadinessCheckStatus.Fail,
                string.Join("; ", parts) + ". Clear per-project ids from the .rte before shipping it as a template.",
                ReadinessActionKind.None,
                ids,
                titleJa: "要素とレベルの識別情報が埋め込まれていないこと",
                detailJa: string.Join("。", partsJa) + "。テンプレートとして配る前に .rte からプロジェクトごとの ID を消去してください。"));
        }
        else
        {
            items.Add(new ReadinessCheckItem(
                "template-element-ids",
                "No baked-in element or level identity",
                ReadinessCheckStatus.Pass,
                "No level_id, element id, or gis_key values are baked into the template.",
                titleJa: "要素とレベルの識別情報が埋め込まれていないこと",
                detailJa: "テンプレートに level_id、要素の id、gis_key の値は埋め込まれていません。"));
        }

        return new ReadinessCheckGroup("template-hygiene", "Template zero-identity hygiene", items, TemplateHygieneTitleJa);
    }

    private static ReadinessCheckGroup EvaluateTemplateViewsGroup(TemplatePreparationPlan templatePlan, ReadinessCheckSnapshot snapshot)
    {
        List<ReadinessCheckItem> items = new();
        Dictionary<string, QaSchedulePlanStep> pendingById = templatePlan.Schedules
            .ToDictionary(step => step.Definition.Id, StringComparer.Ordinal);

        foreach (QaScheduleDefinition definition in TemplateStandardDefinitions.QaSchedules)
        {
            if (pendingById.TryGetValue(definition.Id, out QaSchedulePlanStep? step))
            {
                if (step.CategoryMismatch)
                {
                    string actual = TemplateStandardDefinitions.CategoryLabel(step.ActualCategoryName);
                    string expected = TemplateStandardDefinitions.CategoryLabel(definition.CategoryName);
                    items.Add(new ReadinessCheckItem(
                        definition.Id,
                        definition.Name,
                        ReadinessCheckStatus.Fail,
                        $"Existing schedule '{definition.Name}' targets {actual}, expected {expected}. Rename or delete it, then run Prepare Template.",
                        ReadinessActionKind.None,
                        detailJa: $"既存の集計表 '{definition.Name}' の対象は {actual} ですが、{expected} である必要があります。名前を変えるか削除してから「テンプレートを準備」を実行してください。"));
                }
                else
                {
                    string detail = step.CreateSchedule
                        ? $"QA schedule '{definition.Name}' is missing. Run Prepare Template to create it with {string.Join(", ", definition.RequiredFields)}."
                        : $"QA schedule '{definition.Name}' is missing required field(s): {string.Join(", ", step.MissingFields)}. Run Prepare Template to update it.";
                    string detailJa = step.CreateSchedule
                        ? $"QA 集計表 '{definition.Name}' がありません。「テンプレートを準備」を実行すると {string.Join("、", definition.RequiredFields)} 付きで作成します。"
                        : $"QA 集計表 '{definition.Name}' に必須フィールドがありません：{string.Join("、", step.MissingFields)}。「テンプレートを準備」を実行して更新してください。";
                    items.Add(new ReadinessCheckItem(
                        definition.Id,
                        definition.Name,
                        ReadinessCheckStatus.Fail,
                        detail,
                        ReadinessActionKind.PrepareTemplate,
                        detailJa: detailJa));
                }
            }
            else
            {
                items.Add(new ReadinessCheckItem(
                    definition.Id,
                    definition.Name,
                    ReadinessCheckStatus.Pass,
                    $"Present with required QA fields ({string.Join(", ", definition.RequiredFields)}).",
                    detailJa: $"あります。必須の QA フィールド（{string.Join("、", definition.RequiredFields)}）も揃っています。"));
            }
        }

        if (templatePlan.CreateExportPlanTemplate)
        {
            items.Add(new ReadinessCheckItem(
                "view-template-export-plan",
                TemplateStandardDefinitions.ExportPlanViewTemplateName,
                ReadinessCheckStatus.Fail,
                $"View template '{TemplateStandardDefinitions.ExportPlanViewTemplateName}' is missing. Run Prepare Template to create it.",
                ReadinessActionKind.PrepareTemplate,
                detailJa: $"ビューテンプレート '{TemplateStandardDefinitions.ExportPlanViewTemplateName}' がありません。「テンプレートを準備」を実行して作成してください。"));
        }
        else if (templatePlan.RepairExportPlanTemplate)
        {
            items.Add(new ReadinessCheckItem(
                "view-template-export-plan",
                TemplateStandardDefinitions.ExportPlanViewTemplateName,
                ReadinessCheckStatus.Warn,
                $"View template '{TemplateStandardDefinitions.ExportPlanViewTemplateName}' needs settings repair: {string.Join("; ", templatePlan.ExportPlanTemplateIssues)}.",
                ReadinessActionKind.PrepareTemplate,
                detailJa: $"ビューテンプレート '{TemplateStandardDefinitions.ExportPlanViewTemplateName}' の設定を直す必要があります：{string.Join("、", templatePlan.ExportPlanTemplateIssues.Select(ExportTemplateIssues.ToJapanese))}。"));
        }
        else
        {
            items.Add(new ReadinessCheckItem(
                "view-template-export-plan",
                TemplateStandardDefinitions.ExportPlanViewTemplateName,
                ReadinessCheckStatus.Pass,
                $"View template '{TemplateStandardDefinitions.ExportPlanViewTemplateName}' is present and configured for GIS export.",
                detailJa: $"ビューテンプレート '{TemplateStandardDefinitions.ExportPlanViewTemplateName}' があり、GIS 書き出し用に設定されています。"));
        }

        List<string> hideFilters = (snapshot.ExportViewHideFilterNames ?? Array.Empty<string>())
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(name => name.Trim())
            .Where(name => !IsReservedShowcaseFilter(name))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        if (hideFilters.Count > 0)
        {
            items.Add(new ReadinessCheckItem(
                "view-template-hide-filter",
                "Export view hide-filter guard",
                ReadinessCheckStatus.Fail,
                $"{hideFilters.Count} hide filter(s) attached to the GIS Export template or a GIS_* plan view would silently drop elements from the export: {DescribeList(hideFilters)}. Remove them before export.",
                titleJa: "書き出しビューの非表示フィルタ",
                detailJa: $"GIS Export テンプレートか GIS_* 平面図に非表示フィルタが {hideFilters.Count} 個あるため、警告なしに書き出しから要素が除外されます：{DescribeListJa(hideFilters)}。書き出す前に外してください。"));
        }
        else
        {
            items.Add(new ReadinessCheckItem(
                "view-template-hide-filter",
                "Export view hide-filter guard",
                ReadinessCheckStatus.Pass,
                "No parameter hide-filter is attached to the GIS Export template or GIS_* plan views.",
                titleJa: "書き出しビューの非表示フィルタ",
                detailJa: "GIS Export テンプレートと GIS_* 平面図に非表示のパラメータフィルタは付いていません。"));
        }

        return new ReadinessCheckGroup("template-views", "QA schedules & export view template", items, "QA 集計表と書き出しビューテンプレート");
    }

    private static bool IsReservedShowcaseFilter(string name) =>
        ShowcaseExportGuard.IsReservedShowcaseFilterName(name);

    private static ReadinessCheckGroup EvaluateShowcaseIsolationGroup(
        ReadinessCheckSnapshot snapshot,
        FederationCheckReport? federationReport = null)
    {
        ReadinessCheckItem federationGuard = federationReport != null
            ? federationReport.GetRule(FederationChecker.RuleShowcaseExclusion).ToReadinessCheckItem()
            : ShowcaseReadinessEvaluator.EvaluateFederationGuard(snapshot).ToReadinessCheckItem();
        ReadinessCheckItem elementGuard = ShowcaseReadinessEvaluator
            .EvaluateShowcaseElements(snapshot)
            .ToReadinessCheckItem();

        return new ReadinessCheckGroup(
            "showcase-isolation",
            "Showcase isolation & export-loop guards",
            new[] { federationGuard, elementGuard }, "ショーケースの分離と書き出しループの防止");
    }

    private static ReadinessCheckGroup EvaluateFederationGroup(FederationCheckReport federationReport)
    {
        return new ReadinessCheckGroup(
            "federation",
            "Multi-building federation checks",
            new[]
            {
                federationReport.GetRule(FederationChecker.RuleNearMissLevelDrift).ToReadinessCheckItem(),
                federationReport.GetRule(FederationChecker.RuleTilesLevelKeyCollision).ToReadinessCheckItem(),
                federationReport.GetRule(FederationChecker.RuleStationFolderFederation).ToReadinessCheckItem(),
                federationReport.GetRule(FederationChecker.RuleNoDoublePublishing).ToReadinessCheckItem(),
                federationReport.GetRule(FederationChecker.RuleLinkAndRoleHygiene).ToReadinessCheckItem(),
            }, FederationTitleJa);
    }

    private static ReadinessCheckGroup EvaluateProjectOnlyGroup(
        ReadinessCheckSnapshot snapshot,
        ReadinessMode mode,
        FederationCheckReport? federationReport = null)
    {
        if (mode == ReadinessMode.Template)
        {
            return new ReadinessCheckGroup(
                "project-setup",
                "Project georeferencing, Model IDs & levels",
                new[]
                {
                    new ReadinessCheckItem(
                        "project-crs",
                        "Japan Plane Rectangular CRS (EPSG:6669–6687)",
                        ReadinessCheckStatus.NotApplicable,
                        "Not required in Template mode — configure per station project.",
                        titleJa: "平面直角座標系（EPSG:6669–6687）",
                        detailJa: "テンプレートモードでは不要です。駅プロジェクトごとに設定します。"),
                    new ReadinessCheckItem(
                        "model-ids",
                        "Host & linked model stable ModelId",
                        ReadinessCheckStatus.NotApplicable,
                        "Not required in Template mode — each project gets its own ModelId.",
                        titleJa: "ホストとリンクモデルの固定 ModelId",
                        detailJa: "テンプレートモードでは不要です。ModelId はプロジェクトごとに付きます。"),
                    new ReadinessCheckItem(
                        "level-metadata",
                        "Level ordinal & short_name completeness",
                        ReadinessCheckStatus.NotApplicable,
                        "Not required in Template mode — assign on project levels.",
                        titleJa: "レベルの ordinal と short_name",
                        detailJa: "テンプレートモードでは不要です。プロジェクトのレベルで設定します。"),
                }, ProjectSetupTitleJa);
        }

        if (federationReport != null)
        {
            return new ReadinessCheckGroup(
                "project-setup",
                "Project georeferencing, Model IDs & levels",
                new[]
                {
                    federationReport.GetRule(FederationChecker.RuleCrsAndPose).ToReadinessCheckItem(),
                    federationReport.GetRule(FederationChecker.RuleUniqueModelId).ToReadinessCheckItem(),
                    federationReport.GetRule(FederationChecker.RuleUniqueLevelId).ToReadinessCheckItem(),
                }, ProjectSetupTitleJa);
        }

        List<ReadinessCheckItem> items = new();

        if (!snapshot.ProjectCrsEpsgCode.HasValue || !IsJapanPlaneRectangularEpsg(snapshot.ProjectCrsEpsgCode))
        {
            string current = snapshot.ProjectCrsEpsgCode.HasValue
                ? $"Current EPSG:{snapshot.ProjectCrsEpsgCode.Value} is outside Japan Plane Rectangular CRS (EPSG:6669–6687)."
                : "No georeference CRS configured yet.";
            string currentJa = snapshot.ProjectCrsEpsgCode.HasValue
                ? $"現在の EPSG:{snapshot.ProjectCrsEpsgCode.Value} は平面直角座標系（EPSG:6669–6687）の範囲外です。"
                : "ジオリファレンスの CRS がまだ設定されていません。";
            items.Add(new ReadinessCheckItem(
                "project-crs",
                "Japan Plane Rectangular CRS (EPSG:6669–6687)",
                ReadinessCheckStatus.Fail,
                $"{current} Run Georeference Setup and verify coordinates.",
                titleJa: "平面直角座標系（EPSG:6669–6687）",
                detailJa: $"{currentJa}「ジオリファレンス」で設定し、座標を確認してください。"));
        }
        else if (!snapshot.IsGeoreferenceVerified)
        {
            string name = string.IsNullOrWhiteSpace(snapshot.ProjectCrsName)
                ? $"EPSG:{snapshot.ProjectCrsEpsgCode.Value}"
                : $"EPSG:{snapshot.ProjectCrsEpsgCode.Value} ({snapshot.ProjectCrsName})";
            items.Add(new ReadinessCheckItem(
                "project-crs",
                "Japan Plane Rectangular CRS (EPSG:6669–6687)",
                ReadinessCheckStatus.Warn,
                $"{name} is configured, but georeference confidence is not yet Verified.",
                titleJa: "平面直角座標系（EPSG:6669–6687）",
                detailJa: $"{name} が設定されていますが、ジオリファレンスはまだ確認済みではありません。"));
        }
        else
        {
            string name = string.IsNullOrWhiteSpace(snapshot.ProjectCrsName)
                ? $"EPSG:{snapshot.ProjectCrsEpsgCode.Value}"
                : $"EPSG:{snapshot.ProjectCrsEpsgCode.Value} ({snapshot.ProjectCrsName})";
            items.Add(new ReadinessCheckItem(
                "project-crs",
                "Japan Plane Rectangular CRS (EPSG:6669–6687)",
                ReadinessCheckStatus.Pass,
                $"Verified on {name}.",
                titleJa: "平面直角座標系（EPSG:6669–6687）",
                detailJa: $"{name} で確認済みです。"));
        }

        bool hasHostModelId = !string.IsNullOrWhiteSpace(snapshot.HostModelId);
        List<LinkedModelReadinessInfo> links = (snapshot.LinkedModels ?? Array.Empty<LinkedModelReadinessInfo>()).ToList();
        List<LinkedModelReadinessInfo> loadedMissingId = links
            .Where(link => link.IsLoaded && string.IsNullOrWhiteSpace(link.ModelId))
            .ToList();
        List<LinkedModelReadinessInfo> unloadedLinks = links
            .Where(link => !link.IsLoaded)
            .ToList();

        if (!hasHostModelId || loadedMissingId.Count > 0)
        {
            List<string> problems = new();
            List<string> problemsJa = new();
            if (!hasHostModelId)
            {
                problems.Add("host model has no stable ModelId");
                problemsJa.Add("ホストモデルに固定 ModelId がありません");
            }

            if (loadedMissingId.Count > 0)
            {
                problems.Add($"{loadedMissingId.Count} loaded link(s) lack a ModelId ({DescribeList(loadedMissingId.Select(l => l.Name).ToList())})");
                problemsJa.Add($"ロードされたリンク {loadedMissingId.Count} 個に ModelId がありません（{DescribeListJa(loadedMissingId.Select(l => l.Name).ToList())}）");
            }

            items.Add(new ReadinessCheckItem(
                "model-ids",
                "Host & linked model stable ModelId",
                ReadinessCheckStatus.Fail,
                $"{string.Join("; ", problems)}.",
                titleJa: "ホストとリンクモデルの固定 ModelId",
                detailJa: string.Join("。", problemsJa) + "。"));
        }
        else if (unloadedLinks.Count > 0)
        {
            items.Add(new ReadinessCheckItem(
                "model-ids",
                "Host & linked model stable ModelId",
                ReadinessCheckStatus.Warn,
                $"Host ModelId is set, but {unloadedLinks.Count} link(s) are unloaded and could not be checked ({DescribeList(unloadedLinks.Select(l => l.Name).ToList())}).",
                titleJa: "ホストとリンクモデルの固定 ModelId",
                detailJa: $"ホストの ModelId は設定済みですが、リンク {unloadedLinks.Count} 個がロードされていないため確認できませんでした（{DescribeListJa(unloadedLinks.Select(l => l.Name).ToList())}）。"));
        }
        else
        {
            int loadedCount = links.Count(link => link.IsLoaded);
            string detail = loadedCount == 0
                ? $"Host ModelId is present ({snapshot.HostModelId}); no linked models."
                : $"Host ModelId and all {loadedCount} loaded link(s) have stable ModelIds.";
            string detailJa = loadedCount == 0
                ? $"ホストの ModelId があります（{snapshot.HostModelId}）。リンクモデルはありません。"
                : $"ホストの ModelId と、ロードされたリンク {AllJa(loadedCount)}に固定 ModelId があります。";
            items.Add(new ReadinessCheckItem(
                "model-ids",
                "Host & linked model stable ModelId",
                ReadinessCheckStatus.Pass,
                detail,
                titleJa: "ホストとリンクモデルの固定 ModelId",
                detailJa: detailJa));
        }

        IReadOnlyList<LevelInfo> levels = snapshot.Levels ?? Array.Empty<LevelInfo>();
        List<LevelInfo> checkedLevels = levels.Any(level => level.HasFloors)
            ? levels.Where(level => level.HasFloors).ToList()
            : levels.ToList();

        List<IGrouping<int, LevelInfo>> duplicateOrdinals = levels
            .Where(level => level.Ordinal.HasValue)
            .GroupBy(level => level.Ordinal!.Value)
            .Where(group => group.Count() > 1)
            .ToList();

        List<IGrouping<string, LevelInfo>> duplicateShortNames = levels
            .Where(level => !string.IsNullOrWhiteSpace(level.ShortName))
            .GroupBy(level => level.ShortName.Trim(), StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .ToList();

        List<LevelInfo> missingMetadata = checkedLevels
            .Where(level => !level.Ordinal.HasValue || string.IsNullOrWhiteSpace(level.ShortName))
            .ToList();

        if (levels.Count == 0)
        {
            items.Add(new ReadinessCheckItem(
                "level-metadata",
                "Level ordinal & short_name completeness",
                ReadinessCheckStatus.Fail,
                "Model has no levels.",
                titleJa: "レベルの ordinal と short_name",
                detailJa: "モデルにレベルがありません。"));
        }
        else if (duplicateOrdinals.Count > 0 || duplicateShortNames.Count > 0 || missingMetadata.Count > 0)
        {
            List<string> problems = new();
            List<string> problemsJa = new();
            List<long> problemIds = new();
            if (duplicateOrdinals.Count > 0)
            {
                problems.Add($"duplicate ordinal(s): {string.Join(", ", duplicateOrdinals.Select(g => $"{g.Key} ({string.Join("/", g.Select(l => l.Name))})"))}");
                problemsJa.Add($"ordinal が重複しています：{string.Join("、", duplicateOrdinals.Select(g => $"{g.Key}（{string.Join("/", g.Select(l => l.Name))}）"))}");
                problemIds.AddRange(duplicateOrdinals.SelectMany(g => g.Select(l => l.ElementId)));
            }

            if (duplicateShortNames.Count > 0)
            {
                problems.Add($"duplicate short_name(s): {string.Join(", ", duplicateShortNames.Select(g => $"{g.Key} ({string.Join("/", g.Select(l => l.Name))})"))}");
                problemsJa.Add($"short_name が重複しています：{string.Join("、", duplicateShortNames.Select(g => $"{g.Key}（{string.Join("/", g.Select(l => l.Name))}）"))}");
                problemIds.AddRange(duplicateShortNames.SelectMany(g => g.Select(l => l.ElementId)));
            }

            if (missingMetadata.Count > 0)
            {
                problems.Add($"{missingMetadata.Count} level(s) missing ordinal or short_name ({DescribeList(missingMetadata.Select(l => l.Name).ToList())})");
                problemsJa.Add($"{missingMetadata.Count} 個のレベルに ordinal か short_name がありません（{DescribeListJa(missingMetadata.Select(l => l.Name).ToList())}）");
                problemIds.AddRange(missingMetadata.Select(l => l.ElementId));
            }

            items.Add(new ReadinessCheckItem(
                "level-metadata",
                "Level ordinal & short_name completeness",
                ReadinessCheckStatus.Fail,
                string.Join("; ", problems) + ".",
                ReadinessActionKind.None,
                problemIds.Distinct(),
                titleJa: "レベルの ordinal と short_name",
                detailJa: string.Join("。", problemsJa) + "。"));
        }
        else
        {
            items.Add(new ReadinessCheckItem(
                "level-metadata",
                "Level ordinal & short_name completeness",
                ReadinessCheckStatus.Pass,
                $"All {checkedLevels.Count} level(s) have unique ordinals and short_name values.",
                titleJa: "レベルの ordinal と short_name",
                detailJa: $"レベル {AllJa(checkedLevels.Count)}で ordinal と short_name が一意です。"));
        }

        return new ReadinessCheckGroup("project-setup", "Project georeferencing, Model IDs & levels", items, ProjectSetupTitleJa);
    }

    private static string DescribeList(IReadOnlyList<string> names)
    {
        const int maxShown = 4;
        string shown = string.Join(", ", names.Take(maxShown));
        return names.Count > maxShown ? $"{shown} and {names.Count - maxShown} more" : shown;
    }

    /// <summary>"3 個すべて", or "1 個" where "all" would read oddly.</summary>
    private static string AllJa(int count) => count == 1 ? "1 個" : $"{count} 個すべて";

    private static string DescribeListJa(IReadOnlyList<string> names)
    {
        const int maxShown = 4;
        string shown = string.Join("、", names.Take(maxShown));
        return names.Count > maxShown ? $"{shown} ほか {names.Count - maxShown} 件" : shown;
    }
}
