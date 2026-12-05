using Microsoft.AspNetCore.RateLimiting;
using Kokomija.Data;
using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Kokomija.Models.ViewModels.Account;
using Kokomija.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;

namespace Kokomija.Controllers
{
    public class AccountController : Controller
    {
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly SignInManager<ApplicationUser> _signInManager;
        private readonly IStripeCustomerService _stripeCustomerService;
        private readonly IStripeService _stripeService;
        private readonly IUnitOfWork _unitOfWork;
        private readonly ILogger<AccountController> _logger;
        private readonly IReturnRequestService _returnRequestService;
        private readonly IEmailService _emailService;
        private readonly IConfiguration _configuration;
        private readonly INIPValidationService _nipValidationService;
        private readonly ApplicationDbContext _dbContext;
        private readonly ILocalizationService _localizationService;
        private readonly ITurnstileService _turnstileService;
        private readonly IDisposableEmailService _disposableEmailService;

        public AccountController(
            UserManager<ApplicationUser> userManager,
            SignInManager<ApplicationUser> signInManager,
            IStripeCustomerService stripeCustomerService,
            IStripeService stripeService,
            IUnitOfWork unitOfWork,
            ILogger<AccountController> logger,
            IReturnRequestService returnRequestService,
            IEmailService emailService,
            IConfiguration configuration,
            INIPValidationService nipValidationService,
            ApplicationDbContext dbContext,
            ILocalizationService localizationService,
            ITurnstileService turnstileService,
            IDisposableEmailService disposableEmailService)
        {
            _userManager = userManager;
            _signInManager = signInManager;
            _stripeCustomerService = stripeCustomerService;
            _stripeService = stripeService;
            _unitOfWork = unitOfWork;
            _logger = logger;
            _returnRequestService = returnRequestService;
            _emailService = emailService;
            _configuration = configuration;
            _nipValidationService = nipValidationService;
            _dbContext = dbContext;
            _localizationService = localizationService;
            _turnstileService = turnstileService;
            _disposableEmailService = disposableEmailService;
        }

        #region Login

        [HttpGet]
        public async Task<IActionResult> Login(string? returnUrl = null, string? culture = null, string? error = null)
        {
            // Handle OAuth error messages
            if (!string.IsNullOrEmpty(error))
            {
                TempData["ErrorMessage"] = $"Authentication failed: {error}";
                _logger.LogWarning("OAuth authentication error displayed: {Error}", error);
            }
            
            if (User.Identity?.IsAuthenticated == true)
            {
                return RedirectToAction("Index", "Home");
            }

            // Clear the existing external cookie to ensure a clean login process
            await HttpContext.SignOutAsync(IdentityConstants.ExternalScheme);

            ViewData["ReturnUrl"] = returnUrl;
            return View(new LoginViewModel { ReturnUrl = returnUrl });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [EnableRateLimiting("signin")]
        public async Task<IActionResult> Login(LoginViewModel model)
        {
            ViewData["ReturnUrl"] = model.ReturnUrl;

            if (!ModelState.IsValid)
            {
                return View(model);
            }

            var user = await _userManager.FindByEmailAsync(model.Email);
            if (user == null || !user.IsActive)
            {
                // The same work as checking a real password, so the delay doesn't reveal which addresses have accounts
                _userManager.PasswordHasher.HashPassword(new ApplicationUser(), model.Password);
                ModelState.AddModelError(string.Empty, _localizationService["SignIn_InvalidLogin"]);
                return View(model);
            }

            await SyncStaffCodeAsync(user);

            var result = await _signInManager.PasswordSignInAsync(
                user.UserName ?? user.Email ?? string.Empty,
                model.Password,
                model.RememberMe,
                lockoutOnFailure: true);

            if (result.Succeeded)
            {
                // Update last login
                user.LastLoginAt = DateTime.UtcNow;
                await _userManager.UpdateAsync(user);

                _logger.LogInformation("User {Email} logged in.", model.Email);

                // Store user ID for guest cart merge (will be handled by JavaScript on client side)
                HttpContext.Session.SetString("JustLoggedIn", "true");

                // Check if user is admin and redirect accordingly
                var roles = await _userManager.GetRolesAsync(user);
                if (roles.Contains("Admin"))
                {
                    return RedirectToAction("Index", "Admin");
                }

                // Redirect to return URL or home
                if (!string.IsNullOrEmpty(model.ReturnUrl) && Url.IsLocalUrl(model.ReturnUrl))
                {
                    return Redirect(model.ReturnUrl);
                }

                return RedirectToAction("Index", "Home");
            }

            // Identity answers "locked" and "not confirmed" before it looks at the password. A locked account gets the usual
            // answer and the password is never tested, or the lockout would tell an attacker when a guess was right. Only
            // the right password learns that the address still needs confirming; wrong ones count towards the lockout.
            if (result.IsLockedOut)
            {
                _logger.LogWarning("User {Email} account locked out.", model.Email);
            }
            else if (result.IsNotAllowed && !await _userManager.IsLockedOutAsync(user))
            {
                if (await _userManager.CheckPasswordAsync(user, model.Password))
                {
                    return RedirectToAction("RegisterConfirmation", new { email = user.Email });
                }
                await _userManager.AccessFailedAsync(user);
            }

            if (result.RequiresTwoFactor)
            {
                await SendStaffCodeAsync(user);
                return RedirectToAction(nameof(LoginWith2fa), new { returnUrl = model.ReturnUrl });
            }

            ModelState.AddModelError(string.Empty, _localizationService["SignIn_InvalidLogin"]);
            return View(model);
        }

        /// <summary>
        /// POST: staff sign-in on the maintenance page while the site is closed. One message for every failure, so
        /// the form doesn't reveal which addresses belong to staff; wrong passwords count towards the lockout.
        /// </summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        [EnableRateLimiting("signin")]
        public async Task<IActionResult> MaintenanceLogin(string email, string password, string? returnUrl = null)
        {
            var user = string.IsNullOrWhiteSpace(email) || string.IsNullOrEmpty(password) ? null : await _userManager.FindByEmailAsync(email);
            var isStaff = user != null && StaffRoles.AnyStaff(await _userManager.GetRolesAsync(user));

            if (user != null && isStaff)
            {
                await SyncStaffCodeAsync(user);
                var result = await _signInManager.PasswordSignInAsync(user, password, isPersistent: true, lockoutOnFailure: true);
                if (result.RequiresTwoFactor)
                {
                    await SendStaffCodeAsync(user);
                    return RedirectToAction(nameof(LoginWith2fa), new { returnUrl });
                }
                if (result.Succeeded)
                {
                    _logger.LogInformation("Staff {Email} signed in during maintenance mode", email);
                    return !string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl)
                        ? Redirect(returnUrl)
                        : RedirectToAction("Index", "Admin");
                }
                if (result.IsLockedOut)
                {
                    TempData["Error"] = _localizationService["Maintenance_LockedOut"];
                    return RedirectToAction("Maintenance", "Home", new { returnUrl });
                }
            }
            else if (user != null)
            {
                _logger.LogWarning("Non-staff user {Email} tried the maintenance sign-in", email);
            }

            TempData["Error"] = _localizationService["Maintenance_LoginFailed"];
            return RedirectToAction("Maintenance", "Home", new { returnUrl });
        }

        #endregion

        /// <summary>The menu's way to the customer's support conversations.</summary>
        [Authorize]
        public IActionResult Support() => RedirectToAction("Index", "Support");

        #region Staff sign-in code

        /// <summary>
        /// The code for staff is one setting, Security:StaffEmailCode. Identity reads the flag from the account, so every
        /// sign-in brings the account in step first: switching the setting off restores password-only sign-in for everyone,
        /// with nothing to change in the database. That is the way back if mail stops working (docs/DEPLOYMENT.md).
        /// </summary>
        private async Task SyncStaffCodeAsync(ApplicationUser user)
        {
            var wanted = _configuration.GetValue<bool>("Security:StaffEmailCode") && user.EmailConfirmed
                && StaffRoles.AnyStaff(await _userManager.GetRolesAsync(user));

            if (user.TwoFactorEnabled != wanted)
            {
                await _userManager.SetTwoFactorEnabledAsync(user, wanted);
            }
        }

        /// <summary>A mail failure is shown on the next page, which offers a new code.</summary>
        private async Task SendStaffCodeAsync(ApplicationUser user)
        {
            var code = await _userManager.GenerateTwoFactorTokenAsync(user, TokenOptions.DefaultEmailProvider);
            try
            {
                await _emailService.SendStaffSignInCodeAsync(user.Email!, code, user.PreferredLanguage ?? "pl");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "The sign-in code for staff user {UserId} could not be sent", user.Id);
                TempData["ErrorMessage"] = _localizationService["StaffCode_SendFailed"];
            }
        }

        [HttpGet]
        public async Task<IActionResult> LoginWith2fa(string? returnUrl = null)
        {
            if (await _signInManager.GetTwoFactorAuthenticationUserAsync() == null)
            {
                TempData["ErrorMessage"] = _localizationService["StaffCode_Expired"];
                return RedirectToAction(nameof(Login));
            }

            ViewData["ReturnUrl"] = returnUrl;
            return View();
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [EnableRateLimiting("signin")]
        public async Task<IActionResult> LoginWith2fa(string? code, string? returnUrl = null)
        {
            var user = await _signInManager.GetTwoFactorAuthenticationUserAsync();
            if (user == null)
            {
                TempData["ErrorMessage"] = _localizationService["StaffCode_Expired"];
                return RedirectToAction(nameof(Login));
            }

            var entered = (code ?? string.Empty).Replace(" ", string.Empty);
            var result = await _signInManager.TwoFactorSignInAsync(TokenOptions.DefaultEmailProvider, entered, isPersistent: false, rememberClient: false);

            if (result.Succeeded)
            {
                user.LastLoginAt = DateTime.UtcNow;
                await _userManager.UpdateAsync(user);
                _logger.LogInformation("Staff user {UserId} signed in with a code", user.Id);

                return !string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl)
                    ? Redirect(returnUrl)
                    : RedirectToAction("Index", "Admin");
            }

            // Wrong codes count towards the same lockout as wrong passwords
            if (result.IsLockedOut)
            {
                TempData["ErrorMessage"] = _localizationService["SignIn_InvalidLogin"];
                return RedirectToAction(nameof(Login));
            }

            ViewData["ReturnUrl"] = returnUrl;
            ViewData["Error"] = _localizationService["StaffCode_Wrong"];
            return View();
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [EnableRateLimiting("signin")]
        public async Task<IActionResult> LoginWith2faResend(string? returnUrl = null)
        {
            var user = await _signInManager.GetTwoFactorAuthenticationUserAsync();
            if (user == null)
            {
                TempData["ErrorMessage"] = _localizationService["StaffCode_Expired"];
                return RedirectToAction(nameof(Login));
            }

            await SendStaffCodeAsync(user);
            if (TempData.Peek("ErrorMessage") == null)
            {
                TempData["SuccessMessage"] = _localizationService["StaffCode_Resent"];
            }
            return RedirectToAction(nameof(LoginWith2fa), new { returnUrl });
        }

        #endregion

        #region Register

        [HttpGet]
        public IActionResult Register(string? returnUrl = null, string? culture = null)
        {
            if (User.Identity?.IsAuthenticated == true)
            {
                return RedirectToAction("Index", "Home");
            }

            ViewData["ReturnUrl"] = returnUrl;
            return View(new RegisterViewModel { ReturnUrl = returnUrl });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [EnableRateLimiting("signin")]
        public async Task<IActionResult> Register(RegisterViewModel model)
        {
            ViewData["ReturnUrl"] = model.ReturnUrl;

            if (!ModelState.IsValid)
            {
                return View(model);
            }

            // A bot fills the hidden field: it sees the same page, and nothing is created
            if (Request.HitBotTrap())
            {
                _logger.LogWarning("Bot registration attempt detected (honeypot) from IP {IP}", HttpContext.Connection.RemoteIpAddress);
                return View(model);
            }

            if (!await _turnstileService.PassesAsync(Request.Form["cf-turnstile-response"], HttpContext.Connection.RemoteIpAddress?.ToString()))
            {
                _logger.LogWarning("Turnstile verification failed for registration attempt from IP {IP}", HttpContext.Connection.RemoteIpAddress);
                ModelState.AddModelError(string.Empty, _localizationService["Register_CaptchaFailed"]);
                return View(model);
            }

            // Block disposable/temporary email addresses
            if (_disposableEmailService.IsDisposable(model.Email))
            {
                ModelState.AddModelError("Email", _localizationService["Register_DisposableEmailBlocked"]);
                return View(model);
            }

            // Check if email already exists
            var existingUser = await _userManager.FindByEmailAsync(model.Email);
            if (existingUser != null)
            {
                ModelState.AddModelError("Email", _localizationService["SignIn_EmailTaken"]);
                return View(model);
            }

            // Create the user
            var user = new ApplicationUser
            {
                UserName = model.Email,
                Email = model.Email,
                FirstName = model.FirstName,
                LastName = model.LastName,
                Birthday = model.DateOfBirth,
                EmailConfirmed = false, // Will be confirmed via email
                IsActive = true,
                CreatedAt = DateTime.UtcNow
            };

            var result = await _userManager.CreateAsync(user, model.Password);

            if (result.Succeeded)
            {
                _logger.LogInformation("User {Email} created a new account.", model.Email);

                // Assign Customer role by default
                await _userManager.AddToRoleAsync(user, "Customer");

                // Create Stripe customer
                try
                {
                    var stripeCustomerId = await _stripeCustomerService.CreateCustomerAsync(user);
                    user.StripeCustomerId = stripeCustomerId;
                    await _userManager.UpdateAsync(user);
                    _logger.LogInformation("Stripe customer {StripeCustomerId} created/updated for user {UserId}", stripeCustomerId, user.Id);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to create Stripe customer for user {UserId}", user.Id);
                    // Continue with registration even if Stripe customer creation fails
                }

                // Handle newsletter subscription
                if (model.SubscribeToNewsletter)
                {
                    try
                    {
                        var existingSubscription = await _unitOfWork.Repository<Kokomija.Entity.NewsletterSubscription>()
                            .FirstOrDefaultAsync(ns => ns.Email == model.Email);
                        
                        if (existingSubscription == null)
                        {
                            var confirmationToken = Guid.NewGuid().ToString("N");
                            var subscription = new Kokomija.Entity.NewsletterSubscription
                            {
                                Email = model.Email,
                                IsActive = false, // Pending confirmation
                                SubscribedAt = DateTime.UtcNow,
                                UnsubscribeToken = Guid.NewGuid().ToString("N"),
                                ConfirmationToken = confirmationToken,
                                ConfirmationTokenExpiry = DateTime.UtcNow.AddHours(24),
                                UserId = user.Id,
                                Source = "Registration"
                            };
                            
                            await _unitOfWork.Repository<Kokomija.Entity.NewsletterSubscription>().AddAsync(subscription);
                            await _unitOfWork.SaveChangesAsync();
                            
                            // Send newsletter confirmation email
                            var baseUrlNews = _configuration["AppSettings:BaseUrl"] ?? "https://kokomija.com";
                            var newsConfirmationUrl = $"{baseUrlNews}/Newsletter/Confirm?token={confirmationToken}&email={Uri.EscapeDataString(model.Email)}";
                            await _emailService.SendNewsletterConfirmationAsync(model.Email, newsConfirmationUrl);
                            
                            _logger.LogInformation("Newsletter subscription created for user {Email}, confirmation email sent", model.Email);
                        }
                        else if (!existingSubscription.IsActive)
                        {
                            // Reactivate and send new confirmation
                            existingSubscription.ConfirmationToken = Guid.NewGuid().ToString("N");
                            existingSubscription.ConfirmationTokenExpiry = DateTime.UtcNow.AddHours(24);
                            existingSubscription.UserId = user.Id;
                            await _unitOfWork.SaveChangesAsync();
                            
                            var baseUrlNews = _configuration["AppSettings:BaseUrl"] ?? "https://kokomija.com";
                            var newsConfirmationUrl = $"{baseUrlNews}/Newsletter/Confirm?token={existingSubscription.ConfirmationToken}&email={Uri.EscapeDataString(model.Email)}";
                            await _emailService.SendNewsletterConfirmationAsync(model.Email, newsConfirmationUrl);
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Failed to process newsletter subscription for user {Email}", model.Email);
                        // Continue with registration even if newsletter subscription fails
                    }
                }

                // Generate email confirmation token and send verification email
                var emailConfirmationToken = await _userManager.GenerateEmailConfirmationTokenAsync(user);
                var encodedToken = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(emailConfirmationToken));
                var baseUrl = _configuration["AppSettings:BaseUrl"] ?? "https://kokomija.com";
                var verificationUrl = Url.Action("ConfirmEmail", "Account", 
                    new { userId = user.Id, code = encodedToken }, Request.Scheme);
                
                // Detect user's language preference
                var culture = Thread.CurrentThread.CurrentCulture.TwoLetterISOLanguageName;
                
                if (!string.IsNullOrEmpty(verificationUrl))
                {
                    try
                    {
                        await _emailService.SendEmailVerificationAsync(model.Email, verificationUrl, culture);
                        _logger.LogInformation("Email verification sent to {Email}", model.Email);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Failed to send email verification to {Email}. User account was created successfully.", model.Email);
                        // Continue with registration even if email send fails
                    }
                }

                // Do NOT auto sign-in - user must confirm email first
                TempData["SuccessMessage"] = _localizationService["Register_ConfirmEmailSent"];
                
                if (model.SubscribeToNewsletter)
                {
                    TempData["InfoMessage"] = _localizationService["Register_NewsletterConfirmationSent"];
                }

                // Redirect to registration confirmation page
                return RedirectToAction("RegisterConfirmation", new { email = model.Email });
            }

            // If we got here, something went wrong
            foreach (var error in result.Errors)
            {
                ModelState.AddModelError(string.Empty, error.Description);
            }

            return View(model);
        }

        [HttpGet]
        public IActionResult RegisterConfirmation(string? email = null)
        {
            ViewData["Email"] = email;
            return View();
        }

        [HttpGet]
        public async Task<IActionResult> ConfirmEmail(string userId, string code)
        {
            if (string.IsNullOrEmpty(userId) || string.IsNullOrEmpty(code))
            {
                return RedirectToAction("Index", "Home");
            }

            var user = await _userManager.FindByIdAsync(userId);
            if (user == null)
            {
                _logger.LogWarning("Email confirmation failed: user {UserId} not found", userId);
                return View("ConfirmEmailError");
            }

            string decodedToken;
            try
            {
                decodedToken = Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(code));
            }
            catch (FormatException)
            {
                _logger.LogWarning("Email confirmation failed for user {Email}: the link is damaged", user.Email);
                return View("ConfirmEmailError");
            }

            // Confirming doesn't change the account's security stamp, so the same link stays valid for its whole lifetime.
            // Only the click that confirms the address signs in; opened again (a forwarded mail, a link scanner) it only says so.
            var firstConfirmation = !user.EmailConfirmed;
            var result = await _userManager.ConfirmEmailAsync(user, decodedToken);
            if (result.Succeeded)
            {
                _logger.LogInformation("Email confirmed for user {Email}", user.Email);
                TempData["SuccessMessage"] = _localizationService["ConfirmEmail_Success"];

                // The link proves the mailbox, not the right to sign in: a blocked account stays blocked
                if (firstConfirmation && await _signInManager.CanSignInAsync(user) && !await _userManager.IsLockedOutAsync(user))
                {
                    await _signInManager.SignInAsync(user, isPersistent: false);
                    return RedirectToAction("Index", "Account");  // shows the message; the home page doesn't
                }

                return RedirectToAction("Login");
            }

            _logger.LogWarning("Email confirmation failed for user {Email}", user.Email);
            return View("ConfirmEmailError");
        }

        /// <summary>One answer for every address, so this can't be used to find out who has an account.</summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        [EnableRateLimiting("signin")]
        public async Task<IActionResult> ResendEmailConfirmation(string? email)
        {
            if (!await _turnstileService.PassesAsync(Request.Form["cf-turnstile-response"], HttpContext.Connection.RemoteIpAddress?.ToString()))
            {
                TempData["ErrorMessage"] = _localizationService["Register_CaptchaFailed"];
                return RedirectToAction("RegisterConfirmation", new { email });
            }

            var user = string.IsNullOrWhiteSpace(email) || Request.HitBotTrap() ? null : await _userManager.FindByEmailAsync(email);
            if (user != null && !await _userManager.IsEmailConfirmedAsync(user))
            {
                var emailConfirmationToken = await _userManager.GenerateEmailConfirmationTokenAsync(user);
                var encodedToken = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(emailConfirmationToken));
                var verificationUrl = Url.Action("ConfirmEmail", "Account", new { userId = user.Id, code = encodedToken }, Request.Scheme);

                try
                {
                    await _emailService.SendEmailVerificationAsync(user.Email!, verificationUrl!, Thread.CurrentThread.CurrentCulture.TwoLetterISOLanguageName);
                    _logger.LogInformation("Email verification resent to {Email}", user.Email);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to resend email verification to {Email}", user.Email);
                }
            }

            TempData["SuccessMessage"] = _localizationService["ResendConfirmation_Sent"];
            return RedirectToAction("RegisterConfirmation", new { email });
        }

        #endregion

        #region Logout

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Logout()
        {
            await _signInManager.SignOutAsync();
            _logger.LogInformation("User logged out.");
            return RedirectToAction("Index", "Home");
        }

        #endregion

        #region Forgot Password

        [HttpGet]
        public IActionResult ForgotPassword()
        {
            return View();
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [EnableRateLimiting("signin")]
        public async Task<IActionResult> ForgotPassword(ForgotPasswordViewModel model)
        {
            if (!ModelState.IsValid)
            {
                return View(model);
            }

            if (Request.HitBotTrap())
            {
                return RedirectToAction("ForgotPasswordConfirmation");
            }

            if (!await _turnstileService.PassesAsync(Request.Form["cf-turnstile-response"], HttpContext.Connection.RemoteIpAddress?.ToString()))
            {
                ModelState.AddModelError(string.Empty, _localizationService["Register_CaptchaFailed"]);
                return View(model);
            }

            var user = await _userManager.FindByEmailAsync(model.Email);
            if (user == null || !(await _userManager.IsEmailConfirmedAsync(user)))
            {
                // Don't reveal that the user does not exist or is not confirmed
                return RedirectToAction("ForgotPasswordConfirmation");
            }

            var code = await _userManager.GeneratePasswordResetTokenAsync(user);
            
            var callbackUrl = Url.Action("ResetPassword", "Account", 
                new { code, email = user.Email }, Request.Scheme);
            
            if (!string.IsNullOrEmpty(callbackUrl))
            {
                // The account's own language when it chose one, as the order e-mails do; otherwise the page's
                var culture = string.IsNullOrWhiteSpace(user.PreferredLanguage)
                    ? Thread.CurrentThread.CurrentCulture.TwoLetterISOLanguageName
                    : user.PreferredLanguage;
                try
                {
                    await _emailService.SendPasswordResetAsync(user.Email!, callbackUrl, culture);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to send password reset email to {Email}", user.Email);
                    // Still redirect to confirmation to not reveal user existence
                }
            }

            _logger.LogInformation("Password reset requested for user {Email}", model.Email);
            return RedirectToAction("ForgotPasswordConfirmation");
        }

        [HttpGet]
        public IActionResult ForgotPasswordConfirmation()
        {
            return View();
        }

        #endregion

        #region Reset Password

        [HttpGet]
        public IActionResult ResetPassword(string? code = null, string? email = null)
        {
            if (code == null || email == null)
            {
                return RedirectToAction("ForgotPassword");
            }

            var model = new ResetPasswordViewModel
            {
                Code = code,
                Email = email
            };

            return View(model);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [EnableRateLimiting("signin")]
        public async Task<IActionResult> ResetPassword(ResetPasswordViewModel model)
        {
            if (!ModelState.IsValid)
            {
                return View(model);
            }

            var user = await _userManager.FindByEmailAsync(model.Email);
            if (user == null)
            {
                // Don't reveal that the user does not exist
                return RedirectToAction("ResetPasswordConfirmation");
            }

            var result = await _userManager.ResetPasswordAsync(user, model.Code, model.Password);
            if (result.Succeeded)
            {
                _logger.LogInformation("Password reset successful for user {Email}", model.Email);
                return RedirectToAction("ResetPasswordConfirmation");
            }

            // The reasons Identity gives are English; these two are the only ones the page can't prevent itself
            var expired = result.Errors.Any(e => e.Code == nameof(IdentityErrorDescriber.InvalidToken));
            ModelState.AddModelError(string.Empty, _localizationService[expired ? "Recover_LinkExpired" : "SignIn_PasswordWeak"]);
            return View(model);
        }

        [HttpGet]
        public IActionResult ResetPasswordConfirmation()
        {
            return View();
        }

        #endregion

        #region Account Management

        [Authorize]
        [HttpGet]
        public async Task<IActionResult> Index(string? tab = null)
        {
            // The account used to be one page of tabs; old links (?tab=orders, e-mails, bookmarks) open the page that
            // replaced the tab
            var page = tab switch
            {
                "orders" => nameof(Orders),
                "returns" => nameof(Returns),
                "wishlist" => nameof(Wishlist),
                "coupons" or "vip" => nameof(Coupons),
                "business" => nameof(Business),
                "settings" or "profile" => nameof(Profile),
                _ => null
            };
            if (page != null)
                return RedirectToAction(page);

            return await SectionAsync("overview");
        }

        // One task per page (owner's choice, 2026-11-03), all sharing the side menu (Views/Account/_AccountLayout)
        [Authorize][HttpGet] public Task<IActionResult> Orders() => SectionAsync("orders");
        [Authorize][HttpGet] public Task<IActionResult> Returns() => SectionAsync("returns");
        [Authorize][HttpGet] public Task<IActionResult> Wishlist() => SectionAsync("wishlist");
        [Authorize][HttpGet] public Task<IActionResult> Coupons() => SectionAsync("coupons");
        [Authorize][HttpGet] public Task<IActionResult> Business() => SectionAsync("business");
        [Authorize][HttpGet] public Task<IActionResult> Profile() => SectionAsync("profile");

        private async Task<IActionResult> SectionAsync(string section)
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null)
                return RedirectToAction("Login");

            var model = await BuildAccountAsync(user, section);
            ViewData["AccountSection"] = section;
            ViewBag.PreferredLanguage = user.PreferredLanguage ?? System.Globalization.CultureInfo.CurrentUICulture.Name;
            ViewBag.PreferredTheme = user.PreferredTheme ?? Request.Cookies[UserChoiceService.ThemeCookie] ?? "light";
            ViewData["Robots"] = "noindex, nofollow";
            return View(section == "overview" ? "Index" : char.ToUpperInvariant(section[0]) + section[1..], model);
        }

        // What the account pages show. Each page loads the same model; the parts that cost a remote call or a long
        // list load only for the page that shows them (all orders for Orders, Stripe's used codes for Coupons).
        private async Task<Models.ViewModels.Account.AccountIndexViewModel> BuildAccountAsync(ApplicationUser user, string section)
        {

            // Get user roles
            var roles = await _userManager.GetRolesAsync(user);
            var isAdmin = roles.Contains("Admin");

            // Get user orders
            var orders = await _unitOfWork.Orders.GetOrdersByUserIdAsync(user.Id);
            var recentOrders = section == "orders"
                ? orders.OrderByDescending(o => o.CreatedAt)
                : orders.OrderByDescending(o => o.CreatedAt).Take(3);

            // Calculate statistics
            var totalOrders = orders.Count();
            var pendingOrders = orders.Count(o => o.OrderStatus == "pending" || o.OrderStatus == "processing");
            var completedOrders = orders.Count(o => o.OrderStatus == "completed" || o.OrderStatus == "delivered");
            var totalSpent = orders.Where(o => o.OrderStatus != "cancelled").Sum(o => o.TotalAmount);

            // Get cart and wishlist counts
            var cartItemsCount = await _unitOfWork.Carts.GetCartItemCountAsync(user.Id);
            var wishlistCount = await _unitOfWork.Wishlists.GetWishlistCountAsync(user.Id);

            // Calculate VIP tier based on total spending
            var vipStatus = await CalculateVIPStatusAsync(totalSpent, totalOrders, user.Id);

            // Update user's VIP role to match current tier
            await UpdateUserVIPRoleAsync(user, vipStatus.TierName);

            // Update user's VIP tier in database if changed
            if (user.VipTier != vipStatus.TierName)
            {
                user.VipTier = vipStatus.TierName;
                await _userManager.UpdateAsync(user);
            }

            // Map orders to view models
            var orderViewModels = recentOrders.Select(o => new Models.ViewModels.Account.OrderViewModel
            {
                Id = o.Id,
                OrderNumber = o.OrderNumber,
                OrderDate = o.CreatedAt,
                TotalAmount = o.TotalAmount,
                OrderStatus = o.OrderStatus,
                PaymentStatus = o.PaymentStatus,
                Currency = o.Currency,
                SessionStatus = o.SessionStatus,
                CustomerCountry = o.CustomerCountry,
                ItemCount = o.OrderItems?.Count ?? 0,
                CanCancel = OrderCancellation.CanCancel(o.OrderStatus),
                Items = o.OrderItems?.Select(oi => new Models.ViewModels.Account.OrderItemViewModel
                {
                    Id = oi.Id,
                    ProductId = oi.ProductVariant?.ProductId ?? 0,
                    ProductName = oi.ProductName,
                    ProductImage = oi.ProductVariant?.Product?.Images?.FirstOrDefault()?.ImageUrl,
                    ColorName = oi.ProductVariant?.Color?.Name ?? oi.Color,
                    SizeName = oi.ProductVariant?.Size?.Name ?? oi.Size,
                    Quantity = oi.Quantity,
                    UnitPrice = oi.UnitPrice,
                    TotalPrice = oi.TotalPrice
                }) ?? Enumerable.Empty<Models.ViewModels.Account.OrderItemViewModel>()
            });

            // Get business profile
            var businessProfile = await _nipValidationService.GetBusinessProfileAsync(user.Id);
            var businessProfileViewModel = businessProfile != null ? new Models.ViewModels.Account.BusinessProfileViewModel
            {
                Id = businessProfile.Id,
                NIP = businessProfile.NIP,
                CompanyName = businessProfile.CompanyName,
                REGON = businessProfile.REGON,
                KRS = businessProfile.KRS,
                VATStatus = businessProfile.VATStatus,
                ResidenceAddress = businessProfile.ResidenceAddress,
                WorkingAddress = businessProfile.WorkingAddress,
                Phone = businessProfile.Phone,
                CompanyEmail = businessProfile.CompanyEmail,
                ContactPerson = businessProfile.ContactPerson,
                Position = businessProfile.Position,
                IsVerified = businessProfile.IsVerified,
                IsBusinessModeActive = businessProfile.IsBusinessModeActive,
                VerifiedAt = businessProfile.VerifiedAt,
                CreatedAt = businessProfile.CreatedAt
            } : null;
            
            // Get return requests for user
            var returnRequests = await _dbContext.ReturnRequests
                .Where(rr => rr.UserId == user.Id)
                .OrderByDescending(rr => rr.RequestedAt)
                .Take(5)
                .Include(rr => rr.Order)
                .Include(rr => rr.OrderItem)
                    .ThenInclude(oi => oi.ProductVariant)
                        .ThenInclude(pv => pv!.Product)
                .ToListAsync();
            
            var returnRequestViewModels = returnRequests.Select(rr => new Models.ViewModels.Account.ReturnRequestSummaryViewModel
            {
                Id = rr.Id,
                OrderNumber = rr.Order.OrderNumber,
                ProductName = rr.OrderItem?.ProductName ?? "Unknown",
                Status = rr.Status.ToString(),
                RequestedAmount = rr.RequestedAmount,
                RefundedAmount = rr.RefundedAmount,
                RequestedAt = rr.RequestedAt,
                ReviewedAt = rr.ReviewedAt
            }).ToList();
            
            var pendingReturnRequests = await _dbContext.ReturnRequests
                .CountAsync(rr => rr.UserId == user.Id && 
                    (rr.Status == Entity.ReturnRequestStatus.Pending || 
                     rr.Status == Entity.ReturnRequestStatus.UnderReview));

            // Get external logins for the user
            var userLogins = await _userManager.GetLoginsAsync(user);
            var externalLogins = userLogins.Select(l => new Models.ViewModels.Account.ExternalLoginViewModel
            {
                LoginProvider = l.LoginProvider,
                ProviderDisplayName = l.ProviderDisplayName ?? l.LoginProvider,
                ProviderKey = l.ProviderKey
            }).ToList();
            
            // Get available authentication schemes (providers)
            var schemes = await _signInManager.GetExternalAuthenticationSchemesAsync();
            var currentProviders = userLogins.Select(l => l.LoginProvider).ToList();
            var availableProviders = schemes
                .Where(s => !currentProviders.Contains(s.Name))
                .Select(s => s.Name)
                .ToList();
            
            // Check if user has a password set
            var hasPassword = await _userManager.HasPasswordAsync(user);

            // Load coupons - check both local DB and Stripe for used coupons
            var now = DateTime.Now;
            var allCoupons = await _unitOfWork.Coupons.GetAllAsync("CouponUsages", "Category", "Product");
            
            // Get used promotion codes from Stripe
            var stripeUsedPromotionCodes = new List<string>();
            if (section == "coupons" && !string.IsNullOrEmpty(user.StripeCustomerId))
            {
                try
                {
                    stripeUsedPromotionCodes = await _stripeService.GetCustomerUsedPromotionCodesAsync(user.StripeCustomerId);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to get Stripe used promotion codes for user {UserId}", user.Id);
                }
            }
            
            // Get locally tracked coupon usages
            var localUsedCouponIds = allCoupons
                .SelectMany(c => c.CouponUsages)
                .Where(cu => cu.UserId == user.Id)
                .Select(cu => cu.CouponId)
                .ToList();
            
            // Available coupons: active, valid dates, not used locally AND not used in Stripe
            var tierOrder = new Dictionary<string, int> { { "None", 0 }, { "Bronze", 1 }, { "Silver", 2 }, { "Gold", 3 }, { "Platinum", 4 } };
            var userTierLevel = tierOrder.GetValueOrDefault(user.VipTier ?? "None", 0);
            var userOrders = await _unitOfWork.Orders.GetOrdersByUserIdAsync(user.Id);
            var hasOrders = userOrders.Any();
            var todayDate = DateTime.UtcNow.Date;

            var availableCoupons = allCoupons
                .Where(c => c.IsActive &&
                           !string.IsNullOrEmpty(c.StripePromotionCodeId) &&  // checkout applies only these
                           (!c.ValidFrom.HasValue || c.ValidFrom.Value <= now) &&
                           (!c.ValidUntil.HasValue || c.ValidUntil.Value >= now) &&
                           (!c.UsageLimit.HasValue || c.UsageCount < c.UsageLimit.Value) &&
                           (c.UserId == null || c.UserId == user.Id) &&
                           !localUsedCouponIds.Contains(c.Id) &&
                           (string.IsNullOrEmpty(c.StripePromotionCodeId) || !stripeUsedPromotionCodes.Contains(c.StripePromotionCodeId)))
                // Type-specific eligibility
                .Where(c =>
                    // Birthday: only show during birthday window
                    (c.CouponType != "birthday" || (user.Birthday != null &&
                        CouponEligibility.InBirthdayWindow(user.Birthday.Value, todayDate, c.DaysBeforeBirthday ?? 7, c.DaysAfterBirthday ?? 7))) &&
                    // New user: only if account is young enough
                    (c.CouponType != "new_user" || !c.AccountAgeDays.HasValue || (DateTime.UtcNow - user.CreatedAt).TotalDays <= c.AccountAgeDays.Value) &&
                    // First purchase: only if no prior orders
                    (c.CouponType != "first_purchase" || !hasOrders) &&
                    // VIP tier: only if user meets requirement
                    (string.IsNullOrEmpty(c.VipTierRequired) || userTierLevel >= tierOrder.GetValueOrDefault(c.VipTierRequired, 0))
                )
                .Select(c => new AccountCouponViewModel
                {
                    Id = c.Id,
                    Code = c.Code,
                    Description = c.Description ?? string.Empty,
                    DiscountType = c.DiscountType,
                    DiscountValue = c.DiscountValue,
                    CouponType = c.CouponType,
                    MinimumOrderAmount = c.MinimumOrderAmount,
                    MaximumDiscountAmount = c.MaximumDiscountAmount,
                    ValidUntil = c.ValidUntil,
                    IsNew = c.CreatedAt >= DateTime.UtcNow.AddDays(-7),
                    CategoryName = c.Category?.Name,
                    ProductName = c.Product?.Name
                })
                .ToList();
            
            // Used coupons: from local database (CouponUsages)
            var usedCouponsFromDb = allCoupons
                .SelectMany(c => c.CouponUsages.Where(cu => cu.UserId == user.Id).Select(cu => new { Coupon = c, Usage = cu }))
                .Select(x => new UsedCouponViewModel
                {
                    Id = x.Coupon.Id,
                    Code = x.Coupon.Code,
                    Description = x.Coupon.Description ?? string.Empty,
                    DiscountAmount = x.Usage.DiscountAmount,
                    UsedAt = x.Usage.UsedAt,
                    OrderId = x.Usage.OrderId,
                    OrderNumber = x.Usage.Order?.OrderNumber ?? $"#{x.Usage.OrderId}"
                })
                .ToList();
            
            // Also include coupons used in Stripe but not in local DB (for cases where DB was rebuilt)
            var stripOnlyUsedCoupons = allCoupons
                .Where(c => !string.IsNullOrEmpty(c.StripePromotionCodeId) && 
                           stripeUsedPromotionCodes.Contains(c.StripePromotionCodeId) &&
                           !localUsedCouponIds.Contains(c.Id))
                .Select(c => new UsedCouponViewModel
                {
                    Id = c.Id,
                    Code = c.Code,
                    Description = c.Description ?? string.Empty,
                    DiscountAmount = c.DiscountType == "percentage" ? 0 : c.DiscountValue, // We don't know exact amount
                    UsedAt = DateTime.UtcNow, // We don't know exact date from Stripe in this call
                    OrderId = 0,
                    OrderNumber = "(Used via Stripe)"
                })
                .ToList();
            
            var allUsedCoupons = usedCouponsFromDb.Concat(stripOnlyUsedCoupons).ToList();

            var viewModel = new Models.ViewModels.Account.AccountIndexViewModel
            {
                UserId = user.Id,
                Email = user.Email ?? string.Empty,
                FirstName = user.FirstName ?? string.Empty,
                LastName = user.LastName ?? string.Empty,
                PhoneNumber = user.PhoneNumber,
                Birthday = user.Birthday,
                StripeCustomerId = user.StripeCustomerId,
                CreatedAt = user.CreatedAt,
                LastLoginAt = user.LastLoginAt,
                IsAdmin = isAdmin,
                DefaultAddress = user.DefaultAddress,
                DefaultCity = user.DefaultCity,
                DefaultPostalCode = user.DefaultPostalCode,
                DefaultCountry = user.DefaultCountry,
                RecentOrders = orderViewModels,
                RecentReturnRequests = returnRequestViewModels,
                TotalOrders = totalOrders,
                PendingOrders = pendingOrders,
                CompletedOrders = completedOrders,
                TotalSpent = totalSpent,
                WishlistCount = wishlistCount,
                CartItemsCount = cartItemsCount,
                PendingReturnRequests = pendingReturnRequests,
                VIPStatus = vipStatus,
                BusinessProfile = businessProfileViewModel,
                ExternalLogins = externalLogins,
                AvailableProviders = availableProviders,
                HasPassword = hasPassword,
                AvailableCoupons = availableCoupons,
                UsedCoupons = allUsedCoupons,
                WishlistProductIds = section == "wishlist"
                    ? (await _unitOfWork.Wishlists.GetByUserIdAsync(user.Id)).OrderByDescending(w => w.Id).Select(w => w.ProductId).ToList()
                    : new List<int>()
            };

            return viewModel;
        }

        private async Task<Models.ViewModels.Account.VIPStatusViewModel> CalculateVIPStatusAsync(decimal totalSpent, int totalOrders, string userId)
        {
            string tierName;
            int tierLevel;
            decimal nextTierThreshold;
            decimal discountPercentage;
            bool hasFreeShipping;
            bool hasEarlyAccess;
            bool hasBirthdayGift;

            // VIP Tiers matching database: Bronze (2%), Silver (5%), Gold (8%), Platinum (12%)
            // Thresholds: Bronze (0), Silver (500), Gold (1500), Platinum (5000)
            if (totalSpent >= 5000)
            {
                tierName = "Platinum";
                tierLevel = 4;
                nextTierThreshold = 0; // Max tier
                discountPercentage = 12;
                hasFreeShipping = true;
                hasEarlyAccess = true;
                hasBirthdayGift = true;
            }
            else if (totalSpent >= 1500)
            {
                tierName = "Gold";
                tierLevel = 3;
                nextTierThreshold = 5000;
                discountPercentage = 8;
                hasFreeShipping = true;
                hasEarlyAccess = true;
                hasBirthdayGift = true;
            }
            else if (totalSpent >= 500)
            {
                tierName = "Silver";
                tierLevel = 2;
                nextTierThreshold = 1500;
                discountPercentage = 5;
                hasFreeShipping = true;
                hasEarlyAccess = false;
                hasBirthdayGift = true;
            }
            else if (totalSpent > 0)
            {
                tierName = "Bronze";
                tierLevel = 1;
                nextTierThreshold = 500;
                discountPercentage = 2;
                hasFreeShipping = false;
                hasEarlyAccess = false;
                hasBirthdayGift = false;
            }
            else
            {
                // Not a VIP member yet
                tierName = "None";
                tierLevel = 0;
                nextTierThreshold = 500; // To reach Bronze
                discountPercentage = 0;
                hasFreeShipping = false;
                hasEarlyAccess = false;
                hasBirthdayGift = false;
            }

            var progressPercentage = nextTierThreshold > 0 
                ? (int)((totalSpent / nextTierThreshold) * 100) 
                : 100;

            var benefits = new List<Models.ViewModels.Account.VIPBenefitViewModel>
            {
                new() { Icon = "percent", Title = $"{discountPercentage}% Discount", Description = "On all products", IsUnlocked = tierLevel >= 1 },
                new() { Icon = "truck", Title = "Free Shipping", Description = "On all orders", IsUnlocked = hasFreeShipping },
                new() { Icon = "clock", Title = "Early Access", Description = "New collections", IsUnlocked = hasEarlyAccess },
                new() { Icon = "gift", Title = "Birthday Gift", Description = "Special surprise", IsUnlocked = hasBirthdayGift },
                new() { Icon = "arrow-repeat", Title = "Extended Returns", Description = "60 days return window", IsUnlocked = tierLevel >= 3 },
                new() { Icon = "headset", Title = "Priority Support", Description = "24/7 dedicated support", IsUnlocked = tierLevel >= 4 }
            };

            // Count available coupons for the user (using Repository<T> since no CouponUsage repository exists)
            var couponUsageRepo = _unitOfWork.Repository<CouponUsage>();
            var now = DateTime.UtcNow;
            
            var allCoupons = await _unitOfWork.Coupons.FindAsync(c => 
                c.IsActive && 
                (!c.ValidFrom.HasValue || c.ValidFrom.Value <= now) &&
                (!c.ValidUntil.HasValue || c.ValidUntil.Value >= now));
            
            var usedCouponIds = (await couponUsageRepo.FindAsync(cu => cu.UserId == userId))
                .Select(cu => cu.CouponId)
                .ToList();
            
            var availableCoupons = allCoupons.Count(c => !usedCouponIds.Contains(c.Id));

            return new Models.ViewModels.Account.VIPStatusViewModel
            {
                TierName = tierName,
                TierLevel = tierLevel,
                CurrentSpending = totalSpent,
                NextTierThreshold = nextTierThreshold,
                ProgressPercentage = progressPercentage,
                DiscountPercentage = discountPercentage,
                HasFreeShipping = hasFreeShipping,
                HasEarlyAccess = hasEarlyAccess,
                HasBirthdayGift = hasBirthdayGift,
                AvailableCoupons = availableCoupons,
                Benefits = benefits
            };
        }

        private async Task UpdateUserVIPRoleAsync(ApplicationUser user, string tierName)
        {
            // Remove all existing VIP roles
            var vipRoles = new[] { "VIPBronze", "VIPSilver", "VIPGold", "VIPPlatinum" };
            var currentRoles = await _userManager.GetRolesAsync(user);
            var currentVipRoles = currentRoles.Where(r => vipRoles.Contains(r)).ToList();
            
            if (currentVipRoles.Any())
            {
                await _userManager.RemoveFromRolesAsync(user, currentVipRoles);
            }

            // Add new VIP role based on tier (skip if None)
            if (tierName != "None")
            {
                var newRole = $"VIP{tierName}";
                if (!await _userManager.IsInRoleAsync(user, newRole))
                {
                    await _userManager.AddToRoleAsync(user, newRole);
                }
            }
        }


        [HttpPost]
        [Authorize]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CancelOrder(int id, string? reason, [FromServices] IOrderCancellation cancellation,
            [FromServices] IOrderNotifier notify, [FromServices] ISupportService support)
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null)
            {
                return Json(new { success = false, message = _localizationService["Cart_SignInFirst"] });
            }

            var order = await _unitOfWork.Orders.GetByIdAsync(id);
            if (order == null || order.UserId != user.Id)
            {
                return Json(new { success = false, message = _localizationService["AccountPage_OrderNotFound"] });
            }

            var result = await cancellation.CancelAsync(id, "customer");
            if (result.Problem == RefundProblem.TooLate)
            {
                return Json(new { success = false, message = _localizationService["AccountPage_CancelTooLate"] });
            }
            if (!result.Success)
            {
                // Nothing changed. Staff can see why and finish it by hand.
                return Json(new { success = false, message = _localizationService["AccountPage_CancelFailed"] });
            }

            await notify.CancelledAsync(order);

            // The reason is the shop's to read, so it lands in the inbox, linked to the order
            var why = ReviewText.ToPlain(reason);
            if (why.Length > 0)
            {
                await support.CreateAsync(new NewSupportTicket(user.Id, null, null, $"{user.FirstName} {user.LastName}".Trim(),
                    string.Format(_localizationService["AccountPage_CancelTicket"], order.OrderNumber), "order", order.Id, why));
            }

            return Json(new { success = true, message = _localizationService["AccountPage_CancelSent"] });
        }

        [Authorize]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SubmitEditRequest(int orderId, string requestType, string details,
            [FromServices] ISupportService support, [FromServices] ISupportNotifier notify)
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null)
                return Json(new { success = false, message = _localizationService["Cart_SignInFirst"] });

            var text = ReviewText.ToPlain(details);
            if (string.IsNullOrWhiteSpace(requestType) || text.Length < 10)
                return Json(new { success = false, message = _localizationService["AccountPage_EditTooShort"] });

            var order = await _unitOfWork.Orders.GetByIdAsync(orderId);
            if (order == null || order.UserId != user.Id)
                return Json(new { success = false, message = _localizationService["AccountPage_OrderNotFound"] });

            var kind = requestType switch
            {
                "address_change" => _localizationService["AccountPage_EditAddress"],
                "item_change" => _localizationService["AccountPage_EditItem"],
                "add_note" => _localizationService["AccountPage_EditNote"],
                _ => _localizationService["AccountPage_EditOther"]
            };

            // A ticket, not an e-mail: this way it can't vanish, and the customer sees the answer in Pomoc
            var ticket = await support.CreateAsync(new NewSupportTicket(user.Id, null, null, $"{user.FirstName} {user.LastName}".Trim(),
                $"{kind}: {order.OrderNumber}", "order", order.Id, text));
            ticket.User = user;
            await notify.ToShopAsync(ticket, text);

            return Json(new { success = true, message = _localizationService["AccountPage_EditSent"] });
        }

        [Authorize]
        [HttpGet]
        public async Task<IActionResult> DownloadInvoice(int id)
        {
            if (!_configuration.GetValue("Invoices:Enabled", false))
                return NotFound();

            var user = await _userManager.GetUserAsync(User);
            if (user == null)
                return RedirectToAction("Login");

            var order = await _unitOfWork.Orders.GetByIdAsync(id,
                o => o.OrderItems,
                o => o.Coupon!);

            if (order == null || order.UserId != user.Id)
                return NotFound();

            if (order.PaymentStatus?.ToLower() != "paid")
                return BadRequest("Invoice is only available for paid orders.");

            var cur = order.Currency?.ToUpper() switch
            {
                "EUR" => "EUR",
                "USD" => "USD",
                _ => "PLN"
            };
            var sym = cur switch { "EUR" => "€", "USD" => "$", _ => "zł" };

            // Derive fallback tax rate from stored Stripe amounts
            var effectiveTaxRate = order.TaxRate > 0
                ? order.TaxRate
                : (order.TaxAmount > 0 && order.TotalAmount > order.TaxAmount
                    ? Math.Round(order.TaxAmount / (order.TotalAmount - order.TaxAmount), 4)
                    : 0m);
            var taxPercent = effectiveTaxRate * 100;
            var invoiceNumber = $"INV-{order.CreatedAt:yyyyMMdd}-{order.OrderNumber}";
            var invoiceDate = order.PaidAt ?? order.CreatedAt;

            // VIP loyalty discount (informational)
            var vipTierName = user.VipTier ?? "None";
            decimal vipDiscountPct = vipTierName switch
            {
                "Bronze"   => 2m,
                "Silver"   => 5m,
                "Gold"     => 8m,
                "Platinum" => 12m,
                _          => 0m
            };

            // Fetch actual Stripe line items for accurate per-item tax breakdown
            List<Stripe.LineItem>? stripeLineItems = null;
            try
            {
                if (!string.IsNullOrEmpty(order.StripeCheckoutSessionId))
                {
                    var lineItemService = new Stripe.Checkout.SessionLineItemService();
                    var lineItemsResult = await lineItemService.ListAsync(
                        order.StripeCheckoutSessionId,
                        new Stripe.Checkout.SessionLineItemListOptions { Limit = 100 });
                    stripeLineItems = lineItemsResult?.Data;
                }
            }
            catch
            {
                // Fall back to calculated amounts if Stripe API call fails
            }

            // Load logo
            var logoPath = Path.Combine(HttpContext.RequestServices.GetRequiredService<IWebHostEnvironment>().WebRootPath, "img", "logo_black.png");
            byte[]? logoBytes = System.IO.File.Exists(logoPath) ? await System.IO.File.ReadAllBytesAsync(logoPath) : null;

            var pdf = Document.Create(container =>
            {
                container.Page(page =>
                {
                    page.Size(PageSizes.A4);
                    page.MarginHorizontal(45);
                    page.MarginVertical(35);
                    page.DefaultTextStyle(x => x.FontSize(9.5f));

                    // ─── Header ─────────────────────────────────────────
                    page.Header().Column(col =>
                    {
                        col.Item().Row(row =>
                        {
                            row.RelativeItem(3).Column(left =>
                            {
                                if (logoBytes != null)
                                    left.Item().Width(120).Image(logoBytes);
                                else
                                    left.Item().Text("KOKOMIJA").Bold().FontSize(24).FontColor("#1a1a1a");

                                left.Item().PaddingTop(6).Text("Kokomija").Bold().FontSize(10);
                                left.Item().Text("Kraków, Poland").FontSize(8).FontColor("#555555");
                                left.Item().Text("kontakt@kokomija.com").FontSize(8).FontColor("#555555");
                                left.Item().Text("+48 123 456 789").FontSize(8).FontColor("#555555");
                            });

                            row.RelativeItem(2).AlignRight().PaddingTop(5).Column(right =>
                            {
                                right.Item().Text("FAKTURA / INVOICE").Bold().FontSize(16).FontColor("#1a1a1a");
                                right.Item().PaddingTop(8).Text($"No: {invoiceNumber}").FontSize(9);
                                right.Item().Text($"Invoice date: {invoiceDate:dd.MM.yyyy}").FontSize(9);
                                right.Item().Text($"Sale date: {invoiceDate:dd.MM.yyyy}").FontSize(9);
                                right.Item().Text($"Payment: Stripe (Card)").FontSize(9);
                                right.Item().PaddingTop(4).Text($"Status: PAID").Bold().FontSize(9).FontColor("#2e7d32");
                            });
                        });

                        col.Item().PaddingVertical(12).LineHorizontal(1.5f).LineColor("#1a1a1a");
                    });

                    // ─── Content ────────────────────────────────────────
                    page.Content().Column(content =>
                    {
                        // Seller / Buyer
                        content.Item().PaddingBottom(18).Row(row =>
                        {
                            row.RelativeItem().Border(1).BorderColor("#e0e0e0").Padding(12).Column(seller =>
                            {
                                seller.Item().Text("SELLER / SPRZEDAWCA").Bold().FontSize(8).FontColor("#888888");
                                seller.Item().PaddingTop(4).Text("Kokomija").Bold().FontSize(10);
                                seller.Item().Text("Kraków, Poland");
                                seller.Item().Text("kontakt@kokomija.com");
                                seller.Item().Text("+48 123 456 789");
                            });

                            row.ConstantItem(15);

                            row.RelativeItem().Border(1).BorderColor("#e0e0e0").Padding(12).Column(buyer =>
                            {
                                buyer.Item().Text("BUYER / NABYWCA").Bold().FontSize(8).FontColor("#888888");
                                buyer.Item().PaddingTop(4).Text(order.CustomerName ?? $"{user.FirstName} {user.LastName}").Bold().FontSize(10);
                                buyer.Item().Text(order.CustomerEmail);
                                if (!string.IsNullOrEmpty(order.CustomerPhone))
                                    buyer.Item().Text(order.CustomerPhone);
                                if (!string.IsNullOrEmpty(order.ShippingAddress))
                                    buyer.Item().Text(order.ShippingAddress);
                                var cityParts = new[] { order.ShippingPostalCode, order.ShippingCity }.Where(s => !string.IsNullOrEmpty(s));
                                if (cityParts.Any())
                                    buyer.Item().Text(string.Join(" ", cityParts));
                                if (!string.IsNullOrEmpty(order.ShippingCountry))
                                    buyer.Item().Text(order.ShippingCountry);
                            });
                        });

                        // Items table — EU style with Net / VAT / Gross
                        content.Item().Table(table =>
                        {
                            table.ColumnsDefinition(cols =>
                            {
                                cols.ConstantColumn(28);       // #
                                cols.RelativeColumn(3.8f);     // Description
                                cols.RelativeColumn(0.8f);     // Qty
                                cols.RelativeColumn(1.2f);     // Net unit price
                                cols.RelativeColumn(1.2f);     // Net total
                                cols.RelativeColumn(1.0f);     // VAT % (widened to prevent % wrapping)
                                cols.RelativeColumn(1f);       // VAT amount
                                cols.RelativeColumn(1.3f);     // Gross total
                            });

                            // Header
                            table.Header(header =>
                            {
                                void HCell(string text, bool right = false)
                                {
                                    var cell = header.Cell().Background("#1a1a1a").Padding(6);
                                    var t = right ? cell.AlignRight() : cell;
                                    t.Text(text).FontColor("#ffffff").Bold().FontSize(8);
                                }
                                HCell("#");
                                HCell("Description / Opis");
                                HCell("Qty", true);
                                HCell($"Net ({cur})", true);
                                HCell($"Net total", true);
                                HCell("VAT %", true);
                                HCell($"VAT ({cur})", true);
                                HCell($"Gross ({cur})", true);
                            });

                            if (order.OrderItems != null)
                            {
                                var orderItemsList = order.OrderItems.ToList();
                                var idx = 1;
                                for (int i = 0; i < orderItemsList.Count; i++)
                                {
                                    var item = orderItemsList[i];
                                    var bg = idx % 2 == 0 ? "#f5f5f5" : "#ffffff";
                                    var variant = new List<string>();
                                    if (!string.IsNullOrEmpty(item.Color)) variant.Add(item.Color);
                                    if (!string.IsNullOrEmpty(item.Size)) variant.Add(item.Size);
                                    var variantText = variant.Count > 0 ? $" ({string.Join(", ", variant)})" : "";

                                    // Use actual Stripe line item amounts when available
                                    decimal itemGross, itemNet, itemVat, unitNet;
                                    decimal rowTaxPct;
                                    if (stripeLineItems != null && i < stripeLineItems.Count)
                                    {
                                        var sli = stripeLineItems[i];
                                        itemGross = sli.AmountTotal / 100m;
                                        itemVat = sli.AmountTax / 100m;
                                        itemNet = itemGross - itemVat;
                                        unitNet = item.Quantity > 0 ? Math.Round(itemNet / item.Quantity, 2) : itemNet;
                                        rowTaxPct = itemNet > 0 ? Math.Round(itemVat / itemNet * 100, 2) : 0;
                                    }
                                    else
                                    {
                                        // Fallback: derive from stored amounts
                                        itemGross = item.TotalPrice;
                                        itemNet = effectiveTaxRate > 0 ? Math.Round(itemGross / (1 + effectiveTaxRate), 2) : itemGross;
                                        itemVat = itemGross - itemNet;
                                        unitNet = effectiveTaxRate > 0 ? Math.Round(item.UnitPrice / (1 + effectiveTaxRate), 2) : item.UnitPrice;
                                        rowTaxPct = taxPercent;
                                    }

                                    table.Cell().Background(bg).Padding(5).Text(idx.ToString()).FontSize(8);
                                    table.Cell().Background(bg).Padding(5).Text($"{item.ProductName}{variantText}").FontSize(8.5f);
                                    table.Cell().Background(bg).Padding(5).AlignRight().Text(item.Quantity.ToString()).FontSize(8.5f);
                                    table.Cell().Background(bg).Padding(5).AlignRight().Text($"{unitNet:N2}").FontSize(8.5f);
                                    table.Cell().Background(bg).Padding(5).AlignRight().Text($"{itemNet:N2}").FontSize(8.5f);
                                    table.Cell().Background(bg).Padding(5).AlignRight().Text($"{rowTaxPct:0.##}%").FontSize(8.5f);
                                    table.Cell().Background(bg).Padding(5).AlignRight().Text($"{itemVat:N2}").FontSize(8.5f);
                                    table.Cell().Background(bg).Padding(5).AlignRight().Text($"{itemGross:N2}").FontSize(8.5f);
                                    idx++;
                                }

                                // Shipping row (no tax rates applied to shipping in this store)
                                if (order.ShippingCost > 0)
                                {
                                    var shipBg = idx % 2 == 0 ? "#f5f5f5" : "#ffffff";

                                    table.Cell().Background(shipBg).Padding(5).Text(idx.ToString()).FontSize(8);
                                    table.Cell().Background(shipBg).Padding(5).Text("Shipping / Dostawa").FontSize(8.5f);
                                    table.Cell().Background(shipBg).Padding(5).AlignRight().Text("1").FontSize(8.5f);
                                    table.Cell().Background(shipBg).Padding(5).AlignRight().Text($"{order.ShippingCost:N2}").FontSize(8.5f);
                                    table.Cell().Background(shipBg).Padding(5).AlignRight().Text($"{order.ShippingCost:N2}").FontSize(8.5f);
                                    table.Cell().Background(shipBg).Padding(5).AlignRight().Text("0%").FontSize(8.5f);
                                    table.Cell().Background(shipBg).Padding(5).AlignRight().Text("0.00").FontSize(8.5f);
                                    table.Cell().Background(shipBg).Padding(5).AlignRight().Text($"{order.ShippingCost:N2}").FontSize(8.5f);
                                }
                            }
                        });

                        // ─── Summary section ────────────────────────────
                        content.Item().PaddingTop(18).Row(row =>
                        {
                            // Left: payment info
                            row.RelativeItem().Column(left =>
                            {
                                left.Item().Text("PAYMENT DETAILS / DANE PŁATNOŚCI").Bold().FontSize(8).FontColor("#888888");
                                left.Item().PaddingTop(4).Text($"Method: Stripe (Online Card Payment)").FontSize(9);
                                left.Item().Text($"Paid on: {(order.PaidAt?.ToString("dd.MM.yyyy HH:mm") ?? "N/A")}").FontSize(9);
                                left.Item().Text($"Transaction: {order.StripePaymentIntentId}").FontSize(8).FontColor("#666666");
                                if (vipDiscountPct > 0)
                                    left.Item().PaddingTop(4).Text($"VIP {vipTierName} loyalty discount: {vipDiscountPct:0.##}% applied").FontSize(9).FontColor("#1565c0");
                                if (order.Coupon != null)
                                    left.Item().PaddingTop(4).Text($"Coupon applied: {order.Coupon.Code} (-{order.DiscountAmount:N2} {cur})").FontSize(9).FontColor("#c62828");
                            });

                            // Right: financial summary
                            row.ConstantItem(220).Column(summary =>
                            {
                                void SummaryRow(string label, string value, bool bold = false, string? color = null)
                                {
                                    summary.Item().PaddingVertical(2).Row(r =>
                                    {
                                        var lbl = r.RelativeItem().AlignLeft().Text(label).FontSize(9);
                                        if (bold) lbl.Bold();
                                        var val = r.ConstantItem(90).AlignRight().Text(value).FontSize(9);
                                        if (bold) val.Bold().FontSize(11);
                                        if (color != null) val.FontColor(color);
                                    });
                                }

                                // All amounts are actual Stripe-calculated values
                                SummaryRow("Net amount / Netto:", $"{order.TotalAmount - order.TaxAmount:N2} {sym}");
                                if (order.TaxAmount > 0)
                                    SummaryRow($"VAT ({taxPercent:0.##}%):", $"{order.TaxAmount:N2} {sym}");
                                if (order.ShippingCost > 0)
                                    SummaryRow("Shipping / Dostawa:", $"{order.ShippingCost:N2} {sym}");
                                if (order.DiscountAmount > 0)
                                    SummaryRow("Discount / Rabat:", $"-{order.DiscountAmount:N2} {sym}", color: "#c62828");

                                summary.Item().PaddingVertical(4).LineHorizontal(1.5f).LineColor("#1a1a1a");
                                SummaryRow("TOTAL / DO ZAPŁATY:", $"{order.TotalAmount:N2} {sym}", bold: true);
                            });
                        });

                        // ─── Notes ──────────────────────────────────────
                        content.Item().PaddingTop(25).Border(1).BorderColor("#e0e0e0").Padding(12).Column(notes =>
                        {
                            notes.Item().Text("NOTES / UWAGI").Bold().FontSize(8).FontColor("#888888");
                            notes.Item().PaddingTop(4).Text("This document serves as a proof of purchase. Goods sold online — the consumer has 14 days to withdraw from the contract without giving any reason (EU Directive 2011/83/EU).").FontSize(8).FontColor("#555555");
                            notes.Item().PaddingTop(2).Text("Dokument stanowi dowód zakupu. Towary sprzedane przez internet — konsument ma 14 dni na odstąpienie od umowy bez podania przyczyny (Dyrektywa UE 2011/83/UE).").FontSize(8).FontColor("#555555");
                        });
                    });

                    // ─── Footer ─────────────────────────────────────────
                    page.Footer().Column(footer =>
                    {
                        footer.Item().LineHorizontal(0.5f).LineColor("#cccccc");
                        footer.Item().PaddingTop(6).Row(row =>
                        {
                            row.RelativeItem().Text("Kokomija | Kraków, Poland | kontakt@kokomija.com").FontSize(7).FontColor("#999999");
                            row.RelativeItem().AlignRight().Text(text =>
                            {
                                text.Span("Page ").FontSize(7).FontColor("#999999");
                                text.CurrentPageNumber().FontSize(7).FontColor("#999999");
                                text.Span(" / ").FontSize(7).FontColor("#999999");
                                text.TotalPages().FontSize(7).FontColor("#999999");
                            });
                        });
                    });
                });
            });

            var pdfBytes = pdf.GeneratePdf();
            return File(pdfBytes, "application/pdf", $"Faktura_{invoiceNumber}.pdf");
        }

        [HttpGet]
        public IActionResult AccessDenied(string? returnUrl = null)
        {
            ViewData["ReturnUrl"] = returnUrl;
            return View();
        }

        [Authorize]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdateProfile(UpdateProfileViewModel model)
        {
            if (!ModelState.IsValid)
            {
                TempData["ErrorMessage"] = _localizationService["AccountPage_ProfileInvalid"];
                return RedirectToAction(nameof(Profile));
            }

            var user = await _userManager.GetUserAsync(User);
            if (user == null)
            {
                return RedirectToAction("Login");
            }

            user.FirstName = model.FirstName;
            user.LastName = model.LastName;
            user.Birthday = model.Birthday;
            user.DefaultAddress = model.DefaultAddress;
            user.DefaultCity = model.DefaultCity;
            user.DefaultPostalCode = model.DefaultPostalCode;
            user.DefaultCountry = model.DefaultCountry;

            var result = await _userManager.UpdateAsync(user);
            if (result.Succeeded)
            {
                _logger.LogInformation("User {UserId} updated profile", user.Id);
                TempData["SuccessMessage"] = _localizationService["Account_ProfileUpdatedSuccess"];
            }
            else
            {
                _logger.LogError("Failed to update profile for user {UserId}", user.Id);
                TempData["ErrorMessage"] = _localizationService["Account_ProfileUpdateError"];
            }

            return RedirectToAction(nameof(Profile));
        }

        [Authorize]
        [HttpGet]
        public IActionResult ChangePassword()
        {
            ViewData["AccountSection"] = "profile";
            return View();
        }

        [Authorize]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ChangePassword(ChangePasswordViewModel model)
        {
            ViewData["AccountSection"] = "profile";
            if (!ModelState.IsValid)
            {
                return View(model);
            }

            var user = await _userManager.GetUserAsync(User);
            if (user == null)
            {
                return RedirectToAction("Login");
            }

            var result = await _userManager.ChangePasswordAsync(user, model.CurrentPassword, model.NewPassword);
            if (result.Succeeded)
            {
                await _signInManager.RefreshSignInAsync(user);
                _logger.LogInformation("User {UserId} changed password", user.Id);
                TempData["SuccessMessage"] = _localizationService["AccountPage_PasswordChanged"];
                return RedirectToAction(nameof(Profile));
            }

            foreach (var error in result.Errors)
            {
                ModelState.AddModelError(string.Empty, error.Description);
            }

            return View(model);
        }

        /// <summary>Language and theme from the account page. Cookies open their own dialog there.</summary>
        [Authorize]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SaveChoices(string language, string theme, [FromServices] IUserChoiceService choices)
        {
            if (SiteLanguages.IsSupported(language)) await choices.SetLanguageAsync(HttpContext, language);
            if (UserChoiceService.IsTheme(theme)) await choices.SetThemeAsync(HttpContext, theme);
            TempData["SuccessMessage"] = _localizationService["AccountPage_ChoicesSaved"];
            return RedirectToAction(nameof(Profile));
        }

        [Authorize]
        [HttpPost]
        [ValidateAntiForgeryToken]
        [EnableRateLimiting("signin")]
        public async Task<IActionResult> DeleteAccount([FromBody] DeleteAccountRequest? request)
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null)
            {
                return Json(new { success = false, message = _localizationService["Cart_SignInFirst"] });
            }

            // An owner or developer account can't remove itself by accident: that needs a person with access
            var roles = await _userManager.GetRolesAsync(user);
            if (roles.Contains("Admin") || roles.Contains("Root"))
            {
                return Json(new { success = false, message = _localizationService["AccountPage_DeleteStaff"] });
            }

            // Someone at an unlocked computer can't delete the account. Accounts that only use Google or Facebook have no password.
            if (await _userManager.HasPasswordAsync(user)
                && !(await _signInManager.CheckPasswordSignInAsync(user, request?.Password ?? string.Empty, lockoutOnFailure: true)).Succeeded)
            {
                return Json(new { success = false, message = _localizationService["AccountPage_DeleteWrongPassword"] });
            }

            try
            {
                // All or nothing. Reviews and return requests can block the delete, and the cart and wishlist must survive that.
                await _unitOfWork.ExecuteInTransactionAsync(async () =>
                {
                    foreach (var item in await _unitOfWork.Carts.GetByUserIdAsync(user.Id))
                    {
                        _unitOfWork.Carts.Remove(item);
                    }

                    foreach (var item in await _unitOfWork.Wishlists.GetByUserIdAsync(user.Id))
                    {
                        _unitOfWork.Wishlists.Remove(item);
                    }

                    await _unitOfWork.SaveChangesAsync();

                    var result = await _userManager.DeleteAsync(user);
                    if (!result.Succeeded)
                    {
                        throw new InvalidOperationException(string.Join(", ", result.Errors.Select(e => e.Description)));
                    }
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Account {UserId} could not be deleted; nothing was changed", user.Id);
                return Json(new { success = false, message = _localizationService["AccountPage_DeleteBlocked"] });
            }

            await _signInManager.SignOutAsync();
            _logger.LogInformation("User {UserId} deleted their account", user.Id);
            return Json(new { success = true, message = _localizationService["AccountPage_Deleted"], redirectUrl = "/" });
        }

        [Authorize]
        [HttpGet]
        public async Task<IActionResult> OrderDetails(int id)
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null)
            {
                return RedirectToAction("Login", new { returnUrl = $"/Account/OrderDetails/{id}" });
            }

            // Load business profile for invoice visibility check
            var businessProfile = await _nipValidationService.GetBusinessProfileAsync(user.Id);

            // With its items (plain GetByIdAsync left the page's product list empty)
            var order = await _unitOfWork.Orders.GetOrderWithFullDetailsAsync(id);
            if (order == null || order.UserId != user.Id)
            {
                return NotFound();
            }
            
            // Get shipment info if available
            var shipment = await _unitOfWork.Repository<OrderShipment>()
                .FirstOrDefaultAsync(s => s.OrderId == order.Id, s => s.ShippingRate);

            // Check for existing return requests on this order
            var existingReturn = await _dbContext.ReturnRequests
                .Where(rr => rr.OrderId == order.Id && rr.Status != Entity.ReturnRequestStatus.Cancelled)
                .OrderByDescending(rr => rr.RequestedAt)
                .Select(rr => new { rr.Id, rr.Status })
                .FirstOrDefaultAsync();

            var hasExistingReturn = existingReturn != null;
            var returnWindow = await _returnRequestService.WindowAsync(order);

            // A piece on a live return can't go twice; one that was refused or called off can
            var canRequestReturn = returnWindow.Open && (await _returnRequestService.PiecesLeftAsync(order)).Values.Any(left => left > 0);

            var orderViewModel = new Models.ViewModels.Account.OrderViewModel
            {
                Id = order.Id,
                OrderNumber = order.OrderNumber,
                OrderDate = order.CreatedAt,
                TotalAmount = order.TotalAmount,
                SubtotalAmount = order.SubtotalAmount,
                ShippingCost = order.ShippingCost,
                DiscountAmount = order.DiscountAmount,
                TaxAmount = order.TaxAmount,
                OrderStatus = order.OrderStatus,
                PaymentStatus = order.PaymentStatus,
                Currency = order.Currency,
                SessionStatus = order.SessionStatus,
                CustomerCountry = order.CustomerCountry,
                ItemCount = order.OrderItems?.Count ?? 0,
                CanCancel = OrderCancellation.CanCancel(order.OrderStatus),
                CanRequestReturn = canRequestReturn,
                ReturnDeadlineNote = canRequestReturn ? ReturnDeadlineNote(returnWindow) : null,
                HasReturnRequest = hasExistingReturn,
                ReturnRequestId = existingReturn?.Id,
                ReturnRequestStatus = existingReturn?.Status.ToString(),
                
                // Shipping details
                ShippingMethod = shipment?.ShippingRate?.Name,
                TrackingNumber = shipment?.TrackingNumber,
                ShippedAt = order.ShippedAt,
                DeliveredAt = order.DeliveredAt,
                
                // Address details
                ShippingAddress = order.ShippingAddress,
                ShippingCity = order.ShippingCity,
                ShippingPostalCode = order.ShippingPostalCode,
                ShippingCountry = order.ShippingCountry,
                CustomerEmail = order.CustomerEmail,
                CustomerPhone = order.CustomerPhone,
                
                // Payment details
                PaymentMethod = "Stripe",
                StripePaymentIntentId = order.StripePaymentIntentId,
                PaidAt = order.PaidAt,
                
                // Coupon
                CouponCode = order.Coupon?.Code,
                
                // Business order - check if user has a verified business profile
                IsBusinessOrder = businessProfile != null && businessProfile.IsVerified,
                
                Items = order.OrderItems?.Select(oi => new Models.ViewModels.Account.OrderItemViewModel
                {
                    Id = oi.Id,
                    ProductId = oi.ProductVariant?.ProductId ?? 0,
                    ProductName = oi.ProductName,
                    ProductImage = oi.ProductVariant?.Product?.Images?.FirstOrDefault()?.ImageUrl,
                    ColorName = oi.ProductVariant?.Color?.Name ?? oi.Color,
                    SizeName = oi.ProductVariant?.Size?.Name ?? oi.Size,
                    Quantity = oi.Quantity,
                    UnitPrice = oi.UnitPrice,
                    TotalPrice = oi.TotalPrice
                }) ?? Enumerable.Empty<Models.ViewModels.Account.OrderItemViewModel>()
            };

            return View(orderViewModel);
        }

        [Authorize]
        [HttpGet]
        public async Task<IActionResult> ReturnRequest(int orderId)
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null)
            {
                return RedirectToAction("Login", new { returnUrl = $"/Account/ReturnRequest?orderId={orderId}" });
            }

            var order = await _unitOfWork.Orders.GetOrderWithFullDetailsAsync(orderId);
            if (order == null || order.UserId != user.Id)
            {
                return NotFound();
            }

var window = await _returnRequestService.WindowAsync(order);
            if (!window.Open)
            {
                TempData["ErrorMessage"] = _localizationService[ReturnRefusedKey(order)];
                return RedirectToAction(nameof(OrderDetails), new { id = orderId });
            }

            // Only pieces not on a return yet: a line can go back in parts
            var piecesLeft = await _returnRequestService.PiecesLeftAsync(order);
            var availableItems = (order.OrderItems ?? Enumerable.Empty<Entity.OrderItem>())
                .Where(oi => piecesLeft[oi.Id] > 0)
                .Select(oi => new Models.ViewModels.Account.OrderItemViewModel
                {
                    Id = oi.Id,
                    ProductId = oi.ProductVariant?.ProductId ?? 0,
                    ProductName = oi.ProductName,
                    ProductImage = oi.ProductVariant?.Product?.Images?.FirstOrDefault()?.ImageUrl,
                    ColorName = oi.ProductVariant?.Color?.Name ?? oi.Color,
                    SizeName = oi.ProductVariant?.Size?.Name ?? oi.Size,
                    Quantity = piecesLeft[oi.Id],
                    UnitPrice = oi.UnitPrice,
                    TotalPrice = ReturnMoney.PaidForPieces(order, oi.Id, piecesLeft[oi.Id], oi.Quantity - piecesLeft[oi.Id])
                })
                .ToList();

            // If all items already have return requests, redirect to the most recent one
            if (!availableItems.Any())
            {
                var latestReturn = await _dbContext.ReturnRequests
                    .Where(rr => rr.OrderId == orderId && rr.Status != Entity.ReturnRequestStatus.Cancelled)
                    .OrderByDescending(rr => rr.RequestedAt)
                    .FirstOrDefaultAsync();
                if (latestReturn != null)
                    return RedirectToAction("ReturnRequestDetails", new { id = latestReturn.Id });

                TempData["ErrorMessage"] = _localizationService["AccountPage_ReturnAllSent"];
                return RedirectToAction(nameof(OrderDetails), new { id = orderId });
            }

            var model = new ReturnRequestViewModel
            {
                OrderId = order.Id,
                OrderNumber = order.OrderNumber,
                OrderStatus = order.OrderStatus,
                DeadlineNote = ReturnDeadlineNote(window),
                OrderItems = availableItems
            };

            return View(model);
        }

        [Authorize]
        [HttpPost]
        [ValidateAntiForgeryToken]
        [RequestSizeLimit(60 * 1024 * 1024)] // Five photos of 10 MB each, and the form around them
        public async Task<IActionResult> ReturnRequest(ReturnRequestViewModel model, [FromServices] IReturnPhotos photos)
        {
            if (!ModelState.IsValid)
            {
                TempData["ErrorMessage"] = _localizationService["AccountPage_ReturnBadPieces"];
                return RedirectToAction("ReturnRequest", new { orderId = model.OrderId });
            }

            var user = await _userManager.GetUserAsync(User);
            if (user == null)
            {
                return RedirectToAction("Login");
            }

            var orderToReturn = await _unitOfWork.Orders.GetOrderWithFullDetailsAsync(model.OrderId);
            if (orderToReturn == null || orderToReturn.UserId != user.Id)
            {
                TempData["ErrorMessage"] = _localizationService["AccountPage_OrderNotFound"];
                return RedirectToAction(nameof(Orders));
            }

            if (!(await _returnRequestService.WindowAsync(orderToReturn)).Open)
            {
                TempData["ErrorMessage"] = _localizationService[ReturnRefusedKey(orderToReturn)];
                return RedirectToAction(nameof(OrderDetails), new { id = model.OrderId });
            }

            if (!model.SelectedItemIds.Any())
            {
                TempData["ErrorMessage"] = _localizationService["AccountPage_ReturnPickItem"];
                return RedirectToAction("ReturnRequest", new { orderId = model.OrderId });
            }

            var left = await _returnRequestService.PiecesLeftAsync(orderToReturn);
            if (model.SelectedItemIds.Any(id => !left.TryGetValue(id, out var most) || most < 1 || (model.Quantities.TryGetValue(id, out var pieces) && (pieces < 1 || pieces > most))))
            {
                TempData["ErrorMessage"] = _localizationService["AccountPage_ReturnBadPieces"];
                return RedirectToAction("ReturnRequest", new { orderId = model.OrderId });
            }

            // Photos: optional, at most 5, each decoded and re-encoded (a file that is not a real image fails here)
            var photoFiles = new List<string>();
            foreach (var photo in (model.Photos ?? new List<IFormFile>()).Where(p => p.Length > 0).Take(MaxReturnPhotos))
            {
                if (photo.Length > 10 * 1024 * 1024)
                {
                    TempData["ErrorMessage"] = string.Format(_localizationService["AccountPage_PhotoTooBig"], photo.FileName);
                    return RedirectToAction("ReturnRequest", new { orderId = model.OrderId });
                }
                var saved = await photos.SaveAsync(photo);
                if (saved == null)
                {
                    TempData["ErrorMessage"] = string.Format(_localizationService["AccountPage_PhotoNotImage"], photo.FileName);
                    return RedirectToAction("ReturnRequest", new { orderId = model.OrderId });
                }
                photoFiles.Add(saved);
            }
            var description = ReturnDescription(model.Details);
            var parcelKey = Guid.NewGuid().ToString("N");

            // Create return requests for each selected item
            var created = new List<int>();
            foreach (var orderItemId in model.SelectedItemIds)
            {
                var orderItem = orderToReturn.OrderItems?.FirstOrDefault(oi => oi.Id == orderItemId);
                if (orderItem == null) continue;

                try
                {
                    var createDto = new Models.ViewModels.ReturnRequest.CreateReturnRequestDto
                    {
                        OrderId = model.OrderId,
                        OrderItemId = orderItemId,
                        Reason = string.IsNullOrWhiteSpace(model.Reason) ? ReturnReasons.NotGiven : model.Reason,
                        Description = description,
                        Quantity = model.Quantities.TryGetValue(orderItemId, out var pieces) ? pieces : null,
                        ParcelKey = parcelKey,
                        PhotoFiles = photoFiles
                    };

                    var (success, message, requestId) = await _returnRequestService.CreateReturnRequestAsync(createDto, user.Id);
                    if (success && requestId.HasValue) created.Add(requestId.Value);
                    else _logger.LogWarning("Return request failed for order item {OrderItemId}: {Message}", orderItemId, message);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to create return request for order item {OrderItemId}", orderItemId);
                }
            }

            if (created.Count > 0)
            {
                // One acknowledgement for the whole form, with the address: this is the buyer's proof of withdrawing
                await _returnRequestService.ConfirmReceivedAsync(created);
                TempData["SuccessMessage"] = string.Format(_localizationService["AccountPage_ReturnSent"], created.Count);
            }
            else
            {
                TempData["ErrorMessage"] = _localizationService["AccountPage_ReturnFailed"];
            }

            return RedirectToAction(nameof(Returns));
        }

        private const int MaxReturnPhotos = 5;

        // The stored description is built here from plain text, never taken as HTML from the shopper: the admin page
        // renders it as HTML, and a crafted description used to run script there.
        private static string ReturnDescription(string? text) => string.IsNullOrWhiteSpace(text)
            ? string.Empty
            : "<p>" + System.Net.WebUtility.HtmlEncode(text.Trim()).Replace("\r\n", "<br>").Replace("\n", "<br>") + "</p>";

        // A return's photo, for its customer and for staff: the file sits outside wwwroot, so this is the only way to it
        [Authorize]
        [HttpGet]
        public async Task<IActionResult> ReturnPhoto(int id, [FromServices] IReturnPhotos photos)
        {
            var image = await _unitOfWork.Repository<Entity.ReturnRequestImage>().FirstOrDefaultAsync(i => i.Id == id, i => i.ReturnRequest);
            if (image == null) return NotFound();

            var staff = StaffRoles.IsShopStaff(User);
            if (!staff && image.ReturnRequest.UserId != _userManager.GetUserId(User)) return NotFound();

            var path = photos.PathOf(image.ImageUrl);
            if (path == null) return NotFound();

            Response.Headers.CacheControl = "private, max-age=3600";
            return PhysicalFile(path, "image/jpeg");
        }

        [Authorize]
        [HttpGet]
        public async Task<IActionResult> ReturnRequestDetails(int id, [FromServices] ICompanyProfileService company)
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null)
            {
                return RedirectToAction("Login", new { returnUrl = $"/Account/ReturnRequestDetails?id={id}" });
            }

            var returnRequest = await _dbContext.ReturnRequests
                .Include(rr => rr.Order)
                .Include(rr => rr.OrderItem)
                    .ThenInclude(oi => oi!.ProductVariant)
                        .ThenInclude(pv => pv!.Product)
                            .ThenInclude(p => p!.Images)
                .Include(rr => rr.OrderItem)
                    .ThenInclude(oi => oi!.ProductVariant)
                        .ThenInclude(pv => pv!.Color)
                .Include(rr => rr.OrderItem)
                    .ThenInclude(oi => oi!.ProductVariant)
                        .ThenInclude(pv => pv!.Size)
                .Include(rr => rr.StatusHistory)
                .Include(rr => rr.Images)
                .FirstOrDefaultAsync(rr => rr.Id == id && rr.UserId == user.Id);

            if (returnRequest == null)
            {
                TempData["ErrorMessage"] = _localizationService["return_request_not_found"];
                return RedirectToAction("Index");
            }

            var viewModel = new Models.ViewModels.Account.ReturnRequestDetailsViewModel
            {
                Id = returnRequest.Id,
                OrderId = returnRequest.OrderId,
                OrderNumber = returnRequest.Order?.OrderNumber ?? "N/A",
                Status = returnRequest.Status.ToString(),
                Reason = returnRequest.Reason ?? "Not specified",
                Description = returnRequest.Description,
                RequestedAmount = returnRequest.RequestedAmount,
                RefundedAmount = returnRequest.RefundedAmount,
                RefundTransactionId = returnRequest.StripeRefundId,
                RequestedAt = returnRequest.RequestedAt,
                ReviewedAt = returnRequest.ReviewedAt,
                ReviewedBy = returnRequest.ReviewedBy,
                ReviewNotes = returnRequest.ReviewNotes,
                CompletedAt = returnRequest.RefundedAt,
                ReturnsTo = (await company.GetAsync()).ReturnsTo,
                LastDay = ReturnWindow.LastDayAfter(returnRequest.RequestedAt),
                OrderItem = returnRequest.OrderItem != null ? new Models.ViewModels.Account.OrderItemViewModel
                {
                    Id = returnRequest.OrderItem.Id,
                    ProductId = returnRequest.OrderItem.ProductVariant?.ProductId ?? 0,
                    ProductName = returnRequest.OrderItem.ProductName,
                    ProductImage = returnRequest.OrderItem.ProductVariant?.Product?.Images?.FirstOrDefault()?.ImageUrl,
                    ColorName = returnRequest.OrderItem.ProductVariant?.Color?.Name ?? returnRequest.OrderItem.Color,
                    SizeName = returnRequest.OrderItem.ProductVariant?.Size?.Name ?? returnRequest.OrderItem.Size,
                    Quantity = returnRequest.Quantity ?? returnRequest.OrderItem.Quantity,
                    UnitPrice = returnRequest.OrderItem.UnitPrice,
                    TotalPrice = returnRequest.OrderItem.TotalPrice
                } : null,
                StatusHistory = returnRequest.StatusHistory?
                    .OrderByDescending(sh => sh.ChangedAt)
                    .Select(sh => new Models.ViewModels.Account.ReturnStatusHistoryViewModel
                    {
                        Id = sh.Id,
                        PreviousStatus = null, // StatusHistory tracks current status only
                        NewStatus = sh.Status.ToString(),
                        ChangedAt = sh.ChangedAt,
                        ChangedBy = sh.ChangedBy,
                        Notes = sh.Notes
                    }).ToList() ?? new List<Models.ViewModels.Account.ReturnStatusHistoryViewModel>(),
                Images = returnRequest.Images?.Select(img => Url.Action(nameof(ReturnPhoto), new { id = img.Id })!).ToList() ?? new List<string>()
            };

            return View(viewModel);
        }

        [Authorize]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CancelReturnRequest(int id)
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null)
            {
                return RedirectToAction("Login");
            }

            var returnRequest = await _dbContext.ReturnRequests
                .FirstOrDefaultAsync(rr => rr.Id == id && rr.UserId == user.Id);

            if (returnRequest == null)
            {
                TempData["ErrorMessage"] = _localizationService["return_request_not_found"];
                return RedirectToAction("Index");
            }

            // Once the parcel is back, the return is under way and only staff can end it
            if (returnRequest.Status != Entity.ReturnRequestStatus.Pending)
            {
                TempData["ErrorMessage"] = _localizationService["cannot_cancel_return_request"];
                return RedirectToAction("ReturnRequestDetails", new { id });
            }

            returnRequest.Status = Entity.ReturnRequestStatus.Cancelled;

            // Add status history
            var statusHistory = new Entity.ReturnStatusHistory
            {
                ReturnRequestId = returnRequest.Id,
                Status = Entity.ReturnRequestStatus.Cancelled,
                ChangedAt = DateTime.UtcNow,
                ChangedBy = user.Id,
                Notes = "Cancelled by customer"
            };

            _dbContext.Add(statusHistory);
            await _dbContext.SaveChangesAsync();

            TempData["SuccessMessage"] = _localizationService["return_request_cancelled"];
            return RedirectToAction(nameof(Returns));
        }

        #endregion

        #region Business Profile

        /// <summary>
        /// Checks if the current user can attempt NIP verification (rate limiting)
        /// </summary>
        [Authorize]
        [HttpGet]
        public async Task<IActionResult> CanVerifyNIP()
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null)
            {
                return Json(new { success = false, message = _localizationService["Cart_SignInFirst"] });
            }

            var (canAttempt, waitTime) = await _nipValidationService.CanAttemptVerificationAsync(user.Id);
            
            return Json(new 
            { 
                success = true,
                canAttempt,
                waitMinutes = waitTime?.TotalMinutes,
                waitMessage = waitTime.HasValue
                    ? string.Format(_localizationService["Business_Nip_RateLimited"], Math.Max(1, (int)Math.Ceiling(waitTime.Value.TotalMinutes)))
                    : null
            });
        }

        /// <summary>
        /// Verifies the Polish NIP number with the government API
        /// </summary>
        [Authorize]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> VerifyNIP([FromBody] Models.ViewModels.Account.NIPVerificationRequestModel model)
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null)
            {
                return Json(new { success = false, message = _localizationService["Cart_SignInFirst"] });
            }

            if (string.IsNullOrWhiteSpace(model?.NIP))
            {
                return Json(new { success = false, message = _localizationService["Business_Nip_Required"] });
            }

            // The company name is matched against the registry (see NIPValidationService.CompanyNamesMatch)
            if (string.IsNullOrWhiteSpace(model.CompanyName))
            {
                return Json(new { success = false, message = _localizationService["Business_CompanyNameRequired"] });
            }

            if (string.IsNullOrWhiteSpace(model.Phone))
            {
                return Json(new { success = false, message = _localizationService["Business_PhoneRequired"] });
            }

            var ipAddress = HttpContext.Connection.RemoteIpAddress?.ToString();

            // Save existing user-provided fields before verification (they should survive re-verification)
            var existingProfile = await _nipValidationService.GetBusinessProfileAsync(user.Id);
            var existingPhone = existingProfile?.Phone;
            var existingEmail = existingProfile?.CompanyEmail;
            var existingContact = existingProfile?.ContactPerson;
            var existingPosition = existingProfile?.Position;

            // Checks format, checksum, rate limit, the government registry and the company name, and only then
            // marks the profile verified
            var result = await _nipValidationService.ValidateNIPAsync(model.NIP, user.Id, ipAddress, model.CompanyName);

            if (result.IsValid && result.BusinessProfile != null)
            {
                _logger.LogInformation("User {UserId} verified a tax ID. Company: {Company}", user.Id, result.BusinessProfile.CompanyName);

                // Save SECONDARY fields (user-provided contact info). Priority: new user input > existing saved data
                result.BusinessProfile.Phone = !string.IsNullOrWhiteSpace(model.Phone) ? model.Phone : existingPhone;
                result.BusinessProfile.CompanyEmail = !string.IsNullOrWhiteSpace(model.CompanyEmail) ? model.CompanyEmail : existingEmail;
                result.BusinessProfile.ContactPerson = !string.IsNullOrWhiteSpace(model.ContactPerson) ? model.ContactPerson : existingContact;
                result.BusinessProfile.Position = !string.IsNullOrWhiteSpace(model.Position) ? model.Position : existingPosition;

                await _unitOfWork.SaveChangesAsync();

                return Json(new
                {
                    success = true,
                    message = _localizationService["Business_Verified"],
                    profile = new
                    {
                        nip = result.BusinessProfile.NIP,
                        companyName = result.BusinessProfile.CompanyName,
                        regon = result.BusinessProfile.REGON,
                        krs = result.BusinessProfile.KRS,
                        vatStatus = result.BusinessProfile.VATStatus,
                        residenceAddress = result.BusinessProfile.ResidenceAddress,
                        workingAddress = result.BusinessProfile.WorkingAddress,
                        phone = result.BusinessProfile.Phone,
                        isVerified = result.BusinessProfile.IsVerified,
                        verifiedAt = result.BusinessProfile.VerifiedAt
                    }
                });
            }

            _logger.LogWarning("User {UserId} failed to verify a tax ID: {Error}", user.Id, result.ErrorMessage);

            var message = result.ErrorCode switch
            {
                NIPValidationError.InvalidFormat => _localizationService["Business_Nip_InvalidFormat"],
                NIPValidationError.InvalidChecksum => _localizationService["Business_Nip_InvalidChecksum"],
                NIPValidationError.RateLimited => string.Format(_localizationService["Business_Nip_RateLimited"],
                    Math.Max(1, (int)Math.Ceiling(result.WaitTime?.TotalMinutes ?? 1))),
                NIPValidationError.NotFound => _localizationService["Business_Nip_NotFound"],
                NIPValidationError.NameMismatch => string.Format(_localizationService["Business_Nip_NameMismatch"], result.CompanyName),
                NIPValidationError.RegistryUnavailable => _localizationService["Business_Nip_RegistryUnavailable"],
                NIPValidationError.RegistryBusy => _localizationService["Business_Nip_RegistryBusy"],
                NIPValidationError.NotActive => string.Format(_localizationService["Business_Nip_NotActive"], result.VATStatus),
                NIPValidationError.TakenByAnotherAccount => _localizationService["Business_Nip_Taken"],
                _ => _localizationService["Business_Nip_Error"]
            };

            return Json(new
            {
                success = false,
                message,
                rateLimited = result.RateLimited,
                waitMinutes = result.WaitTime?.TotalMinutes
            });
        }

        /// <summary>
        /// Gets the current user's business profile
        /// </summary>
        [Authorize]
        [HttpGet]
        public async Task<IActionResult> GetBusinessProfile()
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null)
            {
                return Json(new { success = false, message = _localizationService["Cart_SignInFirst"] });
            }

            var profile = await _nipValidationService.GetBusinessProfileAsync(user.Id);
            
            if (profile == null)
            {
                return Json(new { success = true, hasProfile = false });
            }

            return Json(new 
            { 
                success = true, 
                hasProfile = true,
                profile = new
                {
                    id = profile.Id,
                    nip = profile.NIP,
                    companyName = profile.CompanyName,
                    regon = profile.REGON,
                    krs = profile.KRS,
                    vatStatus = profile.VATStatus,
                    residenceAddress = profile.ResidenceAddress,
                    workingAddress = profile.WorkingAddress,
                    isVerified = profile.IsVerified,
                    isBusinessModeActive = profile.IsBusinessModeActive,
                    verifiedAt = profile.VerifiedAt,
                    createdAt = profile.CreatedAt
                }
            });
        }

        /// <summary>
        /// Toggles business mode for shopping (switches between retail and B2B mode)
        /// </summary>
        [Authorize]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ToggleBusinessMode()
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null)
            {
                return Json(new { success = false, message = _localizationService["Cart_SignInFirst"] });
            }

            var profile = await _nipValidationService.GetBusinessProfileAsync(user.Id);
            if (profile == null || !profile.IsVerified)
            {
                return Json(new { success = false, message = _localizationService["Business_NotVerified"] });
            }

            var newStatus = await _nipValidationService.ToggleBusinessModeAsync(user.Id);
            
            _logger.LogInformation("User {UserId} toggled business mode to {Status}", user.Id, newStatus);

            // The header switch is a plain form: without JavaScript, go back to the page it was on
            if (Request.Headers.XRequestedWith != "XMLHttpRequest")
            {
                var referer = Request.Headers.Referer.ToString();
                return Url.IsLocalUrl(referer) || (Uri.TryCreate(referer, UriKind.Absolute, out var uri) && uri.Host == Request.Host.Host)
                    ? Redirect(referer)
                    : RedirectToAction("Index", "Home");
            }

            return Json(new 
            { 
                success = true, 
                isBusinessModeActive = newStatus,
                message = newStatus
                    ? _localizationService["Business_ModeOn"]
                    : _localizationService["Business_ModeOff"]
            });
        }

        #endregion

        #region External Authentication (Google, Facebook, Apple)
        [HttpPost]
        [AllowAnonymous]
        [ValidateAntiForgeryToken]
        public IActionResult ExternalLogin(string provider, string? returnUrl = null, bool popupMode = false)
        {
            _logger.LogInformation("ExternalLogin called with provider: {Provider}, returnUrl: {ReturnUrl}, popupMode: {PopupMode}", provider, returnUrl, popupMode);
            
            // Request a redirect to the external login provider - pass popupMode in state
            var redirectUrl = Url.Action(nameof(ExternalLoginCallback), "Account", new { ReturnUrl = returnUrl, popupMode });
            _logger.LogInformation("Redirect URL: {RedirectUrl}", redirectUrl);
            
            
            var properties = _signInManager.ConfigureExternalAuthenticationProperties(provider, redirectUrl);
            _logger.LogInformation("Configured external authentication properties for {Provider}", provider);
            _logger.LogInformation("About to return Challenge for provider: {Provider}", provider);
            
            return Challenge(properties, provider);
        }

        [HttpGet]
        [AllowAnonymous]
        public async Task<IActionResult> ExternalLoginCallback(string? returnUrl = null, string? remoteError = null, bool popupMode = false)
        {
            returnUrl ??= Url.Content("~/");

            if (remoteError != null)
            {
                _logger.LogError("Error from external provider: {Error}", remoteError);
                TempData["ErrorMessage"] = $"Error from external provider: {remoteError}";
                return RedirectToAction(nameof(Login), new { ReturnUrl = returnUrl });
            }

            try
            {
                var info = await _signInManager.GetExternalLoginInfoAsync();
                if (info == null)
                {
                    _logger.LogWarning("External login info not available. Check OAuth configuration and callback URL.");
                    _logger.LogWarning("Current request URL: {RequestUrl}", $"{Request.Scheme}://{Request.Host}{Request.Path}{Request.QueryString}");
                    _logger.LogWarning("Available cookies: {Cookies}", string.Join(", ", Request.Cookies.Keys));
                    TempData["ErrorMessage"] = "External login information not available. Please ensure your OAuth callback URL is correctly configured.";
                    return RedirectToAction(nameof(Login), new { ReturnUrl = returnUrl });
                }

                _logger.LogInformation("External login info retrieved for provider: {Provider}", info.LoginProvider);

                // Sign in the user with this external login provider if the user already has a login
                var linkedUser = await _userManager.FindByLoginAsync(info.LoginProvider, info.ProviderKey);
                if (linkedUser != null)
                {
                    await SyncStaffCodeAsync(linkedUser);
                }

                var result = await _signInManager.ExternalLoginSignInAsync(info.LoginProvider, info.ProviderKey, isPersistent: false, bypassTwoFactor: false);

                // Google doesn't replace the code: from the small window, the page behind it moves on to the code
                if (result.RequiresTwoFactor && linkedUser != null)
                {
                    await SendStaffCodeAsync(linkedUser);
                    return HandleLoginSuccess(Url.Action(nameof(LoginWith2fa), new { returnUrl })!, popupMode);
                }

                
                if (result.Succeeded)
                {
                    _logger.LogInformation("User logged in with {Provider} provider", info.LoginProvider);
                    
                    // Update last login time
                    var user = await _userManager.FindByLoginAsync(info.LoginProvider, info.ProviderKey);
                    if (user != null)
                    {
                        user.LastLoginAt = DateTime.UtcNow;
                        await _unitOfWork.SaveChangesAsync();
                    }

                    return HandleLoginSuccess(returnUrl, popupMode);
                }

                if (result.IsLockedOut)
                {
                    _logger.LogWarning("User account locked out during external login");
                    return View("Lockout");
                }
                else
                {
                    // Get email from external provider
                    var email = info.Principal.FindFirstValue(ClaimTypes.Email);
                    if (string.IsNullOrEmpty(email))
                    {
                        _logger.LogError("Email claim not received from external provider");
                        TempData["ErrorMessage"] = "Email not provided by the external login provider.";
                        return RedirectToAction(nameof(Login));
                    }

                    // Check if a user with this email already exists
                    var existingUser = await _userManager.FindByEmailAsync(email);
                    
                    if (existingUser != null)
                    {
                        // Never link by e-mail alone. Anyone can register someone else's address with their own password and
                        // wait: linking would open the real owner's account to that password. The owner signs in first and
                        // links the provider in their account (LinkLogin).
                        _logger.LogInformation("{Provider} sign-in refused: an account with that e-mail already exists", info.LoginProvider);
                        await HttpContext.SignOutAsync(IdentityConstants.ExternalScheme);
                        TempData["ErrorMessage"] = string.Format(_localizationService["SignIn_ExternalExists"], info.ProviderDisplayName ?? info.LoginProvider);
                        return RedirectToAction(nameof(Login), new { ReturnUrl = returnUrl });
                    }

                // No existing user - create a new account
                // Extract user information from claims
                var newFirstName = info.Principal.FindFirstValue(ClaimTypes.GivenName) ?? "";
                var newLastName = info.Principal.FindFirstValue(ClaimTypes.Surname) ?? "";
                var newName = info.Principal.FindFirstValue(ClaimTypes.Name) ?? "";
                
                // Extract birthday from claims
                var newBirthdayClaim = info.Principal.FindFirstValue(ClaimTypes.DateOfBirth) 
                    ?? info.Principal.FindFirstValue("urn:google:birthday")
                    ?? info.Principal.FindFirstValue("birthday");
                DateTime? newBirthday = null;
                if (!string.IsNullOrEmpty(newBirthdayClaim) && DateTime.TryParse(newBirthdayClaim, out var parsedBirthday))
                {
                    newBirthday = parsedBirthday;
                    _logger.LogInformation("Extracted birthday from {Provider}: {Birthday}", info.LoginProvider, newBirthday);
                }

                // If first/last name not available, try to split the full name
                if (string.IsNullOrEmpty(newFirstName) && !string.IsNullOrEmpty(newName))
                {
                    var nameParts = newName.Split(' ', 2);
                    newFirstName = nameParts[0];
                    newLastName = nameParts.Length > 1 ? nameParts[1] : "";
                }

                var user = new ApplicationUser
                {
                    UserName = email,
                    Email = email,
                    EmailConfirmed = true, // Email is confirmed by the external provider
                    FirstName = newFirstName,
                    LastName = newLastName,
                    Birthday = newBirthday,
                    IsActive = true,
                    CreatedAt = DateTime.UtcNow
                };

                var createResult = await _userManager.CreateAsync(user);
                if (createResult.Succeeded)
                {
                    // Add the external login
                    createResult = await _userManager.AddLoginAsync(user, info);
                    if (createResult.Succeeded)
                    {
                        _logger.LogInformation("User created an account using {Provider} provider", info.LoginProvider);

                        // Assign Customer role
                        await _userManager.AddToRoleAsync(user, "Customer");

                        // Create Stripe customer
                        try
                        {
                            var stripeCustomerId = await _stripeCustomerService.CreateCustomerAsync(user);
                            user.StripeCustomerId = stripeCustomerId;
                            await _unitOfWork.SaveChangesAsync();
                            
                            _logger.LogInformation("Stripe customer created/updated for external login user: {CustomerId}", stripeCustomerId);
                        }
                        catch (Exception ex)
                        {
                            _logger.LogError(ex, "Failed to create Stripe customer for external login user");
                            // Continue - don't block login if Stripe fails
                        }

                        // Sign in the user
                        await _signInManager.SignInAsync(user, isPersistent: false, info.LoginProvider);

                        TempData["SuccessMessage"] = $"Welcome! Your account has been created with {info.LoginProvider}.";

                        // Check if admin role
                        var roles = await _userManager.GetRolesAsync(user);
                        if (roles.Contains("Admin"))
                        {
                            return popupMode ? HandleLoginSuccess(Url.Action("Index", "Admin")!, popupMode) : RedirectToAction("Index", "Admin");
                        }

                        return HandleLoginSuccess(returnUrl, popupMode);
                    }
                }

                foreach (var error in createResult.Errors)
                {
                    ModelState.AddModelError(string.Empty, error.Description);
                    _logger.LogError("Error creating user from external login: {Error}", error.Description);
                }

                TempData["ErrorMessage"] = "Failed to create account. Please try again or use a different login method.";
                return RedirectToAction(nameof(Login));
            }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Exception during external login callback: {Message}", ex.Message);
                TempData["ErrorMessage"] = $"Authentication failed: {ex.Message}. Please try again.";
                return RedirectToAction(nameof(Login), new { ReturnUrl = returnUrl });
            }
        }

        /// <summary>
        /// Handle successful login - either redirect or show success page for popup mode
        /// </summary>
        private IActionResult HandleLoginSuccess(string returnUrl, bool popupMode)
        {
            // Only addresses on this site: the popup page hands this one to script
            if (string.IsNullOrEmpty(returnUrl) || !Url.IsLocalUrl(returnUrl))
                returnUrl = Url.Content("~/");

            if (popupMode)
            {
                // Show success page that will close popup and notify parent window
                ViewData["RedirectUrl"] = returnUrl;
                ViewData["IsPopup"] = true;
                return View("LoginSuccess");
            }
            
            return LocalRedirect(returnUrl);
        }

        #endregion

        #region Link/Unlink External Logins

        /// <summary>
        /// Link a new external login provider to the current user's account
        /// </summary>
        [HttpPost]
        [Authorize]
        [ValidateAntiForgeryToken]
        public IActionResult LinkLogin(string provider)
        {
            // Request a redirect to the external login provider to link a login for the current user
            var redirectUrl = Url.Action(nameof(LinkLoginCallback), "Account");
            var properties = _signInManager.ConfigureExternalAuthenticationProperties(provider, redirectUrl, _userManager.GetUserId(User));
            return new ChallengeResult(provider, properties);
        }

        /// <summary>
        /// Callback after linking external login
        /// </summary>
        [HttpGet]
        [Authorize]
        public async Task<IActionResult> LinkLoginCallback()
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null)
            {
                return NotFound($"Unable to load user.");
            }

            var info = await _signInManager.GetExternalLoginInfoAsync(user.Id);
            if (info == null)
            {
                TempData["ErrorMessage"] = _localizationService["AccountPage_LinkError"];
                return RedirectToAction(nameof(Profile));
            }

            var result = await _userManager.AddLoginAsync(user, info);
            if (!result.Succeeded)
            {
                TempData["ErrorMessage"] = string.Format(_localizationService["AccountPage_LinkFailed"], info.ProviderDisplayName);
                return RedirectToAction(nameof(Profile));
            }

            // Clear the existing external cookie to ensure a clean login process
            await HttpContext.SignOutAsync(IdentityConstants.ExternalScheme);

            TempData["SuccessMessage"] = string.Format(_localizationService["AccountPage_LinkDone"], info.ProviderDisplayName);
            _logger.LogInformation("User {UserId} linked {Provider} login.", user.Id, info.LoginProvider);
            
            return RedirectToAction(nameof(Profile));
        }

        /// <summary>
        /// Unlink an external login provider from the current user's account
        /// </summary>
        [HttpPost]
        [Authorize]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UnlinkLogin(string loginProvider, string providerKey)
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null)
            {
                return NotFound($"Unable to load user.");
            }

            // Check if user has a password or another login method
            var hasPassword = await _userManager.HasPasswordAsync(user);
            var logins = await _userManager.GetLoginsAsync(user);
            
            if (!hasPassword && logins.Count <= 1)
            {
                TempData["ErrorMessage"] = "You cannot remove your only login method. Please set a password first or link another account.";
                return RedirectToAction(nameof(Index));
            }

            var result = await _userManager.RemoveLoginAsync(user, loginProvider, providerKey);
            if (!result.Succeeded)
            {
                TempData["ErrorMessage"] = $"Failed to unlink {loginProvider}.";
                return RedirectToAction(nameof(Index));
            }

            await _signInManager.RefreshSignInAsync(user);
            TempData["SuccessMessage"] = $"Successfully unlinked {loginProvider} from your account.";
            _logger.LogInformation("User {UserId} unlinked {Provider} login.", user.Id, loginProvider);
            
            return RedirectToAction(nameof(Index));
        }

        #endregion

        #region Helpers

        private string ReturnDeadlineNote(ReturnChance window)
        {
            if (window.DaysLeft is not int left) return _localizationService["AccountPage_ReturnFromReceipt"];
            if (left == 0) return _localizationService["AccountPage_ReturnLastDay"];
            return string.Format(_localizationService[Plurals.Key("AccountPage_ReturnDaysLeft", left, System.Globalization.CultureInfo.CurrentUICulture.Name)], left);
        }

        private static string ReturnRefusedKey(Entity.Order order) =>
            OrderCancellation.CanCancel(order.OrderStatus) ? "AccountPage_ReturnCancelInstead" : "AccountPage_ReturnClosed";


        #endregion
    }
}
