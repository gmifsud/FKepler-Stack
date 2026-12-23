namespace Kepler.Hessian;

/// <summary>The value encoding. The number is also the serial ID of the frame.</summary>
public enum HessianVersion : byte
{
    /// <summary>Java's default, and the format of registry nodes.</summary>
    Hessian1 = 0,

    Hessian2 = 1,
}
