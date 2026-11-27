using System.Text.Json;

namespace KAROS.Core.Services;

public sealed record ValidatedIpcMessage(string Action, JsonElement Payload);

/// <summary>
/// Strict allowlist validator for WebView2 renderer -> host IPC messages.
/// Prevents arbitrary method invocation from renderer JavaScript.
/// </summary>
public static class IpcValidator
{
    private static readonly HashSet<string> AllowedActions = new(StringComparer.Ordinal)
    {
        "rendererReady",
        "calendarPrevMonth",
        "calendarNextMonth",
        "calendarToday",
        "todoAdd",
        "todoComplete",
        "todoEdit",
        "todoDelete",
        "widgetBoundsUpdate",
        "requestInlineAdd",
        "requestInlineEdit"
    };

    public static bool TryParse(string rawJson, out ValidatedIpcMessage? message, out string error)
    {
        message = null;
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(rawJson) || rawJson.Length > 32_768)
        {
            error = "IPC payload missing or exceeds size limit.";
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(rawJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = "IPC message must be a JSON object.";
                return false;
            }

            if (!root.TryGetProperty("action", out var actionProp) || actionProp.ValueKind != JsonValueKind.String)
            {
                error = "Missing string 'action' property.";
                return false;
            }

            var action = actionProp.GetString() ?? string.Empty;
            if (!AllowedActions.Contains(action))
            {
                error = $"IPC action '{action}' is not allowlisted.";
                return false;
            }

            var payload = root.TryGetProperty("payload", out var payloadProp)
                ? payloadProp.Clone()
                : JsonDocument.Parse("{}").RootElement.Clone();

            message = new ValidatedIpcMessage(action, payload);
            return true;
        }
        catch (JsonException ex)
        {
            error = $"Malformed IPC JSON: {ex.Message}";
            return false;
        }
    }
}
