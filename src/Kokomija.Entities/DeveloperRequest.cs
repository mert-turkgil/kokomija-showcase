namespace Kokomija.Entity
{
    /// <summary>
    /// Something the shop's staff ask the developer to build, sent from the panel: today a new 3D object for the home page
    /// wardrobes (Admin → Szafy na stronie głównej). The developer sees it on the developer page and marks it done; staff see
    /// on the same panel whether it is still waiting. Saved before any e-mail goes, so a failed e-mail never loses it.
    /// </summary>
    public class DeveloperRequest
    {
        public int Id { get; set; }

        /// <summary>What it is about (<see cref="DeveloperRequestTopics"/>).</summary>
        public string Topic { get; set; } = DeveloperRequestTopics.WardrobeObject;

        /// <summary>The staff member's own words, plain text.</summary>
        public string Details { get; set; } = string.Empty;

        public string? RequestedById { get; set; }

        /// <summary>The name shown to the developer (the account's name or e-mail when the request was sent).</summary>
        public string RequestedBy { get; set; } = string.Empty;

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        /// <summary>When the developer marked it done; null while it waits.</summary>
        public DateTime? DoneAt { get; set; }
    }

    public static class DeveloperRequestTopics
    {
        public const string WardrobeObject = "wardrobe-object";
    }
}
