namespace Kokomija.Entity
{
    /// <summary>
    /// A product being added in the admin's step-by-step form (roadmap 4.2), saved after every step so the staff
    /// can stop and come back from any computer. The form's answers are kept as JSON (ProductDraftData in the web
    /// project); nothing reaches the shop or Stripe until the draft is published, which creates one product per
    /// pack and deletes the draft.
    /// </summary>
    public class ProductDraft
    {
        public int Id { get; set; }

        /// <summary>The Polish name typed so far, for the drafts list.</summary>
        public string? Title { get; set; }

        /// <summary>The last step the person reached (1–5).</summary>
        public int Step { get; set; } = 1;

        public string DataJson { get; set; } = "{}";

        public string? CreatedById { get; set; }
        public string? CreatedByName { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }
}
