namespace Kokomija.Models.ViewModels.Admin
{
    /// <param name="EanFromPack">The size and colour has no code of its own and borrows the pack's.</param>
    /// <param name="Scannable">The code draws as EAN-13; otherwise the label carries the SKU as Code 128.</param>
    public record LabelRow(int VariantId, string Colour, string? ColourHex, string Size, string Sku, string? Ean, bool EanFromPack, bool Scannable, decimal Price);

    public class AdminLabelsViewModel
    {
        public int ProductId { get; set; }
        public string ProductName { get; set; } = string.Empty;
        public int PackSize { get; set; }
        public List<LabelRow> Rows { get; set; } = new();
        public Dictionary<int, int> Quantities { get; set; } = new();
        public string Layout { get; set; } = "a4";
        public bool ShowPrice { get; set; }
        public string? Error { get; set; }
    }

    /// <param name="BarcodeSvg">Drawn by Kokomija.Services.Barcodes from digits and SKUs only, then encoded: safe to print as is.</param>
    /// <param name="Fallback">No EAN-13: the bars are the SKU in Code 128.</param>
    public record PrintLabel(string Name, string Details, string? Price, string BarcodeSvg, string? Sku, bool Fallback);

    public class AdminLabelPrintViewModel
    {
        public int ProductId { get; set; }
        public string ProductName { get; set; } = string.Empty;
        public string Layout { get; set; } = "a4";
        public List<PrintLabel> Labels { get; set; } = new();
        public int Fallbacks { get; set; }
    }

    public record PackingLine(string Product, string Details, string Sku, int Quantity);

    public class PackingSlipViewModel
    {
        public int OrderId { get; set; }
        public string OrderNumber { get; set; } = string.Empty;
        public string OrderBarcodeSvg { get; set; } = string.Empty;
        public DateTime PlacedAt { get; set; }
        public string? DeliveryMethod { get; set; }
        public string? CustomerName { get; set; }
        public List<string> ShipTo { get; set; } = new();
        public string? CustomerPhone { get; set; }
        public string ShopName { get; set; } = string.Empty;
        public string? ShopAddress { get; set; }
        public List<PackingLine> Lines { get; set; } = new();
        public int Pieces => Lines.Sum(l => l.Quantity);
    }
}
