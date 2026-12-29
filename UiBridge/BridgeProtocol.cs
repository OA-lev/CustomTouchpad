#nullable enable
using System;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CustomTouchpad;

internal sealed record BridgeRequest(string Type, string Id, string Method, JsonElement? Payload = null);

internal sealed record BridgeResponse(string Type, string Id, bool Ok, object? Payload = null, string? Error = null);

internal sealed record BridgeEvent(string Type, string Event, object? Payload = null);

internal static class BridgeProtocol
{
    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static bool TryParseRequest(string? json, out BridgeRequest? request, out string? error)
    {
        request = null;
        error = null;
        if (string.IsNullOrWhiteSpace(json))
        {
            error = "Empty bridge request.";
            return false;
        }
        try
        {
            using var doc = JsonDocument.Parse(json);
            string payloadJson = doc.RootElement.ValueKind == JsonValueKind.String
                ? doc.RootElement.GetString() ?? ""
                : json;
            var parsed = JsonSerializer.Deserialize<BridgeRequest>(payloadJson, JsonOptions);
            if (parsed == null || string.IsNullOrWhiteSpace(parsed.Method))
            {
                error = "Bridge request is missing a valid method field.";
                return false;
            }
            request = parsed;
            return true;
        }
        catch (Exception ex)
        {
            error = "Could not parse bridge request: " + ex.Message;
            return false;
        }
    }

    public static string SerializeResponse(BridgeResponse response)
        => JsonSerializer.Serialize(response, JsonOptions);

    public static string SerializeEvent(string eventName, object? payload)
        => JsonSerializer.Serialize(new BridgeEvent("evt", eventName, payload), JsonOptions);
}

internal static class BridgeJsonHelpers
{
    internal static JsonElement RequireObject(JsonElement? payload, string errorMessage)
    {
        if (!payload.HasValue || payload.Value.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException(errorMessage);
        return payload.Value;
    }

    internal static string? GetString(JsonElement obj, string prop)
        => obj.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;

    internal static TEnum ParseEnum<TEnum>(string? raw, string label) where TEnum : struct, Enum
    {
        if (!Enum.TryParse<TEnum>(raw, ignoreCase: true, out var value))
            throw new InvalidOperationException($"Invalid {label} value: " + (raw ?? ""));
        return value;
    }

    internal static TriggerRef ParseTrigger(JsonElement el)
    {
        if (el.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("Invalid trigger object.");

        string? kindRaw = GetString(el, "kind");
        if (!Enum.TryParse<TriggerKind>(kindRaw, ignoreCase: true, out var kind))
            throw new InvalidOperationException("Invalid trigger type: " + (kindRaw ?? ""));

        int region = el.TryGetProperty("region", out var regEl) && regEl.TryGetInt32(out int r) ? r : 0;
        int count = el.TryGetProperty("count", out var cntEl) && cntEl.TryGetInt32(out int c) ? c : 0;
        int fingers = el.TryGetProperty("fingers", out var fEl) && fEl.TryGetInt32(out int f) ? f : 0;

        TriggerRef trigger = kind switch
        {
            TriggerKind.Gesture => TriggerRef.Gesture(GetString(el, "gestureId") ?? ""),
            TriggerKind.RegionTap => TriggerRef.Tap(region, count),
            TriggerKind.RegionClick => TriggerRef.Click(region, ParseEnum<RegionButton>(GetString(el, "button"), "button")),
            TriggerKind.EdgeSwipe => TriggerRef.Swipe(
                ParseEnum<TouchpadEdge>(GetString(el, "edge"), "edge"),
                ParseEnum<SwipeDirection>(GetString(el, "direction"), "direction")),
            TriggerKind.EdgeTap => TriggerRef.EdgeTap(
                ParseEnum<TouchpadEdge>(GetString(el, "edge"), "edge"),
                count > 0 ? count : 1),
            TriggerKind.EdgeHold => TriggerRef.EdgeHold(
                ParseEnum<TouchpadEdge>(GetString(el, "edge"), "edge")),
            TriggerKind.MultiTap => TriggerRef.MultiTap(fingers, count),
            TriggerKind.MultiSwipe => TriggerRef.MultiSwipe(fingers, ParseEnum<SwipeDirection>(GetString(el, "direction"), "direction")),
            TriggerKind.MultiHold => TriggerRef.MultiHold(fingers),
            TriggerKind.MultiPinch => TriggerRef.MultiPinch(fingers),
            TriggerKind.MultiSpread => TriggerRef.MultiSpread(fingers),
            TriggerKind.RegionHold => TriggerRef.Hold(region),
            TriggerKind.CornerTap => TriggerRef.Corner(region),
            TriggerKind.CornerPull => TriggerRef.CornerPull(region),
            TriggerKind.TipTap => TriggerRef.TipTap(ParseEnum<SwipeDirection>(GetString(el, "direction"), "direction")),
            TriggerKind.RegionFlick => TriggerRef.Flick(region, ParseEnum<SwipeDirection>(GetString(el, "direction"), "direction")),
            _ => throw new InvalidOperationException("Unknown trigger type.")
        };

        if (!trigger.IsValid)
            throw new InvalidOperationException("Invalid trigger parameters.");
        return trigger;
    }
}
