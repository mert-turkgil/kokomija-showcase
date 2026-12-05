namespace Kokomija.Data.Abstract
{
    /// <summary>
    /// What the panel's product list asks for (Produkty). <paramref name="Visible"/>: true = shown in the shop, false = hidden.
    /// <paramref name="Stock"/>: "out" or "low" (under <paramref name="LowStockLimit"/> pieces), as the dashboard links them.
    /// </summary>
    public sealed record AdminProductFilter(string? Search, string? SearchType, bool? BusinessOnly, int? CategoryId, string? Stock,
        bool? Visible, int Page, int PageSize, int LowStockLimit)
    {
        /// <summary>The <see cref="CategoryId"/> that asks for products with no category (theirs was deleted).</summary>
        public const int NoCategory = 0;
    }

    /// <summary>One product row as the list shows it: <paramref name="Photo"/> is the first photo's stored address, as saved.</summary>
    public sealed record AdminProductRow(int Id, string Name, string? CategoryName, string? ParentCategoryName, decimal Price, int PackSize,
        bool IsActive, bool IsBusinessOnly, int Stock, string? Photo, int? CategoryId = null);

    /// <param name="Total">How many products match the filter.</param>
    /// <param name="Shown">Products shown in the shop, the whole catalogue.</param>
    /// <param name="Hidden">Products hidden from the shop, the whole catalogue.</param>
    public sealed record AdminProductPage(IReadOnlyList<AdminProductRow> Rows, int Total, int Shown, int Hidden);
}
