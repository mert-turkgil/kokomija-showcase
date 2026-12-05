namespace Kokomija.Models.ViewModels
{
    /// <summary>The shop assistant (AssistantViewComponent): its words and data as JSON, and the no-script fallback link.</summary>
    public class AssistantViewModel
    {
        public string DataJson { get; set; } = "{}";
        public string ContactUrl { get; set; } = "/";

        /// <summary>Set into the page (the FAQ) instead of the corner: open from the start, no launcher, no close button.</summary>
        public bool Inline { get; set; }
    }
}
