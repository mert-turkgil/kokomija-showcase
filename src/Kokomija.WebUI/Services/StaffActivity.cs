using System.Security.Claims;
using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Kokomija.Services
{
    /// <summary>A panel action that changes nothing (a lookup, a test, a step of a draft) and is left out of the team's record.</summary>
    [AttributeUsage(AttributeTargets.Method)]
    public sealed class NotRecordedAttribute : Attribute { }

    /// <summary>
    /// Records who did what in the panel (StaffAction): after every button on an Admin* page that went through (a POST that
    /// wasn't refused, wasn't a form shown again with its errors, didn't fail), one row: the person, the page's action, the id it
    /// was done on and the page it was pressed on. Form fields are never read. It writes through its own scope, so it never saves
    /// a page's unfinished changes, and a failure to write is only logged: the person's work is never stopped by the record.
    /// A global MVC filter (Program.cs), so a new admin page is recorded with no step.
    /// </summary>
    public sealed class StaffActionRecorder : IAsyncActionFilter
    {
        private readonly IServiceScopeFactory _scopes;
        private readonly ILogger<StaffActionRecorder> _logger;

        public StaffActionRecorder(IServiceScopeFactory scopes, ILogger<StaffActionRecorder> logger)
        {
            _scopes = scopes;
            _logger = logger;
        }

        public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
        {
            // Read before the action runs: it may change what its arguments hold
            var target = StaffActionRules.Target(context.ActionArguments);
            var executed = await next();

            var entry = Entry(context, executed, target);
            if (entry == null) return;

            try
            {
                using var scope = _scopes.CreateScope();
                var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                await unitOfWork.Repository<StaffAction>().AddAsync(entry);
                await unitOfWork.SaveChangesAsync();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not record {Area}.{Action} by {User}", entry.Area, entry.Action, entry.UserName);
            }
        }

        /// <summary>The row to write, or null when this request isn't a staff member's change that went through.</summary>
        public static StaffAction? Entry(ActionExecutingContext context, ActionExecutedContext executed, string? target)
        {
            if (context.ActionDescriptor is not ControllerActionDescriptor action) return null;
            var http = context.HttpContext;
            var method = http.Request.Method;
            if (HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method)) return null;
            if (!action.ControllerName.StartsWith("Admin", StringComparison.Ordinal)) return null;
            if (action.MethodInfo.IsDefined(typeof(NotRecordedAttribute), inherit: true)) return null;
            if (!StaffRoles.IsStaff(http.User)) return null;
            if (executed.Exception != null && !executed.ExceptionHandled) return null;
            if (!WentThrough(executed.Result, context.ModelState.IsValid)) return null;

            var userId = http.User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrEmpty(userId)) return null;

            return new StaffAction
            {
                At = DateTime.UtcNow,
                UserId = userId,
                UserName = Cut(http.User.FindFirstValue(ClaimTypes.Email) ?? http.User.Identity?.Name, 256) ?? string.Empty,
                Area = Cut(action.ControllerName, 60)!,
                Action = Cut(action.ActionName, 60)!,
                TargetId = target,
                Page = PageOf(http.Request),
            };
        }

        /// <summary>
        /// Refused, not found, wrong, or the form shown again with its errors (in ModelState, or in the model's own
        /// <c>Errors</c>, as the panel's forms keep them): nothing was done.
        /// </summary>
        public static bool WentThrough(IActionResult? result, bool modelValid) => result switch
        {
            ForbidResult or ChallengeResult or UnauthorizedResult => false,
            IStatusCodeActionResult { StatusCode: >= 400 } => false,
            ViewResult view when !modelValid || HasErrors(view.Model) => false,
            PartialViewResult view when !modelValid || HasErrors(view.Model) => false,
            _ => true,
        };

        private static bool HasErrors(object? model) =>
            model?.GetType().GetProperty("Errors")?.GetValue(model) is System.Collections.ICollection { Count: > 0 };

        /// <summary>The panel page the button was on: the Referer's path, only from this site.</summary>
        private static string? PageOf(HttpRequest request)
        {
            var referer = request.Headers.Referer.ToString();
            if (!Uri.TryCreate(referer, UriKind.Absolute, out var from)) return null;
            if (!string.Equals(from.Host, request.Host.Host, StringComparison.OrdinalIgnoreCase)) return null;
            return from.AbsolutePath.StartsWith("/Admin", StringComparison.OrdinalIgnoreCase) ? Cut(from.PathAndQuery, 300) : null;
        }

        private static string? Cut(string? text, int max) => text == null ? null : text.Length > max ? text[..max] : text;
    }

    /// <summary>One row of the record as the panel shows it: when (shop time), who, the action's wording key, the page to open.</summary>
    public record StaffActionRow(DateTime At, string Who, string UserId, string Area, string Action, string? TargetId, string? Page)
    {
        public string Key => StaffActionRules.Key(Area, Action);
    }

    public static class StaffActionWords
    {
        /// <summary>The action in plain words (resx <c>Activity_{Area}_{Action}</c>); a page added later without them reads "{page} · {action}".</summary>
        public static string Words(this ILocalizationService l, StaffActionRow row)
        {
            var words = l[row.Key];
            return words != row.Key ? words : $"{row.Area.Replace("Admin", string.Empty)} · {row.Action}";
        }
    }

    /// <summary>A person with panel access, their level (PanelAccess) and when they last changed something.</summary>
    public record TeamMember(string UserId, string Name, string Email, string Level, DateTime? LastAction);

    public interface IStaffActivity
    {
        /// <summary>Everyone with panel access, the highest level first.</summary>
        Task<IReadOnlyList<TeamMember>> TeamAsync();

        /// <summary>One page of the record, newest first, everyone's or one person's; <c>More</c> when older rows exist.</summary>
        Task<(IReadOnlyList<StaffActionRow> Rows, bool More)> PageAsync(string? userId, int page);

        /// <summary>What was done on one thing (an order: area AdminOrders, its id), newest first.</summary>
        Task<IReadOnlyList<StaffActionRow>> OnAsync(string area, string targetId, int take);
    }

    public sealed class StaffActivity : IStaffActivity
    {
        private readonly IUnitOfWork _unitOfWork;
        private readonly UserManager<ApplicationUser> _users;

        public StaffActivity(IUnitOfWork unitOfWork, UserManager<ApplicationUser> users)
        {
            _unitOfWork = unitOfWork;
            _users = users;
        }

        public async Task<IReadOnlyList<TeamMember>> TeamAsync()
        {
            // The highest level counts when someone holds two; Root shows as the site's developer
            var levels = new (string Role, string Level)[]
            {
                (StaffRoles.Root, "root"), (StaffRoles.Admin, "admin"), (StaffRoles.Support, "support"),
                (StaffRoles.Packer, "packer"), (StaffRoles.Editor, "editor"),
            };
            var seen = new Dictionary<string, (ApplicationUser User, string Level)>();
            foreach (var (role, level) in levels)
            {
                foreach (var user in await _users.GetUsersInRoleAsync(role))
                    seen.TryAdd(user.Id, (user, level));
            }

            var ids = seen.Keys.ToList();
            var last = await _unitOfWork.Repository<StaffAction>().Query()
                .Where(a => ids.Contains(a.UserId))
                .GroupBy(a => a.UserId)
                .Select(g => new { g.Key, At = g.Max(a => a.At) })
                .ToDictionaryAsync(x => x.Key, x => x.At);

            return seen.Values
                .Select(s => new TeamMember(s.User.Id, Name(s.User), s.User.Email ?? string.Empty, s.Level,
                    last.TryGetValue(s.User.Id, out var at) ? ShopClock.ToShopTime(at) : null))
                .OrderBy(m => Array.FindIndex(levels, l => l.Level == m.Level))
                .ThenBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }

        public async Task<(IReadOnlyList<StaffActionRow> Rows, bool More)> PageAsync(string? userId, int page)
        {
            page = Math.Max(1, page);
            var query = _unitOfWork.Repository<StaffAction>().Query().AsNoTracking();
            if (!string.IsNullOrEmpty(userId)) query = query.Where(a => a.UserId == userId);
            var rows = await query.OrderByDescending(a => a.At).ThenByDescending(a => a.Id)
                .Skip((page - 1) * StaffActionRules.PageSize).Take(StaffActionRules.PageSize + 1).ToListAsync();
            var more = rows.Count > StaffActionRules.PageSize;
            return (await RowsAsync(rows.Take(StaffActionRules.PageSize).ToList()), more);
        }

        public async Task<IReadOnlyList<StaffActionRow>> OnAsync(string area, string targetId, int take)
        {
            var rows = await _unitOfWork.Repository<StaffAction>().Query().AsNoTracking()
                .Where(a => a.Area == area && a.TargetId == targetId)
                .OrderByDescending(a => a.At).ThenByDescending(a => a.Id).Take(take).ToListAsync();
            return await RowsAsync(rows);
        }

        /// <summary>The people's names today; the e-mail kept on the row when the account is gone.</summary>
        private async Task<IReadOnlyList<StaffActionRow>> RowsAsync(List<StaffAction> rows)
        {
            var ids = rows.Select(r => r.UserId).Distinct().ToList();
            var names = await _users.Users.AsNoTracking().Where(u => ids.Contains(u.Id))
                .Select(u => new { u.Id, u.FirstName, u.LastName, u.Email }).ToListAsync();
            var byId = names.ToDictionary(n => n.Id, n => Name(n.FirstName, n.LastName, n.Email));

            return rows.Select(r => new StaffActionRow(ShopClock.ToShopTime(r.At),
                byId.TryGetValue(r.UserId, out var who) ? who : r.UserName, r.UserId, r.Area, r.Action, r.TargetId, r.Page)).ToList();
        }

        private static string Name(ApplicationUser user) => Name(user.FirstName, user.LastName, user.Email);

        private static string Name(string? first, string? last, string? email)
        {
            var name = $"{first} {last}".Trim();
            return name.Length > 0 ? name : email ?? string.Empty;
        }
    }
}
