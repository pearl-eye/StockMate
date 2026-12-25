using System.Runtime.CompilerServices;
using Dalamud.Utility;
using Lumina.Text;
using Lumina.Text.ReadOnly;

namespace AddonToolkit.Internal.Extensions;

internal static class AtkSeStringBuilderExtension
{
    extension(SeStringBuilder)
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static RentedSeStringBuilder Rent(out SeStringBuilder builder)
        {
            var rented = new RentedSeStringBuilder();
            builder = rented.Builder;

            return rented;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static ReadOnlySeString Build(Action<SeStringBuilder> action)
        {
            using var rented = new RentedSeStringBuilder();
            action(rented.Builder);

            return rented.Builder.ToReadOnlySeString();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static ReadOnlySeString Build<TState>(TState state, Action<SeStringBuilder, TState> action)
        {
            using var rented = new RentedSeStringBuilder();
            action(rented.Builder, state);

            return rented.Builder.ToReadOnlySeString();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static TResult Use<TResult>(Func<SeStringBuilder, TResult> func)
        {
            using var rented = new RentedSeStringBuilder();

            return func(rented.Builder);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static TResult Use<TState, TResult>(TState state, Func<SeStringBuilder, TState, TResult> func)
        {
            using var rented = new RentedSeStringBuilder();

            return func(rented.Builder, state);
        }
    }
}
