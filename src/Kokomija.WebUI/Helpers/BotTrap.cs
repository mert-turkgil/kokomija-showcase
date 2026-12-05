using Microsoft.AspNetCore.Http;

namespace Kokomija
{
    /// <summary>The hidden field in Views/Shared/_BotCheck: people never see it, so only a bot fills it in.</summary>
    public static class BotTrap
    {
        public static bool HitBotTrap(this HttpRequest request) => !string.IsNullOrEmpty(request.Form["website_url"]);
    }
}
