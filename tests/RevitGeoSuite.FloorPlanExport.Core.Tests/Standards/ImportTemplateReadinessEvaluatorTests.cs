using System;
using System.Linq;
using RevitGeoSuite.FloorPlanExport.Core.GisTools;
using RevitGeoSuite.FloorPlanExport.Core.Standards;
using Xunit;

namespace RevitGeoSuite.FloorPlanExport.Core.Tests.Standards;

public sealed class ImportTemplateReadinessEvaluatorTests
{
    private static ReadinessCheckSnapshot ReadyProjectSnapshot()
    {
        GisToolStandard standard = GisToolStandard.LoadEmbedded();
        return new ReadinessCheckSnapshot
        {
            DocumentTitle = "StationModel.rvt",
            DocumentPath = @"D:\Projects\StationModel.rvt",
            IsEmptyModel = false,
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
            ProjectCrsEpsgCode = 6677,
            ProjectCrsName = "JGD2011 / Japan Plane Rectangular CS IX",
            IsGeoreferenceVerified = true,
            HostModelId = "station-model-01",
            HasGisAreaScheme = true,
            Levels = new[] { new LevelInfo(501, "1FL", ordinal: 0, shortName: "1F", hasFloors: true) },
        };
    }

    [Fact]
    public void ReadyProjectReportsReadyWithNoMissingItems()
    {
        ReadinessCheckSnapshot snapshot = ReadyProjectSnapshot();
        ProjectReadinessReport report = ProjectReadinessEvaluator.Evaluate(snapshot);

        ImportTemplateReadinessSummary summary = ImportTemplateReadinessEvaluator.Summarize(
            snapshot,
            report,
            "path:D:\\PROJECTS\\STATIONMODEL.RVT");

        Assert.Equal("path:D:\\PROJECTS\\STATIONMODEL.RVT", summary.DocumentKey);
        Assert.Equal("StationModel.rvt", summary.DocumentTitle);
        Assert.Equal(ImportTemplateReadinessStatus.Ready, summary.Status);
        Assert.Equal("ready", ImportTemplateReadinessSummary.StatusToken(summary.Status));
        Assert.True(summary.IsReady);
        Assert.False(summary.CanPrepareTemplate);
        Assert.True(summary.HasGisAreaScheme);
        Assert.False(summary.MissingGisAreaScheme);
        Assert.Empty(summary.MissingItems);
    }

    [Fact]
    public void UnpreparedModelReportsNotPreparedAndListsMissingItemsWithPrepareAction()
    {
        ReadinessCheckSnapshot snapshot = new()
        {
            DocumentTitle = "FreshModel.rvt",
            DocumentPath = @"D:\Projects\FreshModel.rvt",
            IsEmptyModel = false,
            HasGisAreaScheme = false,
            Levels = new[] { new LevelInfo(501, "Level 1", ordinal: null, shortName: "", hasFloors: false) },
        };
        ProjectReadinessReport report = ProjectReadinessEvaluator.Evaluate(snapshot);

        ImportTemplateReadinessSummary summary = ImportTemplateReadinessEvaluator.Summarize(
            snapshot,
            report,
            "path:D:\\PROJECTS\\FRESHMODEL.RVT");

        Assert.Equal(ImportTemplateReadinessStatus.NotPrepared, summary.Status);
        Assert.Equal("not_prepared", ImportTemplateReadinessSummary.StatusToken(summary.Status));
        Assert.False(summary.IsReady);
        Assert.True(summary.CanPrepareTemplate);
        Assert.False(summary.HasGisAreaScheme);
        Assert.True(summary.MissingGisAreaScheme);
        Assert.True(summary.PrepareStepCount > 0);

        Assert.Contains(summary.MissingItems, item => item.Id == ImportTemplateReadinessEvaluator.ItemStandardVersion && item.FixableByPrepare);
        Assert.Contains(summary.MissingItems, item => item.Id == ImportTemplateReadinessEvaluator.ItemSharedParameters && item.FixableByPrepare);
        Assert.Contains(summary.MissingItems, item => item.Id == ImportTemplateReadinessEvaluator.ItemGisMaterials && item.FixableByPrepare);
        Assert.Contains(summary.MissingItems, item => item.Id == ImportTemplateReadinessEvaluator.ItemStandardFloorTypes && item.FixableByPrepare);
        Assert.Contains(summary.MissingItems, item => item.Id == ImportTemplateReadinessEvaluator.ItemExportViewTemplate && item.FixableByPrepare);
        Assert.Contains(summary.MissingItems, item => item.Id == ImportTemplateReadinessEvaluator.ItemQaSchedules && item.FixableByPrepare);
        Assert.Contains(summary.MissingItems, item => item.Id == ImportTemplateReadinessEvaluator.ItemModelId && !item.FixableByPrepare);
        Assert.Contains(summary.MissingItems, item => item.Id == ImportTemplateReadinessEvaluator.ItemGisAreaScheme && !item.FixableByPrepare);
    }

    [Fact]
    public void PreparedModelMissingGisAreaSchemeReportsNeedsAttentionAndCannotPrepareInPlace()
    {
        ReadinessCheckSnapshot snapshot = ReadyProjectSnapshot();
        snapshot.HasGisAreaScheme = false;
        ProjectReadinessReport report = ProjectReadinessEvaluator.Evaluate(snapshot);

        ImportTemplateReadinessSummary summary = ImportTemplateReadinessEvaluator.Summarize(
            snapshot,
            report,
            "path:D:\\PROJECTS\\STATIONMODEL.RVT");

        Assert.Equal(ImportTemplateReadinessStatus.NeedsAttention, summary.Status);
        Assert.Equal("needs_attention", ImportTemplateReadinessSummary.StatusToken(summary.Status));
        Assert.False(summary.IsReady);
        Assert.False(summary.CanPrepareTemplate);
        Assert.False(summary.HasGisAreaScheme);
        Assert.True(summary.MissingGisAreaScheme);

        ImportTemplateReadinessItem item = Assert.Single(summary.MissingItems);
        Assert.Equal(ImportTemplateReadinessEvaluator.ItemGisAreaScheme, item.Id);
        Assert.False(item.FixableByPrepare);
        Assert.Contains("Starter Kit", item.Detail);
    }

    [Fact]
    public void ReadOnlyUnpreparedModelDisablesCanPrepareTemplate()
    {
        ReadinessCheckSnapshot snapshot = new()
        {
            DocumentTitle = "ReadOnlyModel.rvt",
            DocumentPath = @"D:\Projects\ReadOnlyModel.rvt",
            IsEmptyModel = false,
            HasGisAreaScheme = true,
            Levels = new[] { new LevelInfo(501, "1FL", ordinal: 0, shortName: "1F", hasFloors: false) },
        };
        ProjectReadinessReport report = ProjectReadinessEvaluator.Evaluate(snapshot);

        ImportTemplateReadinessSummary summary = ImportTemplateReadinessEvaluator.Summarize(
            snapshot,
            report,
            "path:D:\\PROJECTS\\READONLYMODEL.RVT",
            isReadOnly: true);

        Assert.Equal(ImportTemplateReadinessStatus.NotPrepared, summary.Status);
        Assert.True(summary.IsReadOnly);
        Assert.False(summary.CanPrepareTemplate);
        Assert.Equal(0, summary.PrepareStepCount);
    }

    [Fact]
    public void NewerStandardVersionModelDoesNotOfferPrepareTemplate()
    {
        GisToolStandard standard = GisToolStandard.LoadEmbedded();
        ReadinessCheckSnapshot snapshot = ReadyProjectSnapshot();
        snapshot.StandardVersionText = (standard.Version + 1).ToString();
        ProjectReadinessReport report = ProjectReadinessEvaluator.Evaluate(snapshot);

        // SetupPlanner would stamp standard.Version if run, so report.CanPrepareTemplate is true,
        // but ImportTemplateReadinessEvaluator must NOT offer Prepare current model when nothing
        // in missingItems is FixableByPrepare (preventing a silent standard downgrade).
        Assert.True(report.CanPrepareTemplate);

        ImportTemplateReadinessSummary summary = ImportTemplateReadinessEvaluator.Summarize(
            snapshot,
            report,
            "path:D:\\PROJECTS\\NEWERMODEL.RVT");

        Assert.Equal(ImportTemplateReadinessStatus.NeedsAttention, summary.Status);
        Assert.False(summary.IsReady);
        Assert.False(summary.CanPrepareTemplate);
        Assert.Equal(0, summary.PrepareStepCount);

        ImportTemplateReadinessItem versionItem = Assert.Single(summary.MissingItems);
        Assert.Equal(ImportTemplateReadinessEvaluator.ItemStandardVersion, versionItem.Id);
        Assert.False(versionItem.FixableByPrepare);
    }
}
