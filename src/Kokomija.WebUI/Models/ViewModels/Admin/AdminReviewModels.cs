using Kokomija.Entity;

namespace Kokomija.Models.ViewModels.Admin
{
    public class AdminReviewsViewModel
    {
        public string Tab { get; set; } = "waiting";
        public int Waiting { get; set; }
        public int Published { get; set; }
        public int Rejected { get; set; }
        public int Page { get; set; }
        public int Pages { get; set; }
        public string BlockedWords { get; set; } = string.Empty;
        public List<AdminReviewRow> Reviews { get; set; } = new();
    }

    public record AdminReviewRow(int Id, int ProductId, string Product, string Customer, decimal Rating, string Comment,
        bool Verified, ReviewStatus Status, string? RejectReason, string? Reply, DateTime CreatedAt);
}
