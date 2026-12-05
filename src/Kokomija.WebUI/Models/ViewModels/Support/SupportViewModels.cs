using Kokomija.Entity;

namespace Kokomija.Models.ViewModels.Support
{
    /// <summary>The shared thread. <paramref name="Token"/> is a guest's key, added to each photo's address.</summary>
    public record SupportMessagesViewModel(List<SupportMessage> Messages, string? Token);

    public record SupportRow(int Id, string Subject, string Category, SupportStatus Status, DateTime LastMessageAt);

    public record SupportOrderOption(int Id, string Number);

    public class SupportFormViewModel
    {
        public string Subject { get; set; } = string.Empty;
        public string Category { get; set; } = "general";
        public int? OrderId { get; set; }
        public string Text { get; set; } = string.Empty;
        public List<SupportOrderOption> Orders { get; set; } = new();
        public Dictionary<string, string> Errors { get; set; } = new();
    }

    public class SupportThreadViewModel
    {
        public int Id { get; set; }
        public string Subject { get; set; } = string.Empty;
        public string Category { get; set; } = string.Empty;
        public SupportStatus Status { get; set; }

        /// <summary>A guest's link: photos and replies carry it. Null for a signed-in customer.</summary>
        public string? Token { get; set; }

        public List<SupportMessage> Messages { get; set; } = new();
    }

    public record AdminSupportRow(int Id, string Subject, string Category, string Customer, SupportStatus Status, DateTime LastMessageAt, int? DaysLeft);

    public class AdminSupportListViewModel
    {
        public string Tab { get; set; } = "waiting";
        public int Waiting { get; set; }
        public int Answered { get; set; }
        public int Closed { get; set; }
        public int Page { get; set; }
        public int Pages { get; set; }
        public List<AdminSupportRow> Tickets { get; set; } = new();
    }

    public class AdminSupportTicketViewModel
    {
        public int Id { get; set; }
        public string Subject { get; set; } = string.Empty;
        public string Category { get; set; } = string.Empty;
        public SupportStatus Status { get; set; }
        public string Customer { get; set; } = string.Empty;
        public string? CustomerEmail { get; set; }
        public int? OrderId { get; set; }
        public string? OrderNumber { get; set; }
        public int? DaysLeft { get; set; }
        public List<SupportMessage> Messages { get; set; } = new();
    }
}
