using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace AddonToolkit.Internal.Extensions;

internal static class AtkCommonExtension
{
    internal static bool AreEqual<T>
    (
        this T? left,
        T?      right
    )
    {
        if (typeof(T).IsValueType)
        {
            if (left is null || right is null)
                return left is null && right is null;

            if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
                return EqualityComparer<T>.Default.Equals(left, right);

            var size       = Unsafe.SizeOf<T>();
            var leftBytes  = MemoryMarshal.CreateReadOnlySpan(ref Unsafe.As<T, byte>(ref left),  size);
            var rightBytes = MemoryMarshal.CreateReadOnlySpan(ref Unsafe.As<T, byte>(ref right), size);
            return leftBytes.SequenceEqual(rightBytes);
        }

        return ReferenceEquals(left, right);
    }
}
