using System.Globalization;
using ClosedXML.Excel;
using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Kokomija.Models.ViewModels.Admin;
using Kokomija.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Kokomija.Controllers;

/// <summary>
/// The money page (admin roadmap 4.5): what customers paid, what went back, and what stays, for a Polish day, week,
/// month or year. Only figures the shop really holds: Stripe's fees aren't recorded per order, so the page points to
/// Stripe instead of showing an invented number. The developer's commission is for Root.
/// </summary>
[Authorize(Roles = StaffRoles.Shop)]
public class AdminMoneyController : Controller
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly ILocalizationService _l;

    public AdminMoneyController(IUnitOfWork unitOfWork, ILocalizationService localizer)
    {
        _unitOfWork = unitOfWork;
        _l = localizer;
    }

    public async Task<IActionResult> Index(string period = "month")
    {
        var (key, start) = Range(period);
        var orders = (await LoadAsync(start)).ToList();

        var ids = orders.Select(o => o.Id).ToList();
        var items = (await _unitOfWork.Repository<OrderItem>().FindAsync(i => ids.Contains(i.OrderId))).ToList();

        var model = new AdminMoneyViewModel
        {
            Period = key,
            Summary = ShopMoney.Summarise(orders),
            ItemsSold = items.Sum(i => i.Quantity),
            Bars = Bars(orders, start),
            TopProducts = items.GroupBy(i => i.ProductName)
                .Select(g => new AdminMoneyProduct(g.Key, g.Sum(i => i.Quantity), g.Sum(i => i.TotalPrice)))
                .OrderByDescending(p => p.Amount).Take(8).ToList()
        };

        // The developer's share is the developer's business, shown only to the developer account
        if (await HttpContext.IsDeveloperAsync())
        {
            var earnings = await _unitOfWork.DeveloperEarnings.FindAsync(e => ids.Contains(e.OrderId));
            model.DeveloperCommission = earnings.Sum(e => e.DeveloperCommission - e.ReversedCommission);
        }

        return View(model);
    }

    public async Task<IActionResult> Export(string period = "month")
    {
        var (key, start) = Range(period);
        var orders = (await LoadAsync(start)).OrderBy(o => o.CreatedAt).ToList();

        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add(_l["AdminMoney_SheetName"]);
        var headers = new[] { "AdminMoney_ColNumber", "AdminMoney_ColDate", "AdminMoney_ColPaid", "AdminMoney_ColRefunded", "AdminMoney_ColKept", "AdminMoney_ColVat", "AdminMoney_ColDiscount", "AdminMoney_ColDelivery" };
        for (var c = 0; c < headers.Length; c++)
            sheet.Cell(1, c + 1).Value = _l[headers[c]].ToString();
        sheet.Row(1).Style.Font.Bold = true;

        var row = 2;
        foreach (var order in orders)
        {
            var one = ShopMoney.Summarise(new[] { order });
            sheet.Cell(row, 1).Value = order.OrderNumber;
            sheet.Cell(row, 2).Value = ShopClock.ToShopTime(order.CreatedAt);
            sheet.Cell(row, 3).Value = one.Sales;
            sheet.Cell(row, 4).Value = one.Refunds;
            sheet.Cell(row, 5).Value = one.Kept;
            sheet.Cell(row, 6).Value = one.Vat;
            sheet.Cell(row, 7).Value = one.Discounts;
            sheet.Cell(row, 8).Value = one.Delivery;
            row++;
        }

        var total = ShopMoney.Summarise(orders);
        sheet.Cell(row, 1).Value = _l["AdminMoney_ColTotal"].ToString();
        sheet.Cell(row, 3).Value = total.Sales;
        sheet.Cell(row, 4).Value = total.Refunds;
        sheet.Cell(row, 5).Value = total.Kept;
        sheet.Cell(row, 6).Value = total.Vat;
        sheet.Cell(row, 7).Value = total.Discounts;
        sheet.Cell(row, 8).Value = total.Delivery;
        sheet.Row(row).Style.Font.Bold = true;

        sheet.Column(2).Style.DateFormat.Format = "yyyy-mm-dd hh:mm";
        sheet.Columns(3, 8).Style.NumberFormat.Format = "#,##0.00";
        sheet.Columns().AdjustToContents();

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return File(stream.ToArray(), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"kokomija-{key}-{ShopClock.Now():yyyy-MM-dd}.xlsx");
    }

    // ---------- helpers ----------

    private async Task<IEnumerable<Order>> LoadAsync(DateTime? start) =>
        await _unitOfWork.Repository<Order>().FindAsync(o => (o.PaymentStatus == "paid" || o.PaymentStatus == "refunded")
            && (start == null || o.CreatedAt >= start));

    /// <summary>The chosen period and its first moment in Polish time, as UTC. "all" has no start.</summary>
    private static (string Key, DateTime? Start) Range(string period)
    {
        var today = ShopClock.Now().Date;
        return period switch
        {
            "today" => ("today", ShopClock.TodayStartUtc()),
            "week" => ("week", TimeZoneInfo.ConvertTimeToUtc(today.AddDays(-6), ShopClock.Zone)),
            "year" => ("year", TimeZoneInfo.ConvertTimeToUtc(new DateTime(today.Year, 1, 1), ShopClock.Zone)),
            "all" => ("all", null),
            _ => ("month", ShopClock.MonthStartUtc())
        };
    }

    /// <summary>One bar a day up to two months, one a month beyond that; days without sales are shown too.</summary>
    private static List<AdminMoneyBar> Bars(List<Order> orders, DateTime? start)
    {
        if (orders.Count == 0) return new();

        var first = ShopClock.ToShopTime(start ?? orders.Min(o => o.CreatedAt)).Date;
        var last = ShopClock.Now().Date;
        var kept = orders.Select(o => (Day: ShopClock.ToShopTime(o.CreatedAt).Date, ShopMoney.Summarise(new[] { o }).Kept)).ToList();

        var bars = new List<(string Label, decimal Amount)>();
        if ((last - first).TotalDays <= 62)
        {
            for (var day = first; day <= last; day = day.AddDays(1))
                bars.Add((day.ToString("d MMM", CultureInfo.CurrentCulture), kept.Where(k => k.Day == day).Sum(k => k.Kept)));
        }
        else
        {
            for (var month = new DateTime(first.Year, first.Month, 1); month <= last; month = month.AddMonths(1))
                bars.Add((month.ToString("MMM yyyy", CultureInfo.CurrentCulture), kept.Where(k => k.Day.Year == month.Year && k.Day.Month == month.Month).Sum(k => k.Kept)));
        }

        var top = bars.Max(b => b.Amount);
        return bars.Select(b => new AdminMoneyBar(b.Label, b.Amount, top > 0 ? (int)Math.Round(b.Amount / top * 100) : 0)).ToList();
    }
}
