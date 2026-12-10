using System.Runtime.CompilerServices;
using Wiaoj.Preconditions;
using Wiaoj.Primitives;

namespace Wiaoj.LoadBalancing.Internal;

internal static class SlowStartPrecaExtensions {
    extension(Preca) {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static void ThrowIfInvalidSlowStartWeight(Percentage weight, string paramName) {
            double fraction = weight.Value;
            Preca.ThrowIf(!double.IsFinite(fraction) || fraction <= 0 || fraction > 1, paramName,
                static name => new ArgumentOutOfRangeException(name, "The initial weight must be greater than 0% and no greater than 100%."));
        }
    }
}
