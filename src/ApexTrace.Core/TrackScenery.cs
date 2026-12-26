namespace ApexTrace.Core;

/// <summary>Read-only triangles in the LMU world frame (X, vertical Y, Z).
/// Never consulted by the lap clock, corner detector or telemetry export.</summary>
public sealed record TrackScenery(Vector3D[] Vertices, TrackScenePart[] Parts, bool ContainsTerrain)
{
    public int TriangleCount => Parts.Sum(part => part.Indices.Length / 3);
}

public sealed record TrackScenePart(string Name, int[] Indices);
