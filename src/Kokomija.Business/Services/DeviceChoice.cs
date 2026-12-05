namespace Kokomija.Services
{
    /// <summary>
    /// A choice a shopper makes (language, theme, cookies) lives on the device and, with an account, on the account too. At sign-in
    /// the two meet. The account wins, because it's what the shopper chose everywhere else; a device with a choice the account
    /// lacks fills it in, so what a guest picked carries into a new account.
    /// </summary>
    public static class DeviceChoice
    {
        /// <returns>What to write to the device and to the account; null means leave that side as it is.</returns>
        public static (string? ToDevice, string? ToAccount) Reconcile(string? account, string? device)
        {
            if (!string.IsNullOrEmpty(account))
                return (account == device ? null : account, null);
            return string.IsNullOrEmpty(device) ? (null, null) : (null, device);
        }
    }

    /// <summary>What a visitor agreed to about cookies. Asked again after a year, or when the wording changes.</summary>
    public record CookieChoice(bool Analytics, bool Marketing, string Version, DateTime DecidedAt)
    {
        /// <summary>Raise it when the banner starts offering something new: everyone is asked again.</summary>
        public const string CurrentVersion = "2";

        public static readonly TimeSpan LastsFor = TimeSpan.FromDays(365);

        public bool IsCurrent(DateTime nowUtc) => Version == CurrentVersion && nowUtc - DecidedAt < LastsFor;

        /// <summary>The account's choice if it's still good, then the device's. The other side takes the result.</summary>
        public static (CookieChoice? ToDevice, CookieChoice? ToAccount) Reconcile(CookieChoice? account, CookieChoice? device, DateTime nowUtc)
        {
            var goodAccount = account?.IsCurrent(nowUtc) == true ? account : null;
            var goodDevice = device?.IsCurrent(nowUtc) == true ? device : null;

            if (goodAccount != null)
                return (goodAccount == goodDevice ? null : goodAccount, null);
            return (null, goodDevice);
        }
    }
}
