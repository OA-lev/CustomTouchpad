#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace CustomTouchpad;

internal static class BridgeAndLifecycleVerification
{
    private static readonly Regex AdapterCaseRegex =
        new(@"^\s*""([a-z]+\.[a-zA-Z0-9_]+)""\s*=>", RegexOptions.Compiled | RegexOptions.Multiline);

    private static readonly Regex FrontendCallRegex =
        new(@"bridgeCall(?:<[^>]+>)?\(\s*""([a-z]+\.[a-zA-Z0-9_]+)""", RegexOptions.Compiled);

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "CustomTouchpad.csproj")) && Directory.Exists(Path.Combine(dir.FullName, "src", "UiBridge")))
                return dir.FullName;
            dir = dir.Parent;
        }
        string cwd = Directory.GetCurrentDirectory();
        if (File.Exists(Path.Combine(cwd, "CustomTouchpad.csproj")) && Directory.Exists(Path.Combine(cwd, "src", "UiBridge")))
            return cwd;
        throw new InvalidOperationException("Repo root containing CustomTouchpad.csproj and src/UiBridge/ was not found.");
    }

    public static void Run(Action<string, Action> testCase, Action<bool, string> check)
    {
        testCase("bridge_manifest_matches_all_csharp_adapters", () =>
        {
            string root = FindRepoRoot();
            string bridgeDir = Path.Combine(root, "src", "UiBridge");
            var excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "BridgeCommandManifest.cs",
                "BridgeProtocol.cs",
                "BridgeRouter.cs",
            };

            var found = new HashSet<string>(StringComparer.Ordinal);
            foreach (string file in Directory.GetFiles(bridgeDir, "*.cs"))
            {
                if (excluded.Contains(Path.GetFileName(file))) continue;
                string text = File.ReadAllText(file, Encoding.UTF8);
                foreach (Match m in AdapterCaseRegex.Matches(text))
                    found.Add(m.Groups[1].Value);
            }

            var manifestKeys = new HashSet<string>(BridgeCommandManifest.Commands.Keys, StringComparer.Ordinal);
            var missing = found.Except(manifestKeys, StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal).ToArray();
            var extra = manifestKeys.Except(found, StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal).ToArray();

            check(missing.Length == 0 && extra.Length == 0,
                $"Manifest mismatch. Missing=[{string.Join(",", missing)}] Extra=[{string.Join(",", extra)}]");
            check(found.Count > 0, "No adapter commands were discovered.");
        });

        testCase("bridge_manifest_covers_all_frontend_calls", () =>
        {
            string root = FindRepoRoot();
            string webSrc = Path.Combine(root, "web-ui", "src");
            check(Directory.Exists(webSrc), "web-ui/src directory not found.");

            var unknown = new SortedSet<string>(StringComparer.Ordinal);
            foreach (string file in Directory.EnumerateFiles(webSrc, "*.*", SearchOption.AllDirectories)
                .Where(f => f.EndsWith(".ts", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".tsx", StringComparison.OrdinalIgnoreCase)))
            {
                string text = File.ReadAllText(file, Encoding.UTF8);
                foreach (Match m in FrontendCallRegex.Matches(text))
                {
                    string method = m.Groups[1].Value;
                    if (!BridgeCommandManifest.Commands.ContainsKey(method))
                        unknown.Add(method);
                }
            }

            check(unknown.Count == 0,
                "Frontend calls missing from BridgeCommandManifest: " + string.Join(", ", unknown));
        });

        testCase("bridge_manifest_generated_ts_is_in_sync", () =>
        {
            string root = FindRepoRoot();
            string tsPath = Path.Combine(root, "web-ui", "src", "bridge", "manifest.generated.ts");
            check(File.Exists(tsPath), "Missing generated manifest: " + tsPath);

            string actual = File.ReadAllText(tsPath, Encoding.UTF8).Replace("\r\n", "\n");
            string expected = BridgeCommandManifest.RenderTypeScriptManifest();
            check(string.Equals(actual, expected, StringComparison.Ordinal),
                "web-ui/src/bridge/manifest.generated.ts is out of sync with BridgeCommandManifest.cs.");
        });

        testCase("bridge_manifest_interactive_and_heavy_classes", () =>
        {
            string[] interactive =
            {
                "template.captureFreeze",
                "template.importPng",
                "slider.capture",
                "sound.addDialog",
                "macro.runDraft",
                "blueprint.test",
                "picker.start",
            };
            foreach (string m in interactive)
            {
                check(BridgeCommandManifest.Commands.TryGetValue(m, out var spec)
                    && spec.TimeoutClass == BridgeTimeoutClass.Interactive
                    && (int)spec.TimeoutClass == 180_000,
                    $"Expected Interactive (180000ms) for '{m}'.");
            }

            string[] heavy =
            {
                "template.testFind",
                "slider.test",
                "macro.mutateDraft",
                "macro.saveDraft",
            };
            foreach (string m in heavy)
            {
                check(BridgeCommandManifest.Commands.TryGetValue(m, out var spec)
                    && spec.TimeoutClass == BridgeTimeoutClass.Heavy
                    && (int)spec.TimeoutClass == 30_000,
                    $"Expected Heavy (30000ms) for '{m}'.");
            }
        });

        testCase("static_no_configure_await_false_in_ui_layers", () =>
        {
            string root = FindRepoRoot();
            var violations = new List<string>();
            foreach (string dirName in new[] { "UiBridge", "UiHost", "Overlay" })
            {
                string dir = Path.Combine(root, "src", dirName);
                if (!Directory.Exists(dir)) continue;
                foreach (string file in Directory.GetFiles(dir, "*.cs"))
                {
                    string text = File.ReadAllText(file, Encoding.UTF8);
                    if (text.Contains("ConfigureAwait(false)", StringComparison.Ordinal))
                        violations.Add(Path.Combine(dirName, Path.GetFileName(file)));
                }
            }
            check(violations.Count == 0,
                "ConfigureAwait(false) forbidden in UI layers: " + string.Join(", ", violations));
        });
    }
}
