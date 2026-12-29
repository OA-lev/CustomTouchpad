namespace CustomTouchpad;

internal static class AtomicFile
{
    // Sync clients (Google Drive, OneDrive) and on-access scanners briefly hold the target file;
    // File.Replace then fails without changing it, so a short retry is safe and keeps saves from failing.
    internal static void Replace(string temp, string path)
    {
        for (int attempt = 1; ; attempt++)
        {
            try { File.Replace(temp, path, path + ".bak", true); return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 10 && File.Exists(temp))
            { Thread.Sleep(100 * attempt); }
        }
    }
}
