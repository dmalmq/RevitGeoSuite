namespace RevitGeoSuite.Verticals.Geometry;

/// <summary>
/// Architectural climb-direction arrow detail geometry (shaft + two arrowhead barbs).
/// </summary>
public sealed class DirectionArrow2D
{
    public DirectionArrow2D(
        VerticalSegment2D shaft,
        VerticalSegment2D leftBarb,
        VerticalSegment2D rightBarb,
        VerticalPoint2D directionUnit)
    {
        Shaft = shaft;
        LeftBarb = leftBarb;
        RightBarb = rightBarb;
        DirectionUnit = directionUnit;
    }

    public VerticalSegment2D Shaft { get; }

    public VerticalSegment2D LeftBarb { get; }

    public VerticalSegment2D RightBarb { get; }

    public VerticalPoint2D DirectionUnit { get; }
}
