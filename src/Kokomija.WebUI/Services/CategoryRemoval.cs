using Kokomija.Data.Abstract;

namespace Kokomija.Services;

/// <summary>What deleting one category did, for the panel's message.</summary>
/// <param name="Categories">The category and its subcategories.</param>
/// <param name="Products">Products left without a category.</param>
/// <param name="Photos">Photo files deleted from the server.</param>
public sealed record CategoryRemoved(string Name, int Categories, int Products, int Photos);

public interface ICategoryRemoval
{
    /// <summary>Deletes the category for good; null when there is no such category (or it is gone already).</summary>
    Task<CategoryRemoved?> DeleteAsync(int id, string userId);
}

/// <summary>
/// Deleting a category (the owner's rule, 2026-12-05): it is gone, so its subcategories go with it, every product in them is
/// left without a category (still in the shop under All products, and listed as "Bez kategorii" in Produkty, where staff give
/// it a new one), and their photos are deleted from the server. The rows stay, marked deleted and out of sight, so the orders,
/// coupons, promotions and QR codes that name them still read.
/// </summary>
public sealed class CategoryRemoval(IUnitOfWork unitOfWork, IWebHostEnvironment environment, ILogger<CategoryRemoval> logger) : ICategoryRemoval
{
    public async Task<CategoryRemoved?> DeleteAsync(int id, string userId)
    {
        var category = await unitOfWork.Categories.GetByIdAsync(id);
        if (category == null || category.IsDeleted) return null;

        var family = (await unitOfWork.Categories.FindAsync(c => c.Id == id || c.ParentCategoryId == id)).ToList();
        var ids = family.Select(c => c.Id).ToList();
        var now = DateTime.UtcNow;

        var products = (await unitOfWork.Products.FindAsync(p => p.CategoryId != null && ids.Contains(p.CategoryId.Value))).ToList();
        foreach (var product in products)
        {
            product.CategoryId = null;
            product.UpdatedAt = now;
        }

        var photos = family.Select(c => c.ImageUrl).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var item in family)
        {
            if (!item.IsDeleted)
            {
                item.IsDeleted = true;
                item.DeletedAt = now;
                item.DeletedBy = userId;
            }
            item.IsActive = false;
            item.ShowInNavbar = false;
            item.ImageUrl = null;
        }
        await unitOfWork.SaveChangesAsync();

        // The files only once the save went through, and never one another category still shows
        var deleted = 0;
        foreach (var photo in photos)
        {
            if (await unitOfWork.Categories.AnyAsync(c => c.ImageUrl == photo)) continue;
            try
            {
                if (CategoryPhotos.Delete(environment.WebRootPath, photo)) deleted++;
            }
            catch (IOException ex)
            {
                // The category is gone either way; a file the server holds open is only left behind
                logger.LogWarning(ex, "Could not delete the photo {Photo} of a deleted category", photo);
            }
        }

        return new CategoryRemoved(category.Name, family.Count(c => c.DeletedAt == now), products.Count, deleted);
    }
}

/// <summary>The photos the panel uploads for categories (wwwroot/img/categories), and their sizes.</summary>
public static class CategoryPhotos
{
    public const string Folder = "/img/categories/";

    /// <summary>
    /// Deletes a category photo and the smaller copies made from it (PhotoSizes). Only a file in the panel's own folder:
    /// a seeded or outside address is left alone. True when the photo was there.
    /// </summary>
    public static bool Delete(string webRoot, string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !url.StartsWith(Folder, StringComparison.OrdinalIgnoreCase)) return false;
        var name = url[Folder.Length..];
        if (name.Length == 0 || name.IndexOfAny(['/', '\\']) >= 0 || name.Contains("..", StringComparison.Ordinal)) return false;

        var folder = Path.Combine(webRoot, "img", "categories");
        var original = Path.Combine(folder, name);
        var found = File.Exists(original);
        if (found) File.Delete(original);

        var stem = Path.GetFileNameWithoutExtension(name);
        if (Directory.Exists(folder))
        {
            foreach (var size in Directory.EnumerateFiles(folder, stem + ".w*.webp"))
            {
                if (PhotoSizes.TryParse(Path.GetFileName(size), out var sizeStem, out _) && sizeStem == stem) File.Delete(size);
            }
        }
        return found;
    }
}
