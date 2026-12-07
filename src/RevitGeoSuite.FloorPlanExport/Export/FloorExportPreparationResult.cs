using System;
using System.Collections.Generic;
using RevitGeoSuite.Verticals.Handover;

namespace RevitGeoSuite.FloorPlanExport.Export;

public sealed class FloorExportPreparationResult
{
    public FloorExportPreparationResult(
        IReadOnlyList<PreparedViewExportData> views,
        IReadOnlyList<string> warnings,
        IReadOnlyList<VerticalHandoverStairInput>? handoverStairs = null,
        IReadOnlyList<VerticalHandoverEscalatorInput>? handoverEscalators = null,
        IReadOnlyList<VerticalHandoverShaftInput>? handoverShafts = null)
    {
        Views = views ?? throw new ArgumentNullException(nameof(views));
        Warnings = warnings ?? throw new ArgumentNullException(nameof(warnings));
        HandoverStairs = handoverStairs ?? Array.Empty<VerticalHandoverStairInput>();
        HandoverEscalators = handoverEscalators ?? Array.Empty<VerticalHandoverEscalatorInput>();
        HandoverShafts = handoverShafts ?? Array.Empty<VerticalHandoverShaftInput>();
    }

    public IReadOnlyList<PreparedViewExportData> Views { get; }

    public IReadOnlyList<string> Warnings { get; }

    public IReadOnlyList<VerticalHandoverStairInput> HandoverStairs { get; }

    public IReadOnlyList<VerticalHandoverEscalatorInput> HandoverEscalators { get; }

    public IReadOnlyList<VerticalHandoverShaftInput> HandoverShafts { get; }

    public bool HasVerticalHandoverElements =>
        HandoverStairs.Count > 0 || HandoverEscalators.Count > 0 || HandoverShafts.Count > 0;
}
