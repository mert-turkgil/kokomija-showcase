using System.Text.Json;
using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Kokomija.Models.ViewModels.Admin;

namespace Kokomija.Services
{
    /// <summary>
    /// "Add a product" (admin roadmap 4.2): drafts saved step by step in the database (ProductDraft), their photos
    /// re-encoded into img/Products/drafts/{id}/ (outside the temp cleanup), the checks of every step, and
    /// publishing: one product per chosen pack, each with one Stripe product and price (variants share it, as the
    /// Stripe seeder does), its translations (English translated automatically when left empty), photos, sizes,
    /// colours and stock. A pack that fails stays in the draft, so trying again creates only what is missing.
    /// </summary>
    public interface IProductDraftService
    {
        Task<List<DraftListItem>> ListAsync();
        Task<ProductDraft> CreateAsync(string? userId, string? userName);
        Task<(ProductDraft Draft, ProductDraftData Data)?> GetAsync(int id);
        Task SaveAsync(ProductDraft draft, ProductDraftData data, int reachedStep);
        Task DeleteAsync(ProductDraft draft);
        Task<List<string>> AddPhotosAsync(ProductDraft draft, ProductDraftData data, IEnumerable<IFormFile> files);
        void RemovePhoto(ProductDraft draft, ProductDraftData data, string file);
        void MovePhoto(ProductDraftData data, string file, int direction);
        Task<Dictionary<string, string>> ValidateAsync(ProductDraftData data, int step);
        Task FillOptionsAsync(ProductDraftStepViewModel model);
        Task<DraftPublishResult> PublishAsync(ProductDraft draft, ProductDraftData data, string origin);
    }

    public class ProductDraftService : IProductDraftService
    {
        public const int MaxPhotos = 12;
        public const long MaxPhotoBytes = 15 * 1024 * 1024;
        private const decimal MaxPrice = 100_000m;
        private const int MaxStock = 100_000;
        private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

        private readonly IUnitOfWork _unitOfWork;
        private readonly IWebHostEnvironment _environment;
        private readonly ILocalizationService _l;
        private readonly IAutoTranslationService _translation;
        private readonly ILogger<ProductDraftService> _logger;

        public ProductDraftService(IUnitOfWork unitOfWork, IWebHostEnvironment environment, ILocalizationService localizer,
            IAutoTranslationService translation, ILogger<ProductDraftService> logger)
        {
            _unitOfWork = unitOfWork;
            _environment = environment;
            _l = localizer;
            _translation = translation;
            _logger = logger;
        }

        // ---------- Drafts ----------

        public async Task<List<DraftListItem>> ListAsync()
        {
            var drafts = await _unitOfWork.Repository<ProductDraft>().GetAllAsync();
            return drafts.OrderByDescending(d => d.UpdatedAt)
                .Select(d => new DraftListItem(d.Id, d.Title, d.Step, Read(d).Photos.FirstOrDefault()?.Url, d.CreatedByName, d.UpdatedAt))
                .ToList();
        }

        public async Task<ProductDraft> CreateAsync(string? userId, string? userName)
        {
            var draft = new ProductDraft
            {
                CreatedById = userId,
                CreatedByName = userName,
                DataJson = JsonSerializer.Serialize(new ProductDraftData { MinBusinessQuantity = 0 })
            };
            await _unitOfWork.Repository<ProductDraft>().AddAsync(draft);
            await _unitOfWork.SaveChangesAsync();
            return draft;
        }

        public async Task<(ProductDraft Draft, ProductDraftData Data)?> GetAsync(int id)
        {
            var draft = await _unitOfWork.Repository<ProductDraft>().GetByIdAsync(id);
            return draft == null ? null : (draft, Read(draft));
        }

        public async Task SaveAsync(ProductDraft draft, ProductDraftData data, int reachedStep)
        {
            draft.DataJson = JsonSerializer.Serialize(data);
            draft.Title = string.IsNullOrWhiteSpace(data.NamePl) ? null : data.NamePl.Trim()[..Math.Min(200, data.NamePl.Trim().Length)];
            draft.Step = Math.Clamp(Math.Max(draft.Step, reachedStep), 1, ProductDraftStepViewModel.StepCount);
            draft.UpdatedAt = DateTime.UtcNow;
            _unitOfWork.Repository<ProductDraft>().Update(draft);
            await _unitOfWork.SaveChangesAsync();
        }

        public async Task DeleteAsync(ProductDraft draft)
        {
            _unitOfWork.Repository<ProductDraft>().Remove(draft);
            await _unitOfWork.SaveChangesAsync();
            try
            {
                var folder = DraftFolder(draft.Id);
                if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Draft {DraftId} photos could not be deleted", draft.Id);
            }
        }

        private static ProductDraftData Read(ProductDraft draft)
        {
            try { return JsonSerializer.Deserialize<ProductDraftData>(draft.DataJson, Json) ?? new ProductDraftData(); }
            catch (JsonException) { return new ProductDraftData(); }
        }

        // ---------- Photos ----------

        private string DraftFolder(int draftId) => Path.Combine(_environment.WebRootPath, "img", "Products", "drafts", draftId.ToString());

        /// <summary>Re-encodes each picture (max 1600 px JPEG); returns one message per file that was refused.</summary>
        public async Task<List<string>> AddPhotosAsync(ProductDraft draft, ProductDraftData data, IEnumerable<IFormFile> files)
        {
            var problems = new List<string>();
            var folder = DraftFolder(draft.Id);
            Directory.CreateDirectory(folder);

            foreach (var file in files.Where(f => f.Length > 0))
            {
                if (data.Photos.Count >= MaxPhotos)
                {
                    problems.Add(string.Format(_l["Draft_PhotoTooMany"], MaxPhotos));
                    break;
                }
                if (file.Length > MaxPhotoBytes)
                {
                    problems.Add(string.Format(_l["Draft_PhotoTooBig"], file.FileName, MaxPhotoBytes / 1024 / 1024));
                    continue;
                }

                var name = $"{Guid.NewGuid():N}.jpg";
                var path = Path.Combine(folder, name);
                try
                {
                    await using var input = file.OpenReadStream();
                    ImageProcessing.ResizeToJpeg(input, path, 1600, 1600, 85, upscale: false);
                    data.Photos.Add(new DraftPhoto { File = name, Url = $"/img/Products/drafts/{draft.Id}/{name}" });
                }
                catch (Exception ex)
                {
                    // Not a picture SkiaSharp can read (a renamed file, a PDF, a damaged photo)
                    _logger.LogInformation(ex, "Draft {DraftId}: {File} is not a readable picture", draft.Id, file.FileName);
                    if (File.Exists(path)) File.Delete(path);
                    problems.Add(PhotoMessages.Unreadable(_l, file.FileName));
                }
            }
            return problems;
        }

        public void RemovePhoto(ProductDraft draft, ProductDraftData data, string file)
        {
            var photo = data.Photos.FirstOrDefault(p => p.File == file);
            if (photo == null) return;
            data.Photos.Remove(photo);
            var path = Path.Combine(DraftFolder(draft.Id), Path.GetFileName(photo.File));
            try { if (File.Exists(path)) File.Delete(path); }
            catch (IOException ex) { _logger.LogWarning(ex, "Draft photo {Path} could not be deleted", path); }
        }

        public void MovePhoto(ProductDraftData data, string file, int direction)
        {
            var index = data.Photos.FindIndex(p => p.File == file);
            var target = index + Math.Sign(direction);
            if (index < 0 || target < 0 || target >= data.Photos.Count) return;
            (data.Photos[index], data.Photos[target]) = (data.Photos[target], data.Photos[index]);
        }

        // ---------- Checks ----------

        /// <summary>The problems of one step (0 = every step, before publishing), keyed by field name.</summary>
        public async Task<Dictionary<string, string>> ValidateAsync(ProductDraftData data, int step)
        {
            var errors = new Dictionary<string, string>();
            bool Check(int s) => step == 0 || step == s;

            if (Check(2))
            {
                var name = data.NamePl?.Trim() ?? string.Empty;
                if (name.Length == 0) errors["NamePl"] = _l["Draft_Error_NameRequired"];
                else if (name.Length > 160) errors["NamePl"] = string.Format(_l["Draft_Error_NameTooLong"], 160);
                else if (data.PublishedProductIds.Count == 0 && await _unitOfWork.Products.AnyAsync(p => p.Name == name))
                    errors["NamePl"] = _l["Draft_Error_NameTaken"];

                if (string.IsNullOrWhiteSpace(data.DescriptionPl)) errors["DescriptionPl"] = _l["Draft_Error_DescriptionRequired"];

                if (data.CategoryId == null) errors["CategoryId"] = _l["Draft_Error_CategoryRequired"];
                else if (!await _unitOfWork.Categories.AnyAsync(c => c.Id == data.CategoryId && c.IsActive && !c.IsDeleted))
                    errors["CategoryId"] = _l["Draft_Error_CategoryRequired"];
            }

            if (Check(3))
            {
                if (data.Packs.Count == 0) errors["Packs"] = _l["Draft_Error_PackRequired"];
                foreach (var pack in data.Packs)
                {
                    if (pack.Price is not > 0 || pack.Price > MaxPrice)
                        errors[$"Price_{pack.Quantity}"] = _l["Draft_Error_PriceRequired"];
                    if (data.ForBusiness && pack.BusinessPrice is <= 0 or > MaxPrice)
                        errors[$"BusinessPrice_{pack.Quantity}"] = _l["Draft_Error_BusinessPriceInvalid"];
                    if (data.BusinessOnly && pack.BusinessPrice == null)
                        errors[$"BusinessPrice_{pack.Quantity}"] = _l["Draft_Error_BusinessOnlyNeedsPrice"];
                }
                if (data.MinBusinessQuantity is < 0 or > 10_000) errors["MinBusinessQuantity"] = _l["Draft_Error_MinQuantity"];
            }

            if (Check(4))
            {
                if (data.SizeIds.Count == 0) errors["SizeIds"] = _l["Draft_Error_SizeRequired"];
                if (data.ColorIds.Count == 0) errors["ColorIds"] = _l["Draft_Error_ColorRequired"];
            }

            if (Check(5) && data.Stock.Values.Any(n => n is < 0 or > MaxStock))
                errors["Stock"] = string.Format(_l["Draft_Error_Stock"], MaxStock);

            return errors;
        }

        public async Task FillOptionsAsync(ProductDraftStepViewModel model)
        {
            var categories = (await _unitOfWork.Categories.FindAsync(c => c.IsActive && !c.IsDeleted)).ToList();
            var byId = categories.ToDictionary(c => c.Id);
            model.Categories = categories
                .Where(c => c.ParentCategoryId == null || byId.ContainsKey(c.ParentCategoryId.Value))
                .OrderBy(c => c.ParentCategoryId == null ? c.DisplayOrder : byId[c.ParentCategoryId!.Value].DisplayOrder)
                .ThenBy(c => c.ParentCategoryId == null ? c.Id : c.ParentCategoryId)
                .ThenBy(c => c.ParentCategoryId == null ? 0 : 1)
                .ThenBy(c => c.DisplayOrder)
                .Select(c => new DraftCategoryOption(c.Id,
                    c.ParentCategoryId == null ? c.Name : $"{byId[c.ParentCategoryId.Value].Name} › {c.Name}",
                    c.ParentCategoryId == null))
                .ToList();
            model.PackOptions = (await _unitOfWork.Repository<PackQuantity>().FindAsync(p => p.IsActive))
                .OrderBy(p => p.Quantity).ToList();
            model.Sizes = (await _unitOfWork.Sizes.FindAsync(s => s.IsActive)).OrderBy(s => s.DisplayOrder).ThenBy(s => s.Id).ToList();
            model.Colors = (await _unitOfWork.Colors.FindAsync(c => c.IsActive)).OrderBy(c => c.DisplayOrder).ThenBy(c => c.Id).ToList();
        }

        // ---------- Publishing ----------

        public async Task<DraftPublishResult> PublishAsync(ProductDraft draft, ProductDraftData data, string origin)
        {
            var result = new DraftPublishResult { Errors = await ValidateAsync(data, 0) };
            if (result.Errors.Count > 0)
                return result;

            var namePl = data.NamePl!.Trim();
            var descriptionPl = data.DescriptionPl!.Trim();
            var nameEn = string.IsNullOrWhiteSpace(data.NameEn) ? await TranslateAsync(namePl, result) : data.NameEn.Trim();
            var descriptionEn = string.IsNullOrWhiteSpace(data.DescriptionEn) ? await TranslateAsync(descriptionPl, result) : data.DescriptionEn.Trim();

            var sizes = (await _unitOfWork.Sizes.FindAsync(s => data.SizeIds.Contains(s.Id))).ToList();
            var colors = (await _unitOfWork.Colors.FindAsync(c => data.ColorIds.Contains(c.Id))).ToList();

            // Several packs are one family in the shop (the pack switcher on the product page)
            int? groupId = data.PublishedGroupId;
            if (groupId == null && data.Packs.Count + data.PublishedProductIds.Count > 1)
            {
                var group = new ProductGroup { Name = namePl[..Math.Min(namePl.Length, 100)] };
                await _unitOfWork.Repository<ProductGroup>().AddAsync(group);
                await _unitOfWork.SaveChangesAsync();
                groupId = group.Id;
                data.PublishedGroupId = group.Id;
            }

            foreach (var pack in data.Packs.OrderBy(p => p.Quantity).ToList())
            {
                try
                {
                    var product = await CreatePackProductAsync(data, pack, groupId, namePl, descriptionPl, nameEn, descriptionEn, sizes, colors, origin);
                    result.Created.Add((product.Id, product.Name, product.PackSize));
                    data.PublishedProductIds.Add(product.Id);
                    data.Packs.Remove(pack);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Draft {DraftId}: the {Pack}-pack could not be published", draft.Id, pack.Quantity);
                    result.Error = ex is Stripe.StripeException ? _l["Draft_Error_Stripe"] : _l["Draft_Error_Publish"];
                    break;
                }
            }

            if (result.Error == null)
            {
                await DeleteAsync(draft);
                result.Success = true;
            }
            else
            {
                // Keep only the packs that are still missing; the ones already in the shop are listed for the person
                await SaveAsync(draft, data, ProductDraftStepViewModel.StepCount);
            }
            return result;
        }

        private async Task<string> TranslateAsync(string polish, DraftPublishResult result)
        {
            try
            {
                var translated = await _translation.TranslateAsync(polish, "pl", "en");
                if (translated.Success && !string.IsNullOrWhiteSpace(translated.TranslatedText))
                    return translated.TranslatedText.Trim();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Automatic translation failed");
            }
            result.TranslationFailed = true;
            return polish;
        }

        private static string PackName(string name, int pack, bool polish) =>
            pack <= 1 ? name : polish ? $"{name} – {pack} szt." : $"{name} – {pack}-pack";

        private async Task<Product> CreatePackProductAsync(ProductDraftData data, DraftPack pack, int? groupId,
            string namePl, string descriptionPl, string nameEn, string descriptionEn, List<Size> sizes, List<Color> colors, string origin)
        {
            var price = pack.Price!.Value;
            var businessPrice = data.ForBusiness ? pack.BusinessPrice : null;
            var plName = PackName(namePl, pack.Quantity, polish: true);
            var enName = PackName(nameEn, pack.Quantity, polish: false);

            // Stripe first: if it refuses, nothing is written to the shop
            var stripeProduct = await new Stripe.ProductService().CreateAsync(new Stripe.ProductCreateOptions
            {
                Name = plName,
                Description = descriptionPl,
                Active = true,
                TaxCode = "txcd_99999999",
                Metadata = new Dictionary<string, string>
                {
                    ["category_id"] = data.CategoryId!.Value.ToString(),
                    ["pack_size"] = pack.Quantity.ToString()
                }
            });

            try
            {
                var prices = new Stripe.PriceService();
                var retail = await prices.CreateAsync(new Stripe.PriceCreateOptions
                {
                    Product = stripeProduct.Id,
                    UnitAmount = Money.ToMinorUnits(price),
                    Currency = "pln",
                    TaxBehavior = "exclusive"
                });
                string? business = null;
                if (businessPrice.HasValue)
                {
                    business = (await prices.CreateAsync(new Stripe.PriceCreateOptions
                    {
                        Product = stripeProduct.Id,
                        UnitAmount = Money.ToMinorUnits(businessPrice.Value),
                        Currency = "pln",
                        TaxBehavior = "exclusive",
                        Metadata = new Dictionary<string, string> { ["type"] = "business" }
                    })).Id;
                }

                var product = new Product
                {
                    Name = plName,
                    Description = descriptionPl,
                    Price = price,
                    PackSize = pack.Quantity,
                    CategoryId = data.CategoryId,
                    ProductGroupId = groupId,
                    StripeProductId = stripeProduct.Id,
                    StripePriceId = retail.Id,
                    StripeTaxCode = "txcd_99999999",
                    IsActive = true,
                    IsBusinessOnly = data.ForBusiness && data.BusinessOnly,
                    IsAvailableForBusiness = data.ForBusiness,
                    MinBusinessQuantity = data.ForBusiness ? data.MinBusinessQuantity : 0,
                    BusinessPrice = businessPrice,
                    BusinessStripePriceId = business
                };

                await _unitOfWork.ExecuteInTransactionAsync(async () =>
                {
                    product.Slug = await UniqueSlugAsync(Slugs.From(plName));
                    await _unitOfWork.Products.AddAsync(product);
                    await _unitOfWork.SaveChangesAsync();

                    var enSlug = await UniqueSlugAsync(Slugs.From(enName));
                    await _unitOfWork.Repository<ProductTranslation>().AddAsync(new ProductTranslation
                        { ProductId = product.Id, CultureCode = "pl-PL", Name = plName, Description = descriptionPl, Slug = product.Slug });
                    await _unitOfWork.Repository<ProductTranslation>().AddAsync(new ProductTranslation
                        { ProductId = product.Id, CultureCode = "en-US", Name = enName, Description = descriptionEn, Slug = enSlug });

                    foreach (var size in sizes)
                        await _unitOfWork.Repository<ProductSize>().AddAsync(new ProductSize { ProductId = product.Id, SizeId = size.Id });
                    foreach (var color in colors)
                        await _unitOfWork.Repository<ProductColor>().AddAsync(new ProductColor { ProductId = product.Id, ColorId = color.Id });

                    foreach (var color in colors)
                    foreach (var size in sizes)
                    {
                        await _unitOfWork.Repository<ProductVariant>().AddAsync(new ProductVariant
                        {
                            ProductId = product.Id,
                            SizeId = size.Id,
                            ColorId = color.Id,
                            SKU = Sku(product.Id, size, color),
                            Price = price,
                            StockQuantity = data.StockFor(pack.Quantity, size.Id, color.Id),
                            StripePriceId = retail.Id,
                            BusinessStripePriceId = business,
                            IsActive = true
                        });
                    }
                    await _unitOfWork.SaveChangesAsync();
                });

                await CopyPhotosAsync(data, product, stripeProduct.Id, origin);
                return product;
            }
            catch
            {
                // Nothing in the shop: take the Stripe product out of the catalogue again
                try { await new Stripe.ProductService().UpdateAsync(stripeProduct.Id, new Stripe.ProductUpdateOptions { Active = false }); }
                catch (Exception ex) { _logger.LogWarning(ex, "Stripe product {StripeProductId} could not be archived", stripeProduct.Id); }
                throw;
            }
        }

        private Task<string> UniqueSlugAsync(string slug) =>
            Slugs.UniqueAsync(string.IsNullOrEmpty(slug) ? "produkt" : slug, async candidate =>
                await _unitOfWork.Repository<ProductTranslation>().AnyAsync(t => t.Slug == candidate)
                || await _unitOfWork.Products.AnyAsync(p => p.Slug == candidate));

        // "KK12-M1-BLAC3": product, size and colour (readable letters plus their ids, so two colours that start
        // alike never share a code); the SKU column is unique
        private static string Sku(int productId, Size size, Color color)
        {
            var sizeCode = new string(size.Name.Where(char.IsLetterOrDigit).Take(6).ToArray()).ToUpperInvariant();
            var colourCode = new string(color.Name.Where(char.IsLetterOrDigit).Take(4).ToArray()).ToUpperInvariant();
            return $"KK{productId}-{sizeCode}{size.Id}-{colourCode}{color.Id}";
        }

        // The draft's photos are copied (not moved): every pack shows the same pictures
        private async Task CopyPhotosAsync(ProductDraftData data, Product product, string stripeProductId, string origin)
        {
            if (data.Photos.Count == 0) return;
            try
            {
                var source = Path.Combine(_environment.WebRootPath, "img", "Products", "drafts");
                var folder = Path.Combine(_environment.WebRootPath, "img", "Products", product.Id.ToString());
                Directory.CreateDirectory(folder);
                var urls = new List<string>();
                for (var i = 0; i < data.Photos.Count; i++)
                {
                    var from = Path.Combine(_environment.WebRootPath, data.Photos[i].Url.TrimStart('/').Replace('/', Path.DirectorySeparatorChar));
                    if (!Path.GetFullPath(from).StartsWith(Path.GetFullPath(source), StringComparison.OrdinalIgnoreCase) || !File.Exists(from))
                        continue;
                    var name = $"{Guid.NewGuid():N}.jpg";
                    File.Copy(from, Path.Combine(folder, name));
                    var url = $"/img/Products/{product.Id}/{name}";
                    urls.Add(origin + url);
                    await _unitOfWork.Repository<ProductImage>().AddAsync(new ProductImage
                        { ProductId = product.Id, ImageUrl = url, DisplayOrder = i, IsPrimary = i == 0, AltText = product.Name });
                }
                await _unitOfWork.SaveChangesAsync();

                if (urls.Count > 0 && !origin.Contains("localhost", StringComparison.OrdinalIgnoreCase))
                    await new Stripe.ProductService().UpdateAsync(stripeProductId, new Stripe.ProductUpdateOptions { Images = urls.Take(8).ToList() });
            }
            catch (Exception ex)
            {
                // The product is in the shop; its photos can be added again on the edit page
                _logger.LogError(ex, "Photos of product {ProductId} could not be copied", product.Id);
            }
        }
    }
}
