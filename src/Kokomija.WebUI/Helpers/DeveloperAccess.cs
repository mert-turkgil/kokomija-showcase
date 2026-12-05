using Kokomija.Services;
using Microsoft.AspNetCore.Authorization;

namespace Kokomija
{
    /// <summary>
    /// "Is this the developer?" for pages that show the developer's figures inside a shop page (the commission on the money
    /// page and on an order). One rule with the developer pages: the <see cref="StaffRoles.DeveloperPolicy"/> policy
    /// (Program.cs). In a controller <c>await HttpContext.IsDeveloperAsync()</c>, in a view <c>await Context.IsDeveloperAsync()</c>.
    /// </summary>
    public static class DeveloperAccess
    {
        public static async Task<bool> IsDeveloperAsync(this HttpContext http)
        {
            var authorization = http.RequestServices.GetRequiredService<IAuthorizationService>();
            return (await authorization.AuthorizeAsync(http.User, StaffRoles.DeveloperPolicy)).Succeeded;
        }
    }
}
