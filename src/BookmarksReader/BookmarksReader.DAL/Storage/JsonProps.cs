using System.Text;
using System.Text.Json;

namespace BookmarksReader.DAL.Storage;

/// <summary>
/// Edits the exact copy of the node properties that the rebuild relies on. Values that are not
/// touched keep their original literals and order.
/// </summary>
internal static class JsonProps
{
    /// <summary>Replaces a string property (or appends it) without touching the rest of the document.</summary>
    public static string SetString(string propsJson, string propertyName, string value)
    {
        using var document = JsonDocument.Parse(propsJson);
        using var buffer = new MemoryStream();

        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();

            var replaced = false;

            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (!replaced && property.NameEquals(propertyName))
                {
                    writer.WriteString(propertyName, value);
                    replaced = true;
                    continue;
                }

                writer.WritePropertyName(property.Name);
                writer.WriteRawValue(property.Value.GetRawText(), skipInputValidation: true);
            }

            if (!replaced)
            {
                writer.WriteString(propertyName, value);
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }
}
