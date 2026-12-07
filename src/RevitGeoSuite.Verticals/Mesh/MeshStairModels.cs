using System;
using System.Collections.Generic;
using System.Globalization;
using RevitGeoSuite.Verticals.Diagnostics;
using RevitGeoSuite.Verticals.Geometry;
using RevitGeoSuite.Verticals.Specs;

namespace RevitGeoSuite.Verticals.Mesh;

/// <summary>
/// Immutable 3D point/vector in right-handed metric coordinates (meters, Z up).
/// </summary>
public readonly struct VerticalPoint3D : IEquatable<VerticalPoint3D>
{
    public VerticalPoint3D(double x, double y, double z)
    {
        X = x;
        Y = y;
        Z = z;
    }

    public double X { get; }

    public double Y { get; }

    public double Z { get; }

    public bool IsFinite =>
        !double.IsNaN(X) && !double.IsInfinity(X) &&
        !double.IsNaN(Y) && !double.IsInfinity(Y) &&
        !double.IsNaN(Z) && !double.IsInfinity(Z);

    public double Length => Math.Sqrt((X * X) + (Y * Y) + (Z * Z));

    public VerticalPoint2D XY => new VerticalPoint2D(X, Y);

    public VerticalPoint3D Normalized()
    {
        double len = Length;
        return len <= 1e-12d ? default : new VerticalPoint3D(X / len, Y / len, Z / len);
    }

    public static VerticalPoint3D Cross(VerticalPoint3D a, VerticalPoint3D b)
    {
        return new VerticalPoint3D(
            (a.Y * b.Z) - (a.Z * b.Y),
            (a.Z * b.X) - (a.X * b.Z),
            (a.X * b.Y) - (a.Y * b.X));
    }

    public static double Dot(VerticalPoint3D a, VerticalPoint3D b) => (a.X * b.X) + (a.Y * b.Y) + (a.Z * b.Z);

    public static VerticalPoint3D operator +(VerticalPoint3D a, VerticalPoint3D b) => new VerticalPoint3D(a.X + b.X, a.Y + b.Y, a.Z + b.Z);

    public static VerticalPoint3D operator -(VerticalPoint3D a, VerticalPoint3D b) => new VerticalPoint3D(a.X - b.X, a.Y - b.Y, a.Z - b.Z);

    public static VerticalPoint3D operator *(VerticalPoint3D a, double s) => new VerticalPoint3D(a.X * s, a.Y * s, a.Z * s);

    public bool Equals(VerticalPoint3D other) => X.Equals(other.X) && Y.Equals(other.Y) && Z.Equals(other.Z);

    public override bool Equals(object? obj) => obj is VerticalPoint3D other && Equals(other);

    public override int GetHashCode()
    {
        unchecked
        {
            int hash = 17;
            hash = (hash * 31) + X.GetHashCode();
            hash = (hash * 31) + Y.GetHashCode();
            hash = (hash * 31) + Z.GetHashCode();
            return hash;
        }
    }

    public override string ToString() =>
        string.Format(CultureInfo.InvariantCulture, "({0:F4}, {1:F4}, {2:F4})", X, Y, Z);
}

/// <summary>
/// A single 3D triangle in right-handed metric plan coordinates + elevation Z (meters).
/// </summary>
public readonly struct MeshTriangle3D
{
    public MeshTriangle3D(VerticalPoint3D a, VerticalPoint3D b, VerticalPoint3D c)
    {
        A = a;
        B = b;
        C = c;
    }

    public VerticalPoint3D A { get; }

    public VerticalPoint3D B { get; }

    public VerticalPoint3D C { get; }

    public bool IsFinite => A.IsFinite && B.IsFinite && C.IsFinite;

    public VerticalPoint3D Centroid => new VerticalPoint3D(
        (A.X + B.X + C.X) / 3d,
        (A.Y + B.Y + C.Y) / 3d,
        (A.Z + B.Z + C.Z) / 3d);

    public double MinZ => Math.Min(A.Z, Math.Min(B.Z, C.Z));

    public double MaxZ => Math.Max(A.Z, Math.Max(B.Z, C.Z));

    public double ZSpan => MaxZ - MinZ;

    /// <summary>Outward unit normal computed from <c>(B - A) x (C - A)</c>.</summary>
    public VerticalPoint3D Normal => VerticalPoint3D.Cross(B - A, C - A).Normalized();

    /// <summary>3D surface area in square meters.</summary>
    public double Area3D => 0.5d * VerticalPoint3D.Cross(B - A, C - A).Length;

    /// <summary>Projected 2D XY area in square meters.</summary>
    public double AreaXY => 0.5d * Math.Abs(((B.X - A.X) * (C.Y - A.Y)) - ((B.Y - A.Y) * (C.X - A.X)));

    public bool IsWalkable(double minNormalZ = MeshStairAnalysisOptions.DefaultMinWalkableNormalZ)
    {
        return IsFinite && Area3D > 1e-6d && Normal.Z > minNormalZ;
    }

    /// <summary>
    /// Creates a <see cref="MeshTriangle3D"/> from mapped vertices, swapping <c>(b, c)</c> when
    /// <paramref name="flipWinding"/> is true to preserve outward normal orientation under mirrored transforms.
    /// </summary>
    public static MeshTriangle3D FromMappedVertices(
        VerticalPoint3D a,
        VerticalPoint3D b,
        VerticalPoint3D c,
        bool flipWinding)
    {
        return flipWinding ? new MeshTriangle3D(a, c, b) : new MeshTriangle3D(a, b, c);
    }

    /// <summary>
    /// Returns true when the 3x3 basis mapping <c>(0, BasisX, BasisY, BasisZ) -&gt; (origin, imageX, imageY, imageZ)</c>
    /// has a negative orientation determinant (i.e., a mirrored/reflected transform that flips triangle winding).
    /// </summary>
    public static bool IsOrientationReflected(
        VerticalPoint3D origin,
        VerticalPoint3D imageX,
        VerticalPoint3D imageY,
        VerticalPoint3D imageZ)
    {
        VerticalPoint3D ux = imageX - origin;
        VerticalPoint3D uy = imageY - origin;
        VerticalPoint3D uz = imageZ - origin;
        double det = VerticalPoint3D.Dot(VerticalPoint3D.Cross(ux, uy), uz);
        return det < -1e-12d;
    }
}

/// <summary>
/// Reference building level elevation used to snap reconstructed mesh stair endpoints to canonical levels.
/// </summary>
public readonly struct KnownLevelElevation
{
    public KnownLevelElevation(string levelId, double elevationMeters)
    {
        LevelId = string.IsNullOrWhiteSpace(levelId)
            ? throw new ArgumentException("LevelId is required.", nameof(levelId))
            : levelId.Trim();
        ElevationMeters = elevationMeters;
    }

    public string LevelId { get; }

    public double ElevationMeters { get; }
}

/// <summary>
/// Tunable parameters for <see cref="MeshStairAnalyzer"/>.
/// </summary>
public sealed class MeshStairAnalysisOptions
{
    public const double DefaultMinWalkableNormalZ = 0.70d;
    public const double DefaultMinTriangleAreaSquareMeters = 1e-4d;
    public const double DefaultZClusterToleranceMeters = 0.04d;
    public const double DefaultMinLandingAreaRatio = 1.80d;
    public const double DefaultMinLandingMinorExtentMeters = 0.65d;
    public const double DefaultMaxRiserStepMeters = 0.45d;
    public const double DefaultTurnSplitAngleDegrees = 35.0d;
    public const double DefaultMinStairRiseMeters = 0.30d;
    public const double DefaultLevelSnapToleranceMeters = 0.35d;
    public const int DefaultMaxTriangleCount = 25_000;

    public double MinWalkableNormalZ { get; set; } = DefaultMinWalkableNormalZ;

    public double MinTriangleAreaSquareMeters { get; set; } = DefaultMinTriangleAreaSquareMeters;

    public double ZClusterToleranceMeters { get; set; } = DefaultZClusterToleranceMeters;

    public double MinLandingAreaRatio { get; set; } = DefaultMinLandingAreaRatio;

    public double MinLandingMinorExtentMeters { get; set; } = DefaultMinLandingMinorExtentMeters;

    public double MaxRiserStepMeters { get; set; } = DefaultMaxRiserStepMeters;

    public double TurnSplitAngleDegrees { get; set; } = DefaultTurnSplitAngleDegrees;

    public double MinStairRiseMeters { get; set; } = DefaultMinStairRiseMeters;

    public double LevelSnapToleranceMeters { get; set; } = DefaultLevelSnapToleranceMeters;

    /// <summary>Maximum triangle budget accepted for mesh analysis before emitting a diagnostic bailout.</summary>
    public int MaxTriangleCount { get; set; } = DefaultMaxTriangleCount;

    public static MeshStairAnalysisOptions Default => new MeshStairAnalysisOptions();

    public MeshStairAnalysisOptions GetEffective()
    {
        return new MeshStairAnalysisOptions
        {
            MinWalkableNormalZ = Math.Max(0.1d, Math.Min(0.999d, MinWalkableNormalZ)),
            MinTriangleAreaSquareMeters = Math.Max(1e-7d, MinTriangleAreaSquareMeters),
            ZClusterToleranceMeters = Math.Max(0.005d, ZClusterToleranceMeters),
            MinLandingAreaRatio = Math.Max(1.2d, MinLandingAreaRatio),
            MinLandingMinorExtentMeters = Math.Max(0.30d, MinLandingMinorExtentMeters),
            MaxRiserStepMeters = Math.Max(0.15d, MaxRiserStepMeters),
            TurnSplitAngleDegrees = Math.Max(10d, Math.Min(150d, TurnSplitAngleDegrees)),
            MinStairRiseMeters = Math.Max(0.05d, MinStairRiseMeters),
            LevelSnapToleranceMeters = Math.Max(0.05d, LevelSnapToleranceMeters),
            MaxTriangleCount = MaxTriangleCount >= 100 ? MaxTriangleCount : DefaultMaxTriangleCount,
        };
    }
}

/// <summary>
/// Output of <see cref="MeshStairAnalyzer.Analyze"/> containing a reconstructed <see cref="StairSpec"/>
/// (when successful) and structured diagnostics.
/// </summary>
public sealed class MeshStairAnalysisResult
{
    public MeshStairAnalysisResult(
        StairSpec? spec,
        IReadOnlyList<VerticalDiagnostic> diagnostics,
        int totalTriangleCount,
        int walkableTriangleCount,
        int extractedTreadCount,
        int extractedLandingCount)
    {
        Spec = spec;
        Diagnostics = diagnostics ?? Array.Empty<VerticalDiagnostic>();
        TotalTriangleCount = totalTriangleCount;
        WalkableTriangleCount = walkableTriangleCount;
        ExtractedTreadCount = extractedTreadCount;
        ExtractedLandingCount = extractedLandingCount;
    }

    public bool Success => Spec != null;

    public StairSpec? Spec { get; }

    public IReadOnlyList<VerticalDiagnostic> Diagnostics { get; }

    public int TotalTriangleCount { get; }

    public int WalkableTriangleCount { get; }

    public int ExtractedTreadCount { get; }

    public int ExtractedLandingCount { get; }
}
