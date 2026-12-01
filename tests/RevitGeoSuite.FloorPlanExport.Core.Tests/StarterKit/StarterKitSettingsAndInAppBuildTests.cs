using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using RevitGeoSuite.FloorPlanExport.Core.StarterKit;
using Xunit;

namespace RevitGeoSuite.FloorPlanExport.Core.Tests.StarterKit;

public sealed class StarterKitSettingsAndInAppBuildTests
{
    [Fact]
    public void SettingsStore_PersistsRememberedTemplatePathPerRevitYearWithIsolation()
    {
        string tempRoot = CreateTempDirectory();
        try
        {
            StarterKitSettingsStore store = new(tempRoot);
            Assert.Equal(Path.Combine(tempRoot, StarterKitSettingsStore.SettingsFileName), store.SettingsFilePath);
            Assert.Null(store.GetRememberedTemplatePath("2024"));
            Assert.Null(store.GetRememberedTemplatePath("2027"));

            string path2024 = Path.Combine(tempRoot, "kit2024", "KanizuStationStarter.rte");
            string path2027 = Path.Combine(tempRoot, "kit2027", "KanizuStationStarter.rte");

            store.SaveRememberedTemplatePath("2024", path2024);
            Assert.Equal(path2024, store.GetRememberedTemplatePath("2024"));
            Assert.Null(store.GetRememberedTemplatePath("2027"));

            store.SaveRememberedTemplatePath("2027", path2027);
            Assert.Equal(path2024, store.GetRememberedTemplatePath("2024"));
            Assert.Equal(path2027, store.GetRememberedTemplatePath("2027"));

            // Updating 2024 preserves 2027 untouched.
            string updated2024 = Path.Combine(tempRoot, "kit2024-v2", "KanizuStationStarter.rte");
            store.SaveRememberedTemplatePath("2024", updated2024);

            StarterKitSettingsStore reloaded = new(tempRoot);
            Assert.Equal(updated2024, reloaded.GetRememberedTemplatePath("2024"));
            Assert.Equal(path2027, reloaded.GetRememberedTemplatePath("2027"));
            Assert.Equal(2, reloaded.LoadAllTemplatePaths().Count);
        }
        finally
        {
            TryDeleteDirectory(tempRoot);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("{ not valid json")]
    [InlineData("[]")]
    [InlineData("{\"schemaVersion\":1,\"templatePathsByRevitYear\":\"wrong-type\"}")]
    [InlineData("{\"schemaVersion\":1,\"templatePathsByRevitYear\":{\"2024\":123}}")]
    public void SettingsStore_RecoversGracefullyFromCorruptOrInvalidSettingsFiles(string corruptContent)
    {
        string tempRoot = CreateTempDirectory();
        try
        {
            StarterKitSettingsStore store = new(tempRoot);
            File.WriteAllText(store.SettingsFilePath, corruptContent, Encoding.UTF8);

            Assert.Null(store.GetRememberedTemplatePath("2024"));
            Assert.Empty(store.LoadAllTemplatePaths());

            string recoveredPath = Path.Combine(tempRoot, "recovered", "KanizuStationStarter.rte");
            store.SaveRememberedTemplatePath("2024", recoveredPath);

            Assert.Equal(recoveredPath, store.GetRememberedTemplatePath("2024"));
        }
        finally
        {
            TryDeleteDirectory(tempRoot);
        }
    }

    [Fact]
    public void SettingsStore_ResolvesDefaultOutputFolderAndExistingTemplatePathPriority()
    {
        string tempRoot = CreateTempDirectory();
        try
        {
            StarterKitSettingsStore store = new(tempRoot);

            string expectedOutputDir2024 = Path.Combine(tempRoot, "StarterKit", "v1.0.0", "Revit2024");
            string expectedOutputDir2027 = Path.Combine(tempRoot, "StarterKit", "v1.0.0", "Revit2027");
            Assert.Equal(expectedOutputDir2024, store.GetDefaultOutputDirectory("1.0.0", "2024"));
            Assert.Equal(expectedOutputDir2024, store.GetDefaultOutputDirectory("v1.0.0", "2024"));
            Assert.Equal(expectedOutputDir2027, StarterKitSettingsStore.GetDefaultOutputDirectory("1.0.0", "2027", tempRoot));

            string defaultRte2024 = store.GetDefaultTemplateFilePath("1.0.0", "2024", "KanizuStationStarter.rte");
            Assert.Equal(Path.Combine(expectedOutputDir2024, "KanizuStationStarter.rte"), defaultRte2024);

            // Neither remembered nor default exists -> returns null
            Assert.Null(store.ResolveExistingTemplatePath("2024", "1.0.0"));

            // Create default .rte on disk -> automatically resolved even with no settings file yet!
            Directory.CreateDirectory(expectedOutputDir2024);
            File.WriteAllText(defaultRte2024, "default-rte");
            Assert.Equal(defaultRte2024, store.ResolveExistingTemplatePath("2024", "1.0.0"));
            Assert.Null(store.ResolveExistingTemplatePath("2027", "1.0.0"));

            // Remembered custom .rte exists -> takes priority over default output path
            string customRte = Path.Combine(tempRoot, "custom", "KanizuStationStarter.rte");
            Directory.CreateDirectory(Path.GetDirectoryName(customRte)!);
            File.WriteAllText(customRte, "custom-rte");
            store.SaveRememberedTemplatePath("2024", customRte);
            Assert.Equal(customRte, store.ResolveExistingTemplatePath("2024", "1.0.0"));

            // If remembered custom .rte is deleted -> gracefully falls back to existing default output path
            File.Delete(customRte);
            Assert.Equal(defaultRte2024, store.ResolveExistingTemplatePath("2024", "1.0.0"));
        }
        finally
        {
            TryDeleteDirectory(tempRoot);
        }
    }

    [Fact]
    public void SettingsStore_ResolveDefaultInitializationModeMatchesDocumentAndTemplateState()
    {
        // Zero-document state ALWAYS defaults to CreateFromTemplate
        Assert.Equal(
            NewKanizuProjectInitializationMode.CreateFromTemplate,
            StarterKitSettingsStore.ResolveDefaultInitializationMode(hasEditableActiveDocument: false, resolvedTemplatePath: null));
        Assert.Equal(
            NewKanizuProjectInitializationMode.CreateFromTemplate,
            StarterKitSettingsStore.ResolveDefaultInitializationMode(hasEditableActiveDocument: false, resolvedTemplatePath: "KanizuStationStarter.rte"));

        // Active document + resolved existing .rte defaults to CreateFromTemplate
        Assert.Equal(
            NewKanizuProjectInitializationMode.CreateFromTemplate,
            StarterKitSettingsStore.ResolveDefaultInitializationMode(hasEditableActiveDocument: true, resolvedTemplatePath: "KanizuStationStarter.rte"));

        // Active document + no .rte preserves InitializeOpenDocument
        Assert.Equal(
            NewKanizuProjectInitializationMode.InitializeOpenDocument,
            StarterKitSettingsStore.ResolveDefaultInitializationMode(hasEditableActiveDocument: true, resolvedTemplatePath: null));
        Assert.Equal(
            NewKanizuProjectInitializationMode.InitializeOpenDocument,
            StarterKitSettingsStore.ResolveDefaultInitializationMode(hasEditableActiveDocument: true, resolvedTemplatePath: "   "));
    }

    [Fact]
    public void SettingsStore_ResolveInitialFieldDefaultsDoesNotLeakOpenDocumentIntoTemplateMode()
    {
        StaleIdentitySnapshot openWorksharedDoc = new()
        {
            DocumentTitle = "ExistingWorksharedStation",
            IsWorkshared = true,
        };

        // Creating a new project from a .rte template must NOT inherit an unrelated open doc's title or worksharing flag.
        (string templateStation, bool templateWorksharing) = StarterKitSettingsStore.ResolveInitialFieldDefaults(
            NewKanizuProjectInitializationMode.CreateFromTemplate,
            openWorksharedDoc);
        Assert.Equal(string.Empty, templateStation);
        Assert.False(templateWorksharing);

        // Initializing the open document preserves its title and worksharing state as defaults.
        (string openDocStation, bool openDocWorksharing) = StarterKitSettingsStore.ResolveInitialFieldDefaults(
            NewKanizuProjectInitializationMode.InitializeOpenDocument,
            openWorksharedDoc);
        Assert.Equal("ExistingWorksharedStation", openDocStation);
        Assert.True(openDocWorksharing);

        // Null snapshot always yields clean empty/false defaults.
        (string nullStation, bool nullWorksharing) = StarterKitSettingsStore.ResolveInitialFieldDefaults(
            NewKanizuProjectInitializationMode.InitializeOpenDocument,
            activeDocumentStaleSnapshot: null);
        Assert.Equal(string.Empty, nullStation);
        Assert.False(nullWorksharing);
    }

    [Fact]
    public void SeedTemplateResolver_ResolvesNestedEnJaLocaleFoldersAndRejectsImperialDirectories()
    {
        string tempRoot = CreateTempDirectory();
        try
        {
            string familyTemplatesRoot = Path.Combine(tempRoot, "Family Templates");
            string imperialDir = Path.Combine(familyTemplatesRoot, "English_I");
            string englishMetricDir = Path.Combine(familyTemplatesRoot, "English");
            string japaneseDir = Path.Combine(familyTemplatesRoot, "Japanese");
            Directory.CreateDirectory(imperialDir);
            Directory.CreateDirectory(englishMetricDir);
            Directory.CreateDirectory(japaneseDir);

            // Populate Imperial, English metric, and Japanese metric seeds
            File.WriteAllText(Path.Combine(imperialDir, "Door.rft"), "imperial-door");
            File.WriteAllText(Path.Combine(imperialDir, "Generic Model.rft"), "imperial-generic");

            string enDoor = Path.Combine(englishMetricDir, "Metric Door.rft");
            string enGeneric = Path.Combine(englishMetricDir, "Metric Generic Model.rft");
            File.WriteAllText(enDoor, "metric-door");
            File.WriteAllText(enGeneric, "metric-generic");

            string jaDoor = Path.Combine(japaneseDir, "ドア(メートル単位).rft");
            string jaGeneric = Path.Combine(japaneseDir, "一般モデル(メートル単位).rft");
            File.WriteAllText(jaDoor, "ja-door");
            File.WriteAllText(jaGeneric, "ja-generic");

            // Metric directory resolution respects EN vs JA preference and skips English_I
            string? resolvedEn = StarterKitSeedTemplateResolver.TryResolveMetricFamilyTemplatesDirectory(
                new[] { familyTemplatesRoot },
                preferJapanese: false);
            string? resolvedJa = StarterKitSeedTemplateResolver.TryResolveMetricFamilyTemplatesDirectory(
                new[] { familyTemplatesRoot },
                preferJapanese: true);

            Assert.Equal(Path.GetFullPath(englishMetricDir), resolvedEn);
            Assert.Equal(Path.GetFullPath(japaneseDir), resolvedJa);

            // Passing root Family Templates directly to ResolveSeedTemplatePath resolves nested metric seeds
            StarterKitSpec spec = StarterKitSpecLoaderTests.LoadShippedSpec();
            FamilyGeometrySpec doorSpec = Assert.Single(spec.Families, f => f.Id == "KNZ_OPEN_DoorSwing");
            Assert.Equal(
                Path.GetFullPath(enDoor),
                StarterKitSeedTemplateResolver.ResolveSeedTemplatePath(doorSpec, familyTemplatesRoot, preferJapanese: false));
            Assert.Equal(
                Path.GetFullPath(jaDoor),
                StarterKitSeedTemplateResolver.ResolveSeedTemplatePath(doorSpec, familyTemplatesRoot, preferJapanese: true));

            // Imperial-only directory (and nested subdirectories under English_I / US Imperial) are strictly rejected
            string nestedImperialDir = Path.Combine(imperialDir, "Doors");
            Directory.CreateDirectory(nestedImperialDir);
            File.WriteAllText(Path.Combine(nestedImperialDir, "Door.rft"), "nested-imperial-door");
            File.WriteAllText(Path.Combine(nestedImperialDir, "Generic Model.rft"), "nested-imperial-generic");

            string? imperialOnly = StarterKitSeedTemplateResolver.TryResolveMetricFamilyTemplatesDirectory(
                new[] { imperialDir, nestedImperialDir },
                preferJapanese: false);
            Assert.Null(imperialOnly);
        }
        finally
        {
            TryDeleteDirectory(tempRoot);
        }
    }

    [Theory]
    [InlineData("English", "Default-Multi-Discipline_Metric.rte", false)]
    [InlineData("English", "Default_M_ENU.rte", false)]
    [InlineData("Japanese", "Default_M_JPN.rte", true)]
    public void ProjectTemplateAndInAppResolvers_SupportStockRevit2024PlusAnd2027MultiDisciplineMetricDefaults(
        string localeFolder,
        string projectTemplateFileName,
        bool preferJapanese)
    {
        string tempRoot = CreateTempDirectory();
        try
        {
            string programData = Path.Combine(tempRoot, "ProgramData");
            string famDir = Path.Combine(programData, "Autodesk", "RVT 2027", "Family Templates", localeFolder);
            string projDir = Path.Combine(programData, "Autodesk", "RVT 2027", "Templates", localeFolder);
            Directory.CreateDirectory(famDir);
            Directory.CreateDirectory(projDir);

            if (preferJapanese)
            {
                File.WriteAllText(Path.Combine(famDir, "ドア(メートル単位).rft"), "ja-door");
                File.WriteAllText(Path.Combine(famDir, "一般モデル(メートル単位).rft"), "ja-generic");
            }
            else
            {
                File.WriteAllText(Path.Combine(famDir, "Metric Door.rft"), "en-door");
                File.WriteAllText(Path.Combine(famDir, "Metric Generic Model.rft"), "en-generic");
            }

            string expectedProjectSeed = Path.Combine(projDir, projectTemplateFileName);
            File.WriteAllText(expectedProjectSeed, "metric-seed");

            // Direct StarterKitProjectTemplateResolver verification
            string resolvedDirect = StarterKitProjectTemplateResolver.ResolveProjectTemplatePath(
                Path.Combine(programData, "Autodesk", "RVT 2027", "Templates"),
                explicitSeedTemplatePath: null,
                preferJapanese: preferJapanese);
            Assert.Equal(Path.GetFullPath(expectedProjectSeed), resolvedDirect);

            if (string.Equals(projectTemplateFileName, "Default_M_JPN.rte", StringComparison.Ordinal))
            {
                Assert.True(StarterKitProjectTemplateResolver.IsJapaneseProjectTemplateFileName(projectTemplateFileName));
            }

            // Full in-app build config verification
            StarterKitBuildConfig config = StarterKitInAppBuildConfigResolver.Resolve(new StarterKitInAppBuildInputs
            {
                RevitYear = "2027",
                OutputDirectory = Path.Combine(tempRoot, "out"),
                ProgramDataDirectory = programData,
                PreferJapaneseSeedTemplates = preferJapanese,
            });
            Assert.Equal(Path.GetFullPath(expectedProjectSeed), config.ProjectSeedTemplatePath);
            Assert.Equal(Path.GetFullPath(famDir), config.FamilySeedTemplatesDirectory);
        }
        finally
        {
            TryDeleteDirectory(tempRoot);
        }
    }

    [Fact]
    public void InAppBuildConfigResolver_FallbackAcceptsUnderscoreMAndRejectsUnderscoreIOrNestedImperial()
    {
        string tempRoot = CreateTempDirectory();
        try
        {
            string famDir = Path.Combine(tempRoot, "Family Templates", "English");
            string nestedImperialFamDir = Path.Combine(tempRoot, "Family Templates", "English_I", "Doors");
            Directory.CreateDirectory(famDir);
            Directory.CreateDirectory(nestedImperialFamDir);
            File.WriteAllText(Path.Combine(famDir, "Metric Door.rft"), "door");
            File.WriteAllText(Path.Combine(famDir, "Metric Generic Model.rft"), "generic");
            File.WriteAllText(Path.Combine(nestedImperialFamDir, "Door.rft"), "imp-door");
            File.WriteAllText(Path.Combine(nestedImperialFamDir, "Generic Model.rft"), "imp-generic");

            string customTemplatesDir = Path.Combine(tempRoot, "CustomTemplates");
            Directory.CreateDirectory(customTemplatesDir);
            string customMetricRte = Path.Combine(customTemplatesDir, "Studio_M_ENU.rte");
            string customImperialRte = Path.Combine(customTemplatesDir, "Default_I_ENU.rte");
            File.WriteAllText(customMetricRte, "metric");
            File.WriteAllText(customImperialRte, "imperial");

            // Accepts custom _M_ default template and recovers metric families from nested English_I/Doors
            StarterKitBuildConfig okConfig = StarterKitInAppBuildConfigResolver.Resolve(new StarterKitInAppBuildInputs
            {
                RevitYear = "2027",
                OutputDirectory = Path.Combine(tempRoot, "out"),
                RevitFamilyTemplatePath = nestedImperialFamDir,
                RevitDefaultProjectTemplatePath = customMetricRte,
                ProgramDataDirectory = Path.Combine(tempRoot, "MissingProgramData"),
            });
            Assert.Equal(Path.GetFullPath(famDir), okConfig.FamilySeedTemplatesDirectory);
            Assert.Equal(Path.GetFullPath(customMetricRte), okConfig.ProjectSeedTemplatePath);

            // Strictly rejects _I_ imperial default template
            Assert.Throws<FileNotFoundException>(() => StarterKitInAppBuildConfigResolver.Resolve(new StarterKitInAppBuildInputs
            {
                RevitYear = "2027",
                OutputDirectory = Path.Combine(tempRoot, "out"),
                RevitFamilyTemplatePath = famDir,
                RevitDefaultProjectTemplatePath = customImperialRte,
                ProgramDataDirectory = Path.Combine(tempRoot, "MissingProgramData"),
            }));
        }
        finally
        {
            TryDeleteDirectory(tempRoot);
        }
    }

    [Fact]
    public void InAppBuildConfigResolver_ResolvesEmbeddedEnAndJaConfigsAndRecoversFromImperialDefaults()
    {
        string tempRoot = CreateTempDirectory();
        try
        {
            // Confirm embedded Starter Kit spec loads cleanly with zero repo path
            StarterKitLoadResult embedded = StarterKitSpecLoader.LoadEmbedded();
            Assert.True(embedded.IsValid);
            Assert.NotNull(embedded.Spec);

            // Simulate standard Autodesk Revit 2024 (EN) + Revit 2027 (JA) ProgramData trees
            string programData = Path.Combine(tempRoot, "ProgramData");

            string famRoot2024 = Path.Combine(programData, "Autodesk", "RVT 2024", "Family Templates");
            string famEn2024 = Path.Combine(famRoot2024, "English");
            string famImperial2024 = Path.Combine(famRoot2024, "English_I");
            Directory.CreateDirectory(famEn2024);
            Directory.CreateDirectory(famImperial2024);
            File.WriteAllText(Path.Combine(famImperial2024, "Door.rft"), "imp");
            File.WriteAllText(Path.Combine(famImperial2024, "Generic Model.rft"), "imp");
            File.WriteAllText(Path.Combine(famEn2024, "Metric Door.rft"), "metric");
            File.WriteAllText(Path.Combine(famEn2024, "Metric Generic Model.rft"), "metric");

            string projRoot2024 = Path.Combine(programData, "Autodesk", "RVT 2024", "Templates");
            string projImperial2024 = Path.Combine(projRoot2024, "English_I");
            string projMetric2024 = Path.Combine(projRoot2024, "US Metric");
            Directory.CreateDirectory(projImperial2024);
            Directory.CreateDirectory(projMetric2024);
            string imperialProjFile = Path.Combine(projImperial2024, "Default.rte");
            string metricProjFile2024 = Path.Combine(projMetric2024, "DefaultMetric.rte");
            File.WriteAllText(imperialProjFile, "imp-proj");
            File.WriteAllText(metricProjFile2024, "metric-proj");

            string out2024 = Path.Combine(tempRoot, "out", "Revit2024");

            // Even if Revit's own defaults point to Imperial English_I, resolver recovers metric siblings!
            StarterKitBuildConfig config2024 = StarterKitInAppBuildConfigResolver.Resolve(new StarterKitInAppBuildInputs
            {
                RevitYear = "2024",
                OutputDirectory = out2024,
                RevitFamilyTemplatePath = famImperial2024,
                RevitDefaultProjectTemplatePath = imperialProjFile,
                ProgramDataDirectory = programData,
                PreferJapaneseSeedTemplates = false,
            });

            Assert.Equal("2024", config2024.RevitYear);
            Assert.Equal(string.Empty, config2024.StarterKitSpecDirectory);
            Assert.Null(config2024.StandardsDirectory);
            Assert.Null(config2024.SharedParametersFilePath);
            Assert.Equal(Path.GetFullPath(famEn2024), config2024.FamilySeedTemplatesDirectory);
            Assert.Equal(Path.GetFullPath(metricProjFile2024), config2024.ProjectSeedTemplatePath);
            Assert.Equal(Path.GetFullPath(out2024), config2024.OutputDirectory);
            Assert.True(config2024.IncludeOptionalFamilies);
            Assert.True(config2024.OverwriteExisting);
            Assert.False(config2024.PreferJapaneseSeedTemplates);

            // Japanese Revit 2027 install tree
            string famJa2027 = Path.Combine(programData, "Autodesk", "RVT 2027", "Family Templates", "Japanese");
            string projJa2027 = Path.Combine(programData, "Autodesk", "RVT 2027", "Templates", "Japan");
            Directory.CreateDirectory(famJa2027);
            Directory.CreateDirectory(projJa2027);
            File.WriteAllText(Path.Combine(famJa2027, "ドア(メートル単位).rft"), "ja-door");
            File.WriteAllText(Path.Combine(famJa2027, "一般モデル(メートル単位).rft"), "ja-generic");
            string jaProjFile2027 = Path.Combine(projJa2027, "意匠(メートル単位).rte");
            File.WriteAllText(jaProjFile2027, "ja-proj");

            string out2027 = Path.Combine(tempRoot, "out", "Revit2027");
            StarterKitBuildConfig config2027 = StarterKitInAppBuildConfigResolver.Resolve(new StarterKitInAppBuildInputs
            {
                RevitYear = "2027.4",
                OutputDirectory = out2027,
                ProgramDataDirectory = programData,
                PreferJapaneseSeedTemplates = true,
            });

            Assert.Equal("2027", config2027.RevitYear);
            Assert.Equal(string.Empty, config2027.StarterKitSpecDirectory);
            Assert.Null(config2027.StandardsDirectory);
            Assert.Null(config2027.SharedParametersFilePath);
            Assert.Equal(Path.GetFullPath(famJa2027), config2027.FamilySeedTemplatesDirectory);
            Assert.Equal(Path.GetFullPath(jaProjFile2027), config2027.ProjectSeedTemplatePath);
            Assert.True(config2027.PreferJapaneseSeedTemplates);

            // JA-only install still resolves even when PreferJapaneseSeedTemplates is false (English UI on JA Revit)
            StarterKitBuildConfig config2027EnUi = StarterKitInAppBuildConfigResolver.Resolve(new StarterKitInAppBuildInputs
            {
                RevitYear = "2027",
                OutputDirectory = out2027,
                ProgramDataDirectory = programData,
                PreferJapaneseSeedTemplates = false,
            });
            Assert.Equal(Path.GetFullPath(famJa2027), config2027EnUi.FamilySeedTemplatesDirectory);
            Assert.Equal(Path.GetFullPath(jaProjFile2027), config2027EnUi.ProjectSeedTemplatePath);

            // Missing templates fail with clear exceptions
            string emptyProgramData = Path.Combine(tempRoot, "EmptyProgramData");
            Directory.CreateDirectory(emptyProgramData);
            Assert.Throws<DirectoryNotFoundException>(() => StarterKitInAppBuildConfigResolver.Resolve(new StarterKitInAppBuildInputs
            {
                RevitYear = "2024",
                OutputDirectory = out2024,
                ProgramDataDirectory = emptyProgramData,
            }));
        }
        finally
        {
            TryDeleteDirectory(tempRoot);
        }
    }

    [Fact]
    public void InAppBuildConfigResolver_ResolvesSiblingTemplatesFromCustomRevitInstallRoot()
    {
        string tempRoot = CreateTempDirectory();
        try
        {
            string customRvt = Path.Combine(tempRoot, "CustomContent", "RVT 2024");
            string customFam = Path.Combine(customRvt, "Family Templates", "US Metric");
            string customProj = Path.Combine(customRvt, "Templates", "US Metric");
            Directory.CreateDirectory(customFam);
            Directory.CreateDirectory(customProj);
            File.WriteAllText(Path.Combine(customFam, "Metric Door.rft"), "door");
            File.WriteAllText(Path.Combine(customFam, "Metric Generic Model.rft"), "generic");
            string customProjRte = Path.Combine(customProj, "DefaultMetric.rte");
            File.WriteAllText(customProjRte, "proj");

            StarterKitBuildConfig config = StarterKitInAppBuildConfigResolver.Resolve(new StarterKitInAppBuildInputs
            {
                RevitYear = "2024",
                OutputDirectory = Path.Combine(tempRoot, "out"),
                RevitFamilyTemplatePath = customFam,
                ProgramDataDirectory = Path.Combine(tempRoot, "MissingProgramData"),
            });

            Assert.Equal(Path.GetFullPath(customFam), config.FamilySeedTemplatesDirectory);
            Assert.Equal(Path.GetFullPath(customProjRte), config.ProjectSeedTemplatePath);
        }
        finally
        {
            TryDeleteDirectory(tempRoot);
        }
    }

    [Theory]
    [InlineData("2024", "2024", "2024")]
    [InlineData("2027", "2024", "2027")]
    [InlineData("2027.4.0", "2024", "2027")]
    [InlineData("Revit 2024", "2027", "2024")]
    [InlineData("", "2027", "2027")]
    [InlineData(null, "2024", "2024")]
    public void InAppBuildConfigResolver_NormalizesRevitYearCleanly(string? raw, string fallback, string expected)
    {
        Assert.Equal(expected, StarterKitInAppBuildConfigResolver.NormalizeRevitYear(raw, fallback));
    }

    [Fact]
    public void GenerateStarterKitStringsAndResultDto_ProvideBilingualCopyAndCleanDefaults()
    {
        Assert.Equal("Generate Starter Kit…", NewKanizuProjectStrings.GenerateStarterKitButtonLabel(NewKanizuProjectLanguage.English));
        Assert.Equal("スターターキット生成…", NewKanizuProjectStrings.GenerateStarterKitButtonLabel(NewKanizuProjectLanguage.Japanese));

        Assert.Contains("KanizuStationStarter.rte", NewKanizuProjectStrings.GenerateStarterKitButtonTooltip(NewKanizuProjectLanguage.English), StringComparison.Ordinal);
        Assert.Contains("KanizuStationStarter.rte", NewKanizuProjectStrings.GenerateStarterKitButtonTooltip(NewKanizuProjectLanguage.Japanese), StringComparison.Ordinal);

        Assert.NotEqual(
            NewKanizuProjectStrings.GenerateStarterKitFolderPrompt(NewKanizuProjectLanguage.English),
            NewKanizuProjectStrings.GenerateStarterKitFolderPrompt(NewKanizuProjectLanguage.Japanese));
        Assert.NotEqual(
            NewKanizuProjectStrings.GenerateStarterKitInProgressNote(NewKanizuProjectLanguage.English),
            NewKanizuProjectStrings.GenerateStarterKitInProgressNote(NewKanizuProjectLanguage.Japanese));

        string generatedEn = NewKanizuProjectStrings.FormatStarterKitGeneratedNote(NewKanizuProjectLanguage.English, "KanizuStationStarter.rte", 16);
        string generatedJa = NewKanizuProjectStrings.FormatStarterKitGeneratedNote(NewKanizuProjectLanguage.Japanese, "KanizuStationStarter.rte", 16);
        Assert.Contains("KanizuStationStarter.rte", generatedEn, StringComparison.Ordinal);
        Assert.Contains("16", generatedEn, StringComparison.Ordinal);
        Assert.Contains("KNZ_*", generatedEn, StringComparison.Ordinal);
        Assert.Contains("KanizuStationStarter.rte", generatedJa, StringComparison.Ordinal);
        Assert.Contains("16", generatedJa, StringComparison.Ordinal);
        Assert.Contains("KNZ_*", generatedJa, StringComparison.Ordinal);

        string verifyErrEn = NewKanizuProjectStrings.FormatStarterKitVerificationFailedError(NewKanizuProjectLanguage.English, 2, 1, "build-report.json");
        string verifyErrJa = NewKanizuProjectStrings.FormatStarterKitVerificationFailedError(NewKanizuProjectLanguage.Japanese, 2, 1, "build-report.json");
        Assert.Contains("2", verifyErrEn, StringComparison.Ordinal);
        Assert.Contains("1", verifyErrEn, StringComparison.Ordinal);
        Assert.Contains("build-report.json", verifyErrEn, StringComparison.Ordinal);
        Assert.Contains("2", verifyErrJa, StringComparison.Ordinal);
        Assert.Contains("1", verifyErrJa, StringComparison.Ordinal);
        Assert.Contains("build-report.json", verifyErrJa, StringComparison.Ordinal);

        string failErrEn = NewKanizuProjectStrings.FormatStarterKitGenerationFailedError(NewKanizuProjectLanguage.English, "Missing seed");
        string failErrJa = NewKanizuProjectStrings.FormatStarterKitGenerationFailedError(NewKanizuProjectLanguage.Japanese, "シード未検出");
        Assert.Contains("Missing seed", failErrEn, StringComparison.Ordinal);
        Assert.Contains("シード未検出", failErrJa, StringComparison.Ordinal);

        StarterKitGenerationResult ok = StarterKitGenerationResult.Success("/tmp/out/KanizuStationStarter.rte", 16, "/tmp/out");
        Assert.True(ok.Succeeded);
        Assert.Equal("KanizuStationStarter.rte", ok.TemplateFileName);
        Assert.Equal(16, ok.FamilyCount);
        Assert.Null(ok.ErrorMessage);

        StarterKitGenerationResult fail = StarterKitGenerationResult.Failure("Something went wrong");
        Assert.False(fail.Succeeded);
        Assert.Null(fail.TemplatePath);
        Assert.Equal("Something went wrong", fail.ErrorMessage);
    }

    private static string CreateTempDirectory()
    {
        string path = Path.Combine(Path.GetTempPath(), "kanizu-sk-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception)
        {
            // Best-effort temp cleanup.
        }
    }
}
