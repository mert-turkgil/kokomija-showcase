using Kokomija.Entity;
using System.ComponentModel.DataAnnotations;

namespace Kokomija.Models.ViewModels.Admin
{
    /// <summary>
    /// DTO for toggling blog publish status
    /// </summary>
    public class BlogTogglePublishDto
    {
        [Required]
        public int Id { get; set; }
    }

}
