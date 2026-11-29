using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using RevitGeoSuite.FloorPlanExport.Core;
using RevitGeoSuite.FloorPlanExport.Core.Assignments;
using RevitGeoSuite.FloorPlanExport.Core.GisTools;
using RevitGeoSuite.FloorPlanExport.Core.Models;
using RevitGeoSuite.FloorPlanExport.Core.Standards;
using RevitGeoSuite.FloorPlanExport.Export;
using RevitGeoSuite.FloorPlanExport.Extractors;

namespace RevitGeoSuite.FloorPlanExport.GisTools;

/// <summary>Reads the export views for <see cref="ExportViewPlanner"/> and applies its plan inside Set up model's transaction.</summary>
public static class ExportViewSetup
{
    private const double CutPlaneFeet = 1200 / 304.8;
    private const double TopClipFeet = 2300 / 304.8;

    // The plan's list, plus what the export also reads from a view: windows as openings, rooms
    // as units, shaft openings, structural columns, and the parts a stair is drawn from.
    private static readonly BuiltInCategory[] VisibleModelCategories =
    {
        BuiltInCategory.OST_Floors,
        BuiltInCategory.OST_Stairs,
        BuiltInCategory.OST_StairsRuns,
        BuiltInCategory.OST_StairsLandings,
        BuiltInCategory.OST_StairsSupports,
        BuiltInCategory.OST_GenericModel,
        BuiltInCategory.OST_SpecialityEquipment,
        BuiltInCategory.OST_MechanicalEquipment,
        BuiltInCategory.OST_Doors,
        BuiltInCategory.OST_Windows,
        BuiltInCategory.OST_Columns,
        BuiltInCategory.OST_StructuralColumns,
        BuiltInCategory.OST_Rooms,
        BuiltInCategory.OST_ShaftOpening,
        BuiltInCategory.OST_Lines,
        BuiltInCategory.OST_RvtLinks,
    };

    public static ExportViewSnapshot Read(Document document)
    {
        List<Floor> floors = new FilteredElementCollector(document).OfClass(typeof(Floor)).Cast<Floor>().ToList();
        HashSet<long> levelsWithFloors = new(floors.Select(floor => floor.LevelId.Value));
        List<ExportViewLevel> levels = new FilteredElementCollector(document)
            .OfClass(typeof(Level))
            .Cast<Level>()
            .Select(level => new ExportViewLevel(
                level.Id.Value,
                level.Name ?? string.Empty,
                levelsWithFloors.Contains(level.Id.Value),
                !string.IsNullOrWhiteSpace(level.LookupParameter(GisSharedParameters.LevelId)?.AsString())))
            .ToList();

        List<View> views = new FilteredElementCollector(document).OfClass(typeof(View)).Cast<View>().ToList();
        List<ExportPlanView> plans = views
            .OfType<ViewPlan>()
            .Where(view => !view.IsTemplate && view.ViewType == ViewType.FloorPlan && view.GenLevel != null)
            .Select(view => new ExportPlanView(
                view.Id.Value,
                view.Name ?? string.Empty,
                view.GenLevel.Id.Value,
                FrameOf(view),
                view.CropBoxActive && IsRectangular(view) ? CropOf(view) : null,
                view.ViewTemplateId == ElementId.InvalidElementId ? null : view.ViewTemplateId.Value))
            .ToList();

        View? template = FindTemplate(document);
        return new ExportViewSnapshot(
            template == null ? null : new ExportTemplate(template.Id.Value, OwnedCategories(document, template)),
            levels,
            plans,
            views.Select(view => view.Name ?? string.Empty),
            FloorPoints(document));
    }

    /// <summary>Applies <paramref name="plan"/>. Call inside an open transaction, after the shared parameters are bound.</summary>
    public static void Apply(Document document, ExportViewPlan plan, List<string> log)
    {
        if (plan.IsEmpty)
        {
            return;
        }

        IReadOnlyList<Point2D> floorPoints = FloorPoints(document).ToList();

        View? template = FindTemplate(document);
        if (plan.Repair is TemplateRepair repair && document.GetElement(new ElementId(repair.TemplateId)) is View repaired)
        {
            foreach (TemplateCategory category in repair.Show)
            {
                repaired.SetCategoryHidden(new ElementId(category.ElementId), false);
            }

            foreach (TemplateCategory category in repair.Hide)
            {
                repaired.SetCategoryHidden(new ElementId(category.ElementId), true);
            }

            log.Add($"Updated view template {ExportViewPlanner.TemplateName}: {repair.Changes()}");
        }

        if (plan.CreatesTemplate || (plan.NewViews.Count > 0 && template == null))
        {
            template = CreateTemplate(document, plan);
            log.Add($"Created view template {ExportViewPlanner.TemplateName}");
        }

        foreach (NewExportView newView in plan.NewViews)
        {
            ViewPlan view = ViewPlan.Create(document, FloorPlanTypeId(document), new ElementId(newView.LevelId));
            view.Name = newView.ViewName;
            if (template != null)
            {
                view.ViewTemplateId = template.Id;
            }

            document.Regenerate();
            SetCrop(view, ExportViewPlanner.CropFor(FrameOf(view), floorPoints));
            log.Add($"Created plan {newView.ViewName}");
        }

        foreach (ExportViewCrop crop in plan.Crops)
        {
            if (document.GetElement(new ElementId(crop.ViewId)) is ViewPlan view)
            {
                SetCrop(view, ExportViewPlanner.CropFor(FrameOf(view), floorPoints));
                log.Add($"Cropped plan {crop.ViewName} to the floors");
            }
        }

        if (plan.LevelIds.Count > 0)
        {
            SharedParameterManager parameters = new(document);
            List<string> warnings = new();
            foreach (ExportViewLevel entry in plan.LevelIds)
            {
                if (document.GetElement(new ElementId(entry.ElementId)) is Level level)
                {
                    parameters.GetOrCreateLevelId(level, warnings);
                }
            }

            log.Add($"Gave {plan.LevelIds.Count} level(s) a level_id");
            log.AddRange(warnings);
        }
    }

    /// <summary>
    /// The categories and line styles whose visibility the template owns, as they are on
    /// <paramref name="template"/>: what the export reads and every line style.
    /// </summary>
    private static IEnumerable<TemplateCategory> OwnedCategories(Document document, View template, params BuiltInCategory[] extraVisibleCategories)
    {
        HashSet<long> reads = ExportReadCategoryIds(document, extraVisibleCategories);
        foreach (Category category in document.Settings.Categories)
        {
            if (category.CategoryType == CategoryType.Model && reads.Contains(category.Id.Value) && template.CanCategoryBeHidden(category.Id))
            {
                yield return new TemplateCategory(category.Id.Value, category.Name ?? string.Empty, TemplateCategoryKind.ExportReads, template.GetCategoryHidden(category.Id));
            }
        }

        foreach (Category style in document.Settings.Categories.get_Item(BuiltInCategory.OST_Lines).SubCategories)
        {
            if (template.CanCategoryBeHidden(style.Id))
            {
                yield return new TemplateCategory(style.Id.Value, style.Name ?? string.Empty, TemplateCategoryKind.LineStyle, template.GetCategoryHidden(style.Id));
            }
        }
    }

    /// <summary>What the export reads from a view, and the category of every family the export maps.</summary>
    private static HashSet<long> ExportReadCategoryIds(Document document, params BuiltInCategory[] extraVisibleCategories)
    {
        HashSet<long> ids = new(VisibleModelCategories.Concat(extraVisibleCategories ?? Array.Empty<BuiltInCategory>()).Select(category => (long)category));
        ids.UnionWith(MappedFamilyCategories(document));
        return ids;
    }

    /// <summary>The template named <c>GIS Export</c> in any case: Revit view names are unique regardless of case.</summary>
    private static View? FindTemplate(Document document) => FindTemplateByName(document, ExportViewPlanner.TemplateName);

    internal static View? FindTemplateByName(Document document, string templateName) =>
        new FilteredElementCollector(document)
            .OfClass(typeof(ViewPlan))
            .Cast<ViewPlan>()
            .FirstOrDefault(view => view.IsTemplate && string.Equals(view.Name, templateName, StringComparison.OrdinalIgnoreCase));

    internal static IReadOnlyList<string> InspectTemplateIssues(Document document, string templateName, params BuiltInCategory[] extraVisibleCategories)
    {
        View? template = FindTemplateByName(document, templateName);
        if (template is null)
        {
            return Array.Empty<string>();
        }

        List<string> issues = new();
        TemplateRepair? repair = ExportViewPlanner.RepairFor(
            new ExportTemplate(template.Id.Value, OwnedCategories(document, template, extraVisibleCategories)));
        if (repair is not null)
        {
            issues.Add(repair.Changes());
        }

        if (!template.AreImportCategoriesHidden)
        {
            issues.Add(ExportTemplateIssues.HideImportCategories);
        }

        if (template.DetailLevel != ViewDetailLevel.Coarse)
        {
            issues.Add(ExportTemplateIssues.CoarseDetailLevel);
        }

        if (template.Discipline != ViewDiscipline.Coordination)
        {
            issues.Add(ExportTemplateIssues.CoordinationDiscipline);
        }

        if (template is ViewPlan planTemplate)
        {
            if (!HasExpectedViewRange(planTemplate))
            {
                issues.Add(ExportTemplateIssues.ViewRange);
            }

            if (HasUnderlay(planTemplate))
            {
                issues.Add(ExportTemplateIssues.ClearUnderlay);
            }
        }

        ElementId showComplete = ShowCompletePhaseFilter(document);
        if (showComplete != ElementId.InvalidElementId
            && template.get_Parameter(BuiltInParameter.VIEW_PHASE_FILTER) is { IsReadOnly: false } phaseFilter
            && phaseFilter.AsElementId() != showComplete)
        {
            issues.Add(ExportTemplateIssues.ShowCompletePhaseFilter);
        }

        return issues;
    }

    internal static bool EnsureNamedExportPlanTemplate(
        Document document,
        string templateName,
        List<string> log,
        params BuiltInCategory[] extraVisibleCategories)
    {
        View? existing = FindTemplateByName(document, templateName);
        if (existing is not null)
        {
            List<string> changes = new();
            TemplateRepair? repair = ExportViewPlanner.RepairFor(
                new ExportTemplate(existing.Id.Value, OwnedCategories(document, existing, extraVisibleCategories)));
            if (repair is not null)
            {
                foreach (TemplateCategory category in repair.Show)
                {
                    existing.SetCategoryHidden(new ElementId(category.ElementId), false);
                }

                foreach (TemplateCategory category in repair.Hide)
                {
                    existing.SetCategoryHidden(new ElementId(category.ElementId), true);
                }

                changes.Add(repair.Changes());
            }

            if (!existing.AreImportCategoriesHidden)
            {
                existing.AreImportCategoriesHidden = true;
                changes.Add(ExportTemplateIssues.HideImportCategories);
            }

            if (existing.DetailLevel != ViewDetailLevel.Coarse)
            {
                existing.DetailLevel = ViewDetailLevel.Coarse;
                changes.Add("set detail level to Coarse");
            }

            if (existing.Discipline != ViewDiscipline.Coordination)
            {
                existing.Discipline = ViewDiscipline.Coordination;
                changes.Add("set discipline to Coordination");
            }

            if (existing is ViewPlan planTemplate)
            {
                if (!HasExpectedViewRange(planTemplate))
                {
                    SetViewRange(planTemplate);
                    changes.Add("reset view range (cut 1200 mm, top 2300 mm)");
                }

                if (HasUnderlay(planTemplate))
                {
                    TryClearUnderlay(planTemplate);
                    changes.Add("clear underlay");
                }
            }

            ElementId showComplete = ShowCompletePhaseFilter(document);
            if (showComplete != ElementId.InvalidElementId
                && existing.get_Parameter(BuiltInParameter.VIEW_PHASE_FILTER) is { IsReadOnly: false } phaseFilter
                && phaseFilter.AsElementId() != showComplete)
            {
                phaseFilter.Set(showComplete);
                changes.Add("set phase filter to Show Complete");
            }

            if (changes.Count == 0)
            {
                return false;
            }

            log.Add($"Updated view template {templateName}: {string.Join("; ", changes)}");
            return true;
        }

        ElementId levelId = new FilteredElementCollector(document).OfClass(typeof(Level)).FirstElementId();
        if (levelId == ElementId.InvalidElementId)
        {
            throw new InvalidOperationException($"Cannot create view template {templateName}: the model has no level.");
        }

        CreateTemplateCore(document, templateName, levelId, extraVisibleCategories);
        log.Add($"Created view template {templateName}");
        return true;
    }

    private static bool HasExpectedViewRange(ViewPlan template)
    {
        const double toleranceFeet = 1e-4;
        try
        {
            PlanViewRange range = template.GetViewRange();
            return range.GetLevelId(PlanViewPlane.CutPlane) == PlanViewRange.Current
                && range.GetLevelId(PlanViewPlane.TopClipPlane) == PlanViewRange.Current
                && range.GetLevelId(PlanViewPlane.BottomClipPlane) == PlanViewRange.Current
                && range.GetLevelId(PlanViewPlane.ViewDepthPlane) == PlanViewRange.Current
                && Math.Abs(range.GetOffset(PlanViewPlane.CutPlane) - CutPlaneFeet) <= toleranceFeet
                && Math.Abs(range.GetOffset(PlanViewPlane.TopClipPlane) - TopClipFeet) <= toleranceFeet
                && Math.Abs(range.GetOffset(PlanViewPlane.BottomClipPlane)) <= toleranceFeet
                && Math.Abs(range.GetOffset(PlanViewPlane.ViewDepthPlane)) <= toleranceFeet;
        }
        catch (Autodesk.Revit.Exceptions.ApplicationException)
        {
            return true;
        }
    }

    private static bool HasUnderlay(ViewPlan template)
    {
        try
        {
            return template.GetUnderlayBaseLevel() != ElementId.InvalidElementId;
        }
        catch (Autodesk.Revit.Exceptions.ApplicationException)
        {
            return false;
        }
    }

    /// <summary>
    /// The <c>GIS Export</c> template, made from a scratch plan that is deleted again. It shows only
    /// what the export reads, only <c>GIS_</c> line styles, and cuts at 1200 mm.
    /// </summary>
    private static View CreateTemplate(Document document, ExportViewPlan plan)
    {
        ElementId levelId = plan.NewViews.Count > 0
            ? new ElementId(plan.NewViews[0].LevelId)
            : new FilteredElementCollector(document).OfClass(typeof(Level)).FirstElementId();
        return CreateTemplateCore(document, ExportViewPlanner.TemplateName, levelId, Array.Empty<BuiltInCategory>());
    }

    private static View CreateTemplateCore(Document document, string templateName, ElementId levelId, BuiltInCategory[] extraVisibleCategories)
    {
        ViewPlan scratch = ViewPlan.Create(document, FloorPlanTypeId(document), levelId);
        View template = scratch.CreateViewTemplate();
        document.Delete(scratch.Id);
        template.Name = templateName;

        HashSet<long> visible = ExportReadCategoryIds(document, extraVisibleCategories);
        foreach (Category category in document.Settings.Categories)
        {
            bool show = category.CategoryType == CategoryType.Model && visible.Contains(category.Id.Value);
            if (category.CategoryType is CategoryType.Model or CategoryType.Annotation && template.CanCategoryBeHidden(category.Id))
            {
                template.SetCategoryHidden(category.Id, !show);
            }
        }

        Category lines = document.Settings.Categories.get_Item(BuiltInCategory.OST_Lines);
        foreach (Category style in lines.SubCategories)
        {
            if (template.CanCategoryBeHidden(style.Id))
            {
                template.SetCategoryHidden(style.Id, !(style.Name ?? string.Empty).StartsWith(GisModelFile.GisViewPrefix, StringComparison.Ordinal));
            }
        }

        template.AreImportCategoriesHidden = true;
        template.DetailLevel = ViewDetailLevel.Coarse;
        template.Discipline = ViewDiscipline.Coordination;
        if (template is ViewPlan planTemplate)
        {
            SetViewRange(planTemplate);
            TryClearUnderlay(planTemplate);
        }

        ElementId showComplete = ShowCompletePhaseFilter(document);
        if (showComplete != ElementId.InvalidElementId)
        {
            template.get_Parameter(BuiltInParameter.VIEW_PHASE_FILTER)?.Set(showComplete);
        }

        return template;
    }

    /// <summary>
    /// The category of every family the export maps, such as an escalator modelled as Mechanical
    /// Equipment: a type tagged with gis_kind or gis_category, and a placed instance the export
    /// takes by its gis_kind or category, the family catalog, the family overrides of the station's rules or this PC's, or as an accepted opening.
    /// </summary>
    private static IEnumerable<long> MappedFamilyCategories(Document document)
    {
        HashSet<long> categories = new(new FilteredElementCollector(document)
            .OfClass(typeof(FamilySymbol))
            .Cast<FamilySymbol>()
            .Where(symbol => symbol.Category != null &&
                (!string.IsNullOrWhiteSpace(symbol.LookupParameter(GisSharedParameters.GisKind)?.AsString()) ||
                 !string.IsNullOrWhiteSpace(symbol.LookupParameter(GisSharedParameters.GisCategory)?.AsString())))
            .Select(symbol => symbol.Category.Id.Value));

        ProjectMappingRules rules = GisRulesSourceFactory.For(document).Load().Value;
        IReadOnlyDictionary<string, string> overrides = rules.FamilyCategoryOverrides;
        IReadOnlyList<string> acceptedOpenings = rules.AcceptedOpeningFamilies;
        int? standardVersion = GisStandardStateReader.ReadStandardVersion(document);
        ZoneCatalog catalog = ZoneCatalog.CreateDefault();
        foreach (FamilyInstance instance in new FilteredElementCollector(document).OfClass(typeof(FamilyInstance)).WhereElementIsNotElementType().Cast<FamilyInstance>())
        {
            if (instance.Category == null || categories.Contains(instance.Category.Id.Value))
            {
                continue;
            }

            string familyName = UnitExtractor.GetFamilyName(instance);
            if (UnitExtractor.HasMappedGisKind(instance) ||
                UnitExtractor.HasStandardCategory(instance) ||
                catalog.TryGetFamilyInfo(familyName, out _) ||
                overrides.ContainsKey(familyName) ||
                OpeningFamilyClassifier.IsAcceptedOpening(instance, acceptedOpenings, standardVersion))
            {
                categories.Add(instance.Category.Id.Value);
            }
        }

        return categories;
    }

    private static void SetViewRange(ViewPlan template)
    {
        PlanViewRange range = template.GetViewRange();
        foreach (PlanViewPlane plane in new[] { PlanViewPlane.CutPlane, PlanViewPlane.BottomClipPlane, PlanViewPlane.ViewDepthPlane, PlanViewPlane.TopClipPlane })
        {
            range.SetLevelId(plane, PlanViewRange.Current);
        }

        range.SetOffset(PlanViewPlane.TopClipPlane, TopClipFeet);
        range.SetOffset(PlanViewPlane.CutPlane, CutPlaneFeet);
        range.SetOffset(PlanViewPlane.BottomClipPlane, 0);
        range.SetOffset(PlanViewPlane.ViewDepthPlane, 0);
        template.SetViewRange(range);
    }

    private static void TryClearUnderlay(ViewPlan template)
    {
        try
        {
            template.SetUnderlayBaseLevel(ElementId.InvalidElementId);
        }
        catch (Autodesk.Revit.Exceptions.ApplicationException)
        {
            // A template that has no underlay setting keeps Revit's default, which is none.
        }
    }

    /// <summary>The phase filter that shows new and existing elements and hides demolished and temporary ones, found by what it does, since its name is translated.</summary>
    private static ElementId ShowCompletePhaseFilter(Document document) =>
        new FilteredElementCollector(document)
            .OfClass(typeof(PhaseFilter))
            .Cast<PhaseFilter>()
            .FirstOrDefault(filter =>
                filter.GetPhaseStatusPresentation(ElementOnPhaseStatus.New) == PhaseStatusPresentation.ShowByCategory &&
                filter.GetPhaseStatusPresentation(ElementOnPhaseStatus.Existing) == PhaseStatusPresentation.ShowByCategory &&
                filter.GetPhaseStatusPresentation(ElementOnPhaseStatus.Demolished) == PhaseStatusPresentation.DontShow &&
                filter.GetPhaseStatusPresentation(ElementOnPhaseStatus.Temporary) == PhaseStatusPresentation.DontShow)
            ?.Id ?? ElementId.InvalidElementId;

    private static ElementId FloorPlanTypeId(Document document) =>
        new FilteredElementCollector(document)
            .OfClass(typeof(ViewFamilyType))
            .Cast<ViewFamilyType>()
            .FirstOrDefault(type => type.ViewFamily == ViewFamily.FloorPlan)
            ?.Id ?? throw new InvalidOperationException("The model has no floor plan view type.");

    private static ViewFrame FrameOf(View view)
    {
        Transform transform = view.CropBox.Transform;
        return new ViewFrame(new Point2D(transform.Origin.X, transform.Origin.Y), transform.BasisX.X, transform.BasisX.Y);
    }

    private static CropRect CropOf(View view)
    {
        BoundingBoxXYZ box = view.CropBox;
        return new CropRect(box.Min.X, box.Min.Y, box.Max.X, box.Max.Y);
    }

    /// <summary>Whether the crop is one rectangle: Revit ignores a new crop box on a shaped or split crop.</summary>
    private static bool IsRectangular(View view)
    {
        ViewCropRegionShapeManager shape = view.GetCropRegionShapeManager();
        return !shape.ShapeSet && !shape.Split;
    }

    private static void SetCrop(View view, CropRect? crop)
    {
        if (crop is not CropRect rect)
        {
            return;
        }

        // The export clips to an assigned scope box before the crop box, so the plan lets go of it.
        Parameter? scopeBox = view.get_Parameter(BuiltInParameter.VIEWER_VOLUME_OF_INTEREST_CROP);
        if (scopeBox != null && !scopeBox.IsReadOnly && scopeBox.AsElementId() != ElementId.InvalidElementId)
        {
            scopeBox.Set(ElementId.InvalidElementId);
        }

        ViewCropRegionShapeManager shape = view.GetCropRegionShapeManager();
        if (shape.ShapeSet)
        {
            shape.RemoveCropRegionShape();
        }

        if (shape.Split)
        {
            shape.RemoveSplit();
        }

        BoundingBoxXYZ box = view.CropBox;
        box.Min = new XYZ(rect.MinX, rect.MinY, box.Min.Z);
        box.Max = new XYZ(rect.MaxX, rect.MaxY, box.Max.Z);
        view.CropBox = box;
        view.CropBoxActive = true;
    }

    /// <summary>
    /// The outline points of every floor in the model and in its loaded Revit links, in host
    /// coordinates: a linked export clips the link to the host plan's crop too.
    /// </summary>
    private static IEnumerable<Point2D> FloorPoints(Document document)
    {
        foreach (Floor floor in new FilteredElementCollector(document).OfClass(typeof(Floor)).Cast<Floor>())
        {
            foreach (Point2D point in OutlinePoints(floor, Transform.Identity))
            {
                yield return point;
            }
        }

        foreach (RevitLinkInstance link in new FilteredElementCollector(document).OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>())
        {
            if (link.GetLinkDocument() is not Document linked)
            {
                continue;
            }

            Transform transform = link.GetTotalTransform();
            foreach (Floor floor in new FilteredElementCollector(linked).OfClass(typeof(Floor)).Cast<Floor>())
            {
                foreach (Point2D point in OutlinePoints(floor, transform))
                {
                    yield return point;
                }
            }
        }
    }

    /// <summary>The XY of the floor's top face edges, tessellated, through <paramref name="transform"/>.</summary>
    private static IEnumerable<Point2D> OutlinePoints(Floor floor, Transform transform)
    {
        foreach (Reference reference in HostObjectUtils.GetTopFaces(floor))
        {
            if (floor.GetGeometryObjectFromReference(reference) is not Face face)
            {
                continue;
            }

            foreach (CurveLoop loop in face.GetEdgesAsCurveLoops())
            {
                foreach (Curve curve in loop)
                {
                    foreach (XYZ local in curve.Tessellate())
                    {
                        XYZ point = transform.OfPoint(local);
                        yield return new Point2D(point.X, point.Y);
                    }
                }
            }
        }
    }
}
