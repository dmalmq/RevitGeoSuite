using System;

namespace RevitGeoSuite.SharedUI.Web.Contracts;

/// <summary>Payload of the <c>verticalImport.inspect</c> request: path to Kanizu's <c>vertical_circulation.json</c>.</summary>
[TsExport]
public sealed class VerticalImportInspectRequest
{
    public string Path { get; set; } = string.Empty;
}

/// <summary>Inspection summary of a <c>kanizu.vertical-circulation</c> v1 file paired with the active Revit model's levels, stair types, and circulation families.</summary>
[TsExport]
public sealed class VerticalImportInspectResponse
{
    public string StationName { get; set; } = string.Empty;

    public int SchemaVersion { get; set; }

    public double OriginLon { get; set; }

    public double OriginLat { get; set; }

    public double OriginTpMeters { get; set; }

    public VerticalImportLevelMappingItem[] Levels { get; set; } = Array.Empty<VerticalImportLevelMappingItem>();

    public GisLevelOption[] ModelLevels { get; set; } = Array.Empty<GisLevelOption>();

    public VerticalImportTypeOption[] StairTypes { get; set; } = Array.Empty<VerticalImportTypeOption>();

    public VerticalImportTypeOption[] CirculationFamilies { get; set; } = Array.Empty<VerticalImportTypeOption>();

    public long? DefaultStairTypeId { get; set; }

    public int FlightCount { get; set; }

    public int StairCount { get; set; }

    public int EscalatorCount { get; set; }

    public int MovingWalkwayCount { get; set; }

    public int ElevatorCount { get; set; }

    public int VoidCount { get; set; }

    public bool HasExistingLinkFile { get; set; }

    public string? ExistingLinkFilePath { get; set; }

    public VerticalImportWarningItem[] Warnings { get; set; } = Array.Empty<VerticalImportWarningItem>();
}

/// <summary>Match status between one Kanizu level entry and a Revit model level.</summary>
[TsExport]
public sealed class VerticalImportLevelMappingItem
{
    public string KanizuLevelId { get; set; } = string.Empty;

    public string KanizuLevelName { get; set; } = string.Empty;

    public string BuildingKey { get; set; } = string.Empty;

    public long Ordinal { get; set; }

    public double KanizuElevationMeters { get; set; }

    public long? MatchedLevelId { get; set; }

    public string MatchedLevelName { get; set; } = string.Empty;

    public double? MatchedElevationMeters { get; set; }

    /// <summary>Unmatched, UserOverride, GisLevelId, NormalizedName, Ordinal, or Elevation.</summary>
    public string MatchKind { get; set; } = string.Empty;

    public double ElevationDeltaMeters { get; set; }
}

/// <summary>A Revit stair type or Starter Kit circulation family available in the active model.</summary>
[TsExport]
public sealed class VerticalImportTypeOption
{
    public long Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public string FamilyName { get; set; } = string.Empty;

    public bool IsStarterKit { get; set; }
}

/// <summary>User override mapping one Kanizu <c>level_id</c> to a specific Revit <c>Level.Id</c>.</summary>
[TsExport]
public sealed class VerticalImportLevelOverride
{
    public string KanizuLevelId { get; set; } = string.Empty;

    public long RevitLevelId { get; set; }
}

/// <summary>Payload of <c>verticalImport.preview</c> and <c>verticalImport.apply</c>.</summary>
[TsExport]
public sealed class VerticalImportPlanRequest
{
    public string Path { get; set; } = string.Empty;

    public VerticalImportLevelOverride[] LevelOverrides { get; set; } = Array.Empty<VerticalImportLevelOverride>();

    public long? StairTypeId { get; set; }

    public string EscalatorFamilyName { get; set; } = string.Empty;

    public string MovingWalkwayFamilyName { get; set; } = string.Empty;

    public string ElevatorFamilyName { get; set; } = string.Empty;

    public bool IncludeStairs { get; set; } = true;

    public bool IncludeEscalators { get; set; } = true;

    public bool IncludeMovingWalkways { get; set; } = true;

    public bool IncludeElevators { get; set; } = true;

    public bool IncludeVoidCutouts { get; set; } = true;

    public bool UpdateExistingOnChange { get; set; } = true;

    public double? MaxRiserHeightMeters { get; set; }

    public double? MinTreadDepthMeters { get; set; }
}

/// <summary>One planned stair, escalator, moving walkway, or elevator item shown in the preview table.</summary>
[TsExport]
public sealed class VerticalImportPreviewItem
{
    public string Id { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    /// <summary>stairs, escalator, movingwalkway, or elevator.</summary>
    public string Kind { get; set; } = string.Empty;

    /// <summary>straight, l_shaped, u_turn, irregular, or shaft.</summary>
    public string Shape { get; set; } = string.Empty;

    /// <summary>NativeStraightRuns, FallbackSketchedRun, FallbackSteppedDirectShape, FamilyInstance, or Skipped.</summary>
    public string BuildMode { get; set; } = string.Empty;

    /// <summary>Create, Update, SkipExisting, SkipUnmatchedLevel, SkipInvalid, or SkipDisabled.</summary>
    public string Action { get; set; } = string.Empty;

    public string BaseLevelName { get; set; } = string.Empty;

    public string TopLevelName { get; set; } = string.Empty;

    public double RiseMeters { get; set; }

    public double WidthMeters { get; set; }

    public double LengthMeters { get; set; }

    public int RunCount { get; set; }

    public int LandingCount { get; set; }

    public int DesiredRisers { get; set; }

    public string Direction { get; set; } = string.Empty;

    public string FamilyOrTypeName { get; set; } = string.Empty;

    public string GisId { get; set; } = string.Empty;

    public string[] WarningKeys { get; set; } = Array.Empty<string>();

    public string[] Warnings { get; set; } = Array.Empty<string>();
}

/// <summary>One planned stairwell or elevator shaft slab opening cutout shown in the preview.</summary>
[TsExport]
public sealed class VerticalImportVoidPreviewItem
{
    public string Id { get; set; } = string.Empty;

    /// <summary>flight_upper, top_down_stub, or elevator_shaft.</summary>
    public string Reason { get; set; } = string.Empty;

    public string LevelName { get; set; } = string.Empty;

    public double AreaSquareMeters { get; set; }

    /// <summary>Create, Update, SkipExisting, SkipUnmatchedLevel, SkipInvalid, or SkipDisabled.</summary>
    public string Action { get; set; } = string.Empty;

    public string? SourceFlightId { get; set; }

    public string? SourceShaftId { get; set; }

    public string[] WarningKeys { get; set; } = Array.Empty<string>();

    public string[] Warnings { get; set; } = Array.Empty<string>();
}

/// <summary>Structured warning with a stable localization key surfaced to the Web UI.</summary>
[TsExport]
public sealed class VerticalImportWarningItem
{
    public string Code { get; set; } = string.Empty;

    public string LocalizationKey { get; set; } = string.Empty;

    public string ItemId { get; set; } = string.Empty;

    /// <summary>Info, Warning, or Error.</summary>
    public string Severity { get; set; } = string.Empty;

    public string Message { get; set; } = string.Empty;
}

/// <summary>Dry-run preview response for <c>verticalImport.preview</c>.</summary>
[TsExport]
public sealed class VerticalImportPreviewResponse
{
    public string StationName { get; set; } = string.Empty;

    public int TotalItems { get; set; }

    public int CreateCount { get; set; }

    public int UpdateCount { get; set; }

    public int SkipCount { get; set; }

    public int NativeStairCount { get; set; }

    public int FallbackStairCount { get; set; }

    public int EscalatorCount { get; set; }

    public int MovingWalkwayCount { get; set; }

    public int ElevatorCount { get; set; }

    public int VoidCount { get; set; }

    public int UnmatchedLevelCount { get; set; }

    public VerticalImportLevelMappingItem[] LevelMappings { get; set; } = Array.Empty<VerticalImportLevelMappingItem>();

    public VerticalImportPreviewItem[] Items { get; set; } = Array.Empty<VerticalImportPreviewItem>();

    public VerticalImportVoidPreviewItem[] Voids { get; set; } = Array.Empty<VerticalImportVoidPreviewItem>();

    public VerticalImportWarningItem[] Warnings { get; set; } = Array.Empty<VerticalImportWarningItem>();
}

/// <summary>Execution outcome for one planned element during <c>verticalImport.apply</c>.</summary>
[TsExport]
public sealed class VerticalImportApplyResultItem
{
    public string Id { get; set; } = string.Empty;

    /// <summary>stairs, escalator, movingwalkway, elevator, or void.</summary>
    public string Kind { get; set; } = string.Empty;

    /// <summary>Create, Update, SkipExisting, SkipUnmatchedLevel, SkipInvalid, or SkipDisabled.</summary>
    public string Action { get; set; } = string.Empty;

    /// <summary>Created, Updated, Skipped, or Failed.</summary>
    public string Status { get; set; } = string.Empty;

    public long? ElementId { get; set; }

    public string UniqueId { get; set; } = string.Empty;

    public string BuildMode { get; set; } = string.Empty;

    public string Message { get; set; } = string.Empty;
}

/// <summary>Execution summary returned by <c>verticalImport.apply</c>.</summary>
[TsExport]
public sealed class VerticalImportApplyResponse
{
    public int Created { get; set; }

    public int Updated { get; set; }

    public int Skipped { get; set; }

    public int Failed { get; set; }

    public int StairsCreated { get; set; }

    public int EscalatorsCreated { get; set; }

    public int MovingWalkwaysCreated { get; set; }

    public int ElevatorsCreated { get; set; }

    public int VoidsCreated { get; set; }

    public string? LinkFilePath { get; set; }

    public VerticalImportApplyResultItem[] Results { get; set; } = Array.Empty<VerticalImportApplyResultItem>();

    public VerticalImportWarningItem[] Warnings { get; set; } = Array.Empty<VerticalImportWarningItem>();
}
