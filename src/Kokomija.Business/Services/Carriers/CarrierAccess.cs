using Kokomija.Entity;

namespace Kokomija.Services.Carriers
{
    /// <summary>Which of a carrier's systems the shop asks: the real one, or its test system.</summary>
    public enum CarrierSystem { Real, Test }

    /// <summary>Whether the keys for that system are there.</summary>
    public enum CarrierKeys
    {
        Ready,
        /// <summary>Real payments, but the real token or organisation id is missing.</summary>
        Missing,
        /// <summary>Test payments, and no test keys: labels are made by hand.</summary>
        TestMissing
    }

    /// <summary>
    /// A carrier as a plug-in should ask it: a copy of its row with the system's address and keys, or null when the keys are missing.
    /// </summary>
    public sealed record CarrierLink(CarrierSystem System, CarrierKeys Keys, ShippingProvider? Carrier);

    public interface ICarrierAccess
    {
        CarrierLink For(ShippingProvider carrier);
    }

    /// <summary>
    /// The carrier's system follows the payments: with real payments (live Stripe keys) labels come from the carrier's real system
    /// with the real keys, and cost money; with test payments they come from its test system with test keys, and without test keys
    /// they are made by hand. So a test order never buys a real label, and the shop never needs a switch of its own for this.
    /// <list type="bullet">
    /// <item>InPost real: <c>InPost:ShipXApiToken</c> and <c>InPost:OrganizationId</c> (else the carrier row's ApiKey and
    /// ApiAccountNumber), at <c>InPost:BaseUrl</c> (else the row's, else ShipX's address).</item>
    /// <item>InPost test: <c>InPost:Sandbox:ShipXApiToken</c> and <c>InPost:Sandbox:OrganizationId</c>, at
    /// <c>InPost:Sandbox:BaseUrl</c> (else ShipX's sandbox address). The row's keys are never used for tests.</item>
    /// </list>
    /// A carrier the shop has no settings section for (a plug-in that reads its own row) is passed as its row says.
    /// </summary>
    public class CarrierAccess : ICarrierAccess
    {
        public const string InPostUrl = "https://api-shipx-pl.easypack24.net";
        public const string InPostSandboxUrl = "https://sandbox-api-shipx-pl.easypack24.net";

        private readonly IConfiguration _configuration;

        public CarrierAccess(IConfiguration configuration) => _configuration = configuration;

        /// <summary>Real payments: the Stripe key is a live one.</summary>
        public bool RealPayments => StripeAccountMark.IsLiveKey(_configuration["Stripe:SecretKey"]);

        public CarrierLink For(ShippingProvider carrier)
        {
            var system = RealPayments ? CarrierSystem.Real : CarrierSystem.Test;
            if (!carrier.Code.StartsWith("inpost", StringComparison.Ordinal))
                return new CarrierLink(system, CarrierKeys.Ready, carrier);

            string? token, organisation, url;
            if (system == CarrierSystem.Real)
            {
                token = Setting("InPost:ShipXApiToken") ?? Blank(carrier.ApiKey);
                organisation = Setting("InPost:OrganizationId") ?? Blank(carrier.ApiAccountNumber);
                url = Setting("InPost:BaseUrl") ?? Blank(carrier.ApiBaseUrl) ?? InPostUrl;
            }
            else
            {
                token = Setting("InPost:Sandbox:ShipXApiToken");
                organisation = Setting("InPost:Sandbox:OrganizationId");
                url = Setting("InPost:Sandbox:BaseUrl") ?? InPostSandboxUrl;
            }

            if (token == null || organisation == null)
                return new CarrierLink(system, system == CarrierSystem.Real ? CarrierKeys.Missing : CarrierKeys.TestMissing, null);

            return new CarrierLink(system, CarrierKeys.Ready, new ShippingProvider
            {
                Id = carrier.Id,
                Name = carrier.Name,
                Code = carrier.Code,
                TrackingUrlTemplate = carrier.TrackingUrlTemplate,
                IsActive = carrier.IsActive,
                ApiKey = token,
                ApiSecret = carrier.ApiSecret,
                ApiAccountNumber = organisation,
                ApiBaseUrl = url,
                UseSandbox = false
            });
        }

        private string? Setting(string key) => Blank(_configuration[key]);

        private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}
