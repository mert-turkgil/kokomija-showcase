using Kokomija.Services;

namespace Kokomija.Models.ViewModels.Admin
{
    /// <summary>
    /// The admin start page: what is waiting (AdminWorkService), today's and this month's sales in shop time
    /// (ShopClock), the latest orders, the products running out, and the shop at a glance. Every number comes from
    /// the database; nothing is estimated.
    /// </summary>
    public class AdminDashboardViewModel
    {
        public string? FirstName { get; set; }
        public DateTime ShopNow { get; set; }

        public AdminWorkCounts Work { get; set; } = new(0, 0, 0, 0, 0, 0);

        public int OrdersToday { get; set; }
        public decimal SalesToday { get; set; }
        public int OrdersThisMonth { get; set; }
        public decimal SalesThisMonth { get; set; }

        public List<DashboardOrderRow> RecentOrders { get; set; } = new();
        public List<DashboardStockRow> LowStock { get; set; } = new();

        public int ProductsOnSale { get; set; }
        public int ProductsTotal { get; set; }
        public int Customers { get; set; }
        public int NewsletterSubscribers { get; set; }
        public int ActiveCoupons { get; set; }
        public int ReviewsLast30Days { get; set; }

        /// <summary>True when the data could not be read; the page says so instead of showing zeros.</summary>
        public bool LoadFailed { get; set; }

        /// <summary>The first steps a new shop still needs; empty when they couldn't be read.</summary>
        public Kokomija.Services.AdminSetup? Setup { get; set; }
    }

    public record DashboardOrderRow(int Id, string OrderNumber, string Customer, DateTime PlacedAt, decimal Total, string OrderStatus, string PaymentStatus);

    public record DashboardStockRow(int Id, string Name, int Pieces, string? ImageUrl, int PackSize = 1);
}
