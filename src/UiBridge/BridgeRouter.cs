#nullable enable
using System;
using System.Threading.Tasks;

namespace CustomTouchpad;

internal sealed class BridgeRouter
{
    public OverviewAndSettingsAdapter Overview { get; } = new();
    public TouchpadMapAdapter Map { get; } = new();
    public GestureStudioAdapter Gesture { get; } = new();
    public MacroEditorAdapter Macro { get; } = new();
    public ImageTemplateAdapter Template { get; } = new();
    public SliderAdapter Slider { get; } = new();
    public BlueprintAdapter Blueprint { get; } = new();

    public async Task<BridgeResponse> HandleAsync(BridgeRequest request)
    {
        try
        {
            object? payload;
            if (request.Method.StartsWith("map.", StringComparison.Ordinal)
                || request.Method.StartsWith("picker.", StringComparison.Ordinal))
                payload = await Map.HandleAsync(request.Method, request.Payload);
            else if (request.Method.StartsWith("gesture.", StringComparison.Ordinal))
                payload = await Gesture.HandleAsync(request.Method, request.Payload);
            else if (request.Method.StartsWith("macro.", StringComparison.Ordinal))
                payload = await Macro.HandleAsync(request.Method, request.Payload);
            else if (request.Method.StartsWith("template.", StringComparison.Ordinal))
                payload = await Template.HandleAsync(request.Method, request.Payload);
            else if (request.Method.StartsWith("slider.", StringComparison.Ordinal))
                payload = await Slider.HandleAsync(request.Method, request.Payload);
            else if (request.Method.StartsWith("blueprint.", StringComparison.Ordinal))
                payload = await Blueprint.HandleAsync(request.Method, request.Payload);
            else
                payload = await Overview.HandleAsync(request.Method, request.Payload);

            return new BridgeResponse("res", request.Id, true, payload);
        }
        catch (Exception ex)
        {
            return new BridgeResponse("res", request.Id, false, null, ex.Message);
        }
    }
}
