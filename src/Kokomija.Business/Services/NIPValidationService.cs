using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Microsoft.Extensions.Caching.Memory;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Kokomija.Services
{
    public interface INIPValidationService
    {
        /// <summary>
        /// Validates a NIP with the Polish government API (VAT white list) and, when it is found, creates or
        /// updates the user's verified business profile. When <paramref name="expectedCompanyName"/> is given
        /// (shopper self-service), the registry name must match it or nothing is verified. The company must be an active or
        /// exempt VAT payer today, and a NIP verified on another account is refused. Staff (<paramref name="byStaff"/>) are
        /// not held to the customer's daily tries and may confirm a second account for one company.
        /// </summary>
        Task<NIPValidationResult> ValidateNIPAsync(string nip, string userId, string? ipAddress = null, string? expectedCompanyName = null, bool byStaff = false);

        /// <summary>
        /// Checks if user can attempt verification (rate limiting)
        /// </summary>
        Task<(bool CanAttempt, TimeSpan? WaitTime)> CanAttemptVerificationAsync(string userId);

        /// <summary>
        /// Gets the business profile for a user
        /// </summary>
        Task<BusinessProfile?> GetBusinessProfileAsync(string userId);

        /// <summary>
        /// Toggles business mode for shopping
        /// </summary>
        Task<bool> ToggleBusinessModeAsync(string userId);

        /// <summary>The public register's entry for a NIP, or null if it has none or can't be reached.</summary>
        Task<NIPSubject?> LookupAsync(string nip);

        /// <summary>
        /// Asks the register again about companies verified longer ago than <paramref name="olderThan"/>, at most
        /// <paramref name="max"/> of them. One that has left the register or is no longer an active or exempt VAT payer
        /// loses its verification; when the register doesn't answer, nothing changes.
        /// </summary>
        Task<NipRecheckReport> RecheckAsync(int max, TimeSpan olderThan);
    }

    /// <summary>What a re-check did: how many companies it asked about, and whose verification ended.</summary>
    public record NipRecheckReport(int Checked, IReadOnlyList<string> LapsedUserIds);

    /// <summary>
    /// How often a customer may ask the register. Only a try the register answered counts: a typo caught before the
    /// call, or a register that is down, costs nothing. The register allows the whole shop about 100 searches a day,
    /// so one account gets a few.
    /// </summary>
    public static class NipAttempts
    {
        public const int PerDay = 5;
        public static readonly TimeSpan Pause = TimeSpan.FromSeconds(30);

        public static bool Counts(string? responseCode) =>
            responseCode is "OK" or "NOT_FOUND" or "NAME_MISMATCH" or "NOT_ACTIVE" or "TAKEN";

        /// <summary>Whether another try is allowed now, and if not, how long to wait.</summary>
        public static (bool CanAttempt, TimeSpan? WaitTime) Check(IEnumerable<(DateTime At, string? Code)> attempts, DateTime now)
        {
            var counted = attempts.Where(a => Counts(a.Code) && a.At > now.AddDays(-1) && a.At <= now)
                .Select(a => a.At).OrderBy(at => at).ToList();
            if (counted.Count >= PerDay) return (false, counted[counted.Count - PerDay].AddDays(1) - now);
            if (counted.Count > 0 && now - counted[^1] < Pause) return (false, Pause - (now - counted[^1]));
            return (true, null);
        }
    }

    /// <summary>What the register's answer means for the shop.</summary>
    public static class NipRegister
    {
        /// <summary>
        /// An active ("Czynny") or exempt ("Zwolniony") VAT payer. "Niezarejestrowany" is a company that was struck off or
        /// refused registration: it is in the register, but not as a business the shop should sell to at business prices.
        /// </summary>
        public static bool IsActive(string? statusVat) =>
            string.Equals(statusVat?.Trim(), "Czynny", StringComparison.OrdinalIgnoreCase)
            || string.Equals(statusVat?.Trim(), "Zwolniony", StringComparison.OrdinalIgnoreCase);
    }

    public class NIPValidationService : INIPValidationService
    {
        private readonly IUnitOfWork _unitOfWork;
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly ILogger<NIPValidationService> _logger;
        private readonly IMemoryCache _cache;
        private readonly IConfiguration _configuration;

        private const string ProductionApiUrl = "https://wl-api.mf.gov.pl";
        private const string TestApiUrl = "https://wl-test.mf.gov.pl";

        public NIPValidationService(
            IUnitOfWork unitOfWork,
            IHttpClientFactory httpClientFactory,
            ILogger<NIPValidationService> logger,
            IMemoryCache cache,
            IConfiguration configuration)
        {
            _unitOfWork = unitOfWork;
            _httpClientFactory = httpClientFactory;
            _logger = logger;
            _cache = cache;
            _configuration = configuration;
        }

        public async Task<NIPValidationResult> ValidateNIPAsync(string nip, string userId, string? ipAddress = null, string? expectedCompanyName = null, bool byStaff = false)
        {
            var result = new NIPValidationResult();

            try
            {
                // Clean and validate NIP format
                nip = CleanNIP(nip);
                if (!IsValidNIPFormat(nip))
                {
                    result.IsValid = false;
                    result.ErrorCode = NIPValidationError.InvalidFormat;
                    result.ErrorMessage = "Invalid NIP format. NIP must be exactly 10 digits.";
                    return result;
                }

                // Check checksum
                if (!ValidateNIPChecksum(nip))
                {
                    result.IsValid = false;
                    result.ErrorCode = NIPValidationError.InvalidChecksum;
                    result.ErrorMessage = "Invalid NIP checksum. Please verify the number.";
                    return result;
                }

                // The customer's own tries are limited; staff checking for a customer are not
                var (canAttempt, waitTime) = byStaff ? (true, null) : await CanAttemptVerificationAsync(userId);
                if (!canAttempt)
                {
                    result.IsValid = false;
                    result.ErrorCode = NIPValidationError.RateLimited;
                    result.ErrorMessage = $"Too many verification attempts. Please wait {waitTime?.TotalMinutes:F0} minutes.";
                    result.RateLimited = true;
                    result.WaitTime = waitTime;
                    return result;
                }

                // Log the attempt
                var log = new NIPVerificationLog
                {
                    UserId = userId,
                    NIP = nip,
                    IPAddress = ipAddress,
                    AttemptedAt = DateTime.UtcNow
                };

                // Call government API
                var apiResult = await CallGovernmentAPIAsync(nip);

                // Shopper self-service: the registry name must match what they typed, or nothing gets verified.
                // (The name used to be compared only after the profile had already been saved as verified.)
                var found = apiResult.IsValid && apiResult.Subject != null;
                var nameMismatch = found && expectedCompanyName != null
                                   && !CompanyNamesMatch(expectedCompanyName, apiResult.Subject!.Name);
                // In the register, but struck off or refused: not a company to verify
                var notActive = found && !nameMismatch && !NipRegister.IsActive(apiResult.Subject!.StatusVat);
                // The NIP and the name are public, so the first account to verify a company keeps it; a second one asks the shop
                var taken = found && !nameMismatch && !notActive && !byStaff
                            && await _unitOfWork.Repository<BusinessProfile>().AnyAsync(p => p.NIP == nip && p.UserId != userId && p.IsVerified);

                var code = nameMismatch ? "NAME_MISMATCH" : notActive ? "NOT_ACTIVE" : taken ? "TAKEN" : apiResult.ResponseCode;
                log.WasSuccessful = found && !nameMismatch && !notActive && !taken;
                // A staff check is recorded, but never counts against the customer's own tries (NipAttempts.Counts)
                log.ResponseCode = byStaff ? "STAFF_" + code : code;
                log.ErrorMessage = nameMismatch ? "Company name does not match the registry."
                    : notActive ? $"VAT status in the registry: {apiResult.Subject!.StatusVat}."
                    : taken ? "This NIP is verified on another account."
                    : apiResult.ErrorMessage;

                await _unitOfWork.Repository<NIPVerificationLog>().AddAsync(log);

                if (nameMismatch)
                {
                    result.IsValid = false;
                    result.ErrorCode = NIPValidationError.NameMismatch;
                    result.ErrorMessage = "Company name does not match the government registry.";
                    result.CompanyName = apiResult.Subject!.Name;
                }
                else if (notActive)
                {
                    result.IsValid = false;
                    result.ErrorCode = NIPValidationError.NotActive;
                    result.ErrorMessage = log.ErrorMessage;
                    result.CompanyName = apiResult.Subject!.Name;
                    result.VATStatus = apiResult.Subject.StatusVat;
                }
                else if (taken)
                {
                    result.IsValid = false;
                    result.ErrorCode = NIPValidationError.TakenByAnotherAccount;
                    result.ErrorMessage = log.ErrorMessage;
                }
                else if (apiResult.IsValid && apiResult.Subject != null)
                {
                    // Create or update business profile
                    var existingProfile = await GetBusinessProfileAsync(userId);
                    
                    if (existingProfile != null)
                    {
                        // Preserve SECONDARY (user-provided) fields before overwriting with GOV data
                        var savedPhone = existingProfile.Phone;
                        var savedEmail = existingProfile.CompanyEmail;
                        var savedContact = existingProfile.ContactPerson;
                        var savedPosition = existingProfile.Position;

                        // Update PRIMARY fields from government API
                        existingProfile.NIP = nip;
                        existingProfile.CompanyName = apiResult.Subject.Name ?? "";
                        existingProfile.REGON = apiResult.Subject.Regon;
                        existingProfile.KRS = apiResult.Subject.Krs;
                        existingProfile.VATStatus = apiResult.Subject.StatusVat;
                        existingProfile.ResidenceAddress = apiResult.Subject.ResidenceAddress;
                        existingProfile.WorkingAddress = apiResult.Subject.WorkingAddress;
                        existingProfile.RegistrationLegalDate = apiResult.Subject.RegistrationLegalDate;
                        
                        // Restore SECONDARY fields (user-provided, not available from gov API)
                        existingProfile.Phone = savedPhone;
                        existingProfile.CompanyEmail = savedEmail;
                        existingProfile.ContactPerson = savedContact;
                        existingProfile.Position = savedPosition;

                        // Update verification metadata
                        existingProfile.IsVerified = true;
                        existingProfile.VerifiedAt = DateTime.UtcNow;
                        existingProfile.LastVerificationAttempt = DateTime.UtcNow;
                        existingProfile.GovernmentRequestId = apiResult.RequestId;
                        existingProfile.RawApiResponse = apiResult.RawResponse;
                        existingProfile.UpdatedAt = DateTime.UtcNow;
                        
                        result.BusinessProfile = existingProfile;
                    }
                    else
                    {
                        // Create new profile with PRIMARY (gov) fields only
                        var newProfile = new BusinessProfile
                        {
                            UserId = userId,
                            NIP = nip,
                            CompanyName = apiResult.Subject.Name ?? "",
                            REGON = apiResult.Subject.Regon,
                            KRS = apiResult.Subject.Krs,
                            VATStatus = apiResult.Subject.StatusVat,
                            ResidenceAddress = apiResult.Subject.ResidenceAddress,
                            WorkingAddress = apiResult.Subject.WorkingAddress,
                            RegistrationLegalDate = apiResult.Subject.RegistrationLegalDate,
                            // SECONDARY fields left null - will be set by caller
                            IsVerified = true,
                            VerifiedAt = DateTime.UtcNow,
                            LastVerificationAttempt = DateTime.UtcNow,
                            GovernmentRequestId = apiResult.RequestId,
                            RawApiResponse = apiResult.RawResponse
                        };

                        await _unitOfWork.Repository<BusinessProfile>().AddAsync(newProfile);
                        result.BusinessProfile = newProfile;
                    }

                    result.IsValid = true;
                    result.CompanyName = apiResult.Subject.Name;
                    result.VATStatus = apiResult.Subject.StatusVat;
                    result.Address = apiResult.Subject.WorkingAddress ?? apiResult.Subject.ResidenceAddress;
                }
                else
                {
                    result.IsValid = false;
                    result.ErrorCode = apiResult.ResponseCode switch
                    {
                        "NOT_FOUND" => NIPValidationError.NotFound,
                        "BUSY" => NIPValidationError.RegistryBusy,
                        _ => NIPValidationError.RegistryUnavailable
                    };
                    result.ErrorMessage = apiResult.ErrorMessage ?? "NIP not found in government registry.";
                }

                await _unitOfWork.SaveChangesAsync();
                return result;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error validating a tax ID for user {UserId}", userId);
                result.IsValid = false;
                result.ErrorCode = NIPValidationError.Unexpected;
                result.ErrorMessage = "An error occurred during verification. Please try again later.";
                return result;
            }
        }

        public async Task<(bool CanAttempt, TimeSpan? WaitTime)> CanAttemptVerificationAsync(string userId)
        {
            var now = DateTime.UtcNow;
            var since = now.AddDays(-1);
            var recent = await _unitOfWork.Repository<NIPVerificationLog>()
                .FindAsync(l => l.UserId == userId && l.AttemptedAt >= since);
            return NipAttempts.Check(recent.Select(l => (l.AttemptedAt, l.ResponseCode)), now);
        }

        public async Task<NipRecheckReport> RecheckAsync(int max, TimeSpan olderThan)
        {
            var cutoff = DateTime.UtcNow - olderThan;
            var due = (await _unitOfWork.Repository<BusinessProfile>()
                    .FindAsync(p => p.IsVerified && (p.LastVerificationAttempt == null || p.LastVerificationAttempt < cutoff)))
                .OrderBy(p => p.LastVerificationAttempt ?? DateTime.MinValue).Take(max).ToList();

            var asked = 0;
            var lapsed = new List<string>();
            foreach (var profile in due)
            {
                var answer = await CallGovernmentAPIAsync(profile.NIP);
                var gone = answer.ResponseCode == "NOT_FOUND";
                // The register is down or busy: stop and try the rest another day, changing nothing
                if (!answer.IsValid && !gone) break;

                asked++;
                profile.LastVerificationAttempt = DateTime.UtcNow;
                profile.UpdatedAt = DateTime.UtcNow;
                if (gone || !NipRegister.IsActive(answer.Subject?.StatusVat))
                {
                    profile.IsVerified = false;
                    profile.IsBusinessModeActive = false;
                    profile.VATStatus = answer.Subject?.StatusVat ?? profile.VATStatus;
                    lapsed.Add(profile.UserId);
                    _logger.LogWarning("Company verification ended for user {UserId}: the register answered {Code}, VAT status {Status}",
                        profile.UserId, answer.ResponseCode, answer.Subject?.StatusVat);
                }
                else
                {
                    profile.VATStatus = answer.Subject!.StatusVat;
                }
            }

            if (asked > 0) await _unitOfWork.SaveChangesAsync();
            return new NipRecheckReport(asked, lapsed);
        }

        public async Task<BusinessProfile?> GetBusinessProfileAsync(string userId)
        {
            var profiles = await _unitOfWork.Repository<BusinessProfile>()
                .FindAsync(p => p.UserId == userId);
            return profiles.FirstOrDefault();
        }

        public async Task<bool> ToggleBusinessModeAsync(string userId)
        {
            var profile = await GetBusinessProfileAsync(userId);
            if (profile == null || !profile.IsVerified)
            {
                return false;
            }

            profile.IsBusinessModeActive = !profile.IsBusinessModeActive;
            profile.UpdatedAt = DateTime.UtcNow;
            await _unitOfWork.SaveChangesAsync();

            return profile.IsBusinessModeActive;
        }

        public async Task<NIPSubject?> LookupAsync(string nip) => (await CallGovernmentAPIAsync(nip)).Subject;

        public static bool IsValidNip(string nip) => ValidateNIPChecksum(nip);

        private async Task<GovernmentAPIResult> CallGovernmentAPIAsync(string nip)
        {
            var result = new GovernmentAPIResult();
            var date = DateTime.UtcNow.ToString("yyyy-MM-dd");
            // The register's answer for a day doesn't change, and the shop may ask only about 100 times a day: a second try
            // with the same number (a corrected company name, most often) reads the first answer
            var cacheKey = $"nip-register:{nip}:{date}";
            if (_cache.TryGetValue(cacheKey, out GovernmentAPIResult? known) && known != null) return known;

            try
            {
                var useTestApi = _configuration.GetValue<bool>("NIPValidation:UseTestApi", false);
                var baseUrl = useTestApi ? TestApiUrl : ProductionApiUrl;
                var url = $"{baseUrl}/api/search/nip/{nip}?date={date}";

                var client = _httpClientFactory.CreateClient("NIPValidation");
                client.Timeout = TimeSpan.FromSeconds(30);

                var response = await client.GetAsync(url);
                var content = await response.Content.ReadAsStringAsync();

                result.RawResponse = content;

                if (response.IsSuccessStatusCode)
                {
                    var apiResponse = JsonSerializer.Deserialize<NIPApiResponse>(content, new JsonSerializerOptions
                    {
                        PropertyNameCaseInsensitive = true
                    });

                    if (apiResponse?.Result?.Subject != null)
                    {
                        result.IsValid = true;
                        result.Subject = apiResponse.Result.Subject;
                        result.RequestId = apiResponse.Result.RequestId;
                        result.ResponseCode = "OK";
                    }
                    else
                    {
                        result.IsValid = false;
                        result.ErrorMessage = "NIP not found in registry.";
                        result.ResponseCode = "NOT_FOUND";
                    }
                }
                else if ((int)response.StatusCode == 429)
                {
                    // The shop's daily share of searches is used up
                    result.IsValid = false;
                    result.ErrorMessage = "The register's daily limit is reached.";
                    result.ResponseCode = "BUSY";
                    _logger.LogWarning("The VAT register refused a search: the daily limit is reached");
                }
                else
                {
                    result.IsValid = false;
                    result.ErrorMessage = $"API error: {response.StatusCode}";
                    result.ResponseCode = response.StatusCode.ToString();
                }

                if (result.ResponseCode is "OK" or "NOT_FOUND") _cache.Set(cacheKey, result, TimeSpan.FromHours(6));
            }
            catch (TaskCanceledException)
            {
                result.IsValid = false;
                result.ErrorMessage = "Government API timeout. Please try again.";
                result.ResponseCode = "TIMEOUT";
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error calling government API for NIP");
                result.IsValid = false;
                result.ErrorMessage = "Unable to contact government API.";
                result.ResponseCode = "ERROR";
            }

            return result;
        }

        /// <summary>
        /// Registry names and what people type differ in case, Polish letters, punctuation and how the legal
        /// form is written ("SPÓŁKA Z OGRANICZONĄ ODPOWIEDZIALNOŚCIĄ" vs "Sp. z o.o."). Compare the essence.
        /// </summary>
        public static bool CompanyNamesMatch(string? entered, string? registry) =>
            !string.IsNullOrWhiteSpace(entered) && !string.IsNullOrWhiteSpace(registry)
            && NormalizeCompanyName(entered) == NormalizeCompanyName(registry);

        private static readonly (Regex Pattern, string Short)[] LegalForms =
        {
            (new Regex(@"\bSPOLKA Z OGRANICZONA ODPOWIEDZIALNOSCIA\b"), "SP Z O O"),
            (new Regex(@"\bSPOLKA KOMANDYTOWO AKCYJNA\b"), "S K A"),
            (new Regex(@"\bSPOLKA AKCYJNA\b"), "S A"),
            (new Regex(@"\bSPOLKA JAWNA\b"), "SP J"),
            (new Regex(@"\bSPOLKA KOMANDYTOWA\b"), "SP K"),
            (new Regex(@"\bSPOLKA PARTNERSKA\b"), "SP P"),
            (new Regex(@"\bSPOLKA CYWILNA\b"), "S C"),
            (new Regex(@"\bSPZOO\b"), "SP Z O O"),
        };

        public static string NormalizeCompanyName(string name)
        {
            // Upper case, Polish letters to ASCII (Ł has no decomposition), punctuation and quotes to spaces
            var upper = name.ToUpperInvariant().Replace('Ł', 'L');
            var builder = new StringBuilder(upper.Length);
            foreach (var c in upper.Normalize(NormalizationForm.FormD))
            {
                var category = CharUnicodeInfo.GetUnicodeCategory(c);
                if (category == UnicodeCategory.NonSpacingMark) continue;
                builder.Append(char.IsLetterOrDigit(c) ? c : ' ');
            }
            var normalized = Regex.Replace(builder.ToString(), @"\s+", " ").Trim();
            foreach (var (pattern, shortForm) in LegalForms)
            {
                normalized = pattern.Replace(normalized, shortForm);
            }
            return normalized;
        }

        private static string CleanNIP(string nip)
        {
            if (string.IsNullOrWhiteSpace(nip))
                return string.Empty;

            // Remove all non-digit characters (spaces, dashes, etc.)
            return new string(nip.Where(char.IsDigit).ToArray());
        }

        private static bool IsValidNIPFormat(string nip)
        {
            return !string.IsNullOrEmpty(nip) && nip.Length == 10 && nip.All(char.IsDigit);
        }

        private static bool ValidateNIPChecksum(string nip)
        {
            if (!IsValidNIPFormat(nip))
                return false;

            // NIP checksum weights
            int[] weights = { 6, 5, 7, 2, 3, 4, 5, 6, 7 };
            int sum = 0;

            for (int i = 0; i < 9; i++)
            {
                sum += weights[i] * (nip[i] - '0');
            }

            int checksum = sum % 11;
            
            // If checksum is 10, NIP is invalid
            if (checksum == 10)
                return false;

            return checksum == (nip[9] - '0');
        }
    }

    #region API Response Models

    /// <summary>Why a verification failed, so the web layer can show a localized message.</summary>
    public enum NIPValidationError
    {
        None,
        InvalidFormat,
        InvalidChecksum,
        RateLimited,
        NotFound,
        NameMismatch,
        RegistryUnavailable,
        Unexpected,
        /// <summary>In the register, but not as an active or exempt VAT payer.</summary>
        NotActive,
        /// <summary>Already verified on another account.</summary>
        TakenByAnotherAccount,
        /// <summary>The register's daily limit for the shop is used up.</summary>
        RegistryBusy
    }

    public class NIPValidationResult
    {
        public bool IsValid { get; set; }
        public NIPValidationError ErrorCode { get; set; }

        /// <summary>English diagnostic text (logs and admin screens).</summary>
        public string? ErrorMessage { get; set; }

        /// <summary>How long a rate-limited user must wait.</summary>
        public TimeSpan? WaitTime { get; set; }
        public string? CompanyName { get; set; }
        public string? VATStatus { get; set; }
        public string? Address { get; set; }
        public bool RateLimited { get; set; }
        public BusinessProfile? BusinessProfile { get; set; }
    }

    public class GovernmentAPIResult
    {
        public bool IsValid { get; set; }
        public string? ErrorMessage { get; set; }
        public string? ResponseCode { get; set; }
        public string? RequestId { get; set; }
        public string? RawResponse { get; set; }
        public NIPSubject? Subject { get; set; }
    }

    public class NIPApiResponse
    {
        [JsonPropertyName("result")]
        public NIPResult? Result { get; set; }
    }

    public class NIPResult
    {
        [JsonPropertyName("subject")]
        public NIPSubject? Subject { get; set; }

        [JsonPropertyName("requestDateTime")]
        public string? RequestDateTime { get; set; }

        [JsonPropertyName("requestId")]
        public string? RequestId { get; set; }
    }

    public class NIPSubject
    {
        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("nip")]
        public string? Nip { get; set; }

        [JsonPropertyName("statusVat")]
        public string? StatusVat { get; set; }

        [JsonPropertyName("regon")]
        public string? Regon { get; set; }

        [JsonPropertyName("krs")]
        public string? Krs { get; set; }

        [JsonPropertyName("residenceAddress")]
        public string? ResidenceAddress { get; set; }

        [JsonPropertyName("workingAddress")]
        public string? WorkingAddress { get; set; }

        [JsonPropertyName("registrationLegalDate")]
        public DateTime? RegistrationLegalDate { get; set; }

        [JsonPropertyName("registrationDenialDate")]
        public DateTime? RegistrationDenialDate { get; set; }

        [JsonPropertyName("removalDate")]
        public DateTime? RemovalDate { get; set; }

        [JsonPropertyName("restorationDate")]
        public DateTime? RestorationDate { get; set; }

        [JsonPropertyName("accountNumbers")]
        public List<string>? AccountNumbers { get; set; }

        [JsonPropertyName("hasVirtualAccounts")]
        public bool HasVirtualAccounts { get; set; }
    }

    #endregion
}
