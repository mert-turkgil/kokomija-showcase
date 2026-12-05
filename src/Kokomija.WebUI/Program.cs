using Microsoft.AspNetCore.Rewrite;
using Kokomija.Data;
using Kokomija.Data.Abstract;
using Kokomija.Data.Concrete;
using Kokomija.Data.Providers;
using Kokomija.Entity;
using Kokomija.Middleware;
using Kokomija.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using Stripe;
using QuestPDF.Infrastructure;

QuestPDF.Settings.License = LicenseType.Community;

var builder = WebApplication.CreateBuilder(args);

// The deploy writes these settings from GitHub Secrets. Environment variables normally win over them, and the hosting panel can
// hold old ones: a stale Stripe key there stopped every payment while the file was right. So in production the file comes last.
if (builder.Environment.IsProduction())
{
    builder.Configuration.AddJsonFile("appsettings.Production.json", optional: true, reloadOnChange: false);
}

// Add services to the container - configured with localization below
// builder.Services.AddControllersWithViews();

// Add HttpContextAccessor for localization service
builder.Services.AddHttpContextAccessor();

// Configure Database with Provider Pattern
var databaseProvider = GetDatabaseProvider(builder.Configuration);
var connectionString = databaseProvider.GetConnectionString(builder.Configuration);

// What shop pages read from the catalogue is kept in memory (ICatalogueCache); every save that touches the catalogue moves its
// version on (CatalogueChangeInterceptor), so a change shows on the next visit
builder.Services.AddMemoryCache();
builder.Services.AddSingleton<ICatalogueCache, CatalogueCache>();
builder.Services.AddSingleton<CatalogueChangeInterceptor>();
builder.Services.AddSingleton<StockHistoryInterceptor>();   // every stock change, with why (StockChanges)
builder.Services.AddSingleton<IWordingOverrides, WordingOverrides>();   // texts changed in the panel, safe from deploys
// The site's errors in the database for Root (Dla dewelopera → Błędy strony), the developer e-mailed about new ones
builder.Services.AddSingleton<ErrorLogQueue>();
builder.Services.AddSingleton<ILoggerProvider, DbErrorLoggerProvider>();
builder.Services.AddHostedService<ErrorLogWriter>();
builder.Services.AddDbContext<ApplicationDbContext>((services, options) =>
{
    databaseProvider.ConfigureDbContext(options, connectionString);
    options.AddInterceptors(services.GetRequiredService<CatalogueChangeInterceptor>(), services.GetRequiredService<StockHistoryInterceptor>());
});

// CRITICAL: Configure DataProtection to persist keys
// Without this, OAuth correlation cookies become invalid after app restart
var keysFolder = Path.Combine(builder.Environment.ContentRootPath, "DataProtection-Keys");
builder.Services.AddDataProtection()
    .SetApplicationName("Kokomija")
    .PersistKeysToFileSystem(new DirectoryInfo(keysFolder));

// Configure Identity
builder.Services.AddIdentity<ApplicationUser, IdentityRole>(options =>
{
    // Password settings
    options.Password.RequireDigit = builder.Configuration.GetValue<bool>("Identity:Password:RequireDigit");
    options.Password.RequiredLength = builder.Configuration.GetValue<int>("Identity:Password:RequiredLength");
    options.Password.RequireNonAlphanumeric = builder.Configuration.GetValue<bool>("Identity:Password:RequireNonAlphanumeric");
    options.Password.RequireUppercase = builder.Configuration.GetValue<bool>("Identity:Password:RequireUppercase");
    options.Password.RequireLowercase = builder.Configuration.GetValue<bool>("Identity:Password:RequireLowercase");

    // Lockout settings
    options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(builder.Configuration.GetValue<int>("Identity:Lockout:DefaultLockoutTimeSpan"));
    options.Lockout.MaxFailedAccessAttempts = builder.Configuration.GetValue<int>("Identity:Lockout:MaxFailedAccessAttempts");
    options.Lockout.AllowedForNewUsers = builder.Configuration.GetValue<bool>("Identity:Lockout:AllowedForNewUsers");

    // User settings
    options.User.RequireUniqueEmail = true;
    
    // SignIn settings
    options.SignIn.RequireConfirmedEmail = builder.Configuration.GetValue<bool>("Identity:SignIn:RequireConfirmedEmail", false);
    options.SignIn.RequireConfirmedPhoneNumber = builder.Configuration.GetValue<bool>("Identity:SignIn:RequireConfirmedPhoneNumber", false);
})
.AddEntityFrameworkStores<ApplicationDbContext>()
.AddErrorDescriber<LocalizedIdentityErrors>()   // Identity's refusals in the shopper's language (resx Identity_*)
.AddDefaultTokenProviders();

// Configure External Authentication Providers (Google, Facebook, Apple)
var authBuilder = builder.Services.AddAuthentication();

// Google Authentication
var googleClientId = builder.Configuration["Authentication:Google:ClientId"];
var googleClientSecret = builder.Configuration["Authentication:Google:ClientSecret"];
if (!string.IsNullOrEmpty(googleClientId) && !string.IsNullOrEmpty(googleClientSecret))
{
    authBuilder.AddGoogle(googleOptions =>
    {
        googleOptions.ClientId = googleClientId;
        googleOptions.ClientSecret = googleClientSecret;
        googleOptions.CallbackPath = "/signin-google";
        googleOptions.SaveTokens = true;
        
        // IMPORTANT: Set CorrelationCookie options for production (fixes cookie correlation issues)
        // SameSite.Lax is required for OAuth redirects - None doesn't work reliably
        googleOptions.CorrelationCookie.SecurePolicy = builder.Environment.IsDevelopment() 
            ? CookieSecurePolicy.SameAsRequest 
            : CookieSecurePolicy.Always;
        googleOptions.CorrelationCookie.SameSite = SameSiteMode.Lax; // Must be Lax for OAuth to work
        googleOptions.CorrelationCookie.HttpOnly = true;
        googleOptions.CorrelationCookie.IsEssential = true; // Bypass cookie consent for auth
        
        // Request email, profile and birthday scopes
        googleOptions.Scope.Add("email");
        googleOptions.Scope.Add("profile");
        googleOptions.Scope.Add("https://www.googleapis.com/auth/user.birthday.read");
        
        // Map birthday claim
        googleOptions.ClaimActions.MapJsonKey("urn:google:birthday", "birthday");
        
        // OAuth Events with enhanced error logging
        googleOptions.Events.OnRemoteFailure = context =>
        {
            var logger = context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>()
                .CreateLogger("GoogleAuth");
            
            logger.LogError(context.Failure, "Google OAuth remote failure: {Message}. Request path: {Path}",
                context.Failure?.Message ?? "Unknown error",
                context.Request.Path);
            
            // Log correlation cookie info for debugging
            var correlationCookie = context.Request.Cookies
                .FirstOrDefault(c => c.Key.StartsWith(".AspNetCore.Correlation"));
            logger.LogWarning("Correlation cookie present: {Present}, All cookies: {Cookies}", 
                !string.IsNullOrEmpty(correlationCookie.Key),
                string.Join(", ", context.Request.Cookies.Keys));
            
            context.Response.Redirect($"/Account/Login?error={Uri.EscapeDataString(context.Failure?.Message ?? "Authentication failed")}");
            context.HandleResponse();
            return Task.CompletedTask;
        };
        
        // Force account selection even if user is already logged in (for logout support)
        googleOptions.Events.OnRedirectToAuthorizationEndpoint = context =>
        {
            context.Response.Redirect(context.RedirectUri + "&prompt=select_account");
            return Task.CompletedTask;
        };
    });
}

// Facebook Authentication
var facebookAppId = builder.Configuration["Authentication:Facebook:AppId"];
var facebookAppSecret = builder.Configuration["Authentication:Facebook:AppSecret"];
if (!string.IsNullOrEmpty(facebookAppId) && !string.IsNullOrEmpty(facebookAppSecret))
{
    authBuilder.AddFacebook(facebookOptions =>
    {
        facebookOptions.AppId = facebookAppId;
        facebookOptions.AppSecret = facebookAppSecret;
        facebookOptions.CallbackPath = "/signin-facebook";
        facebookOptions.SaveTokens = true;
        
        // Request email, public_profile and birthday permissions
        facebookOptions.Scope.Add("email");
        facebookOptions.Scope.Add("public_profile");
        facebookOptions.Scope.Add("user_birthday");
        
        // Map fields
        facebookOptions.Fields.Add("name");
        facebookOptions.Fields.Add("email");
        facebookOptions.Fields.Add("picture");
        facebookOptions.Fields.Add("birthday");
        
        // Map birthday claim
        facebookOptions.ClaimActions.MapJsonKey(ClaimTypes.DateOfBirth, "birthday");
        
        // Force re-authentication even if user is already logged in (for logout support)
        facebookOptions.Events.OnRedirectToAuthorizationEndpoint = context =>
        {
            context.Response.Redirect(context.RedirectUri + "&auth_type=reauthenticate");
            return Task.CompletedTask;
        };
    });
}

// Apple Authentication (only add if all credentials are present)
var appleClientId = builder.Configuration["Authentication:Apple:ClientId"];
var appleTeamId = builder.Configuration["Authentication:Apple:TeamId"];
var appleKeyId = builder.Configuration["Authentication:Apple:KeyId"];
var applePrivateKey = builder.Configuration["Authentication:Apple:PrivateKey"];

if (!string.IsNullOrEmpty(appleClientId) && !string.IsNullOrEmpty(appleTeamId) && 
    !string.IsNullOrEmpty(appleKeyId) && !string.IsNullOrEmpty(applePrivateKey))
{
    authBuilder.AddApple(appleOptions =>
    {
        appleOptions.ClientId = appleClientId;
        appleOptions.TeamId = appleTeamId;
        appleOptions.KeyId = appleKeyId;
        appleOptions.CallbackPath = "/signin-apple";
        appleOptions.SaveTokens = true;
        appleOptions.GenerateClientSecret = true;
        
        // Configure private key
        appleOptions.PrivateKey = (keyId, cancellationToken) =>
        {
            return Task.FromResult<ReadOnlyMemory<char>>(applePrivateKey.AsMemory());
        };
    });
}

// Configure External Authentication Cookie (required for OAuth state preservation)
builder.Services.ConfigureExternalCookie(options =>
{
    options.Cookie.HttpOnly = true;
    options.Cookie.Name = "Kokomija.External";
    options.Cookie.SecurePolicy = builder.Environment.IsDevelopment() 
        ? CookieSecurePolicy.SameAsRequest 
        : CookieSecurePolicy.Always;
    // IMPORTANT: SameSite.Lax is required for OAuth redirects to work properly
    // SameSite.None causes correlation failures because the cookie isn't sent back
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.Cookie.IsEssential = true; // Always essential for authentication
});

// Configure Cookie settings
builder.Services.ConfigureApplicationCookie(options =>
{
    options.LoginPath = "/Account/Login";
    options.LogoutPath = "/Account/Logout";
    options.AccessDeniedPath = "/Account/AccessDenied";
    options.ExpireTimeSpan = TimeSpan.FromDays(30);
    options.SlidingExpiration = true;
    options.Cookie.HttpOnly = true;
    options.Cookie.Name = "Kokomija.Auth";
    // HTTPS only in production; development runs on plain HTTP
    options.Cookie.SecurePolicy = builder.Environment.IsDevelopment()
        ? CookieSecurePolicy.SameAsRequest
        : CookieSecurePolicy.Always;
    // Lax, not Strict: Strict drops this cookie on any arrival from another site, so a buyer coming back from Stripe, or
    // anyone following a link from an e-mail, would look signed out. Nothing signed-in changes data on a GET.
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.Cookie.IsEssential = true;
    
    // A staff account can refund, delete, change prices or write to every subscriber, so its session ends with the browser,
    // or after 12 idle hours
    options.Events.OnSigningIn = context =>
    {
        if (StaffRoles.IsStaff(context.Principal))
        {
            context.Properties.IsPersistent = false;
            context.Properties.ExpiresUtc = DateTimeOffset.UtcNow.AddHours(12);
        }
        return Task.CompletedTask;
    };

    // One place for every way of signing in: the account's language, theme and cookie choices reach this device. A failure here
    // must never stop the sign-in itself.
    options.Events.OnSignedIn = async context =>
    {
        try
        {
            var services = context.HttpContext.RequestServices;
            var user = await services.GetRequiredService<UserManager<ApplicationUser>>().GetUserAsync(context.Principal!);
            if (user != null) await services.GetRequiredService<IUserChoiceService>().ReconcileAsync(context.HttpContext, user);
        }
        catch (Exception ex)
        {
            context.HttpContext.RequestServices.GetRequiredService<ILogger<Program>>().LogError(ex, "Saved choices could not be applied at sign-in");
        }
    };

    // Handle authentication timeout gracefully
    options.Events.OnRedirectToLogin = context =>
    {
        // Preserve the original URL as return URL
        var returnUrl = context.Request.Path + context.Request.QueryString;
        context.Response.Redirect($"/Account/Login?ReturnUrl={Uri.EscapeDataString(returnUrl)}");
        return Task.CompletedTask;
    };
    
    options.Events.OnRedirectToAccessDenied = context =>
    {
        var returnUrl = context.Request.Path + context.Request.QueryString;
        context.Response.Redirect($"/Account/AccessDenied?ReturnUrl={Uri.EscapeDataString(returnUrl)}");
        return Task.CompletedTask;
    };
});

// Configure Localization
var supportedCultures = builder.Configuration.GetSection("Localization:SupportedCultures").Get<string[]>() 
    ?? new[] { "pl-PL", "en-US" };
var defaultCulture = builder.Configuration.GetValue<string>("Localization:DefaultCulture") ?? "en-US";

builder.Services.AddLocalization();

// Add MVC with view localization support
// Every POST needs the anti-forgery token unless it says otherwise: the two signed webhooks do
builder.Services.AddControllersWithViews(options =>
    {
        options.Filters.Add(new Microsoft.AspNetCore.Mvc.AutoValidateAntiforgeryTokenAttribute());
        // Who did what in the panel: every change on an Admin* page that went through (StaffAction)
        options.Filters.Add<StaffActionRecorder>();
        // Tick boxes posted as "1" or "on" read as yes instead of stopping the page (LenientBooleans)
        options.ModelBinderProviders.Insert(0, new Kokomija.LenientBooleanBinderProvider());
    })
    .AddViewLocalization(Microsoft.AspNetCore.Mvc.Razor.LanguageViewLocationExpanderFormat.Suffix)
    .AddDataAnnotationsLocalization(options =>
        options.DataAnnotationLocalizerProvider = (_, factory) => factory.Create(typeof(Kokomija.Resources.SharedResources.SharedResources)));

// Polish letters go out as themselves ("miękkie"), not as entities ("mi&#x119;kkie"): every page is lighter and its titles and
// descriptions read as written. <, >, &, quotes and apostrophes are still encoded, so nothing changes for safety.
builder.Services.Configure<Microsoft.Extensions.WebEncoders.WebEncoderOptions>(options =>
    options.TextEncoderSettings = new System.Text.Encodings.Web.TextEncoderSettings(System.Text.Unicode.UnicodeRanges.All));

builder.Services.Configure<RequestLocalizationOptions>(options =>
{
    options.DefaultRequestCulture = new Microsoft.AspNetCore.Localization.RequestCulture(defaultCulture);
    options.SupportedCultures = supportedCultures.Select(c => new System.Globalization.CultureInfo(c)).ToList();
    options.SupportedUICultures = supportedCultures.Select(c => new System.Globalization.CultureInfo(c)).ToList();
    options.FallBackToParentCultures = true;
    options.FallBackToParentUICultures = true;
    
    // Clear default providers and add in order of priority:
    // 1. The /pl/ or /en/ prefix of the address (the whole page follows it)
    // 2. Query string (?culture=pl-PL)
    // 3. Cookie (the shopper's choice from the language switch)
    // 4. Geo/Language detection (Polish for Poland, English for others)
    options.RequestCultureProviders.Clear();
    options.RequestCultureProviders.Add(new Kokomija.Services.UrlCultureProvider());
    options.RequestCultureProviders.Add(new Microsoft.AspNetCore.Localization.QueryStringRequestCultureProvider());
    options.RequestCultureProviders.Add(new Microsoft.AspNetCore.Localization.CookieRequestCultureProvider());
    options.RequestCultureProviders.Add(new Kokomija.Services.GeoLocationCultureProvider());
});

// Register Unit of Work (provides all repositories)
builder.Services.AddScoped<IUnitOfWork, UnitOfWork>();

// Configure Stripe
StripeConfiguration.ApiKey = builder.Configuration["Stripe:SecretKey"];
builder.Services.AddScoped<IStripeService, StripeService>();
builder.Services.AddScoped<ICouponStripeLink, CouponStripeLink>();
builder.Services.AddScoped<ICouponEligibilityService, CouponEligibility>();
builder.Services.AddScoped<ICompanyProfileService, CompanyProfileService>();
builder.Services.AddScoped<IReviewWordList, ReviewWordList>();
builder.Services.AddScoped<ISupportService, SupportService>();
builder.Services.AddScoped<ISupportNotifier, SupportNotifier>();
builder.Services.AddScoped<IWithdrawalService, WithdrawalService>();
builder.Services.AddScoped<IOrderCancellation, OrderCancellation>();
builder.Services.AddScoped<IOrderNotifier, OrderNotifier>();
// Carrier labels: one plug-in per carrier behind ICarrierLabelProvider. A new carrier is one more line here.
builder.Services.AddHttpClient(Kokomija.Services.Carriers.InPostLabelProvider.ClientName);
builder.Services.AddScoped<Kokomija.Services.Carriers.ICarrierLabelProvider, Kokomija.Services.Carriers.InPostLabelProvider>();
builder.Services.AddScoped<Kokomija.Services.Carriers.IShipmentLabelService, Kokomija.Services.Carriers.ShipmentLabelService>();
// Real payments ask a carrier's real system, test payments its test system (CarrierAccess.cs)
builder.Services.AddSingleton<Kokomija.Services.Carriers.ICarrierAccess, Kokomija.Services.Carriers.CarrierAccess>();
builder.Services.AddScoped<IStripeCustomerService, StripeCustomerService>();
builder.Services.AddScoped<IStripeProductSeeder, StripeProductSeeder>();
builder.Services.AddScoped<IStripePayoutService, StripePayoutService>();
builder.Services.AddScoped<IPriceHistoryService, PriceHistoryService>();
builder.Services.AddScoped<IShippingRateSyncService, ShippingRateSyncService>();
// Test to live (or a new Stripe account): the account check and the sync that brings the shop to Stripe (StripeSync.cs)
builder.Services.AddScoped<IStripeAccount, StripeAccount>();
builder.Services.AddScoped<IStripeAccountSwitch, StripeAccountSwitch>();
builder.Services.AddScoped<IStripeSync, StripeSync>();

// Register Cookie Consent Service
builder.Services.AddScoped<ICookieConsentService, CookieConsentService>();
builder.Services.AddScoped<IUserChoiceService, UserChoiceService>();

// Register Email Service (SMTP)
builder.Services.AddScoped<IEmailService, EmailService>();
// The e-mail log and the Stripe event record write through their own database scopes (Business/Services)
builder.Services.AddSingleton<IEmailLogBook, EmailLogBook>();
builder.Services.AddSingleton<IStripeEventLedger, StripeEventLedger>();
builder.Services.AddScoped<IStripeEventProcessor, StripeEventProcessor>();

// Register Return Request Service
builder.Services.AddScoped<IReturnPhotos, ReturnPhotos>();
builder.Services.AddScoped<IReturnRequestService, ReturnRequestService>();

// Register Shipping Service
builder.Services.AddScoped<IShippingService, ShippingService>();

// Register Carrier API Service
builder.Services.AddScoped<ICarrierApiService, CarrierApiService>();

// Register Tax Service

// Register Wishlist Notification Service
// Wishlist alerts and newsletter announcements (Business/Services/WishlistAlerts, NewsletterService)
builder.Services.AddSingleton<ShopLinks>();
builder.Services.AddSingleton<AlertLinks>();
builder.Services.AddScoped<IWishlistAlertService, WishlistAlertService>();
builder.Services.AddScoped<INewsletterService, NewsletterService>();

// Register Localized URL Service
builder.Services.AddScoped<ILocalizedUrlService, LocalizedUrlService>();
builder.Services.AddScoped<ILanguageUrlService, LanguageUrlService>();
builder.Services.AddScoped<IProductListingService, ProductListingService>();
builder.Services.AddScoped<IOrderConfirmationSender, OrderConfirmationSender>();

// Header / footer data (categories, free-shipping threshold), shared within a request
builder.Services.AddScoped<IStorefrontNavigationService, StorefrontNavigationService>();
builder.Services.AddScoped<ICategoryRemoval, CategoryRemoval>();
builder.Services.AddScoped<ICategoryPicks, CategoryPicks>();
builder.Services.AddScoped<IHomeDoorsService, HomeDoorsService>();
builder.Services.AddScoped<ISitemapService, SitemapService>();
builder.Services.AddScoped<IAdminWorkService, AdminWorkService>();
builder.Services.AddScoped<IAdminSetupService, AdminSetupService>();
builder.Services.AddScoped<IProductDraftService, ProductDraftService>(); // "Add a product" drafts and publishing (admin 4.2) // what waits for the staff: admin menu badges and the dashboard

// Orders are created from paid Checkout Sessions (webhook first, success page as a fallback), exactly once
builder.Services.AddScoped<ICheckoutSessionReader, StripeCheckoutSessionReader>();
builder.Services.AddScoped<IOrderFulfillmentService, OrderFulfillmentService>();
builder.Services.AddScoped<IOrderRefundService, OrderRefundService>(); // one refund rule: webhook, admin button, returns

// Add background services
builder.Services.AddHostedService<Kokomija.BackgroundServices.WishlistAlertWorker>();
builder.Services.AddHostedService<Kokomija.BackgroundServices.NewsletterWorker>();
builder.Services.AddHostedService<Kokomija.BackgroundServices.TempFileCleanupWorker>();
builder.Services.AddHostedService<Kokomija.BackgroundServices.EarningsReportWorker>();
builder.Services.AddHostedService<Kokomija.BackgroundServices.AutomaticPayoutWorker>();

// Email Template and Protection Services
builder.Services.AddScoped<IEmailTemplateService, EmailTemplateService>();
builder.Services.AddScoped<IShopInquiryService, ShopInquiryService>(); // contact form and assistant quote requests → shop inbox
builder.Services.AddScoped<IPublicCouponService, PublicCouponService>(); // coupons a shopper may be shown (checkout honours them)
builder.Services.AddScoped<IPromotionReader, PromotionReader>();       // Promocja: sale prices (PromotionRules)
builder.Services.AddScoped<IPromotionPrices, PromotionPrices>();       // the same, kept with the catalogue for shop pages
builder.Services.AddScoped<IStorefrontPricing, StorefrontPricing>();     // card and product page prices
builder.Services.AddScoped<IProductPageService, ProductPageService>();
builder.Services.AddScoped<IProductCardService, ProductCardService>();   // a page's cards in three queries
builder.Services.AddScoped<IDeveloperRequestService, DeveloperRequestService>();   // staff → developer (a new 3D object)
builder.Services.AddScoped<IProductCodeFinder, ProductCodeFinder>();               // a scanned or typed EAN, SKU or QR code → its product
builder.Services.AddScoped<ISmtpProtectionService, SmtpProtectionService>();

// Email Health Check and SMTP Protection Background Workers
builder.Services.AddHostedService<SmtpProtectionWorker>();
// One report to the developer every three months: e-mail, outside services, files removed
builder.Services.AddScoped<ISystemReportLedger, SystemReportLedger>();
builder.Services.AddHostedService<Kokomija.BackgroundServices.SystemReportWorker>();
builder.Services.AddHostedService<Kokomija.BackgroundServices.ReturnRequestCleanupWorker>();
builder.Services.AddScoped<ILowStockAlert, LowStockAlert>();
builder.Services.AddScoped<IStaffActivity, StaffActivity>();   // the team and who did what (Zespół, an order's history)
builder.Services.AddHostedService<Kokomija.BackgroundServices.LowStockWorker>();   // "Kończy się towar" to the shop, daily, when something new
builder.Services.AddHostedService<Kokomija.BackgroundServices.LogCleanupWorker>();
builder.Services.AddHostedService<Kokomija.BackgroundServices.BusinessRecheckWorker>();
builder.Services.AddHostedService<Kokomija.BackgroundServices.ShipmentLabelWorker>();

// Register Cloudflare Turnstile Service
builder.Services.AddHttpClient(); // Required for TurnstileService
builder.Services.AddScoped<ITurnstileService, TurnstileService>();

// Register Disposable Email blocking service
builder.Services.AddSingleton<IDisposableEmailService, DisposableEmailService>();

// Register Resource Service (Dynamic translations with live reload)
builder.Services.AddSingleton<IResourceService, ResourceService>();

// Register Admin Commission Service

// Register Site Control Service (Emergency closure)
builder.Services.AddScoped<ISiteControlService, SiteControlService>();

builder.Services.AddScoped<IPaymentQrService, PaymentQrService>();

// Register Carousel Service (Homepage and category carousels)
builder.Services.AddScoped<ICarouselService, CarouselService>();
builder.Services.AddScoped<ICarouselImageService, CarouselImageService>();

// Register Blog Image Service (Blog image upload and management)
builder.Services.AddScoped<IBlogImageService, BlogImageService>();
builder.Services.AddScoped<IBlogService, BlogService>();
builder.Services.AddScoped<IBlogPageService, BlogPageService>();
builder.Services.AddHostedService<BlogCleanupService>();

// Register NIP Validation Service (Polish VAT/NIP verification for B2B)
builder.Services.AddHttpClient("NIPValidation");
builder.Services.AddScoped<INIPValidationService, NIPValidationService>();

// Register Category Image Service (Category image upload and management)
builder.Services.AddScoped<ICategoryImageService, CategoryImageService>();

// Register Product Image Service (Product image upload and management)
builder.Services.AddScoped<IProductImageService, ProductImageService>();
// Photos on pages: their WebP sizes (PhotoTagHelper, kk-photo), remembered by the catalog and made by the worker
builder.Services.AddSingleton<IPhotoCatalog, PhotoCatalog>();
builder.Services.AddSingleton<Kokomija.BackgroundServices.PhotoSizesProgress>();
builder.Services.AddHostedService<Kokomija.BackgroundServices.PhotoSizesWorker>();

// Register Localization Service (Translation wrapper with logging)
builder.Services.AddScoped<ILocalizationService, LocalizationService>();

// Register Translation Management Service (Live resx editor)
builder.Services.AddScoped<ITranslationManagementService, TranslationManagementService>();

// Register Auto Translation Service (Product/content auto-translation)
builder.Services.AddScoped<IAutoTranslationService, AutoTranslationService>();

// Add session support (required for cart, emergency access, etc.)
builder.Services.AddSession(options =>
{
    options.IdleTimeout = TimeSpan.FromMinutes(30);
    options.Cookie.HttpOnly = true;
    options.Cookie.IsEssential = true; // GDPR: Session cookies are essential
    options.Cookie.Name = "Kokomija.Session";
    // Use HTTPS in production, allow HTTP in development for OAuth testing
    options.Cookie.SecurePolicy = builder.Environment.IsDevelopment() 
        ? CookieSecurePolicy.SameAsRequest 
        : CookieSecurePolicy.Always;
    options.Cookie.SameSite = SameSiteMode.Lax;
});

// Configure Cookie Policy Options (enforce secure cookies)
builder.Services.Configure<CookiePolicyOptions>(options =>
{
    options.MinimumSameSitePolicy = SameSiteMode.Lax;
    options.CheckConsentNeeded = context => false;
});

// Stripe objects are brought up to date after the app starts, not before it can answer
builder.Services.AddHostedService<Kokomija.BackgroundServices.StripeStartupSync>();

// Pages go out compressed, at the balanced level rather than the fastest (a page is made once and read over a phone's
// connection). Static files are sent as the copies publishing compressed (UsePrecompressedStaticFiles), not again here.
builder.Services.AddResponseCompression(options =>
{
    options.EnableForHttps = true;
    options.Providers.Add<Microsoft.AspNetCore.ResponseCompression.BrotliCompressionProvider>();
    options.Providers.Add<Microsoft.AspNetCore.ResponseCompression.GzipCompressionProvider>();
});
builder.Services.Configure<Microsoft.AspNetCore.ResponseCompression.BrotliCompressionProviderOptions>(
    options => options.Level = System.IO.Compression.CompressionLevel.Optimal);
builder.Services.Configure<Microsoft.AspNetCore.ResponseCompression.GzipCompressionProviderOptions>(
    options => options.Level = System.IO.Compression.CompressionLevel.Optimal);

// Limits per address. Numbers are generous for people and low for scripts; change them in RateLimit:* without a release
// Every cookie travels over HTTPS only in production, the framework's own (anti-forgery, TempData) included
builder.Services.Configure<CookiePolicyOptions>(options =>
{
    if (!builder.Environment.IsDevelopment()) options.Secure = CookieSecurePolicy.Always;
});

// A changed role or a removed account counts within 5 minutes (the security stamp is checked that often), not 30
builder.Services.Configure<SecurityStampValidatorOptions>(options => options.ValidationInterval = TimeSpan.FromMinutes(5));

// The developer pages (commission, earnings, Stripe events) open only for the Root account named in Developer:Email
// (production: the DEVELOPER_EMAIL secret, else ROOT_USER_EMAIL), never for a Root role given to someone else. With no
// address configured they stay closed to everyone.
var developerEmail = builder.Configuration["Developer:Email"];
if (string.IsNullOrWhiteSpace(developerEmail)) developerEmail = builder.Configuration["RootUser:Email"];
builder.Services.AddAuthorizationBuilder()
    .AddPolicy(StaffRoles.DeveloperPolicy, policy => policy
        .RequireRole(StaffRoles.Root)
        .RequireAssertion(context => StaffRoles.IsDeveloper(context.User, developerEmail)));

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = (context, _) =>
    {
        context.HttpContext.Response.Headers.RetryAfter = "60";
        return ValueTask.CompletedTask;
    };

    void Limit(string name, int perMinute) => options.AddPolicy(name, context =>
        System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new System.Threading.RateLimiting.FixedWindowRateLimiterOptions
            {
                PermitLimit = builder.Configuration.GetValue($"RateLimit:{name}", perMinute),
                Window = TimeSpan.FromMinutes(1)
            }));

    Limit("signin", 10);
    Limit("forms", 10);
    Limit("checkout", 20);
    Limit("webhook", 300);
});

var app = builder.Build();

// Seed database with roles and admin user
using (var scope = app.Services.CreateScope())
{
    var services = scope.ServiceProvider;
    var logger = services.GetRequiredService<ILogger<Program>>();
    
    try
    {
        var context = services.GetRequiredService<ApplicationDbContext>();
        
        // Production migrates in deploy.yml, after a backup. Here it would run with no backup, and a failure would only
        // reach the log while the site carried on with the old tables.
        if (app.Environment.IsDevelopment() && context.Database.GetPendingMigrations().Any())
        {
            logger.LogInformation("Applying pending migrations...");
            context.Database.Migrate();
        }
        
        // Seed Identity data (roles and admin user)
        logger.LogInformation("Seeding Identity data...");
        await IdentitySeeder.EnsureDatabaseSeededAsync(services, builder.Configuration);
        logger.LogInformation("Database seeding completed successfully.");
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "An error occurred while migrating or seeding the database.");
        // Don't throw in production, just log the error
        if (builder.Environment.IsDevelopment())
        {
            throw;
        }
    }
}

// Configure the HTTP request pipeline.

// CRITICAL: ForwardedHeaders must come FIRST in the pipeline
// This is essential for OAuth callbacks behind IIS/reverse proxy
// It allows the app to correctly determine the original scheme (HTTPS) and host
// The scheme is read from any proxy: wrong, it would only cause a redirect. A forged client address or host is worse (it
// dodges the rate limits and poisons links in e-mails), so those come only from Proxy:KnownProxies, plus loopback, which is
// how IIS hands requests to the app.
var scheme = new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.XForwardedProto };
scheme.KnownIPNetworks.Clear();
scheme.KnownProxies.Clear();
app.UseForwardedHeaders(scheme);

var clientAddress = new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedHost };
foreach (var proxy in app.Configuration.GetSection("Proxy:KnownProxies").Get<string[]>() ?? Array.Empty<string>())
{
    clientAddress.KnownProxies.Add(System.Net.IPAddress.Parse(proxy));
}
app.UseForwardedHeaders(clientAddress);

// Behind Cloudflare: the shopper's address from Cloudflare's own header, and only on a connection from Cloudflare's ranges
// (BehindCloudflare). Without it every shopper had Cloudflare's address and they all shared the rate limits.
app.UseForwardedHeaders(BehindCloudflare.ClientAddress());

// One address for the whole site: Google, cookies and links all treat www as a different one
if (!app.Environment.IsDevelopment())
{
    app.UseRewriter(new RewriteOptions().AddRedirectToNonWwwPermanent());
}

// Health probe for the deploy smoke check (.github/workflows/deploy.yml) and uptime monitors.
// Mapped before HTTPS redirection, localized-URL redirects and the site-closure middleware
// so none of them can intercept it. 200 = database reachable, 503 = not.
app.Map("/health", health => health.Run(async context =>
{
    var healthy = false;
    try
    {
        var db = context.RequestServices.GetRequiredService<ApplicationDbContext>();
        healthy = await db.Database.CanConnectAsync(context.RequestAborted);
    }
    catch (Exception ex)
    {
        context.RequestServices.GetRequiredService<ILogger<Program>>()
            .LogWarning(ex, "Health check could not reach the database");
    }

    context.Response.StatusCode = healthy ? StatusCodes.Status200OK : StatusCodes.Status503ServiceUnavailable;
    context.Response.Headers.CacheControl = "no-store";
    await context.Response.WriteAsJsonAsync(new { status = healthy ? "Healthy" : "Unhealthy" });
}));

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
    app.UseHttpsRedirection();
}

// Not while developing: dotnet watch can't add its refresh script to a compressed page, and says so on every request
if (!app.Environment.IsDevelopment())
{
    app.UseResponseCompression();
}

// Security headers on everything, static files included
app.UseSecurityHeaders();

// Friendly 404 / error pages for people; API calls and script requests keep their bare status codes
app.UseWhen(
    ctx => !ctx.Request.Path.StartsWithSegments("/api") && ctx.Request.Headers.XRequestedWith != "XMLHttpRequest",
    branch => branch.UseStatusCodePagesWithReExecute("/Home/Status/{0}"));

// Serve static files (needed for runtime-uploaded images like blog images), the published Brotli/gzip copy when there is one
app.UsePrecompressedStaticFiles(app.Environment);
app.UseStaticFiles(new StaticFileOptions
{
    ContentTypeProvider = new PrecompressedStaticFiles.ContentTypes(),
    OnPrepareResponse = ctx =>
    {
        // A file asked for with its version (?v=…, asp-append-version) never changes under that address, and neither does a
        // font: the browser keeps them for a year and asks for nothing. Photos keep their name when replaced, so a month.
        var request = ctx.Context.Request;
        if (request.Query.ContainsKey("v") || request.Path.StartsWithSegments("/fonts"))
        {
            ctx.Context.Response.Headers.CacheControl = "public,max-age=31536000,immutable";
        }
        else if (request.Path.StartsWithSegments("/img") || request.Path.StartsWithSegments("/lib"))
        {
            ctx.Context.Response.Headers.CacheControl = "public,max-age=2592000";
        }
    }
});

// Enable cookie policy (required for secure cookies in production HTTPS)
app.UseCookiePolicy();

// Add localization support
var localizationOptions = app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<RequestLocalizationOptions>>();
app.UseRequestLocalization(localizationOptions.Value);

// Add localized URL redirection (redirects / to /en/home or /pl/strona-glowna based on culture)
app.UseLocalizedUrls();

// Add session before routing
app.UseSession();

app.UseRouting();

app.UseRateLimiter();

app.UseAuthentication();
app.UseAuthorization();

// IMPORTANT: Site Closure Middleware must run AFTER authentication
// so it can check if user is Admin/Root
app.UseMiddleware<SiteClosureCheckMiddleware>();


app.MapStaticAssets();

// SEO-friendly localized routes for key pages. They answer /pl/… and /en/… addresses but never build links:
// asp-action / RedirectToAction("Login", "Account") would otherwise always produce the Polish address (the first
// route that matches), even on an English page. Links come out as /Account/Login, and LocalizedUrlMiddleware sends
// them to the address in the shopper's language.
var localizedPage = new Microsoft.AspNetCore.Routing.SuppressLinkGenerationMetadata();
// Maintenance pages
app.MapControllerRoute(
    name: "en-maintenance",
    pattern: "en/in-maintenance",
    defaults: new { controller = "Home", action = "Maintenance", culture = "en" })
    .WithMetadata(localizedPage);

app.MapControllerRoute(
    name: "pl-maintenance",
    pattern: "pl/w-trakcie-konserwacji",
    defaults: new { controller = "Home", action = "Maintenance", culture = "pl" })
    .WithMetadata(localizedPage);

// Polish routes
app.MapControllerRoute(
    name: "pl-home",
    pattern: "pl/strona-glowna",
    defaults: new { controller = "Home", action = "Index", culture = "pl" })
    .WithMetadata(localizedPage);

app.MapControllerRoute(
    name: "pl-login",
    pattern: "pl/logowanie",
    defaults: new { controller = "Account", action = "Login", culture = "pl" })
    .WithMetadata(localizedPage);

app.MapControllerRoute(
    name: "pl-register",
    pattern: "pl/rejestracja",
    defaults: new { controller = "Account", action = "Register", culture = "pl" })
    .WithMetadata(localizedPage);

app.MapControllerRoute(
    name: "pl-products",
    pattern: "pl/produkty/{id?}",
    defaults: new { controller = "Product", action = "Index", culture = "pl" })
    .WithMetadata(localizedPage);

app.MapControllerRoute(
    name: "pl-sale",
    pattern: "pl/promocje",
    defaults: new { controller = "Product", action = "Sale", culture = "pl" })
    .WithMetadata(localizedPage);

app.MapControllerRoute(
    name: "en-sale",
    pattern: "en/sale",
    defaults: new { controller = "Product", action = "Sale", culture = "en" })
    .WithMetadata(localizedPage);

app.MapControllerRoute(
    name: "pl-category",
    pattern: "pl/kategoria/{slug}",
    defaults: new { controller = "Product", action = "Category", culture = "pl" })
    .WithMetadata(localizedPage);

app.MapControllerRoute(
    name: "pl-faq",
    pattern: "pl/faq",
    defaults: new { controller = "Home", action = "FAQ", culture = "pl" })
    .WithMetadata(localizedPage);

app.MapControllerRoute(
    name: "pl-withdrawal",
    pattern: "pl/odstapienie-od-umowy",
    defaults: new { controller = "Withdrawal", action = "Index", culture = "pl" })
    .WithMetadata(localizedPage);

app.MapControllerRoute(
    name: "en-withdrawal",
    pattern: "en/withdrawal",
    defaults: new { controller = "Withdrawal", action = "Index", culture = "en" })
    .WithMetadata(localizedPage);

app.MapControllerRoute(
    name: "pl-contact",
    pattern: "pl/kontakt",
    defaults: new { controller = "Home", action = "Contact", culture = "pl" })
    .WithMetadata(localizedPage);

app.MapControllerRoute(
    name: "pl-blog",
    pattern: "pl/blog",
    defaults: new { controller = "Blog", action = "Index", culture = "pl" })
    .WithMetadata(localizedPage);

// English routes
app.MapControllerRoute(
    name: "en-home",
    pattern: "en/home",
    defaults: new { controller = "Home", action = "Index", culture = "en" })
    .WithMetadata(localizedPage);

app.MapControllerRoute(
    name: "en-login",
    pattern: "en/login",
    defaults: new { controller = "Account", action = "Login", culture = "en" })
    .WithMetadata(localizedPage);

app.MapControllerRoute(
    name: "en-register",
    pattern: "en/sign-up",
    defaults: new { controller = "Account", action = "Register", culture = "en" })
    .WithMetadata(localizedPage);

app.MapControllerRoute(
    name: "en-products",
    pattern: "en/products/{id?}",
    defaults: new { controller = "Product", action = "Index", culture = "en" })
    .WithMetadata(localizedPage);

app.MapControllerRoute(
    name: "en-category",
    pattern: "en/category/{slug}",
    defaults: new { controller = "Product", action = "Category", culture = "en" })
    .WithMetadata(localizedPage);

app.MapControllerRoute(
    name: "en-faq",
    pattern: "en/faq",
    defaults: new { controller = "Home", action = "FAQ", culture = "en" })
    .WithMetadata(localizedPage);

app.MapControllerRoute(
    name: "en-contact",
    pattern: "en/contact",
    defaults: new { controller = "Home", action = "Contact", culture = "en" })
    .WithMetadata(localizedPage);

app.MapControllerRoute(
    name: "en-blog",
    pattern: "en/blog",
    defaults: new { controller = "Blog", action = "Index", culture = "en" })
    .WithMetadata(localizedPage);


// Default route (fallback)
app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}")
    .WithStaticAssets();

// Shipping rates reach Stripe with the rest after the start (StripeStartupSync), after the account check
using (var scope = app.Services.CreateScope())
{
    var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();

    // Sync shipping provider API keys from configuration
    try
    {
        logger.LogInformation("Syncing shipping provider API keys from configuration...");
        var shippingService = scope.ServiceProvider.GetRequiredService<IShippingService>();
        var configuration = scope.ServiceProvider.GetRequiredService<IConfiguration>();
        await shippingService.SyncApiKeysFromConfigurationAsync(configuration);
        logger.LogInformation("API keys sync completed successfully");
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "Failed to sync API keys from configuration");
        // Don't fail the app startup if API key sync fails
    }
}

// Register cleanup handler for temp files on application shutdown
var lifetime = app.Services.GetRequiredService<IHostApplicationLifetime>();
lifetime.ApplicationStopping.Register(() =>
{
    using var scope = app.Services.CreateScope();
    var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
    
    try
    {
        logger.LogInformation("Application stopping - cleaning up temp files...");
        
        // Clean up blog temp files
        var blogImageService = scope.ServiceProvider.GetRequiredService<IBlogImageService>();
        blogImageService.ClearOldTempFilesAsync(0).Wait(); // Clean ALL temp files on shutdown
        
        logger.LogInformation("Temp file cleanup completed on shutdown");
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "Error during temp file cleanup on shutdown");
    }
});

app.Run();

// Database Provider Factory Method
static IDatabaseProvider GetDatabaseProvider(IConfiguration configuration)
{
    var providerName = configuration.GetValue<string>("Database:Provider") ?? "SqlServer";

    return providerName.ToLowerInvariant() switch
    {
        "sqlserver" => new SqlServerProvider(),
        // Uncomment after installing and enabling the respective provider in DatabaseProviders.cs
        // "postgresql" or "postgres" => new PostgreSqlProvider(),
        // "mysql" => new MySqlProvider(),
        // "sqlite" => new SqliteProvider(),
        _ => throw new NotSupportedException(
            $"Database provider '{providerName}' is not supported or not enabled. " +
            $"Currently enabled: SqlServer. " +
            $"To enable other providers, see Data/Providers/DatabaseProviders.cs")
    };
}
