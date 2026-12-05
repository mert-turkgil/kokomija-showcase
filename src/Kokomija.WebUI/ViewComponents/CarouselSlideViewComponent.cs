using Kokomija.Data.Abstract;
using Kokomija.Models.ViewModels;
using Kokomija.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;
using Kokomija.Resources.CommonResources;

namespace Kokomija.ViewComponents
{
    /// <summary>
    /// View component for displaying carousel slides on homepage
    /// </summary>
    public class CarouselSlideViewComponent : ViewComponent
    {
        private readonly ICarouselService _carouselService;
        private readonly ILogger<CarouselSlideViewComponent> _logger;
        private readonly IPhotoCatalog _photos;
        private readonly IStringLocalizer<CommonResources> _localizer;

        public CarouselSlideViewComponent(
            ICarouselService carouselService,
            ILogger<CarouselSlideViewComponent> logger,
            IPhotoCatalog photos,
            IStringLocalizer<CommonResources> localizer)
        {
            _carouselService = carouselService;
            _logger = logger;
            _photos = photos;
            _localizer = localizer;
        }

        public async Task<IViewComponentResult> InvokeAsync(string location = "home", int? categoryId = null)
        {
            try
            {
                _logger.LogInformation("Loading carousel slides for location: {Location}, categoryId: {CategoryId}", location, categoryId);
                var slides = await _carouselService.GetSlidesByLocationAsync(location, categoryId);

                _logger.LogInformation("Found {Count} total slides for location: {Location}", slides.Count(), location);
                
                if (!slides.Any())
                {
                    _logger.LogWarning("No carousel slides found for location: {Location}", location);
                    return Content(string.Empty);
                }

                var slideViewModels = slides
                    .Where(s => s.IsActive && !s.IsDeleted)
                    .Where(s => 
                        (!s.StartDate.HasValue || s.StartDate.Value <= DateTime.UtcNow) &&
                        (!s.EndDate.HasValue || s.EndDate.Value >= DateTime.UtcNow))
                    .OrderBy(s => s.DisplayOrder)
                    .Select(slide => CreateSlideViewModel(slide))
                    .ToList();

                if (!slideViewModels.Any())
                {
                    _logger.LogInformation("No active carousel slides found for location: {Location}", location);
                    return Content(string.Empty);
                }

                var model = new CarouselSlideCollectionViewModel
                {
                    Slides = slideViewModels,
                    FallbackImagePath = "/img/logo_black.png"
                };

                return View(model);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading carousel slides for location: {Location}", location);
                return Content(string.Empty);
            }
        }

        private CarouselSlideViewModel CreateSlideViewModel(Entity.CarouselSlide slide)
        {
            var desktopImagePath = slide.ImagePath;
            var tabletImagePath = slide.TabletImagePath;
            var mobileImagePath = slide.MobileImagePath;
            
            // Get current culture code
            var currentCulture = System.Globalization.CultureInfo.CurrentUICulture.Name;
            var twoLetterCulture = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
            
            // Log translation info for debugging
            _logger.LogInformation("Slide {SlideId}: Has {TranslationCount} translations. Current culture: {Culture} ({TwoLetter})",
                slide.Id,
                slide.Translations?.Count ?? 0,
                currentCulture,
                twoLetterCulture);
            
            // Get translation for current culture with multiple fallback options
            var translation = slide.Translations?.FirstOrDefault(t => t.CultureCode == currentCulture)
                ?? slide.Translations?.FirstOrDefault(t => t.CultureCode == "en-US")
                ?? slide.Translations?.FirstOrDefault(t => t.CultureCode == "pl-PL")
                ?? slide.Translations?.FirstOrDefault();
            
            if (translation != null)
            {
                _logger.LogInformation("Using translation for slide {SlideId}: CultureCode={Culture}", slide.Id, translation.CultureCode);
            }
            else
            {
                _logger.LogWarning("No translation found for slide {SlideId}", slide.Id);
            }
            
            // Check if desktop image exists, if not use fallback
            var useFallback = false;
            if (!string.IsNullOrEmpty(desktopImagePath))
            {
                if (_photos.Find(desktopImagePath) == null)
                {
                    _logger.LogWarning("Desktop image not found: {ImagePath}, using fallback", desktopImagePath);
                    useFallback = true;
                    desktopImagePath = "/img/logo_black.png";
                }
            }
            else
            {
                useFallback = true;
                desktopImagePath = "/img/logo_black.png";
            }

            // Check tablet image
            if (!string.IsNullOrEmpty(tabletImagePath))
            {
                if (_photos.Find(tabletImagePath) == null)
                {
                    tabletImagePath = desktopImagePath; // Use desktop image if tablet doesn't exist
                }
            }
            else
            {
                tabletImagePath = desktopImagePath; // Use desktop image if no tablet version specified
            }

            // Check mobile image
            if (!string.IsNullOrEmpty(mobileImagePath))
            {
                if (_photos.Find(mobileImagePath) == null)
                {
                    mobileImagePath = tabletImagePath; // Use tablet image if mobile doesn't exist
                }
            }
            else
            {
                mobileImagePath = tabletImagePath; // Use tablet image if no mobile version specified
            }

            // Generate URL from controller/action if specified
            string? linkUrl = translation?.LinkUrl ?? slide.LinkUrl;
            
            // Priority: translation controller/action > slide RouteName > LinkUrl
            if (!string.IsNullOrEmpty(translation?.ControllerName) && !string.IsNullOrEmpty(translation.ActionName))
            {
                try
                {
                    var routeValues = new Dictionary<string, object?>();
                    
                    // Add area if specified
                    if (!string.IsNullOrEmpty(translation.AreaName))
                    {
                        routeValues["area"] = translation.AreaName;
                    }
                    
                    // Parse additional route parameters if provided
                    if (!string.IsNullOrEmpty(translation.RouteParameters))
                    {
                        var additionalParams = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, object>>(translation.RouteParameters);
                        if (additionalParams != null)
                        {
                            foreach (var param in additionalParams)
                            {
                                routeValues[param.Key] = param.Value;
                            }
                        }
                    }
                    
                    linkUrl = Url.Action(translation.ActionName, translation.ControllerName, routeValues.Any() ? routeValues : null);
                    _logger.LogInformation("Generated link URL from translation: {Url} (Controller: {Controller}, Action: {Action})", 
                        linkUrl, translation.ControllerName, translation.ActionName);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Error generating URL from translation controller/action for slide {SlideId}", slide.Id);
                }
            }
            else if (!string.IsNullOrEmpty(slide.RouteName))
            {
                try
                {
                    // Parse route parameters if provided
                    object? routeValues = null;
                    var routeParams = slide.RouteParameters;
                    if (!string.IsNullOrEmpty(routeParams))
                    {
                        routeValues = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, object>>(routeParams);
                    }

                    linkUrl = Url.RouteUrl(slide.RouteName, routeValues);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Error generating route URL for slide {SlideId}, route: {RouteName}", slide.Id, slide.RouteName);
                }
            }

            // Get localized text from translation, fallback to main slide entity
            var title = translation?.Title ?? slide.Title;
            var subtitle = translation?.Subtitle ?? slide.Subtitle;
            var buttonText = translation?.ButtonText ?? slide.ButtonText;
            var imageAlt = translation?.ImageAlt ?? slide.ImageAlt;

            return new CarouselSlideViewModel
            {
                Id = slide.Id,
                Title = title,
                Subtitle = subtitle,
                ImagePath = desktopImagePath,
                TabletImagePath = tabletImagePath,
                MobileImagePath = mobileImagePath,
                FullImagePath = desktopImagePath,
                FullTabletImagePath = !string.IsNullOrEmpty(tabletImagePath) 
                    ? tabletImagePath 
                    : null,
                FullMobileImagePath = !string.IsNullOrEmpty(mobileImagePath) 
                    ? mobileImagePath 
                    : null,
                ImageAlt = imageAlt,
                LinkUrl = linkUrl,
                ButtonText = buttonText,
                ButtonClass = slide.ButtonClass ?? "btn-primary",
                BackgroundColor = slide.BackgroundColor,
                TextColor = slide.TextColor,
                TextAlignment = slide.TextAlign ?? "center",
                DisplayOrder = slide.DisplayOrder,
                UseFallbackImage = useFallback,
                AnimationType = slide.AnimationType ?? "fade",
                Duration = slide.Duration,
                CustomCssClass = slide.CustomCssClass,
                ControllerName = translation?.ControllerName,
                ActionName = translation?.ActionName,
                AreaName = translation?.AreaName,
                ImageSize = ReadSize(desktopImagePath),
                TabletImageSize = ReadSize(tabletImagePath),
                MobileImageSize = ReadSize(mobileImagePath)
            };
        }

        // From the photo catalog (read once, then remembered); a missing, outside or unreadable file leaves the size unknown
        private (int Width, int Height)? ReadSize(string? webPath) =>
            _photos.Find(webPath) is { Width: > 0 } photo ? (photo.Width, photo.Height) : null;
    }
}
