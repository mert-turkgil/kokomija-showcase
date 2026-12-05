using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kokomija.Entity;

namespace Kokomija.Services.Carriers
{
    /// <summary>
    /// InPost through ShipX: Paczkomat (<c>inpost_paczkomat</c>) and courier (<c>inpost_courier</c>). The carrier's row
    /// holds the access: <c>ApiKey</c> is the ShipX token, <c>ApiAccountNumber</c> the organisation's id, and
    /// <c>UseSandbox</c> with <c>SandboxApiBaseUrl</c> points at InPost's test system. ShipX makes a shipment first and
    /// gives it a number a moment later, so the label is read in a second step (ReadAsync).
    /// </summary>
    public class InPostLabelProvider : ICarrierLabelProvider
    {
        public const string ClientName = "Carriers";

        private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
        // "Długa 12", "ul. Polna 4a/7", "Rynek 3-5": the street, then the building at the end
        private static readonly Regex StreetAndBuilding = new(@"^(?<street>.*?\D)[\s,]+(?<building>\d+[A-Za-z]?(?:\s?[/\-]\s?\d+[A-Za-z]?)?)$", RegexOptions.Compiled);

        private readonly IHttpClientFactory _clients;
        private readonly IConfiguration _configuration;
        private readonly ILogger<InPostLabelProvider> _logger;

        public InPostLabelProvider(IHttpClientFactory clients, IConfiguration configuration, ILogger<InPostLabelProvider> logger)
        {
            _clients = clients;
            _configuration = configuration;
            _logger = logger;
        }

        public bool Handles(string carrierCode) => carrierCode is "inpost_paczkomat" or "inpost_courier";

        public async Task<CarrierAnswer> CreateAsync(ShippingProvider carrier, ParcelRequest parcel, CancellationToken cancellation)
        {
            if (!IsSetUp(carrier)) return new CarrierAnswer(CarrierOutcome.Refused, Why: LabelWhy.NotSetUp);

            var phone = Phone(parcel.Phone);
            if (phone == null) return new CarrierAnswer(CarrierOutcome.Refused, Why: LabelWhy.NoPhone);

            object body;
            if (carrier.Code == "inpost_paczkomat")
            {
                if (string.IsNullOrWhiteSpace(parcel.LockerCode)) return new CarrierAnswer(CarrierOutcome.Refused, Why: LabelWhy.NoLocker);
                body = new
                {
                    receiver = new { email = parcel.Email, phone },
                    parcels = new { template = _configuration["Shipping:InPost:LockerSize"] ?? "small" },
                    custom_attributes = new { target_point = parcel.LockerCode.Trim().ToUpperInvariant(), sending_method = "dispatch_order" },
                    service = "inpost_locker_standard",
                    reference = parcel.Reference
                };
            }
            else
            {
                var address = Split(parcel.AddressLine);
                var name = Name(parcel.Name);
                if (address == null || name == null || string.IsNullOrWhiteSpace(parcel.City) || string.IsNullOrWhiteSpace(parcel.PostalCode))
                    return new CarrierAnswer(CarrierOutcome.Refused, Why: LabelWhy.Address);
                body = new
                {
                    receiver = new
                    {
                        first_name = name.Value.First,
                        last_name = name.Value.Last,
                        email = parcel.Email,
                        phone,
                        address = new
                        {
                            street = address.Value.Street,
                            building_number = address.Value.Building,
                            city = parcel.City.Trim(),
                            post_code = parcel.PostalCode.Trim(),
                            country_code = string.IsNullOrWhiteSpace(parcel.Country) ? "PL" : parcel.Country.Trim().ToUpperInvariant()
                        }
                    },
                    parcels = new[]
                    {
                        new
                        {
                            dimensions = new
                            {
                                length = _configuration.GetValue("Shipping:InPost:Parcel:LengthMm", 380),
                                width = _configuration.GetValue("Shipping:InPost:Parcel:WidthMm", 280),
                                height = _configuration.GetValue("Shipping:InPost:Parcel:HeightMm", 80),
                                unit = "mm"
                            },
                            weight = new { amount = _configuration.GetValue("Shipping:InPost:Parcel:WeightKg", 1m), unit = "kg" }
                        }
                    },
                    service = "inpost_courier_standard",
                    reference = parcel.Reference
                };
            }

            try
            {
                using var response = await Client(carrier).PostAsJsonAsync(
                    $"{BaseUrl(carrier)}/v1/organizations/{Uri.EscapeDataString(carrier.ApiAccountNumber!)}/shipments", body, Json, cancellation);
                var text = await response.Content.ReadAsStringAsync(cancellation);
                if (response.IsSuccessStatusCode)
                {
                    using var document = JsonDocument.Parse(text);
                    var id = Text(document.RootElement, "id");
                    return id == null
                        ? new CarrierAnswer(CarrierOutcome.Unsure, Why: LabelWhy.CarrierUnsure, Detail: "201 without a shipment id")
                        : new CarrierAnswer(CarrierOutcome.Accepted, id, Text(document.RootElement, "tracking_number"));
                }
                // 4xx: the data is wrong for InPost. 429 and 5xx: InPost can't answer now, and made nothing.
                var busy = response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500;
                return new CarrierAnswer(busy ? CarrierOutcome.Down : CarrierOutcome.Refused,
                    Why: busy ? LabelWhy.CarrierDown : response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden ? LabelWhy.NotSetUp : LabelWhy.CarrierRefused,
                    Detail: $"{(int)response.StatusCode}: {Short(text)}");
            }
            catch (HttpRequestException ex)
            {
                // No connection: nothing reached InPost
                return new CarrierAnswer(CarrierOutcome.Down, Why: LabelWhy.CarrierDown, Detail: ex.Message);
            }
            catch (Exception ex) when (ex is TaskCanceledException or JsonException or IOException)
            {
                // Cut off after the request went out: InPost may have made the shipment
                return new CarrierAnswer(CarrierOutcome.Unsure, Why: LabelWhy.CarrierUnsure, Detail: ex.Message);
            }
        }

        public async Task<CarrierAnswer> ReadAsync(ShippingProvider carrier, string carrierShipmentId, CancellationToken cancellation)
        {
            if (!IsSetUp(carrier)) return new CarrierAnswer(CarrierOutcome.Refused, Why: LabelWhy.NotSetUp);
            try
            {
                var client = Client(carrier);
                var id = Uri.EscapeDataString(carrierShipmentId);
                using var response = await client.GetAsync($"{BaseUrl(carrier)}/v1/shipments/{id}", cancellation);
                if (!response.IsSuccessStatusCode)
                    return new CarrierAnswer(CarrierOutcome.Down, carrierShipmentId, Why: LabelWhy.CarrierDown, Detail: ((int)response.StatusCode).ToString());

                using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellation));
                var number = Text(document.RootElement, "tracking_number");
                if (number == null) return new CarrierAnswer(CarrierOutcome.Accepted, carrierShipmentId);

                using var label = await client.GetAsync($"{BaseUrl(carrier)}/v1/shipments/{id}/label?format=pdf&type=A6", cancellation);
                if (!label.IsSuccessStatusCode) return new CarrierAnswer(CarrierOutcome.Accepted, carrierShipmentId, number);
                return new CarrierAnswer(CarrierOutcome.Accepted, carrierShipmentId, number, await label.Content.ReadAsByteArrayAsync(cancellation));
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or IOException)
            {
                return new CarrierAnswer(CarrierOutcome.Down, carrierShipmentId, Why: LabelWhy.CarrierDown, Detail: ex.Message);
            }
        }

        public async Task<CarrierProgress> TrackAsync(ShippingProvider carrier, string trackingNumber, CancellationToken cancellation)
        {
            try
            {
                using var response = await Client(carrier).GetAsync($"{BaseUrl(carrier)}/v1/tracking/{Uri.EscapeDataString(trackingNumber)}", cancellation);
                if (!response.IsSuccessStatusCode) return CarrierProgress.Unknown;
                using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellation));
                return Progress(Text(document.RootElement, "status"));
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or IOException)
            {
                _logger.LogInformation("InPost tracking didn't answer: {Message}", ex.Message);
                return CarrierProgress.Unknown;
            }
        }

        /// <summary>InPost's tracking statuses, in the three steps the shop acts on. A status the shop doesn't know changes nothing.</summary>
        public static CarrierProgress Progress(string? status) => status switch
        {
            "created" or "offers_prepared" or "offer_selected" or "confirmed" => CarrierProgress.LabelOnly,
            "delivered" or "collected_by_customer" => CarrierProgress.Delivered,
            "dispatched_by_sender" or "collected_from_sender" or "taken_by_courier" or "adopted_at_source_branch" or "sent_from_source_branch"
                or "adopted_at_sorting_center" or "sent_from_sorting_center" or "adopted_at_target_branch" or "out_for_delivery"
                or "ready_to_pickup" or "pickup_reminder_sent" or "stack_in_box_machine" or "stack_in_customer_service_point"
                or "dispatched_by_sender_to_pok" or "taken_by_courier_from_pok" or "avizo" => CarrierProgress.OnTheWay,
            _ => CarrierProgress.Unknown
        };

        /// <summary>A Polish mobile or landline number as InPost wants it: nine digits. Null when it isn't one.</summary>
        public static string? Phone(string? phone)
        {
            var digits = new string((phone ?? string.Empty).Where(char.IsAsciiDigit).ToArray());
            if (digits.Length == 11 && digits.StartsWith("48", StringComparison.Ordinal)) digits = digits[2..];
            if (digits.Length == 13 && digits.StartsWith("0048", StringComparison.Ordinal)) digits = digits[4..];
            return digits.Length == 9 ? digits : null;
        }

        /// <summary>"ul. Polna 4a/7" → ("ul. Polna", "4a/7"). Null when the line doesn't end in a building number.</summary>
        public static (string Street, string Building)? Split(string? line)
        {
            var match = StreetAndBuilding.Match((line ?? string.Empty).Trim());
            if (!match.Success) return null;
            var street = match.Groups["street"].Value.Trim().TrimEnd(',');
            return street.Length == 0 ? null : (street, Regex.Replace(match.Groups["building"].Value, @"\s", string.Empty));
        }

        /// <summary>First and last name from the one line the payment page gives. Null when there are fewer than two words.</summary>
        public static (string First, string Last)? Name(string? name)
        {
            var parts = (name ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return parts.Length < 2 ? null : (parts[0], string.Join(' ', parts.Skip(1)));
        }

        private static bool IsSetUp(ShippingProvider carrier) =>
            !string.IsNullOrWhiteSpace(carrier.ApiKey) && !string.IsNullOrWhiteSpace(carrier.ApiAccountNumber) && !string.IsNullOrWhiteSpace(BaseUrl(carrier));

        private static string? BaseUrl(ShippingProvider carrier) =>
            (carrier.UseSandbox ? carrier.SandboxApiBaseUrl : carrier.ApiBaseUrl)?.TrimEnd('/');

        private HttpClient Client(ShippingProvider carrier)
        {
            var client = _clients.CreateClient(ClientName);
            client.Timeout = TimeSpan.FromSeconds(25);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", carrier.ApiKey);
            return client;
        }

        private static string? Text(JsonElement element, string name) =>
            element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.String or JsonValueKind.Number
                ? value.ToString()
                : null;

        private static string Short(string text) => text.Length <= 300 ? text : text[..300];
    }
}
