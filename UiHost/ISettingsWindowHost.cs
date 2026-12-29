#nullable enable
using System;
using Microsoft.Web.WebView2.Core;

namespace CustomTouchpad;

internal interface ISettingsWindowHost : IDisposable
{
    bool IsVisible { get; }
    void Show();
    void Hide();
    void SuspendForElementPicker(bool suspend);
    void NotifyStateChanged();
    void PostEvent(string eventName, object? payload);
    void OpenClassicUi();
}

internal static class SettingsHostPolicy
{
    public static bool ShouldUseClassicUi(bool classicFlag, bool testHookEnabled, bool previewOnly, bool webViewRuntimeAvailable)
        => classicFlag || testHookEnabled || previewOnly || !webViewRuntimeAvailable;

    public static bool IsWebView2RuntimeAvailable()
    {
        try
        {
            return !string.IsNullOrWhiteSpace(CoreWebView2Environment.GetAvailableBrowserVersionString());
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            MacroTrace.Limited("ui", "webview2.version-check", "Could not verify WebView2 Runtime.", error: ex);
            return false;
        }
    }
}
