using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using RevitGeoSuite.FloorPlanExport.Core.Federation;
using RevitGeoSuite.FloorPlanExport.Core.GisTools;
using RevitGeoSuite.FloorPlanExport.Core.Standards;
using RevitGeoSuite.FloorPlanExport.Core.StarterKit;
using Xunit;

namespace RevitGeoSuite.FloorPlanExport.Core.Tests.Standards;

public sealed class TemplateReadinessCheckTests
{
    private static ReadinessCheckSnapshot CleanTemplateSnapshot()
    {
        GisToolStandard standard = GisToolStandard.LoadEmbedded();
        return new ReadinessCheckSnapshot
        {
            DocumentTitle = "KanizuStationMaster2024.rte",
            DocumentPath = @"C:\Templates\KanizuStationMaster2024.rte",
            IsEmptyModel = true,
            StandardVersionText = standard.Version.ToString(),
            BoundParameters = standard.Parameters
                .Select(p => new BoundParameterInfo(p.Name, p.Guid, p.Binding, p.Categories))
                .ToList(),
            Materials = standard.Materials
                .Select((m, idx) => new MaterialInfo(100 + idx, m.Name, m.FillHex))
                .ToList(),
            FloorTypes = standard.FloorTypes
                .Select((ft, idx) => new FloorTypeInfo(200 + idx, ft.Name, ft.GisCategory, ft.GisRestriction, ft.Material))
                .ToList(),
            LoadedFamilies = new[]
            {
                new LoadedFamilyCheckInfo(301, "j EV", "EV_1500", "OST_MechanicalEquipment", gisKind: "elevator", hasGisKindParameter: true),
                new LoadedFamilyCheckInfo(302, "j エスカレータ-lightweight", "W1200", "OST_GenericModel", gisKind: "escalator", hasGisKindParameter: true),
                new LoadedFamilyCheckInfo(303, "j 自動改札", "Standard", "OST_SpecialityEquipment", gisKind: "ticket_gate", hasGisKindParameter: true),
                new LoadedFamilyCheckInfo(304, "StationDoor", "Sliding_1800", "OST_Doors", gisDoor: "sliding", gisAccessCon: "none", hasGisDoorParameter: true, hasGisAccessConParameter: true),
            },
            Schedules = TemplateStandardDefinitions.QaSchedules
                .Select((s, idx) => new QaScheduleInfo(
                    400 + idx,
                    s.Name,
                    s.RequiredFields,
                    s.CategoryName,
                    s.RequiredFields.Select(name => new QaScheduleFieldInfo(
                        name,
                        GisSharedParameters.TryGet(name, out GisParameterDefinition def) ? def.Guid : (Guid?)null))))
                .ToList(),
            ViewTemplateNames = new[] { TemplateStandardDefinitions.ExportPlanViewTemplateName },
            Levels = new[] { new LevelInfo(501, "Level 1", ordinal: null, shortName: "", hasFloors: false) },
        };
    }

    private static ReadinessCheckSnapshot CleanProjectSnapshot()
    {
        ReadinessCheckSnapshot snapshot = CleanTemplateSnapshot();
        snapshot.DocumentTitle = "TokyoStation_Concourse.rvt";
        snapshot.DocumentPath = @"D:\Projects\TokyoStation_Concourse.rvt";
        snapshot.IsEmptyModel = false;
        snapshot.ProjectCrsEpsgCode = 6677;
        snapshot.ProjectCrsName = "JGD2011 / Japan Plane Rectangular CS IX";
        snapshot.IsGeoreferenceVerified = true;
        snapshot.HostModelId = "tokyo-concourse-01";
        snapshot.LinkedModels = new[]
        {
            new LinkedModelReadinessInfo("TokyoStation_Platform.rvt", isLoaded: true, modelId: "tokyo-platform-02"),
        };
        snapshot.Levels = new[]
        {
            new LevelInfo(501, "B1FL", ordinal: -1, shortName: "B1", hasFloors: true),
            new LevelInfo(502, "1FL", ordinal: 0, shortName: "1F", hasFloors: true),
        };
        return snapshot;
    }

    [Fact]
    public void CleanTemplateInTemplateModeReaches100PercentReady()
    {
        ReadinessCheckSnapshot snapshot = CleanTemplateSnapshot();

        ProjectReadinessReport report = ProjectReadinessEvaluator.Evaluate(snapshot, ReadinessMode.Template);

        Assert.Equal(ReadinessMode.Template, report.Mode);
        Assert.Equal(ReadinessMode.Template, report.SuggestedMode);
        Assert.True(report.IsReady);
        Assert.Equal(100, report.ScorePercent);
        Assert.Equal(0, report.FailCount);
        Assert.Equal(0, report.WarnCount);
        Assert.Equal(3, report.NotApplicableCount);
        Assert.False(report.CanPrepareTemplate);
        Assert.False(report.CanSetupModel);

        ReadinessCheckGroup projectGroup = Assert.Single(report.Groups, g => g.Id == "project-setup");
        Assert.Equal(ReadinessCheckStatus.NotApplicable, projectGroup.Status);
        Assert.All(projectGroup.Items, item => Assert.Equal(ReadinessCheckStatus.NotApplicable, item.Status));
    }

    [Fact]
    public void CleanTemplateInProjectModeFailsProjectOnlyChecks()
    {
        ReadinessCheckSnapshot snapshot = CleanTemplateSnapshot();

        ProjectReadinessReport report = ProjectReadinessEvaluator.Evaluate(snapshot, ReadinessMode.Project);

        Assert.Equal(ReadinessMode.Project, report.Mode);
        Assert.False(report.IsReady);
        Assert.Equal(3, report.FailCount);
        // Template-hygiene emits 2 NotApplicable items in Project mode (KZ-TPL-001/002).
        Assert.Equal(2, report.NotApplicableCount);

        ReadinessCheckGroup projectGroup = Assert.Single(report.Groups, g => g.Id == "project-setup");
        Assert.Equal(ReadinessCheckStatus.Fail, projectGroup.Status);
        Assert.All(projectGroup.Items, item => Assert.Equal(ReadinessCheckStatus.Fail, item.Status));
    }

    [Fact]
    public void CleanProjectInProjectModeReaches100PercentReady()
    {
        ReadinessCheckSnapshot snapshot = CleanProjectSnapshot();

        ProjectReadinessReport report = ProjectReadinessEvaluator.Evaluate(snapshot, ReadinessMode.Project);

        Assert.Equal(ReadinessMode.Project, report.Mode);
        Assert.Equal(ReadinessMode.Project, report.SuggestedMode);
        Assert.True(report.IsReady);
        Assert.Equal(100, report.ScorePercent);
        Assert.Equal(0, report.FailCount);
        Assert.Equal(0, report.WarnCount);
        // Template-hygiene emits 2 NotApplicable items in Project mode (KZ-TPL-001/002).
        Assert.Equal(2, report.NotApplicableCount);
    }

    [Fact]
    public void ProjectModeFailsMissingCrsOrOutOfRangeEpsg()
    {
        ReadinessCheckSnapshot snapshot = CleanProjectSnapshot();
        snapshot.ProjectCrsEpsgCode = 4326;
        snapshot.ProjectCrsName = "WGS 84";

        ProjectReadinessReport report = ProjectReadinessEvaluator.Evaluate(snapshot, ReadinessMode.Project);

        ReadinessCheckItem crs = report.Groups.SelectMany(g => g.Items).Single(i => i.Id == "project-crs");
        Assert.Equal(ReadinessCheckStatus.Fail, crs.Status);
        Assert.Contains("6669", crs.Detail);
    }

    [Fact]
    public void ProjectModeWarnsUnverifiedJapanCrs()
    {
        ReadinessCheckSnapshot snapshot = CleanProjectSnapshot();
        snapshot.ProjectCrsEpsgCode = 6669;
        snapshot.IsGeoreferenceVerified = false;

        ProjectReadinessReport report = ProjectReadinessEvaluator.Evaluate(snapshot, ReadinessMode.Project);

        ReadinessCheckItem crs = report.Groups.SelectMany(g => g.Items).Single(i => i.Id == "project-crs");
        Assert.Equal(ReadinessCheckStatus.Warn, crs.Status);
        Assert.False(report.IsReady);
    }

    [Fact]
    public void ProjectModeFailsDuplicateLevelOrdinalAndMissingShortName()
    {
        ReadinessCheckSnapshot snapshot = CleanProjectSnapshot();
        snapshot.Levels = new[]
        {
            new LevelInfo(501, "1F North", ordinal: 0, shortName: "1F", hasFloors: true),
            new LevelInfo(502, "1F South", ordinal: 0, shortName: "", hasFloors: true),
        };

        ProjectReadinessReport report = ProjectReadinessEvaluator.Evaluate(snapshot, ReadinessMode.Project);

        ReadinessCheckItem levels = report.Groups.SelectMany(g => g.Items).Single(i => i.Id == "level-metadata");
        Assert.Equal(ReadinessCheckStatus.Fail, levels.Status);
        Assert.Contains("duplicate ordinal", levels.Detail);
        Assert.Contains(501L, levels.ElementIds);
        Assert.Contains(502L, levels.ElementIds);
    }

    [Fact]
    public void ProjectModeFailsDuplicateLevelShortNameCaseInsensitively()
    {
        ReadinessCheckSnapshot snapshot = CleanProjectSnapshot();
        snapshot.Levels = new[]
        {
            new LevelInfo(501, "1F North", ordinal: 0, shortName: " 1f ", hasFloors: true),
            new LevelInfo(502, "1F South", ordinal: 1, shortName: "1F", hasFloors: true),
        };

        ProjectReadinessReport report = ProjectReadinessEvaluator.Evaluate(snapshot, ReadinessMode.Project);

        ReadinessCheckItem levels = report.Groups.SelectMany(g => g.Items).Single(i => i.Id == "level-metadata");
        Assert.Equal(ReadinessCheckStatus.Fail, levels.Status);
        Assert.Contains("duplicate short_name", levels.Detail);
        Assert.Contains(501L, levels.ElementIds);
        Assert.Contains(502L, levels.ElementIds);
    }

    [Fact]
    public void ProjectModeFailsWhenLoadedLinkLacksModelId()
    {
        ReadinessCheckSnapshot snapshot = CleanProjectSnapshot();
        snapshot.LinkedModels = new[]
        {
            new LinkedModelReadinessInfo("SouthAnnex.rvt", isLoaded: true, modelId: ""),
        };

        ProjectReadinessReport report = ProjectReadinessEvaluator.Evaluate(snapshot, ReadinessMode.Project);

        ReadinessCheckItem modelIds = report.Groups.SelectMany(g => g.Items).Single(i => i.Id == "model-ids");
        Assert.Equal(ReadinessCheckStatus.Fail, modelIds.Status);
        Assert.Contains("SouthAnnex.rvt", modelIds.Detail);
    }

    [Fact]
    public void MissingQaSchedulesAndViewTemplateAreReportedAndRemediableByPrepareTemplate()
    {
        ReadinessCheckSnapshot snapshot = CleanTemplateSnapshot();
        snapshot.Schedules = new[]
        {
            new QaScheduleInfo(400, TemplateStandardDefinitions.FloorsScheduleName, new[] { GisSharedParameters.GisCategory }, "OST_Floors"),
        };
        snapshot.ViewTemplateNames = Array.Empty<string>();

        ProjectReadinessReport report = ProjectReadinessEvaluator.Evaluate(snapshot, ReadinessMode.Template);

        Assert.False(report.IsReady);
        Assert.True(report.CanPrepareTemplate);
        Assert.False(report.CanSetupModel);
        Assert.Equal(3, report.TemplatePlan.Schedules.Count);
        Assert.True(report.TemplatePlan.CreateExportPlanTemplate);

        QaSchedulePlanStep floorStep = Assert.Single(report.TemplatePlan.Schedules, s => s.Definition.Name == TemplateStandardDefinitions.FloorsScheduleName);
        Assert.False(floorStep.CreateSchedule);
        Assert.False(floorStep.CategoryMismatch);
        Assert.Contains(GisSharedParameters.GisRestriction, floorStep.MissingFields);
        Assert.Contains(GisSharedParameters.Category, floorStep.MissingFields);

        IReadOnlyList<string> lines = TemplateStandardPlanner.Describe(report.TemplatePlan);
        Assert.Contains(lines, line => line.Contains(TemplateStandardDefinitions.ExportPlanViewTemplateName));
        Assert.Contains(lines, line => line.Contains(TemplateStandardDefinitions.DoorsScheduleName));
    }

    [Fact]
    public void ExistingScheduleWithWrongCategoryFailsReadinessAndIsFlagged()
    {
        ReadinessCheckSnapshot snapshot = CleanTemplateSnapshot();
        snapshot.Schedules = TemplateStandardDefinitions.QaSchedules
            .Select((s, idx) => new QaScheduleInfo(
                400 + idx,
                s.Name,
                s.RequiredFields,
                s.Name == TemplateStandardDefinitions.FloorsScheduleName ? string.Empty : s.CategoryName))
            .ToList();

        ProjectReadinessReport report = ProjectReadinessEvaluator.Evaluate(snapshot, ReadinessMode.Template);

        Assert.False(report.IsReady);
        Assert.False(report.CanPrepareTemplate);
        ReadinessCheckItem floorSchedule = report.Groups.SelectMany(g => g.Items).Single(i => i.Id == "qa-schedule-floors");
        Assert.Equal(ReadinessCheckStatus.Fail, floorSchedule.Status);
        Assert.Equal(ReadinessActionKind.None, floorSchedule.Action);
        Assert.Contains("Multi-Category", floorSchedule.Detail);
        Assert.Contains("OST_Floors", floorSchedule.Detail);
    }

    [Fact]
    public void ExistingScheduleWithWrongGuidSharedParameterFailsReadiness()
    {
        ReadinessCheckSnapshot snapshot = CleanTemplateSnapshot();
        QaScheduleDefinition floorsDef = TemplateStandardDefinitions.QaSchedules
            .Single(s => s.Name == TemplateStandardDefinitions.FloorsScheduleName);
        snapshot.Schedules = TemplateStandardDefinitions.QaSchedules
            .Select((s, idx) => s.Name == floorsDef.Name
                ? new QaScheduleInfo(
                    400 + idx,
                    s.Name,
                    s.RequiredFields,
                    s.CategoryName,
                    s.RequiredFields.Select(name => new QaScheduleFieldInfo(
                        name,
                        name == GisSharedParameters.GisCategory
                            ? Guid.NewGuid()
                            : GisSharedParameters.TryGet(name, out GisParameterDefinition def) ? def.Guid : (Guid?)null)))
                : new QaScheduleInfo(
                    400 + idx,
                    s.Name,
                    s.RequiredFields,
                    s.CategoryName,
                    s.RequiredFields.Select(name => new QaScheduleFieldInfo(
                        name,
                        GisSharedParameters.TryGet(name, out GisParameterDefinition def) ? def.Guid : (Guid?)null))))
            .ToList();

        ProjectReadinessReport report = ProjectReadinessEvaluator.Evaluate(snapshot, ReadinessMode.Template);

        Assert.False(report.IsReady);
        Assert.True(report.CanPrepareTemplate);
        ReadinessCheckItem floorSchedule = report.Groups.SelectMany(g => g.Items).Single(i => i.Id == "qa-schedule-floors");
        Assert.Equal(ReadinessCheckStatus.Fail, floorSchedule.Status);
        Assert.Contains(GisSharedParameters.GisCategory, floorSchedule.Detail);
    }

    [Fact]
    public void TemplateStandardPlannerIsIdempotentWhenAllAssetsExist()
    {
        ReadinessCheckSnapshot snapshot = CleanTemplateSnapshot();

        TemplatePreparationPlan plan = TemplateStandardPlanner.Plan(snapshot.Schedules, snapshot.ViewTemplateNames);

        Assert.True(plan.IsEmpty);
        Assert.Empty(TemplateStandardPlanner.Describe(plan));
    }

    [Fact]
    public void BadRfaGisKindWrongGuidAndInstanceBindingFailFamilyValidation()
    {
        GisToolStandard standard = GisToolStandard.LoadEmbedded();
        Guid gisKindGuid = standard.Parameter(GisSharedParameters.GisKind)!.Guid;
        Guid gisDoorGuid = standard.Parameter(GisSharedParameters.GisDoor)!.Guid;

        LoadedFamilyCheckInfo[] families =
        {
            new LoadedFamilyCheckInfo(
                310,
                "CustomLift",
                "TypeA",
                "OST_GenericModel",
                gisKind: "lift",
                hasGisKindParameter: true,
                instanceIds: new[] { 901L },
                sourcePath: @"C:\Families\CustomLift.rfa",
                parameterBindings: new Dictionary<string, FamilyParameterBindingInfo>
                {
                    [GisSharedParameters.GisKind] = new(GisSharedParameters.GisKind, isShared: true, guid: gisKindGuid, isInstance: false),
                }),
            new LoadedFamilyCheckInfo(
                311,
                "j EV",
                "WrongGuid",
                "OST_MechanicalEquipment",
                gisKind: "elevator",
                hasGisKindParameter: true,
                sourcePath: @"C:\Families\j EV.rfa",
                parameterBindings: new Dictionary<string, FamilyParameterBindingInfo>
                {
                    [GisSharedParameters.GisKind] = new(GisSharedParameters.GisKind, isShared: true, guid: Guid.NewGuid(), isInstance: false),
                }),
            new LoadedFamilyCheckInfo(
                312,
                "j 自動改札",
                "InstanceBound",
                "OST_SpecialityEquipment",
                gisKind: "ticket_gate",
                hasGisKindParameter: true,
                sourcePath: @"C:\Families\j Gate.rfa",
                parameterBindings: new Dictionary<string, FamilyParameterBindingInfo>
                {
                    [GisSharedParameters.GisKind] = new(GisSharedParameters.GisKind, isShared: true, guid: gisKindGuid, isInstance: true),
                }),
            new LoadedFamilyCheckInfo(
                313,
                "NonSharedDoor",
                "D1",
                "OST_Doors",
                hasGisDoorParameter: true,
                hasGisAccessConParameter: false,
                sourcePath: @"C:\Families\NonSharedDoor.rfa",
                parameterBindings: new Dictionary<string, FamilyParameterBindingInfo>
                {
                    [GisSharedParameters.GisDoor] = new(GisSharedParameters.GisDoor, isShared: false, guid: null, isInstance: false),
                }),
            new LoadedFamilyCheckInfo(
                314,
                "InstanceDoor",
                "D2",
                "OST_Doors",
                hasGisDoorParameter: true,
                hasGisAccessConParameter: false,
                sourcePath: @"C:\Families\InstanceDoor.rfa",
                parameterBindings: new Dictionary<string, FamilyParameterBindingInfo>
                {
                    [GisSharedParameters.GisDoor] = new(GisSharedParameters.GisDoor, isShared: true, guid: gisDoorGuid, isInstance: true),
                }),
        };

        IReadOnlyList<FamilyValidationItem> items = FamilyStandardValidator.ValidateFamilies(families, standard);
        Assert.Equal(5, items.Count);
        Assert.All(items, item => Assert.Equal(ReadinessCheckStatus.Fail, item.Status));
        Assert.Contains("GUID", items[1].Detail);
        Assert.Contains("instance", items[2].Detail);
        Assert.Contains("non-shared", items[3].Detail);
        Assert.Contains("instance", items[4].Detail);
    }

    [Fact]
    public void ExternalDoorRfaWithoutEmbeddedDoorParametersPassesBecauseProjectSuppliesBindings()
    {
        LoadedFamilyCheckInfo externalDoor = new(
            0,
            "PlainStationDoor",
            "Sliding_1800",
            "OST_Doors",
            hasGisDoorParameter: false,
            hasGisAccessConParameter: false,
            sourcePath: @"C:\Families\PlainStationDoor.rfa");

        FamilyValidationItem result = Assert.Single(FamilyStandardValidator.ValidateFamilies(new[] { externalDoor }));
        Assert.Equal(ReadinessCheckStatus.Pass, result.Status);
        Assert.Contains("OST_Doors", result.Detail);
    }

    [Fact]
    public void RvtPathSuggestsProjectModeEvenWhenEmptyWhileRteSuggestsTemplateMode()
    {
        ReadinessCheckSnapshot rvt = CleanProjectSnapshot();
        rvt.DocumentPath = @"D:\Projects\LinkedHost.rvt";
        rvt.IsEmptyModel = true;
        Assert.Equal(ReadinessMode.Project, ProjectReadinessEvaluator.Evaluate(rvt).SuggestedMode);

        ReadinessCheckSnapshot rte = CleanProjectSnapshot();
        rte.DocumentPath = @"C:\Templates\Master2024.rte";
        rte.IsEmptyModel = false;
        Assert.Equal(ReadinessMode.Template, ProjectReadinessEvaluator.Evaluate(rte).SuggestedMode);
    }

    [Fact]
    public void FamilyValidatorRejectsOutOfDomainDoorAccessConOpeningCategoryAndFixtureType()
    {
        GisToolStandard standard = GisToolStandard.LoadEmbedded();
        LoadedFamilyCheckInfo[] families =
        {
            new LoadedFamilyCheckInfo(
                320,
                "BadDoor",
                "Hinged",
                "OST_Doors",
                gisDoor: "hinged",
                gisAccessCon: "none",
                hasGisDoorParameter: true,
                hasGisAccessConParameter: true),
            new LoadedFamilyCheckInfo(
                321,
                "BadAccessDoor",
                "Sliding",
                "OST_Doors",
                gisDoor: "sliding",
                gisAccessCon: "public",
                hasGisDoorParameter: true,
                hasGisAccessConParameter: true),
            new LoadedFamilyCheckInfo(
                322,
                "BadOpeningCatDoor",
                "Sliding",
                "OST_Doors",
                gisDoor: "sliding",
                gisAccessCon: "none",
                hasGisDoorParameter: true,
                hasGisAccessConParameter: true,
                gisOpeningCategory: "main_gate",
                hasGisOpeningCategoryParameter: true),
            new LoadedFamilyCheckInfo(
                323,
                "BadWindow",
                "PassThrough",
                "OST_Windows",
                gisOpeningCategory: "invalid_window_cat",
                hasGisOpeningCategoryParameter: true),
            new LoadedFamilyCheckInfo(
                324,
                "BadFixture",
                "Bench",
                "OST_SpecialityEquipment",
                gisFixtureType: "bench",
                hasGisFixtureTypeParameter: true),
        };

        IReadOnlyList<FamilyValidationItem> results = FamilyStandardValidator.ValidateFamilies(families, standard);

        Assert.Equal(5, results.Count);
        Assert.All(results, item => Assert.Equal(ReadinessCheckStatus.Fail, item.Status));
        Assert.Contains("gis_door", results[0].Detail);
        Assert.Contains("gis_access_con", results[1].Detail);
        Assert.Contains("gis_opening_category", results[2].Detail);
        Assert.Contains("gis_opening_category", results[3].Detail);
        Assert.Contains("gis_fixture_type", results[4].Detail);
    }

    [Fact]
    public void FamilyValidatorAllowsValidV3DomainValuesAndPreservesV2ModelsWithoutV3Parameters()
    {
        GisToolStandard standard = GisToolStandard.LoadEmbedded();
        LoadedFamilyCheckInfo[] families =
        {
            // V2 door without gis_opening_category parameter at all
            new LoadedFamilyCheckInfo(
                330,
                "V2Door",
                "Sliding",
                "OST_Doors",
                gisDoor: "sliding",
                gisAccessCon: "employeesonly",
                hasGisDoorParameter: true,
                hasGisAccessConParameter: true,
                hasGisOpeningCategoryParameter: false),
            // V3 door with valid gis_opening_category
            new LoadedFamilyCheckInfo(
                331,
                "V3Door",
                "Principal",
                "OST_Doors",
                gisDoor: "automatic",
                gisAccessCon: "none",
                hasGisDoorParameter: true,
                hasGisAccessConParameter: true,
                gisOpeningCategory: "pedestrian.principal",
                hasGisOpeningCategoryParameter: true),
            // V3 window with valid gis_opening_category
            new LoadedFamilyCheckInfo(
                332,
                "V3Window",
                "TicketCounter",
                "OST_Windows",
                gisOpeningCategory: "service",
                hasGisOpeningCategoryParameter: true),
            // V3 fixture with valid gis_fixture_type
            new LoadedFamilyCheckInfo(
                333,
                "TicketKiosk",
                "Type1",
                "OST_SpecialityEquipment",
                gisFixtureType: "kiosk",
                hasGisFixtureTypeParameter: true),
            // V2 circulation family without gis_fixture_type parameter
            new LoadedFamilyCheckInfo(
                334,
                "j EV",
                "EV_1500",
                "OST_MechanicalEquipment",
                gisKind: "elevator",
                hasGisKindParameter: true,
                hasGisFixtureTypeParameter: false),
        };

        IReadOnlyList<FamilyValidationItem> results = FamilyStandardValidator.ValidateFamilies(families, standard);

        Assert.Equal(5, results.Count);
        Assert.All(results, item => Assert.Equal(ReadinessCheckStatus.Pass, item.Status));
    }

    [Fact]
    public void FamilyValidatorRejectsWrongGuidOrInstanceBindingOnNewV3RfaParameters()
    {
        GisToolStandard standard = GisToolStandard.LoadEmbedded();
        Guid openingCatGuid = standard.Parameter(GisSharedParameters.GisOpeningCategory)!.Guid;
        Guid fixtureTypeGuid = standard.Parameter(GisSharedParameters.GisFixtureType)!.Guid;

        LoadedFamilyCheckInfo[] families =
        {
            new LoadedFamilyCheckInfo(
                340,
                "WrongGuidOpeningDoor",
                "D1",
                "OST_Doors",
                sourcePath: @"C:\Families\WrongGuidOpeningDoor.rfa",
                parameterBindings: new Dictionary<string, FamilyParameterBindingInfo>
                {
                    [GisSharedParameters.GisOpeningCategory] = new(GisSharedParameters.GisOpeningCategory, isShared: true, guid: Guid.NewGuid(), isInstance: false),
                }),
            new LoadedFamilyCheckInfo(
                341,
                "InstanceOpeningWindow",
                "W1",
                "OST_Windows",
                sourcePath: @"C:\Families\InstanceOpeningWindow.rfa",
                parameterBindings: new Dictionary<string, FamilyParameterBindingInfo>
                {
                    [GisSharedParameters.GisOpeningCategory] = new(GisSharedParameters.GisOpeningCategory, isShared: true, guid: openingCatGuid, isInstance: true),
                }),
            new LoadedFamilyCheckInfo(
                342,
                "InstanceFixture",
                "F1",
                "OST_SpecialityEquipment",
                sourcePath: @"C:\Families\InstanceFixture.rfa",
                parameterBindings: new Dictionary<string, FamilyParameterBindingInfo>
                {
                    [GisSharedParameters.GisFixtureType] = new(GisSharedParameters.GisFixtureType, isShared: true, guid: fixtureTypeGuid, isInstance: true),
                }),
        };

        IReadOnlyList<FamilyValidationItem> results = FamilyStandardValidator.ValidateFamilies(families, standard);

        Assert.Equal(3, results.Count);
        Assert.All(results, item => Assert.Equal(ReadinessCheckStatus.Fail, item.Status));
        Assert.Contains("GUID", results[0].Detail);
        Assert.Contains("instance", results[1].Detail);
        Assert.Contains("instance", results[2].Detail);
    }

    public static TheoryData<string> JapaneseScenarios() => new()
    {
        "clean template",
        "clean template checked as a project",
        "clean project",
        "broken template",
        "broken project",
        "drifted project",
        "project whose federation checks could not run",
        "template whose schedules and export view need repair",
        "template with parameter conflicts and odd families",
        "template whose door parameters are not bound",
        "template below the oldest standard",
        "project with placed doors",
        "project with bad placed doors and no links",
        "project with no levels",
        "multi-building project",
        "multi-building project with a link on another CRS",
        "showcase model with a showcase link and showcase elements",
        "project with an unknown model role",
    };

    [Theory]
    [MemberData(nameof(JapaneseScenarios))]
    public void EveryReadinessGroupAndCheckReadsInJapanese(string scenario)
    {
        (ReadinessCheckSnapshot snapshot, ReadinessMode mode) = JapaneseScenario(scenario);

        ProjectReadinessReport report = ProjectReadinessEvaluator.Evaluate(snapshot, mode);

        // QA schedules and the GIS Export view template keep their Revit names as titles.
        HashSet<string> namedInRevit = new(TemplateStandardDefinitions.QaSchedules.Select(s => s.Id), StringComparer.Ordinal)
        {
            "view-template-export-plan",
        };
        Assert.All(report.Groups, group =>
        {
            AssertJapanese($"group {group.Id}", group.Title, group.TitleJa);
            Assert.All(group.Items, item =>
            {
                if (!namedInRevit.Contains(item.Id))
                {
                    AssertJapanese($"{item.Id} title", item.Title, item.TitleJa);
                }

                AssertJapanese($"{item.Id} ({item.Status}) detail", item.Detail, item.DetailJa);
            });
        });
        Assert.All(TemplateStandardPlanner.Describe(report.TemplatePlan, japanese: true), line => AssertJapanese("Prepare Template line", string.Empty, line));
    }

    // The repaired issues sit after "：", which the English-run rule sets aside, so each one is checked here.
    [Fact]
    public void EveryExportTemplateIssueReadsInJapanese()
    {
        string[] issues =
        {
            ExportTemplateIssues.HideImportCategories,
            ExportTemplateIssues.CoarseDetailLevel,
            ExportTemplateIssues.CoordinationDiscipline,
            ExportTemplateIssues.ViewRange,
            ExportTemplateIssues.ClearUnderlay,
            ExportTemplateIssues.ShowCompletePhaseFilter,
            VisibilityRepair().Changes(),
        };
        Assert.All(issues, issue => AssertJapanese(issue, issue, ExportTemplateIssues.ToJapanese(issue)));
        Assert.Equal(
            "Floors、線種 GIS_route を表示する、線種 Thin Lines を非表示にする",
            ExportTemplateIssues.ToJapanese(VisibilityRepair().Changes()));
    }

    private static TemplateRepair VisibilityRepair() => new(
        900,
        new[]
        {
            new TemplateCategory(1, "Floors", TemplateCategoryKind.ExportReads, hidden: true),
            new TemplateCategory(2, "GIS_route", TemplateCategoryKind.LineStyle, hidden: true),
        },
        new[] { new TemplateCategory(3, "Thin Lines", TemplateCategoryKind.LineStyle, hidden: false) });

    [Theory]
    [InlineData(ExportTemplateIssues.CoarseDetailLevel, "詳細レベルを「簡略」にする")]
    [InlineData("show Floors, Doors; hide line style Thin Lines", "Floors、Doors を表示する、線種 Thin Lines を非表示にする")]
    [InlineData("rename the template", "rename the template")]
    public void ExportTemplateIssuesReadInJapanese(string issue, string japanese) =>
        Assert.Equal(japanese, ExportTemplateIssues.ToJapanese(issue));

    [Fact]
    public void PrepareTemplateLinesReadInJapanese()
    {
        ReadinessCheckSnapshot snapshot = CleanTemplateSnapshot();
        snapshot.Schedules = new[]
        {
            new QaScheduleInfo(400, TemplateStandardDefinitions.FloorsScheduleName, new[] { GisSharedParameters.GisCategory }, "OST_Floors"),
        };
        snapshot.ViewTemplateNames = Array.Empty<string>();

        TemplatePreparationPlan plan = ProjectReadinessEvaluator.Evaluate(snapshot, ReadinessMode.Template).TemplatePlan;

        Assert.Equal(
            new[]
            {
                "QA 集計表 Kanizu GIS - Floors に gis_restriction、category を追加",
                "QA 集計表 Kanizu GIS - Circulation を作成（gis_kind、gis_direction、gis_levels_served）",
                "QA 集計表 Kanizu GIS - Doors を作成（gis_door、gis_access_con）",
                "ビューテンプレート GIS Export を作成",
            },
            TemplateStandardPlanner.Describe(plan, japanese: true));
        Assert.Equal(
            "Create view template GIS Export",
            TemplateStandardPlanner.Describe(plan).Last());
    }

    private static bool HasJapanese(string text) =>
        text.Any(c => (c >= '\u3040' && c <= '\u30FF') || (c >= '\u4E00' && c <= '\u9FFF'));

    // Names and values the text quotes: 'name', 「button」, (list), （list）, and what follows a full-width colon.
    private static readonly Regex QuotedData = new("'[^']*'|「[^」]*」|\\([^)]*\\)|（[^）]*）|：.*$");

    // Three plain English words in a row, once quoted data is set aside, is an English sentence left in.
    private static readonly Regex EnglishRun = new(@"\b[A-Za-z][A-Za-z'-]*(?:\s+[A-Za-z][A-Za-z'-]*){2,}");

    private static void AssertJapanese(string where, string english, string japanese)
    {
        Assert.True(HasJapanese(japanese), $"{where} has no Japanese: {japanese}");
        Assert.True(japanese != english, $"{where} is the English text: {japanese}");
        Match run = EnglishRun.Match(QuotedData.Replace(japanese, " "));
        Assert.False(run.Success, $"{where} has English words '{run.Value}': {japanese}");
    }

    private static (ReadinessCheckSnapshot Snapshot, ReadinessMode Mode) JapaneseScenario(string scenario)
    {
        switch (scenario)
        {
            case "clean template":
                return (CleanTemplateSnapshot(), ReadinessMode.Template);
            case "clean template checked as a project":
                return (CleanTemplateSnapshot(), ReadinessMode.Project);
            case "clean project":
                return (CleanProjectSnapshot(), ReadinessMode.Project);
            case "broken template":
            {
                ReadinessCheckSnapshot snapshot = CleanTemplateSnapshot();
                snapshot.StandardVersionText = string.Empty;
                snapshot.BoundParameters = snapshot.BoundParameters.Skip(2).ToList();
                snapshot.Materials = snapshot.Materials.Skip(1).ToList();
                snapshot.FloorTypes = snapshot.FloorTypes.Skip(1).ToList();
                snapshot.Schedules = Array.Empty<QaScheduleInfo>();
                snapshot.ViewTemplateNames = Array.Empty<string>();
                snapshot.HostModelId = "baked-in";
                snapshot.HostStationFolder = @"D:\Stations\Tokyo";
                snapshot.LevelsWithBakedInIdCount = 2;
                snapshot.ElementsWithBakedInIdCount = 5;
                snapshot.ExportViewHideFilterNames = new[] { "Hide shafts" };
                return (snapshot, ReadinessMode.Template);
            }

            case "broken project":
            {
                ReadinessCheckSnapshot snapshot = CleanProjectSnapshot();
                snapshot.StandardVersionText = "1";
                snapshot.ProjectCrsEpsgCode = 4326;
                snapshot.HostModelId = string.Empty;
                snapshot.LinkedModels = new[]
                {
                    new LinkedModelReadinessInfo("SouthAnnex.rvt", isLoaded: true, modelId: ""),
                    new LinkedModelReadinessInfo("Platform.rvt", isLoaded: false),
                };
                snapshot.Levels = new[]
                {
                    new LevelInfo(501, "1F North", ordinal: 0, shortName: "1F", hasFloors: true),
                    new LevelInfo(502, "1F South", ordinal: 0, shortName: "1f", hasFloors: true),
                    new LevelInfo(503, "2F", ordinal: null, shortName: "", hasFloors: true),
                };
                return (snapshot, ReadinessMode.Project);
            }

            case "drifted project":
            {
                ReadinessCheckSnapshot snapshot = CleanProjectSnapshot();
                snapshot.StandardVersionText = "99";
                BoundParameterInfo first = snapshot.BoundParameters[0];
                snapshot.BoundParameters = snapshot.BoundParameters
                    .Select(p => p == first
                        ? new BoundParameterInfo(p.Name, Guid.NewGuid(), p.Binding, p.Categories)
                        : p)
                    .ToList();
                snapshot.Materials = snapshot.Materials.Select(m => new MaterialInfo(m.ElementId, m.Name, "#000000")).ToList();
                snapshot.ProjectCrsEpsgCode = 6669;
                snapshot.IsGeoreferenceVerified = false;
                snapshot.LinkedModels = new[] { new LinkedModelReadinessInfo("Platform.rvt", isLoaded: false) };
                return (snapshot, ReadinessMode.Project);
            }

            case "project whose federation checks could not run":
            {
                ReadinessCheckSnapshot snapshot = CleanProjectSnapshot();
                snapshot.FederationUnavailableReason = "link document closed";
                return (snapshot, ReadinessMode.Project);
            }

            case "template whose schedules and export view need repair":
            {
                ReadinessCheckSnapshot snapshot = CleanTemplateSnapshot();
                QaScheduleDefinition wrongCategory = TemplateStandardDefinitions.QaSchedules[0];
                QaScheduleDefinition missingFields = TemplateStandardDefinitions.QaSchedules[1];
                snapshot.Schedules = new[]
                {
                    new QaScheduleInfo(400, wrongCategory.Name, wrongCategory.RequiredFields, "OST_Walls"),
                    new QaScheduleInfo(401, missingFields.Name, missingFields.RequiredFields.Take(1).ToList(), missingFields.CategoryName),
                };
                snapshot.ExportPlanTemplateIssues = new[]
                {
                    ExportTemplateIssues.HideImportCategories,
                    ExportTemplateIssues.CoarseDetailLevel,
                    ExportTemplateIssues.CoordinationDiscipline,
                    ExportTemplateIssues.ViewRange,
                    ExportTemplateIssues.ClearUnderlay,
                    ExportTemplateIssues.ShowCompletePhaseFilter,
                    VisibilityRepair().Changes(),
                };
                return (snapshot, ReadinessMode.Template);
            }

            case "template with parameter conflicts and odd families":
            {
                ReadinessCheckSnapshot snapshot = CleanTemplateSnapshot();
                snapshot.StandardVersionText = "v3";
                snapshot.BoundParameters = snapshot.BoundParameters
                    .Select(p => p.Name switch
                    {
                        GisSharedParameters.GisCategory => new BoundParameterInfo(p.Name, Guid.NewGuid(), p.Binding, p.Categories),
                        GisSharedParameters.GisRestriction => new BoundParameterInfo(p.Name, p.Guid, p.Binding == GisParameterBinding.Type ? GisParameterBinding.Instance : GisParameterBinding.Type, p.Categories),
                        _ => p,
                    })
                    .ToList();
                snapshot.FloorTypes = snapshot.FloorTypes
                    .Select((t, idx) => idx == 0 ? new FloorTypeInfo(t.ElementId, t.Name, "other", t.GisRestriction, t.Material) : t)
                    .Append(new FloorTypeInfo(299, "Custom concourse floor", floorIds: new long[] { 9001 }))
                    .ToList();
                snapshot.LoadedFamilies = new[]
                {
                    new LoadedFamilyCheckInfo(301, "j EV", "EV_1500", "OST_MechanicalEquipment", gisKind: "teleporter", hasGisKindParameter: true),
                    new LoadedFamilyCheckInfo(304, "StationDoor", "Sliding_1800", "OST_Doors", gisDoor: "portal", gisAccessCon: "none", hasGisDoorParameter: true, hasGisAccessConParameter: true),
                };
                return (snapshot, ReadinessMode.Template);
            }

            case "template whose door parameters are not bound":
            {
                ReadinessCheckSnapshot snapshot = CleanTemplateSnapshot();
                snapshot.BoundParameters = snapshot.BoundParameters
                    .Select(p => p.Name == GisSharedParameters.GisDoor ? new BoundParameterInfo(p.Name, p.Guid, p.Binding, Array.Empty<string>()) : p)
                    .ToList();
                snapshot.LoadedFamilies = new[]
                {
                    new LoadedFamilyCheckInfo(305, "Custom lift", "L1", "OST_MechanicalEquipment", gisKind: "elevator", hasGisKindParameter: true),
                };
                return (snapshot, ReadinessMode.Template);
            }

            case "template below the oldest standard":
            {
                ReadinessCheckSnapshot snapshot = CleanTemplateSnapshot();
                snapshot.StandardVersionText = (GisStandard.OldestSupportedVersion - 1).ToString();
                snapshot.BoundParameters = snapshot.BoundParameters.Take(3).ToList();
                return (snapshot, ReadinessMode.Template);
            }

            case "project with placed doors":
            {
                ReadinessCheckSnapshot snapshot = CleanProjectSnapshot();
                snapshot.LoadedFamilies = new[]
                {
                    new LoadedFamilyCheckInfo(304, "StationDoor", "Sliding_1800", "OST_Doors", gisDoor: "sliding", gisAccessCon: "none", hasGisDoorParameter: true, hasGisAccessConParameter: true, instanceIds: new long[] { 7001 }),
                };
                return (snapshot, ReadinessMode.Project);
            }

            case "project with bad placed doors and no links":
            {
                ReadinessCheckSnapshot snapshot = CleanProjectSnapshot();
                snapshot.LinkedModels = Array.Empty<LinkedModelReadinessInfo>();
                snapshot.LoadedFamilies = new[]
                {
                    new LoadedFamilyCheckInfo(304, "StationDoor", "Sliding_1800", "OST_Doors", gisDoor: "sliding", gisAccessCon: "none", hasGisDoorParameter: true, hasGisAccessConParameter: true, instanceIds: new long[] { 7001 }),
                    new LoadedFamilyCheckInfo(306, "StaffDoor", "Swing_900", "OST_Doors", gisAccessCon: "sometimes", instanceIds: new long[] { 7002 }),
                };
                return (snapshot, ReadinessMode.Project);
            }

            case "project with no levels":
            {
                ReadinessCheckSnapshot snapshot = CleanProjectSnapshot();
                snapshot.Levels = Array.Empty<LevelInfo>();
                return (snapshot, ReadinessMode.Project);
            }

            case "multi-building project":
            {
                ReadinessCheckSnapshot snapshot = CleanProjectSnapshot();
                snapshot.HostModelRole = ShowcaseExportGuard.AuthoringModelRole;
                snapshot.Federation = HubFederation(snapshot, BuildLink("EastWing.rvt", "east-002"));
                return (snapshot, ReadinessMode.Project);
            }

            case "multi-building project with a link on another CRS":
            {
                ReadinessCheckSnapshot snapshot = CleanProjectSnapshot();
                snapshot.HostModelRole = ShowcaseExportGuard.AuthoringModelRole;
                snapshot.Federation = HubFederation(
                    snapshot,
                    BuildLink("EastWing.rvt", "east-002", crsEpsg: 6678, levelOffsetMeters: 0.3),
                    BuildLink("EastWing_Copy.rvt", snapshot.HostModelId, linkElementId: 702));
                return (snapshot, ReadinessMode.Project);
            }

            case "showcase model with a showcase link and showcase elements":
            {
                ReadinessCheckSnapshot snapshot = CleanProjectSnapshot();
                snapshot.HostModelRole = ShowcaseExportGuard.ShowcaseModelRole;
                snapshot.LinkedModels = new[]
                {
                    new LinkedModelReadinessInfo("Companion.rvt", isLoaded: true, modelId: "companion-01", modelRole: ShowcaseExportGuard.ShowcaseModelRole),
                };
                snapshot.ShowcaseElements = new[]
                {
                    new ShowcaseElementFinding(8001, "Kanizu.Showcase mass", ShowcaseElementReason.ShowcaseApplicationId, "Kanizu.Showcase"),
                };
                return (snapshot, ReadinessMode.Project);
            }

            case "project with an unknown model role":
            {
                ReadinessCheckSnapshot snapshot = CleanProjectSnapshot();
                snapshot.HostModelRole = "viewer";
                return (snapshot, ReadinessMode.Project);
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(scenario), scenario, null);
        }
    }

    private static FederationCheckSnapshot HubFederation(ReadinessCheckSnapshot host, params FederationLinkSnapshot[] links) => new()
    {
        HostDocumentTitle = host.DocumentTitle,
        HostDocumentPath = host.DocumentPath,
        HostDocumentKey = "doc-hub-001",
        HostModelId = host.HostModelId,
        HostModelRole = ShowcaseExportGuard.AuthoringModelRole,
        HostFederationMode = KanizuFederationMode.Hub,
        HostCrsEpsg = host.ProjectCrsEpsgCode,
        HostCrsName = host.ProjectCrsName,
        IsHostGeoreferenceVerified = true,
        HostHeightDatum = "TP",
        HostGeoidModel = "EGM2008",
        HostGeoidOffsetMeters = 36.70,
        HostLevels = new[]
        {
            new FederationLevelSnapshot(501, "h-1", "1F", levelId: "host-level-1f", ordinal: 0, shortName: "1F", projectElevationMeters: 0.0, isExportLevel: true),
            new FederationLevelSnapshot(502, "h-2", "2F", levelId: "host-level-2f", ordinal: 1, shortName: "2F", projectElevationMeters: 4.5, isExportLevel: true),
        },
        LinkedModels = links,
    };

    private static FederationLinkSnapshot BuildLink(string name, string modelId, int crsEpsg = 6677, double levelOffsetMeters = 0.0, long linkElementId = 701) => new(
        linkInstanceElementId: linkElementId,
        linkInstanceUniqueId: $"link-uid-{linkElementId}",
        name: name,
        isLoaded: true,
        sourcePath: $@"D:\Station\{name}",
        modelId: modelId,
        modelRole: ShowcaseExportGuard.AuthoringModelRole,
        federationMode: KanizuFederationMode.Spoke,
        hubModelId: "tokyo-concourse-01",
        crsEpsg: crsEpsg,
        isGeoreferenceVerified: true,
        heightDatum: "TP",
        geoidModel: "EGM2008",
        geoidOffsetMeters: 36.70,
        controlPoints: new[]
        {
            new ControlPointPair("Origin", new FederationPoint3D(1000.0, 2000.0, 0.0), new FederationPoint3D(1000.0, 2000.0, 0.0)),
            new ControlPointPair("+X", new FederationPoint3D(1100.0, 2000.0, 0.0), new FederationPoint3D(1100.0, 2000.0, 0.0)),
            new ControlPointPair("+Y", new FederationPoint3D(1000.0, 2100.0, 0.0), new FederationPoint3D(1000.0, 2100.0, 0.0)),
        },
        levels: new[]
        {
            new FederationLevelSnapshot(601, "l-1", "1F", levelId: $"{modelId}-level-1f", ordinal: 0, shortName: "1F", projectElevationMeters: levelOffsetMeters, isExportLevel: true),
            new FederationLevelSnapshot(602, "l-2", "2F", levelId: $"{modelId}-level-2f", ordinal: 1, shortName: "2F", projectElevationMeters: 4.5 + levelOffsetMeters, isExportLevel: true),
        },
        isIncludedInHubExport: true);
}
