using System;
using RevitGeoSuite.FloorPlanExport.StarterKit;
using RevitGeoSuite.Shell;
using RevitGeoSuite.Shell.Commands;
using Xunit;

namespace RevitGeoSuite.Georeference.Tests;

public class RibbonAvailabilityAssemblyTests
{
    [Fact]
    public void ShellCommandWithShellAvailabilityIsAccepted()
    {
        App.ValidateAvailabilityAssembly(
            "SyncFromKanizuBootstrap",
            typeof(SyncFromKanizuBootstrapCommand),
            typeof(ShellZeroDocumentCommandAvailability));
    }

    [Fact]
    public void ButtonWithoutAvailabilityIsAccepted()
    {
        App.ValidateAvailabilityAssembly("GisStandard", typeof(GisStandardCommand), null);
    }

    [Fact]
    public void ShellCommandWithFloorPlanExportAvailabilityIsRejected()
    {
        Assert.Throws<InvalidOperationException>(() => App.ValidateAvailabilityAssembly(
            "SyncFromKanizuBootstrap",
            typeof(SyncFromKanizuBootstrapCommand),
            typeof(ZeroDocumentCommandAvailability)));
    }
}
