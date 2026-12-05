using System.ComponentModel.DataAnnotations;

namespace Kokomija.Entity
{
    /// <summary>
    /// A text changed in Admin → Translations: kept in the database, where a deploy can't overwrite it (the deploy uploads the
    /// repository's resx files). Shop pages read it before the resx file's own text (WordingOverrides).
    /// </summary>
    public class WordingOverride
    {
        [Key]
        public int Id { get; set; }

        /// <summary>The resx group, as Admin → Translations names it (SharedResources, CommonResources…).</summary>
        [Required]
        [MaxLength(60)]
        public string ResourceFile { get; set; } = string.Empty;

        [Required]
        [MaxLength(200)]
        public string Key { get; set; } = string.Empty;

        /// <summary>pl-PL or en-US.</summary>
        [Required]
        [MaxLength(10)]
        public string Culture { get; set; } = string.Empty;

        [Required]
        [MaxLength(4000)]
        public string Value { get; set; } = string.Empty;

        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

        [MaxLength(256)]
        public string? UpdatedBy { get; set; }
    }
}
