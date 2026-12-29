#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace CustomTouchpad;

/// <summary>
/// Chrome / Edge / Brave ve Electron (VSCode, Discord, Notion, Spotify vb.) pencerelerinde
/// eklenti gerektirmeden sayfanın hâlâ yüklenip yüklenmediğini UIA sinyalleriyle yoklar.
/// </summary>
internal static class WebReadinessProbe
{
    private static readonly HashSet<string> ChromiumExes = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome.exe", "msedge.exe", "brave.exe", "opera.exe", "vivaldi.exe", "chromium.exe",
        "code.exe", "discord.exe", "slack.exe", "notion.exe", "spotify.exe", "obsidian.exe",
        "teams.exe", "ms-teams.exe", "electron.exe", "steam.exe", "steamwebhelper.exe"
    };

    private static readonly string[] StopButtonNames =
    {
        "Durdur",
        "Stop",
        "Stop loading",
        "Bu sayfayı yüklemeyi durdur",
        "Stop loading this page",
        "Yüklemeyi durdur"
    };

    internal static bool IsChromiumApp(WindowsWindowTarget? target)
    {
        if (target == null) return false;
        if (string.Equals(target.FrameworkId, "Chrome", StringComparison.OrdinalIgnoreCase))
            return true;
        if (target.ClassName.StartsWith("Chrome_WidgetWin_", StringComparison.OrdinalIgnoreCase))
            return true;

        string exePath = target.HostedContent?.ExecutablePath ?? target.ExecutablePath;
        if (!string.IsNullOrWhiteSpace(exePath))
        {
            string exeName = Path.GetFileName(exePath);
            if (ChromiumExes.Contains(exeName))
                return true;
        }
        return false;
    }

    internal static bool IsPageLoading(AutomationElement? root)
    {
        if (root == null) return false;
        try
        {
            if (root.Automation is FlaUI.UIA3.UIA3Automation uia3
                && (root.FrameworkAutomationElement as FlaUI.UIA3.UIA3FrameworkAutomationElement)?.NativeElement is { } nativeRoot)
            {
                return IsPageLoadingCachedUia3(uia3, nativeRoot);
            }

            var walker = root.Automation.TreeWalkerFactory.GetRawViewWalker();
            var queue = new Queue<(AutomationElement Node, int Depth)>();
            queue.Enqueue((root, 0));
            int visited = 0;

            while (queue.Count > 0 && visited < 80)
            {
                var (node, depth) = queue.Dequeue();
                visited++;

                ControlType ct;
                try { ct = node.ControlType; }
                catch { continue; }

                if (ct == ControlType.Button)
                {
                    if (IsStopLoadingButton(node))
                        return true;
                    continue;
                }

                if (ct == ControlType.Document)
                {
                    if (IsDocumentBusy(node))
                        return true;
                    // Yalnız sığ tarama yapılır; DOM ağacının derinliklerine inilmez.
                    continue;
                }

                if (depth >= 6) continue;

                AutomationElement? child;
                try { child = walker.GetFirstChild(node); }
                catch { continue; }

                int siblingGuard = 0;
                while (child != null && siblingGuard++ < 32)
                {
                    queue.Enqueue((child, depth + 1));
                    try { child = walker.GetNextSibling(child); }
                    catch { break; }
                }
            }
        }
        catch
        {
            // UIA okuma hatası makro çalıştırmasını kesmemeli.
        }
        return false;
    }

    internal static bool WaitForPageReady(AutomationElement? root, CancellationToken token, int maxWaitMs = 10_000, int settleMs = 220)
    {
        if (root == null) return false;
        var sw = System.Diagnostics.Stopwatch.StartNew();

        bool loading = IsPageLoading(root);
        if (!loading)
        {
            if (token.WaitHandle.WaitOne(120))
                token.ThrowIfCancellationRequested();
            loading = IsPageLoading(root);
        }

        if (!loading)
            return false;

        MacroTrace.Stage("page-loading");
        while (loading && sw.ElapsedMilliseconds < maxWaitMs)
        {
            if (token.WaitHandle.WaitOne(80))
                token.ThrowIfCancellationRequested();
            loading = IsPageLoading(root);
        }

        if (settleMs > 0)
        {
            if (token.WaitHandle.WaitOne(settleMs))
                token.ThrowIfCancellationRequested();
        }
        return true;
    }

    private const int PropControlType = 30003;
    private const int PropName = 30005;
    private const int PropIsEnabled = 30010;
    private const int PropAriaProperties = 30102;
    private const int ControlTypeButton = 50000;
    private const int ControlTypeToolBar = 50021;
    private const int ControlTypeDocument = 50030;

    private static bool IsPageLoadingCachedUia3(FlaUI.UIA3.UIA3Automation automation, Interop.UIAutomationClient.IUIAutomationElement nativeRoot)
    {
        var uia = automation.NativeAutomation;
        var cache = uia.CreateCacheRequest();
        cache.TreeScope = Interop.UIAutomationClient.TreeScope.TreeScope_Element;
        cache.AutomationElementMode = Interop.UIAutomationClient.AutomationElementMode.AutomationElementMode_Full;
        cache.AddProperty(PropControlType);
        cache.AddProperty(PropAriaProperties);

        var cond = uia.CreateOrCondition(
            uia.CreatePropertyCondition(PropControlType, ControlTypeToolBar),
            uia.CreatePropertyCondition(PropControlType, ControlTypeDocument));

        var arr = nativeRoot.FindAllBuildCache(Interop.UIAutomationClient.TreeScope.TreeScope_Subtree, cond, cache);
        int count = Math.Min(arr?.Length ?? 0, 64);

        Interop.UIAutomationClient.IUIAutomationCacheRequest? btnCache = null;
        Interop.UIAutomationClient.IUIAutomationCondition? btnCond = null;
        int toolbarsChecked = 0;

        for (int i = 0; i < count; i++)
        {
            var el = arr!.GetElement(i);
            int ctId;
            try { ctId = el.GetCachedPropertyValue(PropControlType) is int v ? v : 0; }
            catch { continue; }

            if (ctId == ControlTypeDocument)
            {
                string? aria;
                try { aria = el.GetCachedPropertyValue(PropAriaProperties) as string; }
                catch { continue; }

                if (!string.IsNullOrEmpty(aria) && aria.Contains("busy=true", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            else if (ctId == ControlTypeToolBar && toolbarsChecked < 8)
            {
                toolbarsChecked++;
                if (btnCache == null)
                {
                    btnCache = uia.CreateCacheRequest();
                    btnCache.TreeScope = Interop.UIAutomationClient.TreeScope.TreeScope_Element;
                    btnCache.AutomationElementMode = Interop.UIAutomationClient.AutomationElementMode.AutomationElementMode_None;
                    btnCache.AddProperty(PropName);
                    btnCache.AddProperty(PropIsEnabled);
                    btnCond = uia.CreatePropertyCondition(PropControlType, ControlTypeButton);
                }

                Interop.UIAutomationClient.IUIAutomationElementArray? buttons;
                try { buttons = el.FindAllBuildCache(Interop.UIAutomationClient.TreeScope.TreeScope_Subtree, btnCond, btnCache); }
                catch { continue; }

                int btnCount = Math.Min(buttons?.Length ?? 0, 32);
                for (int b = 0; b < btnCount; b++)
                {
                    var btn = buttons!.GetElement(b);
                    string? name;
                    bool enabled;
                    try
                    {
                        name = btn.GetCachedPropertyValue(PropName) as string;
                        enabled = btn.GetCachedPropertyValue(PropIsEnabled) is bool eb && eb;
                    }
                    catch { continue; }

                    if (enabled && MatchesStopButtonName(name))
                        return true;
                }
            }
        }
        return false;
    }

    internal static bool MatchesStopButtonName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        string trimmed = name.Trim();
        for (int i = 0; i < StopButtonNames.Length; i++)
        {
            if (trimmed.Equals(StopButtonNames[i], StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static bool IsStopLoadingButton(AutomationElement button)
    {
        try
        {
            string? name = button.Properties.Name.ValueOrDefault;
            if (!MatchesStopButtonName(name)) return false;
            return button.Properties.IsEnabled.ValueOrDefault;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsDocumentBusy(AutomationElement document)
    {
        try
        {
            string? aria = document.Properties.AriaProperties.ValueOrDefault;
            return !string.IsNullOrEmpty(aria)
                && aria.Contains("busy=true", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }
}
