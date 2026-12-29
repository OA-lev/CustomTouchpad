using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;

namespace CustomTouchpad;

public interface IPreferenceStore
{
    int? Read(string name);
    void Write(string name, int value);
    void Delete(string name);
}

public sealed class PreferenceJournalEntry
{
    public int? Previous { get; set; }
    public int Applied { get; set; }
}

/// <summary>Save original values before mutation, restore only values still owned by this session.</summary>
public sealed class TouchpadPreferenceSession
{
    private static readonly object Gate = new();
    private readonly IPreferenceStore _store;
    private readonly string _journal;
    public static readonly string[] DefaultThreeFourNames =
    {
        "ThreeFingerSlideEnabled",
        "FourFingerSlideEnabled",
        "ThreeFingerTapEnabled",
        "FourFingerTapEnabled"
    };
    private static readonly HashSet<string> AllowedNames = new(StringComparer.Ordinal)
    {
        "ThreeFingerSlideEnabled",
        "FourFingerSlideEnabled",
        "ThreeFingerTapEnabled",
        "FourFingerTapEnabled",
        "ZoomStatus",
        "PanEnabled",
        "TwoFingerTapEnabled"
    };
    public TouchpadPreferenceSession(IPreferenceStore store, string journal) { _store = store; _journal = Path.GetFullPath(journal); }

    public bool Apply(out string error) => Apply(DefaultThreeFourNames, out error);

    public bool Apply(IReadOnlyList<string> keys, out string error)
    {
        lock (Gate) return ApplyCore(keys, out error);
    }

    private bool ApplyCore(IReadOnlyList<string> keys, out string error)
    {
        error = "";
        var cleanKeys = keys == null
            ? Array.Empty<string>()
            : keys.Where(k => !string.IsNullOrEmpty(k)).Distinct(StringComparer.Ordinal).ToArray();
        if (cleanKeys.Length == 0) return RestoreCore(out error);
        foreach (string name in cleanKeys)
        {
            if (!AllowedNames.Contains(name))
            {
                error = "İzin verilmeyen touchpad tercihi: " + name;
                return false;
            }
        }
        if (File.Exists(_journal) && !RestoreCore(out error)) return false;
        string? temp = null;
        bool journalWritten = false;
        try
        {
            if (Directory.Exists(_journal)) throw new InvalidDataException("Tercih kurtarma kaydı yolunda bir klasör var.");
            var entries = new Dictionary<string, PreferenceJournalEntry>();
            foreach (string name in cleanKeys) entries[name] = new PreferenceJournalEntry { Previous = _store.Read(name), Applied = 0 };
            Directory.CreateDirectory(Path.GetDirectoryName(_journal)!);
            temp = _journal + "." + Guid.NewGuid().ToString("N") + ".tmp";
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(entries);
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(true);
            }
            File.Move(temp, _journal);
            temp = null;
            journalWritten = true;
            foreach (string name in cleanKeys) _store.Write(name, 0);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            if (journalWritten && !RestoreCore(out string restoreError)) error += " | geri alma: " + restoreError;
            return false;
        }
        finally
        {
            if (temp != null)
            {
                try { if (File.Exists(temp)) File.Delete(temp); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    public bool Restore(out string error)
    {
        lock (Gate) return RestoreCore(out error);
    }

    private bool RestoreCore(out string error)
    {
        error = "";
        if (Directory.Exists(_journal)) { error = "Tercih kurtarma kaydı yolunda bir klasör var; korunuyor."; return false; }
        if (!File.Exists(_journal)) return true;
        try
        {
            var entries = JsonSerializer.Deserialize<Dictionary<string, PreferenceJournalEntry>>(File.ReadAllText(_journal));
            if (entries == null || entries.Count < 1 || entries.Count > AllowedNames.Count)
                throw new InvalidDataException("Tercih kurtarma kaydı geçersiz; korunuyor.");
            foreach (var pair in entries)
            {
                if (!AllowedNames.Contains(pair.Key) || pair.Value == null || pair.Value.Applied != 0)
                    throw new InvalidDataException("Tercih kurtarma kaydı beklenen alanları içermiyor.");
            }
            foreach (var pair in entries)
            {
                var entry = pair.Value;
                // A value changed independently after activation belongs to the user, not this session.
                if (_store.Read(pair.Key) != entry.Applied) continue;
                if (entry.Previous.HasValue) _store.Write(pair.Key, entry.Previous.Value);
                else _store.Delete(pair.Key);
            }
            File.Delete(_journal);
            return true;
        }
        catch (Exception ex) { error = ex.Message; return false; }
    }
}

internal sealed class RegistryPreferenceStore : IPreferenceStore
{
    private const string KeyPath = @"Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad";
    public int? Read(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(KeyPath, false);
        object? value = key?.GetValue(name);
        if (value == null) return null;
        if (value is int number) return number;
        throw new InvalidDataException(name + " beklenen DWORD türünde değil.");
    }
    public void Write(string name, int value)
    {
        using var key = Registry.CurrentUser.CreateSubKey(KeyPath, true);
        key.SetValue(name, value, RegistryValueKind.DWord);
    }
    public void Delete(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(KeyPath, true);
        key?.DeleteValue(name, false);
    }
}

public static class TouchpadAyarlari
{
    public static string SonHata { get; private set; } = "";
    private static TouchpadPreferenceSession Session => new(new RegistryPreferenceStore(), AyarlarYoneticisi.DosyaYolu + ".touchpad-session.json");
    public static IReadOnlyList<string> BuildKeysForSettings(JsonVeriModeli settings)
    {
        var list = new List<string>(7);
        if (settings.bloke_jestleri)
            list.AddRange(TouchpadPreferenceSession.DefaultThreeFourNames);
        if (settings.iki_parmak_yakinlastirma_engelle)
            list.Add("ZoomStatus");
        if (settings.iki_parmak_kaydirma_engelle)
            list.Add("PanEnabled");
        if (settings.iki_parmak_tik_engelle || !HybridSurfacePolicy.IsHybrid(settings))
            list.Add("TwoFingerTapEnabled");
        return list;
    }

    public static bool Kurtar() => Uygula(Array.Empty<string>());
    public static bool Uygula(bool blokeEt) => Uygula(blokeEt ? TouchpadPreferenceSession.DefaultThreeFourNames : Array.Empty<string>());
    public static bool Uygula(IReadOnlyList<string> keys)
    {
        bool hadJournal = File.Exists(AyarlarYoneticisi.DosyaYolu + ".touchpad-session.json");
        var cleanKeys = keys ?? Array.Empty<string>();
        bool success = cleanKeys.Count > 0 ? Session.Apply(cleanKeys, out string error) : Session.Restore(out error);
        SonHata = error;
        if (success && (cleanKeys.Count > 0 || hadJournal)) Broadcast();
        return success;
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint message, IntPtr wparam, IntPtr lparam, uint flags, uint timeout, out IntPtr result);
    private static void Broadcast()
    {
        IntPtr parameter = Marshal.StringToHGlobalUni("PrecisionTouchPad");
        try { SendMessageTimeout((IntPtr)0xffff, 0x001A, IntPtr.Zero, parameter, 2, 100, out _); }
        finally { Marshal.FreeHGlobal(parameter); }
    }
}
