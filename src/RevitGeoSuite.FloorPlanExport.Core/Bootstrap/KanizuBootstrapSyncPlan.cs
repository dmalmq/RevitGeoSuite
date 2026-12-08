using System;
using System.Collections.Generic;
using RevitGeoSuite.Core.Coordinates;

namespace RevitGeoSuite.FloorPlanExport.Core.Bootstrap;

/// <summary>Execution mode for from-scratch creation vs. in-place re-sync on an open Revit project.</summary>
public enum KanizuBootstrapSyncMode
{
    CreateNewProject = 0,
    SyncIntoOpenDocument = 1,
}

/// <summary>Template resolution action for Step 1 of the bootstrap sync plan.</summary>
public enum BootstrapTemplateAction
{
    CreateFromTemplate = 0,
    UseExistingDocument = 1,
}

/// <summary>Shared coordinate setup action for Step 2 of the bootstrap sync plan.</summary>
public enum BootstrapCoordinateAction
{
    ApplySharedCoordinates = 0,
    UpdateSharedCoordinates = 1,
}

/// <summary>Per-level action for Step 3 of the bootstrap sync plan.</summary>
public enum BootstrapLevelAction
{
    CreateLevel = 0,
    ReuseExistingLevel = 1,
}

/// <summary>Per-DXF link action for Steps 4 and 5 (supports idempotent reload in place).</summary>
public enum BootstrapDxfLinkAction
{
    CreateNewLink = 0,
    ReloadExistingLink = 1,
    SkipDisabled = 2,
    SkipMissingSource = 3,
}

/// <summary>Handover execution action for Steps 7a (<c>ShellImport</c>) and 7b (<c>VerticalImport</c>).</summary>
public enum BootstrapHandoverAction
{
    ExecuteImport = 0,
    SkipDisabled = 1,
    SkipMissingFile = 2,
}

/// <summary>User/caller options driving <see cref="KanizuBootstrapSyncPlanner"/>.</summary>
public sealed class KanizuBootstrapSyncOptions
{
    public KanizuBootstrapSyncMode Mode { get; set; } = KanizuBootstrapSyncMode.CreateNewProject;

    /// <summary>Explicit path to <c>KanizuStationStarter.rte</c> (or seed <c>.rte</c>).</summary>
    public string? ExplicitTemplatePath { get; set; }

    /// <summary>Optional Revit project templates folder used with <c>StarterKitProjectTemplateResolver</c>.</summary>
    public string? ProjectTemplatesDirectory { get; set; }

    public bool PreferJapaneseTemplates { get; set; }

    /// <summary>Directory where generated reference DXFs are written; defaults to <c>&lt;bootstrapDir&gt;/dxf-ref</c>.</summary>
    public string? DxfOutputDirectory { get; set; }

    /// <summary>Optional destination <c>.rvt</c> save path when creating a new project from scratch.</summary>
    public string? SaveAsRvtPath { get; set; }

    public bool IncludeSiteMapDxf { get; set; } = true;

    public bool IncludeFloorGdbDxfs { get; set; } = true;

    public bool IncludeContextBuildings3D { get; set; } = true;

    public bool IncludeShellImport { get; set; } = true;

    public bool IncludeVerticalImport { get; set; } = true;

    public ContextBuildingsPlanOptions ContextBuildingsOptions { get; set; } = new();
}

/// <summary>Snapshot of one existing Revit <see cref="Level"/> for idempotent re-sync planning.</summary>
public sealed class ExistingBootstrapLevelSnapshot
{
    public long ElementId { get; set; }

    public string Name { get; set; } = string.Empty;

    /// <summary>Revit <c>Level.ProjectElevation</c> in metres (relative to internal Z = 0).</summary>
    public double InternalElevationMeters { get; set; }

    public string? GisLevelId { get; set; }

    public long? FloorPlanViewId { get; set; }

    public string? FloorPlanViewName { get; set; }
}

/// <summary>Snapshot of one existing linked CAD type/instance for idempotent DXF reload planning.</summary>
public sealed class ExistingCadLinkSnapshot
{
    public long CadLinkTypeId { get; set; }

    public string FileName { get; set; } = string.Empty;

    public string FullPath { get; set; } = string.Empty;

    public bool IsViewSpecific { get; set; }

    public long? OwnerViewId { get; set; }
}

/// <summary>Snapshot of an open Revit project used by <see cref="KanizuBootstrapSyncPlanner"/> for re-sync idempotency.</summary>
public sealed class KanizuBootstrapExistingDocumentState
{
    public bool IsGeoreferenced { get; set; }

    public int? ExistingProjectEpsg { get; set; }

    public List<ExistingBootstrapLevelSnapshot> ExistingLevels { get; set; } = new();

    public List<ExistingCadLinkSnapshot> ExistingCadLinks { get; set; } = new();

    public long? ExistingContextBuildingsElementId { get; set; }
}

/// <summary>Step 1: Template resolution plan.</summary>
public sealed class BootstrapTemplatePlan
{
    public BootstrapTemplateAction Action { get; set; }

    public string? ResolvedTemplatePath { get; set; }

    public string? SaveAsRvtPath { get; set; }
}

/// <summary>Step 2: Shared coordinate &amp; geodetic metadata setup plan.</summary>
public sealed class BootstrapCoordinateSetupPlan
{
    public BootstrapCoordinateAction Action { get; set; }

    public int ProjectEpsg { get; set; }

    public int? VerticalDatumEpsg { get; set; }

    public NorthReference? NorthReference { get; set; }

    public double? CombinedScaleFactor { get; set; }

    public double? MeridianConvergenceRad { get; set; }

    public double Latitude { get; set; }

    public double Longitude { get; set; }

    public double EastingMeters { get; set; }

    public double NorthingMeters { get; set; }

    public double ElevationTpMeters { get; set; }

    public double TrueNorthAngleDeg { get; set; }
}

/// <summary>Step 3: One ordered station level create/match + FloorPlan view plan.</summary>
public sealed class BootstrapLevelSyncItem
{
    public string LevelId { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public int Ordinal { get; set; }

    /// <summary>Orthometric Tokyo Peil elevation from <c>kanizu-bootstrap.json</c>.</summary>
    public double ElevationTpMeters { get; set; }

    /// <summary>Elevation relative to <c>anchor.elevationTpM</c> (Revit internal <c>ProjectElevation</c> in metres).</summary>
    public double InternalElevationMeters { get; set; }

    public double? FloorHeightMeters { get; set; }

    public BootstrapLevelAction Action { get; set; }

    public long? MatchedLevelElementId { get; set; }

    public bool NeedsFloorPlanView { get; set; }

    public long? MatchedFloorPlanViewId { get; set; }

    public string TargetFloorPlanViewName { get; set; } = string.Empty;
}

/// <summary>Steps 4 &amp; 5: Planned Site Map DXF or Per-Floor 2D GDB DXF generation &amp; link/reload.</summary>
public sealed class BootstrapDxfLinkPlan
{
    public BootstrapDxfKind Kind { get; set; }

    public BootstrapDxfLinkAction Action { get; set; }

    public string SourceGeoJsonPath { get; set; } = string.Empty;

    public string OutputDxfFileName { get; set; } = string.Empty;

    public string OutputDxfPath { get; set; } = string.Empty;

    /// <summary>Always true for per-floor 2D GDB overlays so each floor toggles independently and stays out of 3D views.</summary>
    public bool ThisViewOnly { get; set; }

    /// <summary>Always true per contract (<c>ImportPlacement.Shared</c> in projected CRS metres).</summary>
    public bool UseSharedPlacement { get; set; } = true;

    public string? TargetLevelId { get; set; }

    public string? TargetLevelName { get; set; }

    public string? TargetViewName { get; set; }

    public long? ExistingCadLinkTypeId { get; set; }
}

/// <summary>Steps 7a &amp; 7b: Handover delegation plan for <c>ShellImport</c> or <c>VerticalImport</c>.</summary>
public sealed class BootstrapHandoverStepPlan
{
    public string HandoverKind { get; set; } = string.Empty;

    public BootstrapHandoverAction Action { get; set; }

    public string? FilePath { get; set; }

    public bool UpdateExistingOnChange { get; set; } = true;
}

/// <summary>Complete ordered, deterministic execution plan computed by <see cref="KanizuBootstrapSyncPlanner"/>.</summary>
public sealed class KanizuBootstrapSyncPlan
{
    public KanizuBootstrapSyncPlan(
        KanizuBootstrapManifest manifest,
        KanizuBootstrapResolvedPaths paths,
        KanizuBootstrapSyncMode mode,
        BootstrapTemplatePlan templatePlan,
        BootstrapCoordinateSetupPlan coordinatePlan,
        IReadOnlyList<BootstrapLevelSyncItem> levels,
        BootstrapDxfLinkPlan siteMapDxfPlan,
        IReadOnlyList<BootstrapDxfLinkPlan> floorGdbDxfPlans,
        BootstrapContextBuildingsPlan contextBuildingsPlan,
        BootstrapHandoverStepPlan shellImportPlan,
        BootstrapHandoverStepPlan verticalImportPlan,
        IReadOnlyList<string> orderedStepIds,
        IReadOnlyList<string> warnings)
    {
        Manifest = manifest ?? throw new ArgumentNullException(nameof(manifest));
        Paths = paths ?? throw new ArgumentNullException(nameof(paths));
        Mode = mode;
        TemplatePlan = templatePlan ?? throw new ArgumentNullException(nameof(templatePlan));
        CoordinatePlan = coordinatePlan ?? throw new ArgumentNullException(nameof(coordinatePlan));
        Levels = levels ?? Array.Empty<BootstrapLevelSyncItem>();
        SiteMapDxfPlan = siteMapDxfPlan ?? throw new ArgumentNullException(nameof(siteMapDxfPlan));
        FloorGdbDxfPlans = floorGdbDxfPlans ?? Array.Empty<BootstrapDxfLinkPlan>();
        ContextBuildingsPlan = contextBuildingsPlan ?? throw new ArgumentNullException(nameof(contextBuildingsPlan));
        ShellImportPlan = shellImportPlan ?? throw new ArgumentNullException(nameof(shellImportPlan));
        VerticalImportPlan = verticalImportPlan ?? throw new ArgumentNullException(nameof(verticalImportPlan));
        OrderedStepIds = orderedStepIds ?? Array.Empty<string>();
        Warnings = warnings ?? Array.Empty<string>();
    }

    public KanizuBootstrapManifest Manifest { get; }

    public KanizuBootstrapResolvedPaths Paths { get; }

    public KanizuBootstrapSyncMode Mode { get; }

    public BootstrapTemplatePlan TemplatePlan { get; }

    public BootstrapCoordinateSetupPlan CoordinatePlan { get; }

    public IReadOnlyList<BootstrapLevelSyncItem> Levels { get; }

    public BootstrapDxfLinkPlan SiteMapDxfPlan { get; }

    public IReadOnlyList<BootstrapDxfLinkPlan> FloorGdbDxfPlans { get; }

    public BootstrapContextBuildingsPlan ContextBuildingsPlan { get; }

    public BootstrapHandoverStepPlan ShellImportPlan { get; }

    public BootstrapHandoverStepPlan VerticalImportPlan { get; }

    public IReadOnlyList<string> OrderedStepIds { get; }

    public IReadOnlyList<string> Warnings { get; }
}
