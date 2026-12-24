using System.Numerics;

namespace EtheirysExporter;

/// <summary>Where a triangle came from; used to label the surface mask.</summary>
internal enum SurfaceKind : byte
{
    Void = 0,
    Terrain = 1,
    Structure = 2,
    Water = 3,
    /// <summary>Terrain rebuilt from collision (tr*.pcb) where no .tera plate covers the cell.</summary>
    TerrainCollision = 4,
}

internal readonly record struct Tri(Vector3 A, Vector3 B, Vector3 C, SurfaceKind Kind, MaterialClass Material = MaterialClass.Empty)
{
    public Tri Transform(Matrix4x4 m, SurfaceKind? kind = null, MaterialClass? material = null) =>
        new(Vector3.Transform(A, m), Vector3.Transform(B, m), Vector3.Transform(C, m), kind ?? Kind, material ?? Material);

    public Vector3 Min => Vector3.Min(A, Vector3.Min(B, C));
    public Vector3 Max => Vector3.Max(A, Vector3.Max(B, C));
}

internal static class Transforms
{
    /// <summary>
    /// FFXIV layout transform convention (as used by SaintCoinach's territory viewer):
    /// Scale * RotX * RotY * RotZ * Translation, row-vector convention (matches System.Numerics).
    /// </summary>
    public static Matrix4x4 Compose(Vector3 translation, Vector3 rotation, Vector3 scale) =>
        Matrix4x4.CreateScale(scale)
        * Matrix4x4.CreateRotationX(rotation.X)
        * Matrix4x4.CreateRotationY(rotation.Y)
        * Matrix4x4.CreateRotationZ(rotation.Z)
        * Matrix4x4.CreateTranslation(translation);

    public static Vector3 ToVec(Lumina.Data.Parsing.Common.Vector3 v) => new(v.X, v.Y, v.Z);
    public static Vector3 ToVec(Lumina.Data.Parsing.Common.Transformation t) => ToVec(t.Translation);
}
