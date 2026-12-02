using System;

namespace RevitGeoSuite.SharedUI.Web.Contracts;

/// <summary>Payload of the <c>shellImport.inspect</c> request: path to Kanizu's <c>station_shell.json</c>.</summary>
[TsExport]
public sealed class ShellImportInspectRequest
{
    public string Path { get; set; } = string.Empty;
}

/// <summary>
/// Inspection summary of a <c>kanizu.station-shell</c> v1 file paired with the active Revit model's
/// levels, Basic wall types, wall-hosted opening families, and ticket-gate families.
/// </summary>
[TsExport]
public sealed class ShellImportInspectResponse
{
    public string StationName { get; set; } = string.Empty;

    public int SchemaVersion { get; set; }

    public double OriginLon { get; set; }

    public double OriginLat { get; set; }

    public double OriginTpMeters { get; set; }

    public ShellImportLevelMappingItem[] Levels { get; set; } = Array.Empty<ShellImportLevelMappingItem>();

    public GisLevelOption[] ModelLevels { get; set; } = Array.Empty<GisLevelOption>();

    public ShellImportTypeOption[] WallTypes { get; set; } = Array.Empty<ShellImportTypeOption>();

    public ShellImportTypeOption[] OpeningFamilies { get; set; } = Array.Empty<ShellImportTypeOption>();

    public ShellImportTypeOption[] TicketGateFamilies { get; set; } = Array.Empty<ShellImportTypeOption>();

    public long? DefaultPerimeterWallTypeId { get; set; }

    public long? DefaultPartitionWallTypeId { get; set; }

    public long? DefaultGuardWallTypeId { get; set; }

    public int WallCount { get; set; }

    public int PerimeterWallCount { get; set; }

    public int PartitionWallCount { get; set; }

    public int GuardWallCount { get; set; }

    public int OpeningCount { get; set; }

    public int HostedOpeningCount { get; set; }

    public int UnhostedOpeningCount { get; set; }

    public int TicketGateCount { get; set; }

    public bool HasExistingLinkFile { get; set; }

    public string? ExistingLinkFilePath { get; set; }

    public ShellImportWarningItem[] Warnings { get; set; } = Array.Empty<ShellImportWarningItem>();
}

/// <summary>Match status between one Kanizu level entry and a Revit model level.</summary>
[TsExport]
public sealed class ShellImportLevelMappingItem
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

/// <summary>A Revit wall type, wall-hosted opening family, or ticket-gate family available in the active model.</summary>
[TsExport]
public sealed class ShellImportTypeOption
{
    public long Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public string FamilyName { get; set; } = string.Empty;

    public double? ThicknessMeters { get; set; }

    public bool IsStarterKit { get; set; }
}

/// <summary>User override mapping one Kanizu <c>level_id</c> to a specific Revit <c>Level.Id</c>.</summary>
[TsExport]
public sealed class ShellImportLevelOverride
{
    public string KanizuLevelId { get; set; } = string.Empty;

    public long RevitLevelId { get; set; }
}

/// <summary>Payload of <c>shellImport.preview</c> and <c>shellImport.apply</c>.</summary>
[TsExport]
public sealed class ShellImportPlanRequest
{
    public string Path { get; set; } = string.Empty;

    public ShellImportLevelOverride[] LevelOverrides { get; set; } = Array.Empty<ShellImportLevelOverride>();

    public long? PerimeterWallTypeId { get; set; }

    public long? PartitionWallTypeId { get; set; }

    public long? GuardWallTypeId { get; set; }

    public string DoorSwingFamilyName { get; set; } = string.Empty;

    public string DoorSlideFamilyName { get; set; } = string.Empty;

    public string DoorAutoFamilyName { get; set; } = string.Empty;

    public string ShutterFamilyName { get; set; } = string.Empty;

    public string OpeningFamilyName { get; set; } = string.Empty;

    public string TicketGateFamilyName { get; set; } = string.Empty;

    public bool IncludePerimeterWalls { get; set; } = true;

    public bool IncludePartitionWalls { get; set; } = true;

    public bool IncludeGuardWalls { get; set; } = true;

    public bool IncludeOpenings { get; set; } = true;

    public bool IncludeTicketGates { get; set; } = true;

    public bool UpdateExistingOnChange { get; set; } = true;

    public double? MinWallLengthMeters { get; set; }
}

/// <summary>One planned native Revit wall shown in the shell import preview table.</summary>
[TsExport]
public sealed class ShellImportWallPreviewItem
{
    public string Id { get; set; } = string.Empty;

    /// <summary>perimeter, partition, or guard.</summary>
    public string WallClass { get; set; } = string.Empty;

    /// <summary>NativeBasicWall or Skipped.</summary>
    public string BuildMode { get; set; } = string.Empty;

    /// <summary>Create, Update, SkipExisting, SkipUnmatchedLevel, SkipUnhosted, SkipInvalid, or SkipDisabled.</summary>
    public string Action { get; set; } = string.Empty;

    public string LevelName { get; set; } = string.Empty;

    public double LengthMeters { get; set; }

    public double ThicknessMeters { get; set; }

    public double HeightMeters { get; set; }

    public string WallTypeName { get; set; } = string.Empty;

    public int HostedOpeningCount { get; set; }

    public string GisId { get; set; } = string.Empty;

    public string[] WarningKeys { get; set; } = Array.Empty<string>();

    public string[] Warnings { get; set; } = Array.Empty<string>();
}

/// <summary>One planned wall-hosted door/opening (or unhosted threshold) shown in the shell import preview table.</summary>
[TsExport]
public sealed class ShellImportOpeningPreviewItem
{
    public string Id { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    /// <summary>opening, swing, slide, auto, shutter, or transit_gate.</summary>
    public string DoorKind { get; set; } = string.Empty;

    public string Category { get; set; } = string.Empty;

    /// <summary>HostedDoorFamily, UnhostedOpening, or Skipped.</summary>
    public string BuildMode { get; set; } = string.Empty;

    /// <summary>Create, Update, SkipExisting, SkipUnmatchedLevel, SkipUnhosted, SkipInvalid, or SkipDisabled.</summary>
    public string Action { get; set; } = string.Empty;

    public string LevelName { get; set; } = string.Empty;

    public string? HostWallId { get; set; }

    public double WidthMeters { get; set; }

    public double HeightMeters { get; set; }

    public double SillHeightMeters { get; set; }

    public bool WasWidthClamped { get; set; }

    public string FamilyName { get; set; } = string.Empty;

    public string GisId { get; set; } = string.Empty;

    public string GisDoor { get; set; } = string.Empty;

    public string GisOpeningCategory { get; set; } = string.Empty;

    public string[] WarningKeys { get; set; } = Array.Empty<string>();

    public string[] Warnings { get; set; } = Array.Empty<string>();
}

/// <summary>One planned ticket-gate bank shown in the shell import preview table.</summary>
[TsExport]
public sealed class ShellImportTicketGatePreviewItem
{
    public string Id { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    /// <summary>FamilyInstance, FallbackDirectShape, or Skipped.</summary>
    public string BuildMode { get; set; } = string.Empty;

    /// <summary>Create, Update, SkipExisting, SkipUnmatchedLevel, SkipUnhosted, SkipInvalid, or SkipDisabled.</summary>
    public string Action { get; set; } = string.Empty;

    public string LevelName { get; set; } = string.Empty;

    public double WidthMeters { get; set; }

    public double DepthMeters { get; set; }

    public double HeightMeters { get; set; }

    public int LaneCount { get; set; }

    public string FamilyName { get; set; } = string.Empty;

    public string FamilyTypeName { get; set; } = string.Empty;

    public string GisId { get; set; } = string.Empty;

    public string[] WarningKeys { get; set; } = Array.Empty<string>();

    public string[] Warnings { get; set; } = Array.Empty<string>();
}

/// <summary>Structured warning with a stable localization key surfaced to the Web UI.</summary>
[TsExport]
public sealed class ShellImportWarningItem
{
    public string Code { get; set; } = string.Empty;

    public string LocalizationKey { get; set; } = string.Empty;

    public string ItemId { get; set; } = string.Empty;

    /// <summary>Info, Warning, or Error.</summary>
    public string Severity { get; set; } = string.Empty;

    public string Message { get; set; } = string.Empty;
}

/// <summary>Dry-run preview response for <c>shellImport.preview</c>.</summary>
[TsExport]
public sealed class ShellImportPreviewResponse
{
    public string StationName { get; set; } = string.Empty;

    public int TotalItems { get; set; }

    public int CreateCount { get; set; }

    public int UpdateCount { get; set; }

    public int SkipCount { get; set; }

    public int WallCount { get; set; }

    public int PerimeterWallCount { get; set; }

    public int PartitionWallCount { get; set; }

    public int GuardWallCount { get; set; }

    public int HostedOpeningCount { get; set; }

    public int UnhostedOpeningCount { get; set; }

    public int TicketGateCount { get; set; }

    public int DirectShapeFallbackGateCount { get; set; }

    public int UnmatchedLevelCount { get; set; }

    public ShellImportLevelMappingItem[] LevelMappings { get; set; } = Array.Empty<ShellImportLevelMappingItem>();

    public ShellImportWallPreviewItem[] Walls { get; set; } = Array.Empty<ShellImportWallPreviewItem>();

    public ShellImportOpeningPreviewItem[] Openings { get; set; } = Array.Empty<ShellImportOpeningPreviewItem>();

    public ShellImportTicketGatePreviewItem[] TicketGates { get; set; } = Array.Empty<ShellImportTicketGatePreviewItem>();

    public ShellImportWarningItem[] Warnings { get; set; } = Array.Empty<ShellImportWarningItem>();
}

/// <summary>Execution outcome for one planned element during <c>shellImport.apply</c>.</summary>
[TsExport]
public sealed class ShellImportApplyResultItem
{
    public string Id { get; set; } = string.Empty;

    /// <summary>wall, opening, or ticket_gate.</summary>
    public string Kind { get; set; } = string.Empty;

    /// <summary>Create, Update, SkipExisting, SkipUnmatchedLevel, SkipUnhosted, SkipInvalid, or SkipDisabled.</summary>
    public string Action { get; set; } = string.Empty;

    /// <summary>Created, Updated, Skipped, or Failed.</summary>
    public string Status { get; set; } = string.Empty;

    public long? ElementId { get; set; }

    public string UniqueId { get; set; } = string.Empty;

    public string BuildMode { get; set; } = string.Empty;

    public string Message { get; set; } = string.Empty;
}

/// <summary>Execution summary returned by <c>shellImport.apply</c>.</summary>
[TsExport]
public sealed class ShellImportApplyResponse
{
    public int Created { get; set; }

    public int Updated { get; set; }

    public int Skipped { get; set; }

    public int Failed { get; set; }

    public int WallsCreated { get; set; }

    public int OpeningsCreated { get; set; }

    public int TicketGatesCreated { get; set; }

    public string? LinkFilePath { get; set; }

    public ShellImportApplyResultItem[] Results { get; set; } = Array.Empty<ShellImportApplyResultItem>();

    public ShellImportWarningItem[] Warnings { get; set; } = Array.Empty<ShellImportWarningItem>();
}
