using System.Globalization;
using System.Text.Json;

namespace EgDashboard.OctoMesh;

/// <summary>Helpers to read OctoMesh GraphQL responses defensively.</summary>
internal static class GraphQlJson
{
    /// <summary>Values are stored with 6 decimals; rounding also removes float noise such as 2.2e-16.</summary>
    public const int KwhDecimals = 6;

    /// <summary>Follows a path of properties; throws <see cref="OctoMeshException"/> when one is missing.</summary>
    public static JsonElement Path(JsonElement element, string operation, params string[] path)
    {
        var current = element;
        foreach (var name in path)
        {
            if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(name, out current) || current.ValueKind == JsonValueKind.Null)
            {
                throw Invalid(operation, $"missing '{string.Join('.', path)}'");
            }
        }

        return current;
    }

    public static IEnumerable<JsonElement> Items(JsonElement connection, string operation)
    {
        var items = Path(connection, operation, "items");
        if (items.ValueKind != JsonValueKind.Array)
        {
            throw Invalid(operation, "'items' is not a list");
        }

        return items.EnumerateArray();
    }

    /// <summary>The cells of a stream-data row as attributePath → value.</summary>
    public static Dictionary<string, JsonElement> Cells(JsonElement row, string operation) =>
        Items(Path(row, operation, "cells"), operation)
            .Where(c => c.TryGetProperty("attributePath", out var p) && p.ValueKind == JsonValueKind.String)
            .GroupBy(c => c.GetProperty("attributePath").GetString()!)
            .ToDictionary(g => g.Key, g => g.Last().TryGetProperty("value", out var v) ? v : default);

    public static (bool HasNextPage, string? EndCursor) PageInfo(JsonElement connection, string operation)
    {
        var info = Path(connection, operation, "pageInfo");
        var hasNext = info.TryGetProperty("hasNextPage", out var h) && h.ValueKind == JsonValueKind.True;
        var cursor = info.TryGetProperty("endCursor", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
        return (hasNext, cursor);
    }

    /// <summary>
    /// The cursor for the next page, or null when this was the last page. Guards against endless
    /// paging: a next page without a new cursor is an invalid answer.
    /// </summary>
    public static string? NextCursor(JsonElement connection, string? previousCursor, string operation)
    {
        var (hasNext, cursor) = PageInfo(connection, operation);
        if (!hasNext)
        {
            return null;
        }

        if (string.IsNullOrEmpty(cursor) || cursor == previousCursor)
        {
            throw Invalid(operation, "next page announced without a new cursor");
        }

        return cursor;
    }

    public static string? String(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) ? AsString(value) : null;

    public static string? AsString(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Number => value.GetRawText(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => null,
    };

    public static decimal? Decimal(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) ? AsDecimal(value) : null;

    /// <summary>A number (or numeric string) as decimal, rounded to <see cref="KwhDecimals"/>; null if absent.</summary>
    public static decimal? AsDecimal(JsonElement value)
    {
        double number;
        if (value.ValueKind == JsonValueKind.Number)
        {
            number = value.GetDouble();
        }
        else if (value.ValueKind == JsonValueKind.String
                 && double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
        {
            number = parsed;
        }
        else
        {
            return null;
        }

        return double.IsFinite(number) ? Math.Round((decimal)number, KwhDecimals) : null;
    }

    public static int? AsInt(JsonElement value) => AsDecimal(value) is { } d ? (int)d : null;

    public static DateTimeOffset? AsInstant(JsonElement value) =>
        value.ValueKind == JsonValueKind.String
        && DateTimeOffset.TryParse(value.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var instant)
            ? instant
            : null;

    public static OctoMeshException Invalid(string operation, string detail) =>
        new(OctoMeshErrorKind.InvalidResponse, $"Unexpected OctoMesh answer to '{operation}': {detail}.") { Operation = operation };
}
