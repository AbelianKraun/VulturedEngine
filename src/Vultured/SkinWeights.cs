using System.Numerics;

namespace Vultured;

/// <summary>Four indices into the instance's joint palette and their corresponding weights.</summary>
public readonly record struct SkinWeights(ushort J0, ushort J1, ushort J2, ushort J3, Vector4 Weights)
{
    internal ushort Joint(int slot) => slot switch { 0 => J0, 1 => J1, 2 => J2, _ => J3 };
}
