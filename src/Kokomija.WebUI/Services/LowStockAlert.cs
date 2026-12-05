using System.Globalization;
using System.Net;
using System.Text;
using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Microsoft.EntityFrameworkCore;

namespace Kokomija.Services
{
    /// <summary>
    /// "Kończy się towar": the shop's inbox hears when a product on sale is out or below AdminWorkService.LowStockLimit pieces,
    /// once something new is on that list (LowStockRules), with the whole list and a button to Produkty's "low" view. Run daily by
    /// LowStockWorker; the products told are kept in SiteSettings (Stock.Told).
    /// </summary>
    public interface ILowStockAlert
    {
        /// <summary>True when an e-mail went out.</summary>
        Task<bool> RunAsync();
    }

    public class LowStockAlert : ILowStockAlert
    {
        public const string Category = "Stock";
        public const string ToldKey = "Stock.Told";

        private readonly IUnitOfWork _unitOfWork;
        private readonly IEmailService _email;
        private readonly IConfiguration _configuration;
        private readonly ILogger<LowStockAlert> _logger;

        public LowStockAlert(IUnitOfWork unitOfWork, IEmailService email, IConfiguration configuration, ILogger<LowStockAlert> logger)
        {
            _unitOfWork = unitOfWork;
            _email = email;
            _configuration = configuration;
            _logger = logger;
        }

        public async Task<bool> RunAsync()
        {
            var items = await _unitOfWork.Products.Query().AsNoTracking()
                .Where(p => p.IsActive && p.Variants.Any(v => v.IsActive))
                .Select(p => new { p.Id, p.Name, Stock = p.Variants.Where(v => v.IsActive).Sum(v => (int?)v.StockQuantity) ?? 0 })
                .Where(p => p.Stock < AdminWorkService.LowStockLimit)
                .OrderBy(p => p.Stock).ThenBy(p => p.Name)
                .Take(200)
                .ToListAsync();
            var current = items.Select(i => new LowStockItem(i.Id, i.Name, i.Stock)).ToList();

            var row = (await _unitOfWork.SiteSettings.FindAsync(s => s.Category == Category && s.Key == ToldKey)).FirstOrDefault();
            var told = LowStockRules.Parse(row?.Value);
            var sent = false;
            if (LowStockRules.Warn(current.Select(i => i.ProductId), told))
            {
                await SendAsync(current, told);
                sent = true;
            }

            // What is low now is what has been told: a product that recovers and runs low again is new again
            var value = LowStockRules.Format(current.Select(i => i.ProductId));
            if (row == null) await _unitOfWork.SiteSettings.AddAsync(new SiteSetting { Category = Category, Key = ToldKey, Value = value });
            else if (row.Value != value) row.Value = value;
            await _unitOfWork.SaveChangesAsync();
            return sent;
        }

        private async Task SendAsync(IReadOnlyList<LowStockItem> items, IReadOnlySet<int> told)
        {
            var polish = CultureInfo.GetCultureInfo("pl-PL");
            var baseUrl = (_configuration["AppSettings:BaseUrl"] ?? "https://kokomija.com").TrimEnd('/');
            var inbox = _configuration["Email:AdminEmail"] is { Length: > 0 } address ? address : "kontakt@kokomija.com";
            var rows = new StringBuilder();
            foreach (var item in items)
            {
                rows.Append("<tr><td style=\"padding:8px 0;border-bottom:1px solid #e2e8f0;font-size:15px;\"><a href=\"")
                    .Append(WebUtility.HtmlEncode($"{baseUrl}/AdminProduct/Edit/{item.ProductId}/stock")).Append("\" style=\"color:#15232D;\">")
                    .Append(WebUtility.HtmlEncode(item.Name)).Append("</a>");
                if (!told.Contains(item.ProductId)) rows.Append(" <strong style=\"color:#C2410C;\">nowe</strong>");
                rows.Append("</td><td style=\"padding:8px 0;border-bottom:1px solid #e2e8f0;font-size:15px;text-align:right;white-space:nowrap;\">")
                    .Append(item.Stock == 0 ? "<strong style=\"color:#B91C1C;\">brak</strong>" : item.Stock.ToString(polish) + " szt.")
                    .Append("</td></tr>");
            }
            var html = (await _email.LoadEmailTemplate("LowStock_PL"))
                .Replace("{{COUNT}}", items.Count.ToString(polish))
                .Replace("{{LIMIT}}", AdminWorkService.LowStockLimit.ToString(polish))
                .Replace("{{ITEMS}}", rows.ToString())
                .Replace("{{LINK}}", WebUtility.HtmlEncode($"{baseUrl}/AdminProduct?stock=low"))
                .Replace("{{YEAR}}", DateTime.UtcNow.Year.ToString(CultureInfo.InvariantCulture));
            var news = items.Count(i => !told.Contains(i.ProductId));
            await _email.SendEmailAsync(inbox, $"Kończy się towar: {news} {(news == 1 ? "nowy produkt" : "nowe produkty")} na liście", html, null, EmailKinds.StockAlert);
            _logger.LogInformation("Low-stock e-mail sent: {Count} products, {New} new", items.Count, news);
        }
    }
}
