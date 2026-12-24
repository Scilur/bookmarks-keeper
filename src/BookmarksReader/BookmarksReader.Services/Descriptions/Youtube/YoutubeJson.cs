using System.Globalization;
using System.Text.Json;

namespace BookmarksReader.Services.Descriptions.Youtube;

/// <summary>Small null-safe readers for JSON returned by the YouTube Data API.</summary>
internal static class YoutubeJson
{
    public static JsonElement? GetObject(JsonElement? parent, string property) =>
        parent is { ValueKind: JsonValueKind.Object } element &&
        element.TryGetProperty(property, out var value) &&
        value.ValueKind == JsonValueKind.Object
            ? value
            : null;

    public static bool TryGetElement(JsonElement? parent, string property, out JsonElement value)
    {
        value = default;

        return parent is { ValueKind: JsonValueKind.Object } element && element.TryGetProperty(property, out value);
    }

    public static string? GetString(JsonElement? parent, string property) =>
        TryGetElement(parent, property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    public static long? GetInt64(JsonElement? parent, string property)
    {
        if (!TryGetElement(parent, property, out var value))
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number))
        {
            return number;
        }

        return value.ValueKind == JsonValueKind.String &&
               long.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;
    }

    public static int? GetInt32(JsonElement? parent, string property)
    {
        var value = GetInt64(parent, property);
        return value is >= int.MinValue and <= int.MaxValue ? (int)value.Value : null;
    }

    public static DateTimeOffset? GetDateTimeOffset(JsonElement? parent, string property) =>
        TryGetElement(parent, property, out var value) &&
        value.ValueKind == JsonValueKind.String &&
        DateTimeOffset.TryParse(value.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed)
            ? parsed
            : null;

    public static IReadOnlyList<string>? GetStringArray(JsonElement? parent, string property)
    {
        if (!TryGetElement(parent, property, out var value) || value.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var items = new List<string>();
        foreach (var element in value.EnumerateArray())
        {
            if (element.ValueKind == JsonValueKind.String)
            {
                items.Add(element.GetString()!);
            }
        }

        return items.Count == 0 ? null : items;
    }

    public static JsonElement? GetFirstItem(JsonElement root)
    {
        if (!root.TryGetProperty("items", out var items) ||
            items.ValueKind != JsonValueKind.Array ||
            items.GetArrayLength() == 0)
        {
            return null;
        }

        return items[0];
    }

    public static IEnumerable<JsonElement> GetItems(JsonElement root)
    {
        if (root.ValueKind == JsonValueKind.Object &&
            root.TryGetProperty("items", out var items) &&
            items.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in items.EnumerateArray())
            {
                yield return item;
            }
        }
    }
}
