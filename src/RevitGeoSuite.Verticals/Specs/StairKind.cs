namespace RevitGeoSuite.Verticals.Specs;

/// <summary>
/// Canonical stair topology classification aligned 1:1 with Kanizu vertical circulation kinds.
/// </summary>
public enum StairKind
{
    Straight = 0,
    L = 1,
    U = 2,
    T = 3,
    Assembly = 4,
    Irregular = 5,
}
