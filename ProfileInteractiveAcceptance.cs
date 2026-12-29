using System.Text.Json;

namespace CustomTouchpad;

// The computer-use launcher accepts an executable path, not command-line arguments. An explicitly named copy
// of this build's apphost runs the SAME public test entry points on the interactive desktop, without starting
// touchpad hooks, loading user settings or enabling the production application.
internal static class ProfileInteractiveAcceptance
{
    public static int Run()
    {
        string folder = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "audit", "profil-dilim-1", "interactive-acceptance"));
        Directory.CreateDirectory(folder);
        using var output = new StreamWriter(Path.Combine(folder, "test-output.txt")) { AutoFlush = true };
        Console.SetOut(output); Console.SetError(output);
        int live = -1, scenarios = -1; string error = "";
        try {
            live = WindowsLiveVerification.Run(Path.Combine(folder, "windows-live-test"));
            scenarios = WindowsLiveScenarios.Run(Path.Combine(folder, "windows-scenario-test"));
        }
        catch (Exception ex) { error = ex.ToString(); Console.WriteLine(error); }
        File.WriteAllText(Path.Combine(folder, "completed.json"), JsonSerializer.Serialize(new { live, scenarios, error, runtime = Environment.Version.ToString() }, new JsonSerializerOptions { WriteIndented = true }));
        return live == 0 && scenarios == 0 && error.Length == 0 ? 0 : 1;
    }
}
