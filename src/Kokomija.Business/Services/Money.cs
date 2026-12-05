namespace Kokomija.Services
{
    /// <summary>
    /// Conversions between złoty amounts and Stripe's minor units (grosze).
    /// </summary>
    public static class Money
    {
        /// <summary>
        /// Złoty → grosze, rounded half away from zero. A plain <c>(long)(amount * 100)</c> truncates, so computed
        /// amounts such as 59.70 × 0.95 = 56.715 lost a grosz (5671 instead of 5672).
        /// </summary>
        public static long ToMinorUnits(decimal amount) =>
            (long)Math.Round(amount * 100m, MidpointRounding.AwayFromZero);

        /// <summary>Grosze → złoty.</summary>
        public static decimal FromMinorUnits(long minorUnits) => minorUnits / 100m;
    }
}
