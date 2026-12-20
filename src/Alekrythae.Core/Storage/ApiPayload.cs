using System.Text.Json;
namespace AlekrythaeCore.Storage;

internal static class ApiPayload
{
    public static JsonElement ReadObject(JsonElement payload, string property)
    {
        if (payload.ValueKind == JsonValueKind.Object
            && payload.TryGetProperty(property, out JsonElement node))
        {
            return node;
        }

        return payload;
    }

    public static string ReadString(JsonElement payload, string property)
    {
        if (payload.ValueKind == JsonValueKind.Object
            && payload.TryGetProperty(property, out JsonElement node)
            && node.ValueKind == JsonValueKind.String)
        {
            return node.GetString() ?? string.Empty;
        }

        return string.Empty;
    }

}
