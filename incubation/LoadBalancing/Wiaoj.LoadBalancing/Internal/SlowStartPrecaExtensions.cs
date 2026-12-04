using System.Runtime.CompilerServices;
using Wiaoj.Preconditions;
using Wiaoj.Primitives;

namespace Wiaoj.LoadBalancing.Internal;

internal static class SlowStartPrecaExtensions {
    extension(Preca) {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static void ThrowIfInvalidSlowStartWeight(Percentage weight, string paramName) {
            double fraction = weight.Value;
            if(!double.IsFinite(fraction) || fraction <= 0 || fraction > 1)
                throw new ArgumentOutOfRangeException(paramName, "The initial weight must be greater than 0% and no greater than 100%.");
        }
    }
}
