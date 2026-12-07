using RevitGeoSuite.FloorPlanExport.Core.Models;
using Xunit;

namespace RevitGeoSuite.FloorPlanExport.Core.Tests.Models;

public sealed class VerticalSpanFilterTests
{
    [Theory]
    [InlineData(0.0d, 4.0d, 0.0d, true)]   // Departing from L1
    [InlineData(0.0d, 4.0d, 4.0d, true)]   // Arriving at L2 (even if ViewDepth is 0)
    [InlineData(0.0d, 3.7d, 4.0d, true)]   // Arriving 0.3 m short of L2 (within 0.5 m tolerance)
    [InlineData(0.0d, 8.0d, 4.0d, true)]   // Passing through L2
    [InlineData(4.0d, 8.0d, 0.0d, false)]  // Floor above L1
    [InlineData(-8.0d, -3.0d, 0.0d, false)] // Floor below L1 (with 1 m balustrade)
    public void OverlapsLevel_FiltersByVerticalSpanWithoutViewDepth(
        double minZMeters,
        double maxZMeters,
        double levelElevationMeters,
        bool expected)
    {
        Assert.Equal(expected, VerticalSpanFilter.OverlapsLevel(minZMeters, maxZMeters, levelElevationMeters));
    }

    [Fact]
    public void ResolveEscalatorEffectiveMinZ_ClampsDeepMechanicalPitToBaseLevel()
    {
        // Escalator on L2 (4.0 m) has a 1.5 m pit reaching down to 2.5 m.
        double clamped = VerticalSpanFilter.ResolveEscalatorEffectiveMinZ(bboxMinZMeters: 2.5d, baseLevelElevationMeters: 4.0d);

        Assert.Equal(3.85d, clamped, 6);
        Assert.False(VerticalSpanFilter.OverlapsLevel(clamped, 8.0d, levelElevationMeters: 2.8d));
        Assert.True(VerticalSpanFilter.OverlapsLevel(clamped, 8.0d, levelElevationMeters: 4.0d));
    }

    [Theory]
    [InlineData(0.0d, 0.0d, 8.0d, 9.0d, true)]  // Express L1->L3 escalator on lower landing L1
    [InlineData(4.0d, 0.0d, 8.0d, 9.0d, false)] // Skipped intermediate level L2 -> suppress phantom unit
    [InlineData(8.0d, 0.0d, 8.0d, 9.0d, true)]  // Express L1->L3 escalator on upper landing L3
    [InlineData(4.0d, 0.0d, null, 9.0d, false)] // Skipped intermediate level L2 when top level unmatched
    [InlineData(8.0d, 0.0d, null, 9.0d, true)]  // Upper landing L3 when top level unmatched (1 m balustrade)
    public void IsEscalatorServedLevel_SuppressesSkippedIntermediateExpressLevels(
        double viewElevationMeters,
        double bottomElevationMeters,
        double? topElevationMeters,
        double geometryMaxZMeters,
        bool expected)
    {
        Assert.Equal(
            expected,
            VerticalSpanFilter.IsEscalatorServedLevel(
                viewElevationMeters,
                bottomElevationMeters,
                topElevationMeters,
                geometryMaxZMeters));
    }
}
