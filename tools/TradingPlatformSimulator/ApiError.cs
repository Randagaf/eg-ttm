using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace TradingPlatformSimulator;

/// <summary>A contract error answer (HTTP status, error code, message, optional details per field).</summary>
public sealed class ApiError(int status, string code, string message, IReadOnlyList<ErrorDetailDto>? details = null, string? retryAfter = null)
    : Exception(message)
{
    public int Status { get; } = status;
    public string Code { get; } = code;
    public IReadOnlyList<ErrorDetailDto>? Details { get; } = details;
    public string? RetryAfter { get; } = retryAfter;

    public static ApiError Unauthorized() => new(401, "UNAUTHORIZED", "API key or token is missing, invalid or expired.");
    public static ApiError InvalidCredentials() => new(401, "INVALID_CREDENTIALS", "Email or password is wrong.");
    public static ApiError Forbidden(string message = "You are not allowed to access this resource or perform this action.") => new(403, "FORBIDDEN", message);
    public static ApiError NotActive() => new(403, "ENERGY_COMMUNITY_NOT_ACTIVE", "The energy community is not active (pending approval or suspended).");
    public static ApiError CommunityNotFound() => new(404, "ENERGY_COMMUNITY_NOT_FOUND", "The energy community does not exist.");
    public static ApiError PositionNotFound() => new(404, "POSITION_NOT_FOUND", "The position does not exist.");
    public static ApiError MarketNotFound() => new(404, "MARKET_NOT_FOUND", "No market exists for the delivery date.");
    public static ApiError MarketClosed() => new(409, "MARKET_CLOSED", "The market is already closed.");
    public static ApiError MarketNotSettled() => new(409, "MARKET_NOT_SETTLED", "The market result is not available yet.");
    public static ApiError RateLimited(TimeSpan retryAfter) =>
        new(429, "RATE_LIMITED", "Too many requests. Retry after the time given in Retry-After.", retryAfter: Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture));
}

/// <summary>
/// Collects validation problems of one request (stage "400" of the contract's check order). One
/// problem with a specific code (e.g. INVALID_QUANTITY) is answered with that code, several with
/// VALIDATION_FAILED; <c>details</c> always lists every field.
/// </summary>
public sealed partial class Validation
{
    private readonly List<ErrorDetailDto> _details = [];

    public bool HasErrors => _details.Count > 0;

    public void Add(string field, string code, string message) => _details.Add(new ErrorDetailDto(field, code, message));

    public void ThrowIfAny()
    {
        if (_details.Count == 0)
        {
            return;
        }

        var code = _details.Count == 1 ? _details[0].Code : "VALIDATION_FAILED";
        var message = code == "VALIDATION_FAILED" ? "At least one field is invalid." : _details[0].Message;
        throw new ApiError(400, code, message, _details);
    }

    // ---- body helpers ----

    public JsonObject? Object(JsonNode? node)
    {
        if (node is JsonObject obj)
        {
            return obj;
        }

        Add("/", "VALIDATION_FAILED", "The body must be a JSON object.");
        return null;
    }

    public void OnlyFields(JsonObject body, params string[] allowed)
    {
        foreach (var (name, _) in body)
        {
            if (!allowed.Contains(name, StringComparer.Ordinal))
            {
                Add($"/{name}", "VALIDATION_FAILED", $"Unknown field {name}.");
            }
        }
    }

    public bool Required(JsonObject body, string name)
    {
        if (body.ContainsKey(name))
        {
            return true;
        }

        Add($"/{name}", "VALIDATION_FAILED", $"{name} is required.");
        return false;
    }

    public string? String(JsonObject body, string name, string code = "VALIDATION_FAILED")
    {
        if (body[name] is JsonValue value && value.TryGetValue<string>(out var text))
        {
            return text;
        }

        if (body.ContainsKey(name))
        {
            Add($"/{name}", code, $"{name} must be a string.");
        }

        return null;
    }

    public decimal? Number(JsonObject body, string name, string code)
    {
        if (body[name] is JsonValue value && value.GetValueKind() == System.Text.Json.JsonValueKind.Number && value.TryGetValue<decimal>(out var number))
        {
            return number;
        }

        if (body.ContainsKey(name))
        {
            Add($"/{name}", code, $"{name} must be a number.");
        }

        return null;
    }

    // ---- value parsers shared by body, path and query ----

    public Guid? Id(string? text, string field)
    {
        if (text is null)
        {
            return null;
        }

        if (UuidRegex().IsMatch(text) && Guid.TryParse(text, out var id))
        {
            return id;
        }

        Add(field, "INVALID_ID", "The ID is not a valid UUID.");
        return null;
    }

    public DateOnly? Date(string? text, string field)
    {
        if (text is null)
        {
            return null;
        }

        if (DateRegex().IsMatch(text) && DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            return date;
        }

        Add(field, "INVALID_DELIVERY_DATE", "deliveryDate must be in the format YYYY-MM-DD.");
        return null;
    }

    public DateTimeOffset? Interval(string? text, string field)
    {
        if (text is null)
        {
            return null;
        }

        if (IntervalRegex().IsMatch(text)
            && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var start))
        {
            return start;
        }

        Add(field, "INVALID_INTERVAL", "intervalStart is missing, not allowed or not a quarter hour of the delivery day.");
        return null;
    }

    public T? Enum<T>(string? text, string field, string code) where T : struct, System.Enum
    {
        if (text is null)
        {
            return null;
        }

        if (System.Enum.TryParse<T>(text, ignoreCase: false, out var value) && System.Enum.IsDefined(value) && !char.IsDigit(text[0]))
        {
            return value;
        }

        Add(field, code, code == "INVALID_POSITION_TYPE" ? "type must be OFFER or DEMAND." : $"{text} is not an allowed value.");
        return null;
    }

    public decimal? Quantity(decimal? quantity, string field)
    {
        if (quantity is not { } q)
        {
            return null;
        }

        if (q <= 0 || q > 1_000_000m || Decimals.Places(q) > 3)
        {
            Add(field, "INVALID_QUANTITY", "quantityKwh must be greater than 0 (max. 3 decimal places).");
            return null;
        }

        return q;
    }

    public decimal? Price(decimal? price, string field)
    {
        if (price is not { } p)
        {
            return null;
        }

        if (p < 0 || p > 100m || Decimals.Places(p) > 5)
        {
            Add(field, "INVALID_PRICE", "The price must be between 0 and 100 EUR/kWh (max. 5 decimal places).");
            return null;
        }

        return p;
    }

    public string? Text(string? value, string field, int min, int max, bool notBlank)
    {
        if (value is null)
        {
            return null;
        }

        if (value.Length < min || value.Length > max || (notBlank && string.IsNullOrWhiteSpace(value)))
        {
            Add(field, "VALIDATION_FAILED", $"{field.TrimStart('/')} must have {min}-{max} characters{(notBlank ? " and not only spaces" : string.Empty)}.");
            return null;
        }

        return value;
    }

    public string? Email(string? value, string field)
    {
        if (value is null)
        {
            return null;
        }

        if (value.Length > 254 || !EmailRegex().IsMatch(value))
        {
            Add(field, "VALIDATION_FAILED", "email must be a valid email address (max. 254 characters).");
            return null;
        }

        return value;
    }

    public string? CommunityCode(string? value, string field)
    {
        if (value is null)
        {
            return null;
        }

        if (value.Length is < 3 or > 40 || !CommunityCodeRegex().IsMatch(value))
        {
            Add(field, "VALIDATION_FAILED", "communityCode: lower-case letters, digits and single hyphens, 3-40 characters.");
            return null;
        }

        return value;
    }

    [GeneratedRegex("^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$")]
    private static partial Regex UuidRegex();

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}$")]
    private static partial Regex DateRegex();

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}T\d{2}:(00|15|30|45):00(\.0+)?Z$")]
    private static partial Regex IntervalRegex();

    [GeneratedRegex(@"^[^@\s]+@[^@\s]+\.[^@\s]+$")]
    private static partial Regex EmailRegex();

    [GeneratedRegex("^[a-z0-9]+(-[a-z0-9]+)*$")]
    private static partial Regex CommunityCodeRegex();
}
