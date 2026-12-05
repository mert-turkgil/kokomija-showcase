namespace Kokomija.Models.ViewModels.Admin
{
    /// <summary>The Promocje page: what runs now, what is planned, and what ended in the last three months.</summary>
    public class AdminPromotionsViewModel
    {
        public List<AdminPromotionRow> Running { get; set; } = new();
        public List<AdminPromotionRow> Planned { get; set; } = new();
        public List<AdminPromotionRow> Ended { get; set; } = new();
    }

    /// <param name="What">What it covers, in words ("Kategoria: Majtki", "3 produkty: …", "Cały sklep").</param>
    /// <param name="FirstDay">The first day, in Polish time.</param>
    /// <param name="LastDay">The last day, in Polish time.</param>
    public record AdminPromotionRow(int Id, string Name, int Percent, string What, DateOnly FirstDay, DateOnly LastDay, bool EndedEarly);

    /// <summary>Adding or changing a promotion (AdminPromotionsController).</summary>
    public class AdminPromotionFormViewModel
    {
        public int? Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public int? Percent { get; set; }

        /// <summary>"products", "category" or "shop".</summary>
        public string Scope { get; set; } = "products";
        public int? CategoryId { get; set; }
        public List<int> ProductIds { get; set; } = new();
        public DateOnly? From { get; set; }
        public DateOnly? Until { get; set; }

        // ---------- For the page ----------

        /// <summary>"planned" or "running": a running promotion keeps its percent, what it covers and its start.</summary>
        public string State { get; set; } = "planned";
        public bool Locked => State == "running";
        public string? CategoryName { get; set; }
        public List<AdminPromotionProduct> Products { get; set; } = new();
        public List<AdminPromotionCategory> Categories { get; set; } = new();
        public Dictionary<string, string> Errors { get; set; } = new();
    }

    public record AdminPromotionProduct(int Id, string Name, decimal Price);

    /// <param name="Label">The name, indented under its parent.</param>
    public record AdminPromotionCategory(int Id, string Label, string Name);
}
