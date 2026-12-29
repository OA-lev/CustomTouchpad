using System;
using System.Collections.Generic;

namespace CustomTouchpad;

public enum WindowsEditorPhase { Empty, Editing, Unsaved, Selecting, Inspecting, Running, AwaitingTrial, Error, AwaitingRecovery }

// Presentation only: no provider, persistence, input or WinForms dependencies.
public sealed class WindowsEditorState
{
    public event Action? Changed;
    public WindowsEditorPhase Phase { get; private set; }
    public bool Selecting { get; private set; }
    public bool Dirty { get; private set; }
    public int Count { get; private set; }
    public int Step { get; private set; }
    public int Total { get; private set; }
    public string LastAdded { get; private set; } = "";
    public string Reason { get; private set; } = "";
    public string Mode { get; private set; } = "Tanı";
    public string Message { get; private set; } = "AltGr ile öğe seç → adımı düzenle → makroyu kaydet.";
    private readonly Queue<string> _history = new();
    public IReadOnlyList<string> History => _history.ToArray();
    public string Action => Selecting ? "Seçimi bitir" : Phase == WindowsEditorPhase.Running ? "Durdur" : Dirty ? "Kaydet" : "";
    public string Text => Phase switch {
        WindowsEditorPhase.Inspecting => "İnceleniyor / bulunuyor" + (Selecting ? " · seçim açık" : ""),
        WindowsEditorPhase.Running => $"Çalışıyor · {Step}/{Total} adım",
        WindowsEditorPhase.AwaitingTrial => "Deneme sonucu bekleniyor",
        WindowsEditorPhase.Error => "Hata" + (Step > 0 ? $" · {Step}. adım" : "") + ": " + Reason,
        WindowsEditorPhase.AwaitingRecovery => "Kurtarma bekleniyor · " + Reason,
        _ when Selecting => $"Seçim açık · {Count} adım" + (LastAdded.Length > 0 ? " · son: " + LastAdded : ""),
        WindowsEditorPhase.Empty => "Boş · öğe seçerek başlayın",
        _ when Dirty => "Kaydedilmemiş değişiklik",
        _ => "Düzenleniyor"
    };
    public void SetMode(string mode) { Mode = mode; Notify(); }
    public void Sync(int count, bool dirty, bool selecting, string lastAdded)
    {
        if (count > Count) LastAdded = lastAdded;
        if (count == 0) LastAdded = "";
        Count = count; Dirty = dirty; Selecting = selecting;
        if (Phase is WindowsEditorPhase.Empty or WindowsEditorPhase.Editing or WindowsEditorPhase.Unsaved or WindowsEditorPhase.Selecting)
            Idle();
        Notify();
    }
    private void Idle() { Phase = Selecting ? WindowsEditorPhase.Selecting : Count == 0 && !Dirty ? WindowsEditorPhase.Empty : Dirty ? WindowsEditorPhase.Unsaved : WindowsEditorPhase.Editing; }
    public void Begin(WindowsEditorPhase phase, int total = 0) { Phase = phase; Step = 0; Total = total; Reason = ""; Notify(); }
    public void Progress(int step, int total) { Phase = WindowsEditorPhase.Running; Step = step; Total = total; Notify(); }
    public void Finish() { Idle(); Notify(); }
    public void Fail(int step, string reason) { Step = step; Reason = reason; Phase = WindowsEditorPhase.Error; Notify(); }
    public void Recover(string reason) { Reason = reason; Phase = WindowsEditorPhase.AwaitingRecovery; Notify(); }
    public void Report(string message) {
        Message = message;
        if (message.Length > 0 && (_history.Count == 0 || System.Linq.Enumerable.Last(_history) != message)) {
            if (_history.Count == 5) _history.Dequeue();
            _history.Enqueue(message);
        }
        Notify();
    }
    private void Notify() => Changed?.Invoke();
}
