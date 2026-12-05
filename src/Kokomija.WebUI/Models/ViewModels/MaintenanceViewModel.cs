namespace Kokomija.Models.ViewModels;

/// <summary>
/// The page shoppers see while Root has closed the site (SiteClosure): the reason typed in the admin, the planned
/// reopening, the shop inbox and a sign-in for the shop staff.
/// </summary>
/// <param name="Reason">Free text from the closure form; shown as typed (encoded).</param>
/// <param name="ReopenAt">In Polish time.</param>
public record MaintenanceViewModel(string? Reason, DateTime? ReopenAt, string ContactEmail, string? ReturnUrl, string? Error);
