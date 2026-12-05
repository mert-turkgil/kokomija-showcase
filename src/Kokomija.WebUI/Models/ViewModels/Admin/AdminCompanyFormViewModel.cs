namespace Kokomija.Models.ViewModels.Admin
{
    public class AdminCompanyFormViewModel
    {
        public string? LegalName { get; set; }
        public string? Address { get; set; }
        public string? Nip { get; set; }
        public string? Regon { get; set; }
        public string? Krs { get; set; }
        public string? ShareCapital { get; set; }
        public string? Phone { get; set; }
        public string? ReturnsAddress { get; set; }

        public IReadOnlyList<string> Missing { get; set; } = Array.Empty<string>();
        public Dictionary<string, string> Errors { get; set; } = new();
    }
}
