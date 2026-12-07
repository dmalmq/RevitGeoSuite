using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using RevitGeoSuite.FloorPlanExport.Core.Assignments;
using RevitGeoSuite.FloorPlanExport.Core.Geometry;
using RevitGeoSuite.FloorPlanExport.Core.Models;
using RevitGeoSuite.FloorPlanExport.Core.Preview;
using RevitGeoSuite.FloorPlanExport.Core.Schema;
using RevitGeoSuite.FloorPlanExport.Core.Standards;
using RevitGeoSuite.FloorPlanExport.Core.Utilities;

namespace RevitGeoSuite.FloorPlanExport.Export;

public sealed class ExportPreviewService
{
    private const string UnitStrokeColorHex = "4A5568";
    private const string OpeningStrokeColorHex = "C45100";

    private readonly Document _document;
    private readonly ZoneCatalog _zoneCatalog;
    private readonly FloorExportDataPreparer _preparer;
    private readonly ViewExportContextProvider _contextProvider;
    private readonly PreviewExportMetadataProvider _metadataProvider;
    private readonly PreviewPaletteResolver _paletteResolver;
    private readonly GisRulesSource _rules;
    private ProjectMappingRules _loadedRules;
    private readonly PreviewCategoryAssignmentSession _floorAssignmentSession;
    private readonly PreviewCategoryAssignmentSession _roomAssignmentSession;
    private readonly IReadOnlyList<string> _loadWarnings;
    private readonly StairDrawingSettings _stairDrawingSettings;
    private readonly GisFieldList _fieldList;
    private readonly IReadOnlyList<string> _supportedCategories;
    private readonly IReadOnlyDictionary<string, string> _familyCategoryOverrides;
    private readonly IReadOnlyList<string> _acceptedOpeningFamilies;
    private readonly GeometryRepairOptions _geometryRepairOptions;
    private readonly UnitSource _unitSource;
    private readonly UnitGeometrySource _unitGeometrySource;
    private readonly UnitAttributeSource _unitAttributeSource;
    private readonly string _roomCategoryParameterName;
    private readonly LinkExportOptions _linkExportOptions;
    private readonly SchemaProfile _activeSchemaProfile;
    private readonly bool _simplifyStairUnits;
    private readonly bool _simplifyEscalatorUnits;
    private readonly IReadOnlyList<string> _unitCategories;
    private readonly bool _use3DSectionBoxExport;
    private readonly double _sectionBoxAboveFloorMeters;
    private readonly double _sectionBoxBelowFloorMeters;
    private readonly bool _keep3DTempViewsForDebug;

    /// <summary>
    /// Shared across every view in the preview session. The preview builds one temp 3D
    /// scope per view (unlike the exporter, which batches all views into a single scope),
    /// so without this the document-wide bounds scan would run once per view.
    /// </summary>
    private Temp3DViewScope.ProjectBounds? _projectBounds;

    public ExportPreviewService(
        Document document,
        UnitSource unitSource = UnitSource.Floors,
        UnitGeometrySource unitGeometrySource = UnitGeometrySource.Unset,
        UnitAttributeSource unitAttributeSource = UnitAttributeSource.Unset,
        string roomCategoryParameterName = "Name",
        GeometryRepairOptions? geometryRepairOptions = null,
        LinkExportOptions? linkExportOptions = null,
        SchemaProfile? activeSchemaProfile = null,
        bool simplifyStairUnits = false,
        bool simplifyEscalatorUnits = false,
        bool use3DSectionBoxExport = false,
        double sectionBoxAboveFloorMeters = Temp3DViewScope.DefaultAboveFloorMeters,
        double sectionBoxBelowFloorMeters = Temp3DViewScope.DefaultBelowFloorMeters,
        bool keep3DTempViewsForDebug = false,
        IReadOnlyList<string>? unitCategories = null)

    {
        if (document is null)
        {
            throw new ArgumentNullException(nameof(document));
        }

        _document = document;
        ZoneCatalog zoneCatalog = ZoneCatalog.CreateDefault();
        _zoneCatalog = zoneCatalog;
        _rules = GisRulesSourceFactory.For(document);
        _unitGeometrySource = UnitExportSettingsResolver.ResolveGeometrySource(unitSource, unitGeometrySource);
        _unitAttributeSource = UnitExportSettingsResolver.ResolveAttributeSource(unitSource, _unitGeometrySource, unitAttributeSource);
        _unitSource = UnitExportSettingsResolver.ToLegacy(_unitGeometrySource, _unitAttributeSource);
        _roomCategoryParameterName = string.IsNullOrWhiteSpace(roomCategoryParameterName) ? "Name" : roomCategoryParameterName.Trim();
        LoadResult<ProjectMappingRules> rulesLoad = _rules.Load();
        _loadedRules = rulesLoad.Value;
        _floorAssignmentSession = new PreviewCategoryAssignmentSession(_loadedRules.FloorCategoryOverrides);
        _roomAssignmentSession = new PreviewCategoryAssignmentSession(_loadedRules.RoomCategoryOverrides);
        _familyCategoryOverrides = _loadedRules.FamilyCategoryOverrides;
        _acceptedOpeningFamilies = _loadedRules.AcceptedOpeningFamilies;
        List<string> gisModelWarnings = new();
        GisModelSettings gisModelSettings = GisModelSettings.Load(document, gisModelWarnings);
        _stairDrawingSettings = gisModelSettings.StairDrawingSettings;
        _fieldList = gisModelSettings.LoadFieldList(gisModelWarnings);
        gisModelWarnings.AddRange(FloorGeoPackageExporter.GisStandardWarnings(GisStandardStateReader.Check(document)));
        _loadWarnings = rulesLoad.Warnings
            .Concat(gisModelWarnings)
            .ToList();
        _preparer = new FloorExportDataPreparer(document, zoneCatalog);
        _contextProvider = new ViewExportContextProvider(document);
        _metadataProvider = new PreviewExportMetadataProvider();
        _paletteResolver = new PreviewPaletteResolver();
        _supportedCategories = zoneCatalog.GetKnownCategories(includeUnspecified: true);
        _geometryRepairOptions = (geometryRepairOptions ?? new GeometryRepairOptions()).GetEffectiveOptions();
        _linkExportOptions = linkExportOptions?.Clone() ?? new LinkExportOptions();
        _activeSchemaProfile = _fieldList.ApplyTo(activeSchemaProfile);
        _simplifyStairUnits = simplifyStairUnits;
        _simplifyEscalatorUnits = simplifyEscalatorUnits;
        _use3DSectionBoxExport = use3DSectionBoxExport;
        _sectionBoxAboveFloorMeters =
            (sectionBoxAboveFloorMeters > 0d && !double.IsNaN(sectionBoxAboveFloorMeters) && !double.IsInfinity(sectionBoxAboveFloorMeters))
                ? sectionBoxAboveFloorMeters
                : Temp3DViewScope.DefaultAboveFloorMeters;
        _sectionBoxBelowFloorMeters =
            (!double.IsNaN(sectionBoxBelowFloorMeters) && !double.IsInfinity(sectionBoxBelowFloorMeters))
                ? sectionBoxBelowFloorMeters
                : Temp3DViewScope.DefaultBelowFloorMeters;
        _keep3DTempViewsForDebug = keep3DTempViewsForDebug;
        _unitCategories = unitCategories ?? Array.Empty<string>();
    }

    public IReadOnlyList<string> GetSupportedFloorCategories()
    {
        return _supportedCategories;
    }

    public string GetAssignmentSourceLabel()
    {
        return _unitAttributeSource switch
        {
            UnitAttributeSource.Rooms => $"Room Values ({_roomCategoryParameterName})",
            UnitAttributeSource.Hybrid => $"Hybrid ({_roomCategoryParameterName} + Floor fallback)",
            _ => "Floor Types",
        };
    }

    /// <summary>"Saved for station ..." when assignments are saved to the station's rules file; null for this PC's.</summary>
    public string? RulesSavedStatus => _rules.SavedStatus;

    public string RulesStationName => _rules.StationName;

    public bool HasPendingFloorCategoryChanges =>
        _floorAssignmentSession.HasPendingChanges || _roomAssignmentSession.HasPendingChanges;

    public void StageFloorCategoryOverride(string key, string category, IEnumerable<string?>? sourceKinds = null)
    {
        PreviewCategoryAssignmentRouter.StageOverride(
            _unitAttributeSource,
            _floorAssignmentSession,
            _roomAssignmentSession,
            key,
            category,
            sourceKinds);
    }

    public void StageClearFloorCategoryOverride(string key, IEnumerable<string?>? sourceKinds = null)
    {
        PreviewCategoryAssignmentRouter.StageClearOverride(
            _unitAttributeSource,
            _floorAssignmentSession,
            _roomAssignmentSession,
            key,
            sourceKinds);
    }

    public void ApplyPendingFloorCategoryOverrides()
    {
        if (!HasPendingFloorCategoryChanges)
        {
            return;
        }

        IReadOnlyDictionary<string, string> floor = _floorAssignmentSession.HasPendingChanges
            ? _floorAssignmentSession.ApplyPendingChanges()
            : _loadedRules.FloorCategoryOverrides;
        IReadOnlyDictionary<string, string> room = _roomAssignmentSession.HasPendingChanges
            ? _roomAssignmentSession.ApplyPendingChanges()
            : _loadedRules.RoomCategoryOverrides;
        ProjectMappingRules saved = ProjectMappingRules.Create(
            floor,
            room,
            _loadedRules.FamilyCategoryOverrides,
            _loadedRules.AcceptedOpeningFamilies);
        _rules.Save(_loadedRules, saved);
        _loadedRules = saved;
    }

    public void DiscardPendingFloorCategoryOverrides()
    {
        _floorAssignmentSession.DiscardPendingChanges();
        _roomAssignmentSession.DiscardPendingChanges();
    }

    public PreviewViewData PrepareView(ViewPlan view, ExportFeatureType featureTypes)
    {
        if (view is null)
        {
            throw new ArgumentNullException(nameof(view));
        }

        ExportFeatureType previewFeatureTypes = featureTypes & ExportFeatureType.All;
        if (previewFeatureTypes == ExportFeatureType.None)
        {
            throw new ArgumentException("Preview requires at least one feature type.", nameof(featureTypes));
        }

        Temp3DViewScope? threeDViewScope = null;
        Temp3DViewScope? verticalFallbackScope = null;
        string? threeDScopeError = null;
        if (_use3DSectionBoxExport)
        {
            try
            {
                threeDViewScope = new Temp3DViewScope(
                    _document,
                    new[] { view },
                    _sectionBoxAboveFloorMeters,
                    _sectionBoxBelowFloorMeters,
                    _keep3DTempViewsForDebug,
                    projectBounds: _projectBounds,
                    projectBoundsFactory: () => _projectBounds ??= Temp3DViewScope.ProjectBounds.Compute(_document));
                // Explicit 3D section-box opt-in: materialize 3D view upfront for consistent whole-view extraction.
                threeDViewScope.EnsureCreated();
            }
            catch (Exception ex)
            {
                threeDScopeError = $"{ex.GetType().Name}: {ex.Message}";
            }
        }
        else
        {
            try
            {
                // Lazy fallback-only scope: creates zero temporary 3D views unless a non-parametric fallback triggers it.
                verticalFallbackScope = new Temp3DViewScope(
                    _document,
                    new[] { view },
                    _sectionBoxAboveFloorMeters,
                    _sectionBoxBelowFloorMeters,
                    keepViewsForInspection: false,
                    projectBounds: _projectBounds,
                    projectBoundsFactory: () => _projectBounds ??= Temp3DViewScope.ProjectBounds.Compute(_document));
            }
            catch (Exception ex)
            {
                threeDScopeError = $"{ex.GetType().Name}: {ex.Message}";
            }
        }

        try
        {
            IReadOnlyList<ViewExportContext>? prebuiltContexts = (threeDViewScope != null || verticalFallbackScope != null)
                ? _contextProvider.BuildContexts(
                    new[] { view },
                    _zoneCatalog,
                    _familyCategoryOverrides,
                    _acceptedOpeningFamilies,
                    _linkExportOptions,
                    threeDViewScope,
                    verticalFallbackThreeDViewScope: verticalFallbackScope)
                : null;

            PreparedViewExportData prepared = _preparer.PrepareView(
                view,
                previewFeatureTypes,
                _metadataProvider,
                new FloorExportPreparationOptions
                {
                    FloorCategoryOverrides = _floorAssignmentSession.GetEffectiveOverrides(),
                    RoomCategoryOverrides = _roomAssignmentSession.GetEffectiveOverrides(),
                    FamilyCategoryOverrides = _familyCategoryOverrides,
                    AcceptedOpeningFamilies = _acceptedOpeningFamilies,
                    InitialWarnings = _loadWarnings,
                    GeometryRepairOptions = _geometryRepairOptions,
                    UnitSource = _unitSource,
                    UnitGeometrySource = _unitGeometrySource,
                    UnitAttributeSource = _unitAttributeSource,
                    RoomCategoryParameterName = _roomCategoryParameterName,
                    LinkExportOptions = _linkExportOptions,
                    ActiveSchemaProfile = _activeSchemaProfile,
                    SimplifyStairUnits = _simplifyStairUnits,
                    SimplifyEscalatorUnits = _simplifyEscalatorUnits,
                    StairDrawingSettings = _stairDrawingSettings,
                    UnitCategories = _unitCategories,
                    ViewContexts = prebuiltContexts,
                });
            return BuildPreviewViewData(prepared, threeDViewScope, verticalFallbackScope, threeDScopeError);
        }
        finally
        {
            threeDViewScope?.Dispose();
            verticalFallbackScope?.Dispose();
        }
    }

    private PreviewViewData BuildPreviewViewData(
        PreparedViewExportData prepared,
        Temp3DViewScope? threeDViewScope,
        Temp3DViewScope? verticalFallbackScope,
        string? threeDScopeError)
    {
        List<PreviewFeatureData> features = new();

        if (prepared.UnitLayer != null)
        {
            foreach (ExportPolygon feature in prepared.UnitLayer.Features.OfType<ExportPolygon>())
            {
                string category = ReadString(feature.Attributes, "category");
                string? fallbackFillColor = ReadString(feature.Attributes, "preview_fill_color");
                string? stairVisibilityWarning = ReadNullableString(feature.Attributes, "stair_visibility_warning");
                features.Add(
                    new PreviewFeatureData(
                        ExportFeatureType.Unit,
                        feature,
                        ReadNullableLong(feature.Attributes, "source_element_id"),
                        ReadString(feature.Attributes, "id"),
                        category,
                        ReadString(feature.Attributes, "restrict"),
                        ReadString(feature.Attributes, "name"),
                        ReadNullableString(feature.Attributes, "source_label"),
                        _paletteResolver.ResolveFillColor(category, fallbackFillColor),
                        UnitStrokeColorHex,
                        ReadNullableString(feature.Attributes, "assignment_source_kind"),
                        ReadNullableString(feature.Attributes, "assignment_mapping_key") ?? ReadNullableString(feature.Attributes, "source_floor_type_name"),
                        ReadNullableString(feature.Attributes, "assignment_parsed_candidate") ?? ReadNullableString(feature.Attributes, "parsed_zone_candidate"),
                        ReadNullableString(feature.Attributes, "assignment_parameter_name"),
                        ReadBool(feature.Attributes, "is_unassigned"),
                        ReadResolutionSource(feature.Attributes, "category_resolution_source"),
                        ReadBool(feature.Attributes, "is_unassigned") || !string.IsNullOrWhiteSpace(stairVisibilityWarning),
                        ReadNullableString(feature.Attributes, "stair_visibility_source"),
                        ReadNullableInt(feature.Attributes, "stair_visibility_evidence_count"),
                        ReadNullableInt(feature.Attributes, "stair_visibility_candidate_count"),
                        ReadNullableBool(feature.Attributes, "stair_visibility_mask_applied"),
                        stairVisibilityWarning));
            }
        }

        if (prepared.OpeningLayer != null)
        {
            foreach (ExportLineString feature in prepared.OpeningLayer.Features.OfType<ExportLineString>())
            {
                features.Add(
                    new PreviewFeatureData(
                        ExportFeatureType.Opening,
                        feature,
                        ReadNullableLong(feature.Attributes, "element_id"),
                        ReadString(feature.Attributes, "id"),
                        ReadString(feature.Attributes, "category"),
                        null,
                        null,
                        ReadNullableString(feature.Attributes, "source_label"),
                        OpeningStrokeColorHex,
                        OpeningStrokeColorHex,
                        hasWarning: !ReadBool(feature.Attributes, "is_snapped_to_outline", defaultValue: true)));
            }
        }

        if (prepared.DetailLayer != null)
        {
            foreach (ExportLineString feature in prepared.DetailLayer.Features.OfType<ExportLineString>())
            {
                string? stairVisibilityWarning = ReadNullableString(feature.Attributes, "stair_visibility_warning");
                features.Add(
                    new PreviewFeatureData(
                        ExportFeatureType.Detail,
                        feature,
                        ReadNullableLong(feature.Attributes, "element_id"),
                        ReadString(feature.Attributes, "id"),
                        "detail",
                        null,
                        null,
                        ReadNullableString(feature.Attributes, "source_label"),
                        "666666",
                        "666666",
                        hasWarning: !string.IsNullOrWhiteSpace(stairVisibilityWarning),
                        stairVisibilitySource: ReadNullableString(feature.Attributes, "stair_visibility_source"),
                        stairVisibilityEvidenceCount: ReadNullableInt(feature.Attributes, "stair_visibility_evidence_count"),
                        stairVisibilityCandidateCount: ReadNullableInt(feature.Attributes, "stair_visibility_candidate_count"),
                        stairVisibilityMaskApplied: ReadNullableBool(feature.Attributes, "stair_visibility_mask_applied"),
                        stairVisibilityWarning: stairVisibilityWarning));
            }
        }

        if (prepared.LevelLayer != null)
        {
            foreach (ExportPolygon feature in prepared.LevelLayer.Features.OfType<ExportPolygon>())
            {
                features.Add(
                    new PreviewFeatureData(
                        ExportFeatureType.Level,
                        feature,
                        null,
                        ReadString(feature.Attributes, "id"),
                        "level",
                        null,
                        ReadString(feature.Attributes, "name"),
                        ReadNullableString(feature.Attributes, "name"),
                        "DDE7F0",
                        "607D8B"));
            }
        }

        if (prepared.FixtureLayer != null)
        {
            foreach (ExportPolygon feature in prepared.FixtureLayer.Features.OfType<ExportPolygon>())
            {
                features.Add(
                    new PreviewFeatureData(
                        ExportFeatureType.Fixture,
                        feature,
                        null,
                        ReadString(feature.Attributes, "id"),
                        "fixture",
                        null,
                        ReadString(feature.Attributes, "name"),
                        ReadNullableString(feature.Attributes, "name"),
                        "D4C5A9",
                        "8D6E63"));
            }
        }

        Bounds2D bounds = FeatureBoundsCalculator.FromFeatures(features.Select(x => x.Feature));
        List<PreviewUnassignedFloorGroup> unassignedFloors = BuildUnassignedFloorGroups(features);
        List<string> sourceLabels = features
            .Select(feature => feature.SourceLabel)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(value => value, StringComparer.OrdinalIgnoreCase)
            .ToList();
        List<string> combinedWarnings = new();
        combinedWarnings.Add(string.Format(
            CultureInfo.InvariantCulture,
            "[3D] _use3DSectionBoxExport={0}, _sectionBoxAboveFloorMeters={1:0.##}",
            _use3DSectionBoxExport,
            _sectionBoxAboveFloorMeters));
        if (threeDScopeError != null)
        {
            combinedWarnings.Add($"[3D] Temp3DViewScope construction failed: {threeDScopeError}");
        }
        else if (threeDViewScope != null)
        {
            combinedWarnings.Add(string.Format(
                CultureInfo.InvariantCulture,
                "[3D] Temp3DViewScope created {0} view(s)",
                threeDViewScope.CreatedViewCount));
            foreach (Temp3DViewScope.SectionBoxDiagnostic d in threeDViewScope.Diagnostics)
            {
                string floorZ = d.FloorTopZFeet.HasValue
                    ? d.FloorTopZFeet.Value.ToString("0.0", CultureInfo.InvariantCulture)
                    : "n/a";
                combinedWarnings.Add(string.Format(
                    CultureInfo.InvariantCulture,
                    "[3D] view='{0}' xy={1} rot={2:0.#}deg z={3} X=[{4:0.0},{5:0.0}]ft Y=[{6:0.0},{7:0.0}]ft Z=[{8:0.0},{9:0.0}]ft (level.Elev={10:0.0}ft, level.ProjElev={11:0.0}ft, floor_top={12}ft)",
                    d.PlanViewName,
                    d.Source,
                    d.RotationDegrees,
                    d.ZSource,
                    d.MinXFeet, d.MaxXFeet,
                    d.MinYFeet, d.MaxYFeet,
                    d.ZMinFeet, d.ZMaxFeet,
                    d.LevelElevationFeet,
                    d.LevelProjectElevationFeet,
                    floorZ));
            }
        }

        if (threeDViewScope != null && threeDViewScope.Warnings.Count > 0)
        {
            combinedWarnings.AddRange(threeDViewScope.Warnings);
        }

        if (verticalFallbackScope != null && verticalFallbackScope.Warnings.Count > 0)
        {
            combinedWarnings.AddRange(verticalFallbackScope.Warnings);
        }

        combinedWarnings.AddRange(prepared.Warnings);

        return new PreviewViewData(
            prepared.View.Id.Value,
            prepared.View.Name,
            prepared.Level.Name,
            features,
            unassignedFloors,
            combinedWarnings,
            sourceLabels,
            bounds,
            _unitSource,
            _roomCategoryParameterName);
    }

    /// <summary>
    /// Builds a reprojector bound to the assignment overrides currently in effect
    /// (staged changes included). Cheap to construct; reuse it across the views of
    /// a single refresh so the override dictionaries are only built once.
    /// </summary>
    public PreviewCategoryReprojector CreateCategoryReprojector()
    {
        return new PreviewCategoryReprojector(
            _zoneCatalog,
            _floorAssignmentSession.GetEffectiveOverrides(),
            _roomAssignmentSession.GetEffectiveOverrides(),
            _paletteResolver);
    }

    /// <summary>
    /// Re-resolves category fields on an already-extracted view. Geometry, bounds and
    /// warnings carry over untouched, because an assignment change cannot affect them.
    /// This is what makes a remap cost no Revit work at all.
    /// </summary>
    public PreviewViewData ReprojectCategories(
        PreviewViewData viewData,
        PreviewCategoryReprojector reprojector)
    {
        if (viewData is null)
        {
            throw new ArgumentNullException(nameof(viewData));
        }

        IReadOnlyList<PreviewFeatureData> features = ReprojectCategories(viewData.Features, reprojector);
        return new PreviewViewData(
            viewData.ViewId,
            viewData.ViewName,
            viewData.LevelName,
            features,
            BuildUnassignedFloorGroups(features),
            viewData.Warnings,
            viewData.AvailableSourceLabels,
            viewData.Bounds,
            viewData.UnitSource,
            viewData.RoomCategoryParameterName);
    }

    /// <summary>
    /// Re-resolves category fields on a feature list, preserving each feature's geometry.
    /// Non-unit features and units without an assignment key pass through unchanged.
    /// </summary>
    public IReadOnlyList<PreviewFeatureData> ReprojectCategories(
        IReadOnlyList<PreviewFeatureData> features,
        PreviewCategoryReprojector reprojector)
    {
        if (features is null)
        {
            throw new ArgumentNullException(nameof(features));
        }

        if (reprojector is null)
        {
            throw new ArgumentNullException(nameof(reprojector));
        }

        List<PreviewFeatureData> reprojected = new(features.Count);
        foreach (PreviewFeatureData feature in features)
        {
            // A category from the model's own parameters does not depend on per-PC overrides.
            if (feature.FeatureType != ExportFeatureType.Unit ||
                string.IsNullOrWhiteSpace(feature.AssignmentMappingKey) ||
                feature.CategoryResolutionSource == FloorCategoryResolutionSource.TypeParameter ||
                feature.CategoryResolutionSource == FloorCategoryResolutionSource.InstanceParameter)
            {
                reprojected.Add(feature);
                continue;
            }

            ReprojectedPreviewCategory resolved = reprojector.Reproject(
                feature.AssignmentSourceKind,
                feature.AssignmentMappingKey,
                feature.AssignmentParsedCandidate,
                feature.AssignmentParameterName);

            reprojected.Add(feature.WithResolvedCategory(
                resolved.Category,
                resolved.Restriction,
                resolved.FillColorHex,
                resolved.IsUnassigned,
                resolved.ResolutionSource));
        }

        return reprojected;
    }

    private List<PreviewUnassignedFloorGroup> BuildUnassignedFloorGroups(
        IReadOnlyList<PreviewFeatureData> features)
    {
        return features
            .Where(feature => feature.FeatureType == ExportFeatureType.Unit &&
                              feature.IsUnassigned &&
                              !string.IsNullOrWhiteSpace(feature.AssignmentMappingKey))
            .GroupBy(feature => $"{feature.AssignmentSourceKind}|{feature.AssignmentParameterName}|{feature.AssignmentMappingKey}", StringComparer.Ordinal)
            .OrderBy(group => group.First().AssignmentMappingKey, StringComparer.OrdinalIgnoreCase)
            .Select(group =>
            {
                PreviewFeatureData first = group.First();
                return new PreviewUnassignedFloorGroup(
                    first.AssignmentMappingKey!,
                    group.Select(feature => feature.AssignmentParsedCandidate)
                        .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)),
                    group.Count(),
                    first.AssignmentSourceKind ?? (UnitExportSettingsResolver.UsesRoomCategoryAssignments(_unitAttributeSource) ? "room" : "floor"),
                    first.AssignmentParameterName);
            })
            .ToList();
    }

    private static string ReadString(IReadOnlyDictionary<string, object?> attributes, string key)
    {
        if (attributes.TryGetValue(key, out object? value))
        {
            return value?.ToString()?.Trim() ?? string.Empty;
        }

        return string.Empty;
    }

    private static string? ReadNullableString(IReadOnlyDictionary<string, object?> attributes, string key)
    {
        if (!attributes.TryGetValue(key, out object? value) || value == null)
        {
            return null;
        }

        string trimmed = value.ToString()?.Trim() ?? string.Empty;
        return trimmed.Length == 0 ? null : trimmed;
    }

    private static bool ReadBool(IReadOnlyDictionary<string, object?> attributes, string key, bool defaultValue = false)
    {
        if (!attributes.TryGetValue(key, out object? value) || value == null)
        {
            return defaultValue;
        }

        return value switch
        {
            bool boolValue => boolValue,
            string stringValue when bool.TryParse(stringValue, out bool parsed) => parsed,
            _ => false,
        };
    }

    private static long? ReadNullableLong(IReadOnlyDictionary<string, object?> attributes, string key)
    {
        if (!attributes.TryGetValue(key, out object? value) || value == null)
        {
            return null;
        }

        return value switch
        {
            long longValue => longValue,
            int intValue => intValue,
            string stringValue when long.TryParse(stringValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed) => parsed,
            _ => null,
        };
    }

    private static int? ReadNullableInt(IReadOnlyDictionary<string, object?> attributes, string key)
    {
        if (!attributes.TryGetValue(key, out object? value) || value == null)
        {
            return null;
        }

        return value switch
        {
            int intValue => intValue,
            long longValue when longValue >= int.MinValue && longValue <= int.MaxValue => (int)longValue,
            string stringValue when int.TryParse(stringValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) => parsed,
            _ => null,
        };
    }

    private static bool? ReadNullableBool(IReadOnlyDictionary<string, object?> attributes, string key)
    {
        if (!attributes.TryGetValue(key, out object? value) || value == null)
        {
            return null;
        }

        return value switch
        {
            bool boolValue => boolValue,
            string stringValue when bool.TryParse(stringValue, out bool parsed) => parsed,
            _ => null,
        };
    }

    private static FloorCategoryResolutionSource? ReadResolutionSource(
        IReadOnlyDictionary<string, object?> attributes,
        string key)
    {
        if (!attributes.TryGetValue(key, out object? value) || value == null)
        {
            return null;
        }

        return Enum.TryParse(value.ToString(), ignoreCase: true, out FloorCategoryResolutionSource parsed)
            ? parsed
            : null;
    }
}
