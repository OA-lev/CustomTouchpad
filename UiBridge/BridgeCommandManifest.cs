#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace CustomTouchpad;

internal enum BridgeTimeoutClass
{
    Fast = 10_000,
    Heavy = 30_000,
    Interactive = 180_000,
}

internal sealed record BridgeCommandSpec(string Method, BridgeTimeoutClass TimeoutClass, string Adapter);

internal static class BridgeCommandManifest
{
    private static readonly BridgeCommandSpec[] SpecList =
    {
        // BlueprintAdapter (6)
        new("blueprint.list", BridgeTimeoutClass.Fast, "BlueprintAdapter"),
        new("blueprint.test", BridgeTimeoutClass.Interactive, "BlueprintAdapter"),
        new("blueprint.install", BridgeTimeoutClass.Fast, "BlueprintAdapter"),
        new("blueprint.installPack", BridgeTimeoutClass.Fast, "BlueprintAdapter"),
        new("blueprint.uninstall", BridgeTimeoutClass.Fast, "BlueprintAdapter"),
        new("blueprint.uninstallPack", BridgeTimeoutClass.Fast, "BlueprintAdapter"),

        // GestureStudioAdapter (9)
        new("gesture.list", BridgeTimeoutClass.Fast, "GestureStudioAdapter"),
        new("gesture.startTraining", BridgeTimeoutClass.Fast, "GestureStudioAdapter"),
        new("gesture.cancelTraining", BridgeTimeoutClass.Fast, "GestureStudioAdapter"),
        new("gesture.confirmFirst", BridgeTimeoutClass.Fast, "GestureStudioAdapter"),
        new("gesture.retryFirst", BridgeTimeoutClass.Fast, "GestureStudioAdapter"),
        new("gesture.confirmConflict", BridgeTimeoutClass.Fast, "GestureStudioAdapter"),
        new("gesture.discardConflict", BridgeTimeoutClass.Fast, "GestureStudioAdapter"),
        new("gesture.rename", BridgeTimeoutClass.Fast, "GestureStudioAdapter"),
        new("gesture.delete", BridgeTimeoutClass.Fast, "GestureStudioAdapter"),

        // ImageTemplateAdapter (7)
        new("template.list", BridgeTimeoutClass.Fast, "ImageTemplateAdapter"),
        new("template.preview", BridgeTimeoutClass.Fast, "ImageTemplateAdapter"),
        new("template.captureFreeze", BridgeTimeoutClass.Interactive, "ImageTemplateAdapter"),
        new("template.importPng", BridgeTimeoutClass.Interactive, "ImageTemplateAdapter"),
        new("template.updatePolicy", BridgeTimeoutClass.Fast, "ImageTemplateAdapter"),
        new("template.delete", BridgeTimeoutClass.Fast, "ImageTemplateAdapter"),
        new("template.testFind", BridgeTimeoutClass.Heavy, "ImageTemplateAdapter"),

        // MacroEditorAdapter (11)
        new("macro.list", BridgeTimeoutClass.Fast, "MacroEditorAdapter"),
        new("macro.getCatalog", BridgeTimeoutClass.Fast, "MacroEditorAdapter"),
        new("macro.getDraft", BridgeTimeoutClass.Fast, "MacroEditorAdapter"),
        new("macro.newDraft", BridgeTimeoutClass.Fast, "MacroEditorAdapter"),
        new("macro.openDraft", BridgeTimeoutClass.Fast, "MacroEditorAdapter"),
        new("macro.previewShowcase", BridgeTimeoutClass.Fast, "MacroEditorAdapter"),
        new("macro.loadShowcase", BridgeTimeoutClass.Fast, "MacroEditorAdapter"),
        new("macro.saveDraft", BridgeTimeoutClass.Heavy, "MacroEditorAdapter"),
        new("macro.delete", BridgeTimeoutClass.Fast, "MacroEditorAdapter"),
        new("macro.runDraft", BridgeTimeoutClass.Interactive, "MacroEditorAdapter"),
        new("macro.mutateDraft", BridgeTimeoutClass.Heavy, "MacroEditorAdapter"),

        // OverviewAndSettingsAdapter (27)
        new("app.bootstrap", BridgeTimeoutClass.Fast, "OverviewAndSettingsAdapter"),
        new("app.setMode", BridgeTimeoutClass.Fast, "OverviewAndSettingsAdapter"),
        new("app.reloadSettings", BridgeTimeoutClass.Fast, "OverviewAndSettingsAdapter"),
        new("app.openClassicUi", BridgeTimeoutClass.Fast, "OverviewAndSettingsAdapter"),
        new("app.exit", BridgeTimeoutClass.Fast, "OverviewAndSettingsAdapter"),
        new("settings.patch", BridgeTimeoutClass.Fast, "OverviewAndSettingsAdapter"),
        new("settings.previewEbruSound", BridgeTimeoutClass.Fast, "OverviewAndSettingsAdapter"),
        new("settings.previewRadialMenu", BridgeTimeoutClass.Fast, "OverviewAndSettingsAdapter"),
        new("ui.setPassiveTelemetry", BridgeTimeoutClass.Fast, "OverviewAndSettingsAdapter"),
        new("clipboard.setupRecommended", BridgeTimeoutClass.Fast, "OverviewAndSettingsAdapter"),
        new("clipboard.list", BridgeTimeoutClass.Fast, "OverviewAndSettingsAdapter"),
        new("clipboard.setText", BridgeTimeoutClass.Fast, "OverviewAndSettingsAdapter"),
        new("clipboard.setFromPath", BridgeTimeoutClass.Fast, "OverviewAndSettingsAdapter"),
        new("clipboard.pasteFromSystem", BridgeTimeoutClass.Fast, "OverviewAndSettingsAdapter"),
        new("clipboard.copyToSystem", BridgeTimeoutClass.Fast, "OverviewAndSettingsAdapter"),
        new("clipboard.clearSlot", BridgeTimeoutClass.Fast, "OverviewAndSettingsAdapter"),
        new("clipboard.clearAll", BridgeTimeoutClass.Fast, "OverviewAndSettingsAdapter"),
        new("clipboard.openHistoryLog", BridgeTimeoutClass.Fast, "OverviewAndSettingsAdapter"),
        new("clipboard.clearHistoryLog", BridgeTimeoutClass.Fast, "OverviewAndSettingsAdapter"),
        new("clipboard.openPracticeWindows", BridgeTimeoutClass.Fast, "OverviewAndSettingsAdapter"),
        new("sound.list", BridgeTimeoutClass.Fast, "OverviewAndSettingsAdapter"),
        new("sound.addDialog", BridgeTimeoutClass.Interactive, "OverviewAndSettingsAdapter"),
        new("sound.addPath", BridgeTimeoutClass.Fast, "OverviewAndSettingsAdapter"),
        new("sound.update", BridgeTimeoutClass.Fast, "OverviewAndSettingsAdapter"),
        new("sound.bindTrigger", BridgeTimeoutClass.Fast, "OverviewAndSettingsAdapter"),
        new("sound.unbindTrigger", BridgeTimeoutClass.Fast, "OverviewAndSettingsAdapter"),
        new("sound.delete", BridgeTimeoutClass.Fast, "OverviewAndSettingsAdapter"),
        new("sound.play", BridgeTimeoutClass.Fast, "OverviewAndSettingsAdapter"),
        new("sound.stopAll", BridgeTimeoutClass.Fast, "OverviewAndSettingsAdapter"),
        new("logs.snapshot", BridgeTimeoutClass.Fast, "OverviewAndSettingsAdapter"),
        new("logs.clearView", BridgeTimeoutClass.Fast, "OverviewAndSettingsAdapter"),
        new("logs.openFolder", BridgeTimeoutClass.Fast, "OverviewAndSettingsAdapter"),
        new("logs.openFailureBundle", BridgeTimeoutClass.Fast, "OverviewAndSettingsAdapter"),
        new("dialog.pickPath", BridgeTimeoutClass.Interactive, "OverviewAndSettingsAdapter"),

        // SliderAdapter (5)
        new("slider.list", BridgeTimeoutClass.Fast, "SliderAdapter"),
        new("slider.capture", BridgeTimeoutClass.Interactive, "SliderAdapter"),
        new("slider.delete", BridgeTimeoutClass.Fast, "SliderAdapter"),
        new("slider.test", BridgeTimeoutClass.Heavy, "SliderAdapter"),
        new("slider.assignEdge", BridgeTimeoutClass.Fast, "SliderAdapter"),

        // TouchpadMapAdapter (11)
        new("map.getSnapshot", BridgeTimeoutClass.Fast, "TouchpadMapAdapter"),
        new("map.saveBinding", BridgeTimeoutClass.Fast, "TouchpadMapAdapter"),
        new("map.deleteBinding", BridgeTimeoutClass.Fast, "TouchpadMapAdapter"),
        new("map.explainTrigger", BridgeTimeoutClass.Fast, "TouchpadMapAdapter"),
        new("map.saveClass", BridgeTimeoutClass.Fast, "TouchpadMapAdapter"),
        new("map.deleteClass", BridgeTimeoutClass.Fast, "TouchpadMapAdapter"),
        new("map.removeClassMember", BridgeTimeoutClass.Fast, "TouchpadMapAdapter"),
        new("map.saveTemplate", BridgeTimeoutClass.Fast, "TouchpadMapAdapter"),
        new("map.deleteTemplate", BridgeTimeoutClass.Fast, "TouchpadMapAdapter"),
        new("map.saveMacroGroup", BridgeTimeoutClass.Fast, "TouchpadMapAdapter"),
        new("map.deleteMacroGroup", BridgeTimeoutClass.Fast, "TouchpadMapAdapter"),
        new("map.assignMacroGroup", BridgeTimeoutClass.Fast, "TouchpadMapAdapter"),
        new("map.setEdgeAudioTarget", BridgeTimeoutClass.Fast, "TouchpadMapAdapter"),
        new("picker.start", BridgeTimeoutClass.Interactive, "TouchpadMapAdapter"),
        new("picker.cancel", BridgeTimeoutClass.Fast, "TouchpadMapAdapter"),
    };

    public static IReadOnlyDictionary<string, BridgeCommandSpec> Commands { get; } =
        SpecList.ToDictionary(s => s.Method, s => s, StringComparer.Ordinal);

    public static string RenderTypeScriptManifest()
    {
        var sb = new StringBuilder();
        sb.Append("// AUTO-GENERATED from UiBridge/BridgeCommandManifest.cs — DO NOT EDIT MANUALLY.\n");
        sb.Append("// Regenerate via: bin\\codex\\CustomTouchpad.exe --export-bridge-manifest web-ui\\src\\bridge\\manifest.generated.ts\n\n");
        sb.Append("export type BridgeTimeoutClass = \"Fast\" | \"Heavy\" | \"Interactive\";\n\n");
        sb.Append("export const BRIDGE_TIMEOUT_MS: Record<BridgeTimeoutClass, number> = {\n");
        sb.Append($"  Fast: {(int)BridgeTimeoutClass.Fast},\n");
        sb.Append($"  Heavy: {(int)BridgeTimeoutClass.Heavy},\n");
        sb.Append($"  Interactive: {(int)BridgeTimeoutClass.Interactive},\n");
        sb.Append("};\n\n");
        sb.Append("export const BRIDGE_COMMAND_MANIFEST: Record<string, BridgeTimeoutClass> = {\n");
        foreach (var kv in Commands.OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            sb.Append($"  \"{kv.Key}\": \"{kv.Value.TimeoutClass}\",\n");
        }
        sb.Append("};\n\n");
        sb.Append("export function getBridgeTimeoutMs(method: string): number {\n");
        sb.Append("  const cls = BRIDGE_COMMAND_MANIFEST[method] ?? \"Fast\";\n");
        sb.Append("  return BRIDGE_TIMEOUT_MS[cls];\n");
        sb.Append("}\n");
        return sb.ToString();
    }

    public static int RunExportCli(string outputPath, bool checkOnly)
    {
        string expected = RenderTypeScriptManifest();
        if (!checkOnly)
        {
            string? dir = Path.GetDirectoryName(Path.GetFullPath(outputPath));
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            File.WriteAllText(outputPath, expected, new UTF8Encoding(false));
            Console.WriteLine($"OK manifest exported ({Commands.Count} commands): {outputPath}");
            return 0;
        }

        if (!File.Exists(outputPath))
        {
            Console.Error.WriteLine($"FAIL manifest missing: {outputPath}");
            return 1;
        }

        string actual = File.ReadAllText(outputPath, Encoding.UTF8).Replace("\r\n", "\n");
        if (!string.Equals(actual, expected, StringComparison.Ordinal))
        {
            Console.Error.WriteLine($"FAIL manifest drift detected: {outputPath}");
            Console.Error.WriteLine("Run: bin\\codex\\CustomTouchpad.exe --export-bridge-manifest " + outputPath);
            return 1;
        }

        Console.WriteLine($"OK manifest up-to-date ({Commands.Count} commands)");
        return 0;
    }
}
