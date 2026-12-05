using Kokomija.Entity;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Localization;

namespace Kokomija.Services
{
    /// <summary>
    /// Language, theme and cookie choices: remembered on the device for everyone, and on the account for anyone signed in. A change
    /// saves to both at once. Signing in brings the two together (DeviceChoice), so a new device opens the way the shopper left the
    /// last one. Signing out leaves the device as it is.
    /// </summary>
    public interface IUserChoiceService
    {
        Task SetLanguageAsync(HttpContext context, string culture);
        Task SetThemeAsync(HttpContext context, string theme);
        Task SetCookiesAsync(HttpContext context, bool analytics, bool marketing);

        /// <summary>Runs once for every way of signing in (ConfigureApplicationCookie → OnSignedIn).</summary>
        Task ReconcileAsync(HttpContext context, ApplicationUser user);
    }

    public class UserChoiceService : IUserChoiceService
    {
        public const string ThemeCookie = "kk_theme";
        private static readonly string[] Themes = { "light", "dark" };

        private readonly UserManager<ApplicationUser> _users;
        private readonly ICookieConsentService _cookies;

        public UserChoiceService(UserManager<ApplicationUser> users, ICookieConsentService cookies)
        {
            _users = users;
            _cookies = cookies;
        }

        public static bool IsTheme(string? theme) => Themes.Contains(theme);

        public async Task SetLanguageAsync(HttpContext context, string culture)
        {
            WriteLanguage(context, culture);
            await SaveAsync(context, user => user.PreferredLanguage = culture);
        }

        public async Task SetThemeAsync(HttpContext context, string theme)
        {
            WriteTheme(context, theme);
            await SaveAsync(context, user => user.PreferredTheme = theme);
        }

        public async Task SetCookiesAsync(HttpContext context, bool analytics, bool marketing)
        {
            var choice = new CookieChoice(analytics, marketing, CookieChoice.CurrentVersion, DateTime.UtcNow);
            _cookies.Write(context, choice);
            await SaveAsync(context, user => Store(user, choice));
        }

        public async Task ReconcileAsync(HttpContext context, ApplicationUser user)
        {
            var changed = false;

            var device = context.Request.Cookies[SiteLanguages.ChoiceCookie];
            var language = DeviceChoice.Reconcile(user.PreferredLanguage, SiteLanguages.IsSupported(device) ? device : null);
            if (language.ToDevice != null) WriteLanguage(context, language.ToDevice);
            if (language.ToAccount != null) { user.PreferredLanguage = language.ToAccount; changed = true; }

            var deviceTheme = context.Request.Cookies[ThemeCookie];
            var theme = DeviceChoice.Reconcile(user.PreferredTheme, IsTheme(deviceTheme) ? deviceTheme : null);
            if (theme.ToDevice != null) WriteTheme(context, theme.ToDevice);
            if (theme.ToAccount != null) { user.PreferredTheme = theme.ToAccount; changed = true; }

            var onAccount = user.CookieConsentAt is { } at
                ? new CookieChoice(user.CookieAnalytics, user.CookieMarketing, user.CookieConsentVersion ?? string.Empty, at)
                : null;
            var cookies = CookieChoice.Reconcile(onAccount, _cookies.Read(context), DateTime.UtcNow);
            if (cookies.ToDevice != null) _cookies.Write(context, cookies.ToDevice);
            if (cookies.ToAccount != null) { Store(user, cookies.ToAccount); changed = true; }

            if (changed) await _users.UpdateAsync(user);
        }

        private async Task SaveAsync(HttpContext context, Action<ApplicationUser> change)
        {
            if (context.User.Identity?.IsAuthenticated != true) return;
            var user = await _users.GetUserAsync(context.User);
            if (user == null) return;
            change(user);
            await _users.UpdateAsync(user);
        }

        private static void Store(ApplicationUser user, CookieChoice choice)
        {
            user.CookieAnalytics = choice.Analytics;
            user.CookieMarketing = choice.Marketing;
            user.CookieConsentVersion = choice.Version;
            user.CookieConsentAt = choice.DecidedAt;
        }

        private static CookieOptions ForAYear(HttpContext context) => new()
        {
            Expires = DateTimeOffset.UtcNow.AddYears(1),
            IsEssential = true,
            Path = "/",
            HttpOnly = false,  // theme-init.js reads the theme before the first paint
            Secure = context.Request.IsHttps,
            SameSite = SameSiteMode.Lax
        };

        private static void WriteLanguage(HttpContext context, string culture)
        {
            var options = ForAYear(context);
            context.Response.Cookies.Append(CookieRequestCultureProvider.DefaultCookieName,
                CookieRequestCultureProvider.MakeCookieValue(new RequestCulture(culture)), options);
            context.Response.Cookies.Append(SiteLanguages.ChoiceCookie, culture, options);
        }

        private static void WriteTheme(HttpContext context, string theme) =>
            context.Response.Cookies.Append(ThemeCookie, theme, ForAYear(context));
    }
}
