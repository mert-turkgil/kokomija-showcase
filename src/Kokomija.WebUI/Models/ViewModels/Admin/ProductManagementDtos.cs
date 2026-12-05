using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace Kokomija.Models.ViewModels.Admin;

public class ProductManagementViewModel
{
    public List<ProductListItemDto> Products { get; set; } = new();
    public int ActiveProducts { get; set; }
    public int InactiveProducts { get; set; }
    
    // Search/filter parameters
    public string? SearchTerm { get; set; }
    public string? SearchType { get; set; } // "name", "sku", "id"
    public bool? IsBusinessOnly { get; set; }
    public int? CategoryId { get; set; }
    /// <summary>"out" or "low" when the list was opened from the dashboard's stock warnings.</summary>
    public string? Stock { get; set; }
    /// <summary>"on" (shown in the shop) or "off" (hidden).</summary>
    public string? Visible { get; set; }
    /// <summary>Unfinished products in "Add a product".</summary>
    public int DraftCount { get; set; }

    public bool HasFilters => !string.IsNullOrWhiteSpace(SearchTerm) || CategoryId.HasValue || IsBusinessOnly.HasValue || Stock != null || Visible != null;
    
    // Pagination
    public int CurrentPage { get; set; } = 1;
    public int PageSize { get; set; } = 25;
    public int TotalPages { get; set; }
    public int TotalFilteredProducts { get; set; }
    public bool HasPreviousPage => CurrentPage > 1;
    public bool HasNextPage => CurrentPage < TotalPages;
}

public class ProductListItemDto
{
    public int Id { get; set; }

    /// <summary>A running promotion's percent and price for it (Produkty marks it), else null.</summary>
    public int? SalePercent { get; set; }
    public decimal? SalePrice { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? CategoryName { get; set; }
    public string? ParentCategoryName { get; set; }
    public decimal Price { get; set; }
    public int PackSize { get; set; }
    public bool IsActive { get; set; }
    public int TotalStock { get; set; }
    public int TotalVariants { get; set; }
    public int ReviewCount { get; set; }
    public decimal AverageRating { get; set; }
    public string? FeaturedImage { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public string StripeProductId { get; set; } = string.Empty;
    public string StripePriceId { get; set; } = string.Empty;
    
    // Business (B2B) fields
    public bool IsBusinessOnly { get; set; }
    public bool IsAvailableForBusiness { get; set; }
    public int MinBusinessQuantity { get; set; }
    public decimal? BusinessPrice { get; set; }
    
    // SKU info for search
    public List<string> SKUs { get; set; } = new();

    // Each size and colour's own barcode, for search
    public List<string> VariantEans { get; set; } = new();
    
    // EAN/GTIN barcode
    public string? EanCode { get; set; }
}

/// <summary>
/// Request model for auto-translation API
/// </summary>
public class TranslateContentRequest
{
    public string SourceLanguage { get; set; } = "en";
    public string TargetLanguage { get; set; } = "pl";
    public string? Name { get; set; }
    public string? Description { get; set; }
    public string? MetaDescription { get; set; }
    public string? MetaKeywords { get; set; }
}

/// <summary>
/// Response model for auto-translation API
/// </summary>
public class TranslateContentResponse
{
    public string? Name { get; set; }
    public string? Description { get; set; }
    public string? Slug { get; set; }
    public string? MetaDescription { get; set; }
    public string? MetaKeywords { get; set; }
}
