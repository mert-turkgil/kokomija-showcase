using System.ComponentModel.DataAnnotations;

namespace Kokomija.Models.ViewModels.Account
{
    public class ReturnRequestViewModel
    {
        [Required]
        public int OrderId { get; set; }

        public string OrderNumber { get; set; } = string.Empty;

        // Both optional: withdrawing from a sale needs no reason
        public string? Reason { get; set; }

        public string? Details { get; set; }

        // Pieces per order line; a line left out goes back whole
        public Dictionary<int, int> Quantities { get; set; } = new();

        public List<int> SelectedItemIds { get; set; } = new List<int>();

        // Optional photos of the problem (Account/ReturnRequest POST re-encodes each one)
        public List<Microsoft.AspNetCore.Http.IFormFile>? Photos { get; set; }

        // Display context
        public string OrderStatus { get; set; } = string.Empty;
        public string? DeadlineNote { get; set; }

        // For display purposes
        public IEnumerable<OrderItemViewModel> OrderItems { get; set; } = new List<OrderItemViewModel>();
    }

    public class ReturnReason
    {
        public static readonly List<string> Reasons = new()
        {
            "Defective or damaged item",
            "Wrong item received",
            "Item doesn't match description",
            "Wrong size ordered",
            "No longer needed",
            "Quality not as expected",
            "Other"
        };
    }
}
