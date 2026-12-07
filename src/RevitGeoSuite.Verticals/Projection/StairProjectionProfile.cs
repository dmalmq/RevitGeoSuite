namespace RevitGeoSuite.Verticals.Projection;

/// <summary>
/// Selects the plan-view slicing and overlap strategy for stair floor projections.
/// </summary>
public enum StairProjectionProfile
{
    /// <summary>
    /// Default MLIT/GSI/GDB &amp; Shapefile delivery parity profile: lower and upper floor projections
    /// include intermediate landings and overlap across the mid-height cut zone (default 1.80 m overlap
    /// with 0.60 m grid-snapped step/break lines).
    /// </summary>
    ReferenceGdb = 0,

    /// <summary>
    /// Opt-in BIM cut-plane handover profile: cuts cleanly at <see cref="StairProjectionOptions.CutHeightMeters"/>
    /// (default 1.20 m above floor level, riser-snapped to exact tread/riser boundary) with zero overlap
    /// between departing and arriving projections, emitting true BIM riser lines and angled break lines.
    /// </summary>
    CutPlane = 1,
}
