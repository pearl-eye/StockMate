using System.Numerics;

namespace AddonToolkit.Internal.Extensions;

internal static class AtkNumericExtension
{
    extension<T>(ref T value) where T : unmanaged, IBinaryInteger<T>
    {
        internal bool ReadFlag(T mask) =>
            (value & mask) != T.Zero;

        internal void SetFlag(T mask) =>
            value |= mask;

        internal void ClearFlag(T mask) =>
            value &= ~mask;

        internal void UpdateFlag(T mask, bool enabled) =>
            value = enabled ?
                        value | mask :
                        value & ~mask;
    }
}
