using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using RevitGeoSuite.FloorPlanExport.Core.Geometry;
using RevitGeoSuite.FloorPlanExport.Core.Models;
using RevitGeoSuite.FloorPlanExport.Extractors;

namespace RevitGeoSuite.FloorPlanExport.Export;

public sealed class ViewExportContextProvider
{
    private const double MinUsefulClipExtentFeet = 3.28d; // 1 m
    private const double FeetToMeters = 0.3048d;

    private readonly Document _document;

    public ViewExportContextProvider(Document document)
    {
        _document = document ?? throw new ArgumentNullException(nameof(document));
    }

    public IReadOnlyList<ViewExportContext> BuildContexts(
        IReadOnlyList<ViewPlan> selectedViews,
        ZoneCatalog zoneCatalog,
        IReadOnlyDictionary<string, string>? familyCategoryOverrides = null,
        IReadOnlyList<string>? acceptedOpeningFamilies = null,
        LinkExportOptions? linkExportOptions = null,
        Temp3DViewScope? threeDViewScope = null,
        ICollection<LinkCoverageProblem>? linkReadFailures = null)
    {
        if (selectedViews is null)
        {
            throw new ArgumentNullException(nameof(selectedViews));
        }

        if (zoneCatalog is null)
        {
            throw new ArgumentNullException(nameof(zoneCatalog));
        }

        bool includeLinks = linkExportOptions?.IncludeLinkedModels == true &&
                            (linkExportOptions.SelectedLinkInstanceIds?.Count ?? 0) > 0;
        IReadOnlyList<RevitLinkInstance> loadedLinkInstances = includeLinks
            ? GetLoadedLinkInstances()
            : Array.Empty<RevitLinkInstance>();
        HashSet<long> selectedLinkIds = includeLinks
            ? new HashSet<long>(linkExportOptions!.SelectedLinkInstanceIds ?? new List<long>())
            : new HashSet<long>();

        int? hostStandardVersion = GisStandardStateReader.ReadStandardVersion(_document);
        List<ViewExportContext> contexts = new(selectedViews.Count);
        foreach (ViewPlan? candidate in selectedViews)
        {
            if (candidate == null)
            {
                continue;
            }

            ViewPlan view = candidate;
            Level? level = view.GenLevel;
            if (level == null)
            {
                continue;
            }

            ClipRegion2D? clipRegion = TryGetViewClipRegion(view);
            View3D? geometryView = threeDViewScope?.GetGeometryView(view);
            if (clipRegion == null && geometryView != null)
            {
                clipRegion = TryGetSectionBoxClipRegion(geometryView);
            }

            contexts.Add(
                new ViewExportContext(
                    view,
                    level,
                    CollectFloorsInView(view.Id, clipRegion),
                    CollectHostOpeningsForLevel(view, level, clipRegion),
                    CollectRoomsInView(view.Id, clipRegion),
                    CollectStairsForLevel(view, level, clipRegion),
                    CollectFamilyUnitsForLevel(view, level, zoneCatalog, familyCategoryOverrides, clipRegion),
                    CollectOpeningInstancesInView(view.Id, acceptedOpeningFamilies, clipRegion, hostStandardVersion),
                    CollectUnsupportedOpeningInstancesInView(view.Id, acceptedOpeningFamilies, clipRegion, hostStandardVersion),
                    CollectDetailCurvesInView(view.Id, clipRegion),
                    CollectLinkedSourcesInView(
                        view.Id,
                        level,
                        zoneCatalog,
                        familyCategoryOverrides,
                        acceptedOpeningFamilies,
                        linkExportOptions,
                        loadedLinkInstances,
                        selectedLinkIds,
                        clipRegion,
                        linkReadFailures),
                    geometryView,
                    CollectColumnsInView(view.Id, zoneCatalog, familyCategoryOverrides, clipRegion)));
        }

        return contexts;
    }

    public IReadOnlyList<RevitLinkInstance> GetLoadedLinkInstances()
    {
        return new FilteredElementCollector(_document)
            .OfClass(typeof(RevitLinkInstance))
            .WhereElementIsNotElementType()
            .Cast<RevitLinkInstance>()
            .Where(instance => instance.GetLinkDocument() is Document linkedDoc &&
                               !RevitShowcaseElementFilter.IsShowcaseDocument(linkedDoc))
            .OrderBy(instance => GetLinkDisplayName(instance), StringComparer.OrdinalIgnoreCase)
            .ThenBy(instance => instance.Id.Value)
            .ToList();
    }

    /// <summary>
    /// The selected links an export cannot fully and stably cover: those not loaded, and those
    /// whose model has no model id. A selected link that no longer exists is not a problem here.
    /// Linked Forma Companion showcase documents are intentionally excluded from authoring export.
    /// </summary>
    public IReadOnlyList<LinkCoverageProblem> FindLinkCoverageProblems(LinkExportOptions? linkExportOptions)
    {
        List<LinkCoverageProblem> problems = new();
        if (linkExportOptions?.IncludeLinkedModels != true || linkExportOptions.SelectedLinkInstanceIds == null)
        {
            return problems;
        }

        foreach (long linkInstanceId in linkExportOptions.SelectedLinkInstanceIds.Distinct())
        {
            if (_document.GetElement(new ElementId(linkInstanceId)) is not RevitLinkInstance linkInstance)
            {
                continue;
            }

            Document? linkedDocument = linkInstance.GetLinkDocument();
            if (linkedDocument == null)
            {
                problems.Add(new LinkCoverageProblem(GetLinkDisplayName(linkInstance), LinkCoverageProblemKind.NotLoaded));
            }
            else if (RevitShowcaseElementFilter.IsShowcaseDocument(linkedDocument))
            {
                continue;
            }
            else if (RevitKey.IsDocumentModelKey(RevitModelKeyResolver.Resolve(linkedDocument)))
            {
                problems.Add(new LinkCoverageProblem(GetLinkDisplayName(linkInstance), LinkCoverageProblemKind.NoModelId));
            }
        }

        return problems;
    }

    private List<Floor> CollectFloorsInView(ElementId viewId, ClipRegion2D? clipRegion)
    {
        return new FilteredElementCollector(_document, viewId)
            .OfClass(typeof(Floor))
            .WhereElementIsNotElementType()
            .Cast<Floor>()
            .Where(element => !RevitShowcaseElementFilter.IsShowcaseElement(element))
            .Where(element => IsElementInClipRegion(element, clipRegion))
            .ToList();
    }

    private List<Opening> CollectHostOpeningsForLevel(ViewPlan view, Level level, ClipRegion2D? clipRegion)
    {
        Dictionary<long, Opening> openingsById = new();

        foreach (Opening opening in new FilteredElementCollector(_document, view.Id)
                     .OfClass(typeof(Opening))
                     .WhereElementIsNotElementType()
                     .Cast<Opening>())
        {
            if ((opening.Host is Floor || opening.Host == null) &&
                !RevitShowcaseElementFilter.IsShowcaseElement(opening) &&
                IsElementInClipRegion(opening, clipRegion) &&
                DoesOpeningOverlapLevel(opening, level, transformToHost: null))
            {
                openingsById[opening.Id.Value] = opening;
            }
        }

        // Document-wide pass ensures shaft and floor openings hidden by a plan view's visibility
        // settings still cut the slab occlusion mask on levels they vertically intersect.
        foreach (Opening opening in new FilteredElementCollector(_document)
                     .OfClass(typeof(Opening))
                     .WhereElementIsNotElementType()
                     .Cast<Opening>())
        {
            if (openingsById.ContainsKey(opening.Id.Value))
            {
                continue;
            }

            if ((opening.Host is Floor || opening.Host == null) &&
                !RevitShowcaseElementFilter.IsShowcaseElement(opening) &&
                !IsElementHiddenInView(opening, view) &&
                IsElementInClipRegion(opening, clipRegion) &&
                DoesOpeningOverlapLevel(opening, level, transformToHost: null))
            {
                openingsById[opening.Id.Value] = opening;
            }
        }

        return openingsById.Values.ToList();
    }

    private List<Room> CollectRoomsInView(ElementId viewId, ClipRegion2D? clipRegion)
    {
        return new FilteredElementCollector(_document, viewId)
            .OfCategory(BuiltInCategory.OST_Rooms)
            .WhereElementIsNotElementType()
            .Cast<Room>()
            .Where(room => room.Area > 0d)
            .Where(element => !RevitShowcaseElementFilter.IsShowcaseElement(element))
            .Where(element => IsElementInClipRegion(element, clipRegion))
            .ToList();
    }

    /// <summary>
    /// Collects stairs document-wide filtered by 2D clip bounds and vertical Z-span overlap with
    /// <paramref name="level"/> (plus multistory placement expansion), so a view's ViewDepth never
    /// silently drops arriving flights whose base level sits below.
    /// </summary>
    private List<Stairs> CollectStairsForLevel(ViewPlan view, Level level, ClipRegion2D? clipRegion)
    {
        return new FilteredElementCollector(_document)
            .OfClass(typeof(Stairs))
            .WhereElementIsNotElementType()
            .Cast<Stairs>()
            .Where(element => !RevitShowcaseElementFilter.IsShowcaseElement(element))
            .Where(element => !IsElementHiddenInView(element, view))
            .Where(element => IsElementInClipRegion(element, clipRegion))
            .Where(stair => DoesStairOverlapLevel(stair, level, transformToHost: null))
            .ToList();
    }

    private List<FamilyInstance> CollectFamilyUnitsForLevel(
        ViewPlan view,
        Level level,
        ZoneCatalog zoneCatalog,
        IReadOnlyDictionary<string, string>? familyCategoryOverrides,
        ClipRegion2D? clipRegion)
    {
        IReadOnlyDictionary<string, string> overrides = familyCategoryOverrides ??
            new Dictionary<string, string>(StringComparer.Ordinal);
        List<FamilyInstance> collected = new();
        HashSet<long> seenIds = new();

        // Regular family units remain view-scoped, while moving circulation (escalators and moving
        // walkways) is collected document-wide below so ViewDepth never drops arriving escalators.
        foreach (FamilyInstance instance in new FilteredElementCollector(_document, view.Id)
                     .OfClass(typeof(FamilyInstance))
                     .WhereElementIsNotElementType()
                     .Cast<FamilyInstance>())
        {
            if (RevitShowcaseElementFilter.IsShowcaseElement(instance))
            {
                continue;
            }

            if (UnitExtractor.IsMovingCirculationFamilyInstance(instance, zoneCatalog, overrides))
            {
                continue;
            }

            string familyName = UnitExtractor.GetFamilyName(instance);
            bool isMappedUnit = UnitExtractor.HasMappedGisKind(instance) ||
                                UnitExtractor.HasStandardCategory(instance) ||
                                zoneCatalog.TryGetFamilyInfo(familyName, out _) ||
                                overrides.ContainsKey(familyName);
            if (isMappedUnit &&
                IsElementInClipRegion(instance, clipRegion) &&
                seenIds.Add(instance.Id.Value))
            {
                collected.Add(instance);
            }
        }

        // Document-wide BBox + Z-span collection for escalators & moving walkways.
        foreach (FamilyInstance instance in new FilteredElementCollector(_document)
                     .OfClass(typeof(FamilyInstance))
                     .WhereElementIsNotElementType()
                     .Cast<FamilyInstance>())
        {
            if (RevitShowcaseElementFilter.IsShowcaseElement(instance) ||
                !UnitExtractor.IsMovingCirculationFamilyInstance(instance, zoneCatalog, overrides) ||
                IsElementHiddenInView(instance, view) ||
                !IsElementInClipRegion(instance, clipRegion) ||
                !DoesEscalatorOverlapLevel(instance, level, transformToHost: null))
            {
                continue;
            }

            if (seenIds.Add(instance.Id.Value))
            {
                collected.Add(instance);
            }
        }

        return collected;
    }

    private List<FamilyInstance> CollectColumnsInView(
        ElementId viewId,
        ZoneCatalog zoneCatalog,
        IReadOnlyDictionary<string, string>? familyCategoryOverrides,
        ClipRegion2D? clipRegion)
    {
        IReadOnlyDictionary<string, string> overrides = familyCategoryOverrides ??
            new Dictionary<string, string>(StringComparer.Ordinal);
        return new FilteredElementCollector(_document, viewId)
            .OfClass(typeof(FamilyInstance))
            .WherePasses(ColumnCategoryFilter)
            .WhereElementIsNotElementType()
            .Cast<FamilyInstance>()
            .Where(instance => !RevitShowcaseElementFilter.IsShowcaseElement(instance))
            .Where(instance =>
            {
                // A column family already mapped as a family unit is collected by
                // CollectFamilyUnitsInView; the existing mapping wins to avoid double export.
                string familyName = UnitExtractor.GetFamilyName(instance);
                return !UnitExtractor.HasMappedGisKind(instance) &&
                       !UnitExtractor.HasStandardCategory(instance) &&
                       !zoneCatalog.TryGetFamilyInfo(familyName, out _) &&
                       !overrides.ContainsKey(familyName);
            })
            .Where(element => IsElementInClipRegion(element, clipRegion))
            .ToList();
    }

    private static ElementMulticategoryFilter ColumnCategoryFilter { get; } = new(
        new List<BuiltInCategory> { BuiltInCategory.OST_Columns, BuiltInCategory.OST_StructuralColumns });

    private List<FamilyInstance> CollectOpeningInstancesInView(
        ElementId viewId,
        IReadOnlyList<string>? acceptedOpeningFamilies,
        ClipRegion2D? clipRegion,
        int? standardVersion)
    {
        return new FilteredElementCollector(_document, viewId)
            .OfClass(typeof(FamilyInstance))
            .WhereElementIsNotElementType()
            .Cast<FamilyInstance>()
            .Where(instance => !RevitShowcaseElementFilter.IsShowcaseElement(instance))
            .Where(instance => OpeningFamilyClassifier.IsAcceptedOpening(instance, acceptedOpeningFamilies, standardVersion))
            .Where(element => IsElementInClipRegion(element, clipRegion))
            .ToList();
    }

    private List<FamilyInstance> CollectUnsupportedOpeningInstancesInView(
        ElementId viewId,
        IReadOnlyList<string>? acceptedOpeningFamilies,
        ClipRegion2D? clipRegion,
        int? standardVersion)
    {
        return new FilteredElementCollector(_document, viewId)
            .OfClass(typeof(FamilyInstance))
            .WhereElementIsNotElementType()
            .Cast<FamilyInstance>()
            .Where(instance => !RevitShowcaseElementFilter.IsShowcaseElement(instance))
            .Where(instance => IsUnsupportedOpening(instance, acceptedOpeningFamilies, standardVersion))
            .Where(element => IsElementInClipRegion(element, clipRegion))
            .ToList();
    }

    private List<CurveElement> CollectDetailCurvesInView(ElementId viewId, ClipRegion2D? clipRegion)
    {
        return new FilteredElementCollector(_document, viewId)
            .OfClass(typeof(CurveElement))
            .WhereElementIsNotElementType()
            .Cast<CurveElement>()
            .Where(element => !RevitShowcaseElementFilter.IsShowcaseElement(element))
            .Where(element => IsElementInClipRegion(element, clipRegion))
            .ToList();
    }

    private List<LinkedViewSourceContext> CollectLinkedSourcesInView(
        ElementId viewId,
        Level hostLevel,
        ZoneCatalog zoneCatalog,
        IReadOnlyDictionary<string, string>? familyCategoryOverrides,
        IReadOnlyList<string>? acceptedOpeningFamilies,
        LinkExportOptions? linkExportOptions,
        IReadOnlyList<RevitLinkInstance> loadedLinkInstances,
        ISet<long> selectedLinkIds,
        ClipRegion2D? clipRegion,
        ICollection<LinkCoverageProblem>? linkReadFailures)
    {
        if (linkExportOptions == null || !linkExportOptions.IncludeLinkedModels)
        {
            return new List<LinkedViewSourceContext>();
        }

        if (selectedLinkIds.Count == 0)
        {
            return new List<LinkedViewSourceContext>();
        }

        List<LinkedViewSourceContext> linkedSources = new();
        foreach (RevitLinkInstance linkInstance in loadedLinkInstances)
        {
            if (!selectedLinkIds.Contains(linkInstance.Id.Value))
            {
                continue;
            }

            Document? linkedDocument = linkInstance.GetLinkDocument();
            if (linkedDocument == null)
            {
                continue;
            }

            if (RevitShowcaseElementFilter.IsShowcaseDocument(linkedDocument))
            {
                continue;
            }

            try
            {
                Transform linkTransform = linkInstance.GetTotalTransform();
                int? linkedStandardVersion = GisStandardStateReader.ReadStandardVersion(linkedDocument);

                linkedSources.Add(
                    new LinkedViewSourceContext(
                        linkInstance,
                        linkedDocument,
                        linkTransform,
                        DocumentProjectKeyBuilder.Create(linkedDocument),
                        DocumentProjectKeyBuilder.CreateDisplayName(linkedDocument),
                        CollectFloorsInLinkView(viewId, linkInstance.Id, linkTransform, clipRegion),
                        CollectRoomsInLinkView(viewId, linkInstance.Id, linkTransform, clipRegion),
                        CollectStairsInLink(linkedDocument, linkTransform, hostLevel, clipRegion),
                        CollectFamilyUnitsInLinkView(viewId, linkInstance.Id, linkedDocument, hostLevel, zoneCatalog, familyCategoryOverrides, linkTransform, clipRegion),
                        CollectOpeningInstancesInLinkView(viewId, linkInstance.Id, acceptedOpeningFamilies, linkTransform, clipRegion, linkedStandardVersion),
                        CollectUnsupportedOpeningInstancesInLinkView(viewId, linkInstance.Id, acceptedOpeningFamilies, linkTransform, clipRegion, linkedStandardVersion),
                        CollectDetailCurvesInLinkView(viewId, linkInstance.Id, linkTransform, clipRegion),
                        CollectColumnsInLinkView(viewId, linkInstance.Id, zoneCatalog, familyCategoryOverrides, linkTransform, clipRegion),
                        CollectSlabOpeningsInLink(linkedDocument, linkTransform, hostLevel, clipRegion)));
            }
            catch (Exception ex)
            {
                // Some host view/link combinations cannot be queried with Revit's linked-view
                // collector. The link is skipped for this view; an export that must cover every
                // link stops on the recorded failure.
                linkReadFailures?.Add(new LinkCoverageProblem(
                    GetLinkDisplayName(linkInstance),
                    LinkCoverageProblemKind.ReadFailed,
                    $"view '{_document.GetElement(viewId)?.Name}': {ex.Message}"));
            }
        }

        return linkedSources;
    }

    private List<Floor> CollectFloorsInLinkView(
        ElementId viewId, ElementId linkInstanceId, Transform linkTransform, ClipRegion2D? clipRegion)
    {
        return new FilteredElementCollector(_document, viewId, linkInstanceId)
            .OfClass(typeof(Floor))
            .WhereElementIsNotElementType()
            .Cast<Floor>()
            .Where(element => !RevitShowcaseElementFilter.IsShowcaseElement(element))
            .Where(element => IsLinkedElementInClipRegion(element, linkTransform, clipRegion))
            .ToList();
    }

    private List<Room> CollectRoomsInLinkView(
        ElementId viewId, ElementId linkInstanceId, Transform linkTransform, ClipRegion2D? clipRegion)
    {
        return new FilteredElementCollector(_document, viewId, linkInstanceId)
            .OfCategory(BuiltInCategory.OST_Rooms)
            .WhereElementIsNotElementType()
            .Cast<Room>()
            .Where(room => room.Area > 0d)
            .Where(element => !RevitShowcaseElementFilter.IsShowcaseElement(element))
            .Where(element => IsLinkedElementInClipRegion(element, linkTransform, clipRegion))
            .ToList();
    }

    private List<Stairs> CollectStairsInLink(
        Document linkedDocument, Transform linkTransform, Level hostLevel, ClipRegion2D? clipRegion)
    {
        return new FilteredElementCollector(linkedDocument)
            .OfClass(typeof(Stairs))
            .WhereElementIsNotElementType()
            .Cast<Stairs>()
            .Where(element => !RevitShowcaseElementFilter.IsShowcaseElement(element))
            .Where(element => IsLinkedElementInClipRegion(element, linkTransform, clipRegion))
            .Where(stair => DoesStairOverlapLevel(stair, hostLevel, linkTransform))
            .ToList();
    }

    private List<Opening> CollectSlabOpeningsInLink(
        Document linkedDocument, Transform linkTransform, Level hostLevel, ClipRegion2D? clipRegion)
    {
        return new FilteredElementCollector(linkedDocument)
            .OfClass(typeof(Opening))
            .WhereElementIsNotElementType()
            .Cast<Opening>()
            .Where(opening => opening.Host is Floor || opening.Host == null)
            .Where(element => !RevitShowcaseElementFilter.IsShowcaseElement(element))
            .Where(element => IsLinkedElementInClipRegion(element, linkTransform, clipRegion))
            .Where(opening => DoesOpeningOverlapLevel(opening, hostLevel, linkTransform))
            .ToList();
    }

    private List<FamilyInstance> CollectFamilyUnitsInLinkView(
        ElementId viewId,
        ElementId linkInstanceId,
        Document linkedDocument,
        Level hostLevel,
        ZoneCatalog zoneCatalog,
        IReadOnlyDictionary<string, string>? familyCategoryOverrides,
        Transform linkTransform,
        ClipRegion2D? clipRegion)
    {
        IReadOnlyDictionary<string, string> overrides = familyCategoryOverrides ??
            new Dictionary<string, string>(StringComparer.Ordinal);
        List<FamilyInstance> collected = new();
        HashSet<long> seenIds = new();

        foreach (FamilyInstance instance in new FilteredElementCollector(_document, viewId, linkInstanceId)
                     .OfClass(typeof(FamilyInstance))
                     .WhereElementIsNotElementType()
                     .Cast<FamilyInstance>())
        {
            if (RevitShowcaseElementFilter.IsShowcaseElement(instance) ||
                UnitExtractor.IsMovingCirculationFamilyInstance(instance, zoneCatalog, overrides))
            {
                continue;
            }

            string familyName = UnitExtractor.GetFamilyName(instance);
            bool isMappedUnit = UnitExtractor.HasMappedGisKind(instance) ||
                                UnitExtractor.HasStandardCategory(instance) ||
                                zoneCatalog.TryGetFamilyInfo(familyName, out _) ||
                                overrides.ContainsKey(familyName);
            if (isMappedUnit &&
                IsLinkedElementInClipRegion(instance, linkTransform, clipRegion) &&
                seenIds.Add(instance.Id.Value))
            {
                collected.Add(instance);
            }
        }

        // Document-wide BBox + Z-span collection for linked escalators & moving walkways.
        foreach (FamilyInstance instance in new FilteredElementCollector(linkedDocument)
                     .OfClass(typeof(FamilyInstance))
                     .WhereElementIsNotElementType()
                     .Cast<FamilyInstance>())
        {
            if (RevitShowcaseElementFilter.IsShowcaseElement(instance) ||
                !UnitExtractor.IsMovingCirculationFamilyInstance(instance, zoneCatalog, overrides) ||
                !IsLinkedElementInClipRegion(instance, linkTransform, clipRegion) ||
                !DoesEscalatorOverlapLevel(instance, hostLevel, linkTransform))
            {
                continue;
            }

            if (seenIds.Add(instance.Id.Value))
            {
                collected.Add(instance);
            }
        }

        return collected;
    }

    private List<FamilyInstance> CollectColumnsInLinkView(
        ElementId viewId,
        ElementId linkInstanceId,
        ZoneCatalog zoneCatalog,
        IReadOnlyDictionary<string, string>? familyCategoryOverrides,
        Transform linkTransform,
        ClipRegion2D? clipRegion)
    {
        IReadOnlyDictionary<string, string> overrides = familyCategoryOverrides ??
            new Dictionary<string, string>(StringComparer.Ordinal);
        return new FilteredElementCollector(_document, viewId, linkInstanceId)
            .OfClass(typeof(FamilyInstance))
            .WherePasses(ColumnCategoryFilter)
            .WhereElementIsNotElementType()
            .Cast<FamilyInstance>()
            .Where(instance => !RevitShowcaseElementFilter.IsShowcaseElement(instance))
            .Where(instance =>
            {
                string familyName = UnitExtractor.GetFamilyName(instance);
                return !UnitExtractor.HasMappedGisKind(instance) &&
                       !UnitExtractor.HasStandardCategory(instance) &&
                       !zoneCatalog.TryGetFamilyInfo(familyName, out _) &&
                       !overrides.ContainsKey(familyName);
            })
            .Where(element => IsLinkedElementInClipRegion(element, linkTransform, clipRegion))
            .ToList();
    }

    private List<FamilyInstance> CollectOpeningInstancesInLinkView(
        ElementId viewId,
        ElementId linkInstanceId,
        IReadOnlyList<string>? acceptedOpeningFamilies,
        Transform linkTransform,
        ClipRegion2D? clipRegion,
        int? standardVersion)
    {
        return new FilteredElementCollector(_document, viewId, linkInstanceId)
            .OfClass(typeof(FamilyInstance))
            .WhereElementIsNotElementType()
            .Cast<FamilyInstance>()
            .Where(instance => !RevitShowcaseElementFilter.IsShowcaseElement(instance))
            .Where(instance => OpeningFamilyClassifier.IsAcceptedOpening(instance, acceptedOpeningFamilies, standardVersion))
            .Where(element => IsLinkedElementInClipRegion(element, linkTransform, clipRegion))
            .ToList();
    }

    private List<FamilyInstance> CollectUnsupportedOpeningInstancesInLinkView(
        ElementId viewId,
        ElementId linkInstanceId,
        IReadOnlyList<string>? acceptedOpeningFamilies,
        Transform linkTransform,
        ClipRegion2D? clipRegion,
        int? standardVersion)
    {
        return new FilteredElementCollector(_document, viewId, linkInstanceId)
            .OfClass(typeof(FamilyInstance))
            .WhereElementIsNotElementType()
            .Cast<FamilyInstance>()
            .Where(instance => !RevitShowcaseElementFilter.IsShowcaseElement(instance))
            .Where(instance => IsUnsupportedOpening(instance, acceptedOpeningFamilies, standardVersion))
            .Where(element => IsLinkedElementInClipRegion(element, linkTransform, clipRegion))
            .ToList();
    }

    private List<CurveElement> CollectDetailCurvesInLinkView(
        ElementId viewId, ElementId linkInstanceId, Transform linkTransform, ClipRegion2D? clipRegion)
    {
        return new FilteredElementCollector(_document, viewId, linkInstanceId)
            .OfClass(typeof(CurveElement))
            .WhereElementIsNotElementType()
            .Cast<CurveElement>()
            .Where(element => !RevitShowcaseElementFilter.IsShowcaseElement(element))
            .Where(element => IsLinkedElementInClipRegion(element, linkTransform, clipRegion))
            .ToList();
    }

    private static string GetLinkDisplayName(RevitLinkInstance linkInstance)
    {
        if (linkInstance == null)
        {
            return string.Empty;
        }

        string name = linkInstance.Name?.Trim() ?? string.Empty;
        if (name.Length > 0)
        {
            return name;
        }

        Document? linkedDocument = linkInstance.GetLinkDocument();
        return linkedDocument == null
            ? $"Link {linkInstance.Id.Value}"
            : DocumentProjectKeyBuilder.CreateDisplayName(linkedDocument);
    }

    private static bool IsUnsupportedOpening(
        FamilyInstance instance,
        IReadOnlyList<string>? acceptedOpeningFamilies,
        int? standardVersion)
    {
        if (instance == null)
        {
            return false;
        }

        Category? category = instance.Category;
        if (category == null)
        {
            return false;
        }

        BuiltInCategory categoryId = (BuiltInCategory)(int)category.Id.Value;
        bool isDoorOrWindow = categoryId == BuiltInCategory.OST_Doors || categoryId == BuiltInCategory.OST_Windows;
        return isDoorOrWindow && !OpeningFamilyClassifier.IsAcceptedOpening(instance, acceptedOpeningFamilies, standardVersion);
    }

    private static ClipRegion2D? TryGetSectionBoxClipRegion(View3D view3D)
    {
        if (view3D == null || !view3D.IsSectionBoxActive)
        {
            return null;
        }

        BoundingBoxXYZ? box;
        try
        {
            box = view3D.GetSectionBox();
        }
        catch (Exception)
        {
            return null;
        }

        if (box == null)
        {
            return null;
        }

        Transform t = box.Transform ?? Transform.Identity;
        XYZ[] corners =
        {
            t.OfPoint(new XYZ(box.Min.X, box.Min.Y, box.Min.Z)),
            t.OfPoint(new XYZ(box.Max.X, box.Min.Y, box.Min.Z)),
            t.OfPoint(new XYZ(box.Max.X, box.Max.Y, box.Min.Z)),
            t.OfPoint(new XYZ(box.Min.X, box.Max.Y, box.Min.Z)),
            t.OfPoint(new XYZ(box.Min.X, box.Min.Y, box.Max.Z)),
            t.OfPoint(new XYZ(box.Max.X, box.Min.Y, box.Max.Z)),
            t.OfPoint(new XYZ(box.Max.X, box.Max.Y, box.Max.Z)),
            t.OfPoint(new XYZ(box.Min.X, box.Max.Y, box.Max.Z)),
        };

        List<Point2D> xyPoints = corners
            .Select(c => new Point2D(c.X, c.Y))
            .Distinct()
            .ToList();

        if (xyPoints.Count < 3)
        {
            return null;
        }

        List<Point2D> hull = ComputeConvexHull(xyPoints);
        if (hull.Count < 3)
        {
            return null;
        }

        if (!ClipRegion2D.TryCreate(hull, out ClipRegion2D region))
        {
            return null;
        }

        return region.IsEmpty ? null : region;
    }

    private static List<Point2D> ComputeConvexHull(List<Point2D> points)
    {
        if (points.Count <= 3)
        {
            return points.ToList();
        }

        List<Point2D> sorted = points
            .OrderBy(p => p.X)
            .ThenBy(p => p.Y)
            .ToList();

        List<Point2D> lower = new();
        foreach (Point2D p in sorted)
        {
            while (lower.Count >= 2 && Cross(lower[lower.Count - 2], lower[lower.Count - 1], p) <= 0)
            {
                lower.RemoveAt(lower.Count - 1);
            }
            lower.Add(p);
        }

        List<Point2D> upper = new();
        for (int i = sorted.Count - 1; i >= 0; i--)
        {
            Point2D p = sorted[i];
            while (upper.Count >= 2 && Cross(upper[upper.Count - 2], upper[upper.Count - 1], p) <= 0)
            {
                upper.RemoveAt(upper.Count - 1);
            }
            upper.Add(p);
        }

        lower.RemoveAt(lower.Count - 1);
        upper.RemoveAt(upper.Count - 1);
        lower.AddRange(upper);
        return lower;
    }

    private static double Cross(Point2D o, Point2D a, Point2D b)
    {
        return ((a.X - o.X) * (b.Y - o.Y)) - ((a.Y - o.Y) * (b.X - o.X));
    }

    internal static ClipRegion2D? TryGetViewClipRegion(ViewPlan view)
    {
        if (view == null)
        {
            return null;
        }

        Element? scopeBox = Temp3DViewScope.TryGetScopeBoxElement(view);
        if (scopeBox != null &&
            ScopeBoxFootprintBuilder.TryBuild(
                Temp3DViewScope.TryGetScopeBoxGeometryEdges(scopeBox),
                MinUsefulClipExtentFeet,
                out ScopeBoxFootprint footprint))
        {
            ClipRegion2D scopeRegion = ClipRegion2D.FromFootprint(footprint);
            if (!scopeRegion.IsEmpty)
            {
                return scopeRegion;
            }
        }

        return TryGetViewCropBoxClipRegion(view);
    }

    private static ClipRegion2D? TryGetViewCropBoxClipRegion(ViewPlan view)
    {
        if (view == null || !view.CropBoxActive)
        {
            return null;
        }

        BoundingBoxXYZ cropBox = view.CropBox;
        Transform transform = cropBox.Transform ?? Transform.Identity;

        XYZ min = cropBox.Min;
        XYZ max = cropBox.Max;

        if (ClipRegion2D.TryCreate(
                new[]
                {
                    ToPoint2D(transform.OfPoint(new XYZ(min.X, min.Y, min.Z))),
                    ToPoint2D(transform.OfPoint(new XYZ(max.X, min.Y, min.Z))),
                    ToPoint2D(transform.OfPoint(new XYZ(max.X, max.Y, min.Z))),
                    ToPoint2D(transform.OfPoint(new XYZ(min.X, max.Y, min.Z))),
                },
                out ClipRegion2D region))
        {
            return region;
        }

        return null;
    }

    private static bool IsElementInClipRegion(Element element, ClipRegion2D? clipRegion)
    {
        if (clipRegion == null)
        {
            return true;
        }

        BoundingBoxXYZ? box = GetElementModelBounds(element);
        if (box == null)
        {
            return true;
        }

        if (!TryGetBoundingBoxXyBounds(
                box,
                finalTransform: null,
                out double minX,
                out double minY,
                out double maxX,
                out double maxY))
        {
            return true;
        }

        return clipRegion.Value.IntersectsBounds(minX, minY, maxX, maxY);
    }

    private static bool IsLinkedElementInClipRegion(
        Element element, Transform linkTransform, ClipRegion2D? clipRegion)
    {
        if (clipRegion == null)
        {
            return true;
        }

        BoundingBoxXYZ? localBox = GetElementModelBounds(element);
        if (localBox == null)
        {
            return true;
        }

        if (!TryGetBoundingBoxXyBounds(
                localBox,
                linkTransform,
                out double hostMinX,
                out double hostMinY,
                out double hostMaxX,
                out double hostMaxY))
        {
            return true;
        }

        return clipRegion.Value.IntersectsBounds(hostMinX, hostMinY, hostMaxX, hostMaxY);
    }

    private static BoundingBoxXYZ? GetElementModelBounds(Element element)
    {
        if (element == null)
        {
            return null;
        }

        try
        {
            return element.get_BoundingBox(null);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static bool TryGetBoundingBoxXyBounds(
        BoundingBoxXYZ box,
        Transform? finalTransform,
        out double minX,
        out double minY,
        out double maxX,
        out double maxY)
    {
        minX = double.MaxValue;
        minY = double.MaxValue;
        maxX = double.MinValue;
        maxY = double.MinValue;
        if (box == null)
        {
            return false;
        }

        Transform boxTransform = box.Transform ?? Transform.Identity;
        XYZ[] corners =
        {
            new(box.Min.X, box.Min.Y, box.Min.Z),
            new(box.Max.X, box.Min.Y, box.Min.Z),
            new(box.Max.X, box.Max.Y, box.Min.Z),
            new(box.Min.X, box.Max.Y, box.Min.Z),
            new(box.Min.X, box.Min.Y, box.Max.Z),
            new(box.Max.X, box.Min.Y, box.Max.Z),
            new(box.Max.X, box.Max.Y, box.Max.Z),
            new(box.Min.X, box.Max.Y, box.Max.Z),
        };

        foreach (XYZ localCorner in corners)
        {
            XYZ corner = boxTransform.OfPoint(localCorner);
            if (finalTransform != null)
            {
                corner = finalTransform.OfPoint(corner);
            }

            if (corner.X < minX) minX = corner.X;
            if (corner.Y < minY) minY = corner.Y;
            if (corner.X > maxX) maxX = corner.X;
            if (corner.Y > maxY) maxY = corner.Y;
        }

        return maxX >= minX && maxY >= minY;
    }

    private static Point2D ToPoint2D(XYZ point)
    {
        return new Point2D(point.X, point.Y);
    }

    private static bool IsElementHiddenInView(Element element, View view)
    {
        if (element == null || view == null)
        {
            return false;
        }

        try
        {
            return element.IsHidden(view);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool DoesStairOverlapLevel(Stairs stair, Level hostLevel, Transform? transformToHost)
    {
        if (stair == null || hostLevel == null)
        {
            return false;
        }

        Func<XYZ, XYZ> toHost = transformToHost == null
            ? (point => point)
            : (point => transformToHost.OfPoint(point));
        double levelElevationMeters = hostLevel.ProjectElevation * FeetToMeters;

        if (StairDrawingPieces.TryExpandMultistoryStoreys(stair, out IReadOnlyList<MultistoryStairStorey> storeys))
        {
            double linkZOffset = toHost(XYZ.Zero).Z;
            for (int i = 0; i < storeys.Count; i++)
            {
                MultistoryStairStorey storey = storeys[i];
                if (transformToHost == null &&
                    (storey.BaseLevelId == hostLevel.Id.Value || storey.TopLevelId == hostLevel.Id.Value))
                {
                    return true;
                }

                double minZMeters = (storey.BottomElevationFeet + linkZOffset) * FeetToMeters;
                double maxZMeters = (storey.TopElevationFeet + linkZOffset) * FeetToMeters;
                if (VerticalSpanFilter.OverlapsLevel(minZMeters, maxZMeters, levelElevationMeters))
                {
                    return true;
                }
            }

            return false;
        }

        if (transformToHost == null)
        {
            ElementId? baseLevelId = stair.get_Parameter(BuiltInParameter.STAIRS_BASE_LEVEL_PARAM)?.AsElementId();
            ElementId? topLevelId = stair.get_Parameter(BuiltInParameter.STAIRS_TOP_LEVEL_PARAM)?.AsElementId();
            if (baseLevelId == hostLevel.Id || topLevelId == hostLevel.Id)
            {
                return true;
            }
        }

        if (StairDrawingPieces.TryGetStairElevationSpanHostFeet(
                stair,
                toHost,
                storey: null,
                out double bottomFeet,
                out double topFeet))
        {
            return VerticalSpanFilter.OverlapsLevel(
                bottomFeet * FeetToMeters,
                topFeet * FeetToMeters,
                levelElevationMeters);
        }

        return TryGetElementZSpanMeters(stair, transformToHost, out double minMeters, out double maxMeters) &&
               VerticalSpanFilter.OverlapsLevel(minMeters, maxMeters, levelElevationMeters);
    }

    private static bool DoesEscalatorOverlapLevel(FamilyInstance escalator, Level hostLevel, Transform? transformToHost)
    {
        if (escalator == null || hostLevel == null)
        {
            return false;
        }

        if (transformToHost == null && escalator.LevelId == hostLevel.Id)
        {
            return true;
        }

        if (!TryGetElementZSpanMeters(escalator, transformToHost, out double bboxMinMeters, out double bboxMaxMeters))
        {
            return false;
        }

        double? baseLevelElevationMeters = null;
        if (escalator.LevelId != ElementId.InvalidElementId &&
            escalator.Document.GetElement(escalator.LevelId) is Level baseLevel)
        {
            XYZ hostBasePoint = transformToHost == null
                ? new XYZ(0d, 0d, baseLevel.ProjectElevation)
                : transformToHost.OfPoint(new XYZ(0d, 0d, baseLevel.ProjectElevation));
            baseLevelElevationMeters = hostBasePoint.Z * FeetToMeters;
        }

        double effectiveMinMeters = VerticalSpanFilter.ResolveEscalatorEffectiveMinZ(
            bboxMinMeters,
            baseLevelElevationMeters);
        double levelElevationMeters = hostLevel.ProjectElevation * FeetToMeters;
        return VerticalSpanFilter.OverlapsLevel(effectiveMinMeters, bboxMaxMeters, levelElevationMeters);
    }

    private static bool DoesOpeningOverlapLevel(Opening opening, Level hostLevel, Transform? transformToHost)
    {
        if (opening == null || hostLevel == null)
        {
            return false;
        }

        if (opening.Host is Floor hostFloor && transformToHost == null && hostFloor.LevelId == hostLevel.Id)
        {
            return true;
        }

        if (!TryGetElementZSpanMeters(opening, transformToHost, out double minMeters, out double maxMeters))
        {
            return opening.Host is Floor;
        }

        double levelElevationMeters = hostLevel.ProjectElevation * FeetToMeters;
        return VerticalSpanFilter.OverlapsLevel(minMeters, maxMeters, levelElevationMeters);
    }

    private static bool TryGetElementZSpanMeters(
        Element element,
        Transform? finalTransform,
        out double minZMeters,
        out double maxZMeters)
    {
        minZMeters = 0d;
        maxZMeters = 0d;
        BoundingBoxXYZ? box = GetElementModelBounds(element);
        if (box == null)
        {
            return false;
        }

        Transform boxTransform = box.Transform ?? Transform.Identity;
        double minZ = double.MaxValue;
        double maxZ = double.MinValue;
        for (int i = 0; i < 8; i++)
        {
            XYZ localCorner = new(
                (i & 1) != 0 ? box.Max.X : box.Min.X,
                (i & 2) != 0 ? box.Max.Y : box.Min.Y,
                (i & 4) != 0 ? box.Max.Z : box.Min.Z);
            XYZ corner = boxTransform.OfPoint(localCorner);
            if (finalTransform != null)
            {
                corner = finalTransform.OfPoint(corner);
            }

            if (corner.Z < minZ) minZ = corner.Z;
            if (corner.Z > maxZ) maxZ = corner.Z;
        }

        if (maxZ < minZ)
        {
            return false;
        }

        minZMeters = minZ * FeetToMeters;
        maxZMeters = maxZ * FeetToMeters;
        return true;
    }
}
