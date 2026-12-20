using System;
using System.Text.Json;

namespace AlekrythaeCore.Bridge;

internal sealed record BridgeMessage(string Operation, string? Id, JsonElement Payload, string? Data)
{
    // Both legacy objects and JSON-string envelopes are part of the public bridge contract.
    public static BridgeMessage Parse(string raw)
    {
        using JsonDocument envelope = JsonDocument.Parse(raw);
        if (envelope.RootElement.ValueKind == JsonValueKind.String)
        {
            using JsonDocument inner = JsonDocument.Parse(envelope.RootElement.GetString() ?? "");
            return FromElement(inner.RootElement);
        }
        return FromElement(envelope.RootElement);
    }

    private static BridgeMessage FromElement(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("op", out var op)
            || op.ValueKind != JsonValueKind.String) throw new JsonException("invalid_bridge_message");
        string? id = root.TryGetProperty("id", out var idNode) && idNode.ValueKind == JsonValueKind.String ? idNode.GetString() : null;
        JsonElement payload = root.TryGetProperty("payload", out var p) ? p.Clone() : default;
        string? data = root.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() : null;
        return new BridgeMessage(op.GetString()!, id, payload, data);
    }
}
