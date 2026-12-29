namespace CustomTouchpad;

// blok-5 B: ekransız testler. Gerçek ses aygıtı, mikrofon, hoparlör, SAPI ve ekran yok; yalnız sahte arayüzler.
internal static class MacroBlock5BVerification
{
    private sealed class FakeAudio : IAudioControl
    {
        internal bool Mic; internal bool IgnoreMicSet; internal bool FailMicRead;
        internal List<string> Devices = new() { "Hoparlörler (Realtek)", "Kulaklık (USB)", "Kulaklık (Bluetooth)" };
        internal string Default = "Hoparlörler (Realtek)"; internal bool FailSetOutput, FailList, IgnoreOutputSet;
        internal int Volume = 40; internal bool Mute; internal int Brightness = 70;
        internal readonly HashSet<string> BrokenRead = new(), BrokenWrite = new();
        internal readonly List<string> Writes = new();
        private static void Gate(HashSet<string> set, string key) { if (set.Contains(key)) throw new InvalidDataException(key + " erişilemez"); }
        public bool GetMicMute() { if (FailMicRead) throw new InvalidDataException("okunamadı"); Gate(BrokenRead, "mic"); return Mic; }
        public void SetMicMute(bool mute) { Gate(BrokenWrite, "mic"); Writes.Add("mic=" + mute); if (!IgnoreMicSet) Mic = mute; }
        public IReadOnlyList<string> OutputDevices() { if (FailList) throw new InvalidDataException("liste yok"); return Devices; }
        public string DefaultOutputDevice() => Default;
        public void SetDefaultOutput(string name) { if (FailSetOutput) throw new InvalidDataException("arayüz yok"); Writes.Add("out=" + name); if (!IgnoreOutputSet) Default = name; }
        public int GetSystemVolume() { Gate(BrokenRead, "vol"); return Volume; }
        public void SetSystemVolume(int percent) { Gate(BrokenWrite, "vol"); Writes.Add("vol=" + percent); Volume = percent; }
        public bool GetSystemMute() { Gate(BrokenRead, "mute"); return Mute; }
        public void SetSystemMute(bool mute) { Gate(BrokenWrite, "mute"); Writes.Add("mute=" + mute); Mute = mute; }
        public int GetExternalBrightness() { Gate(BrokenRead, "bright"); return Brightness; }
        public void SetExternalBrightness(int percent) { Gate(BrokenWrite, "bright"); Writes.Add("bright=" + percent); Brightness = percent; }
    }
    private sealed class FakeSpeaker : ISpeaker
    {
        internal readonly List<string> Spoken = new(); internal bool Block; internal bool Purged; internal string? LastVoice; internal int LastRate;
        internal volatile bool Started;
        public IReadOnlyList<string> Voices() => new[] { "Microsoft Tolga", "Microsoft David" };
        public string? TurkishVoice() => "Microsoft Tolga";
        public void Speak(string text, string? voice, int rate, CancellationToken token) {
            LastVoice = voice; LastRate = rate; Started = true;
            if (Block) { try { Task.Delay(Timeout.Infinite, token).GetAwaiter().GetResult(); } catch (OperationCanceledException) { Purged = true; throw; } }
            Spoken.Add(text);
        }
    }
    private sealed class FakeWindow : IOverlayWindow
    {
        internal readonly string Text; internal bool Open;
        internal FakeWindow(string text) => Text = text;
        public void Show() => Open = true; public void Close() => Open = false;
    }
    private sealed class Host : IMacroLocalHost, IMacroAudioHost, IMacroSpeechHost, IMacroOverlayHost, IMacroStateHost
    {
        internal readonly FakeAudio Fake = new(); internal readonly FakeSpeaker Voice = new(); internal readonly MacroStateService State = new();
        internal readonly List<(string Text, int Seconds, string Size, string Position)> Overlays = new();
        public IAudioControl Audio => Fake; public ISpeaker Speaker => Voice; public MacroStateService States => State;
        public void ShowOverlay(string text, int seconds, string size, string position) => Overlays.Add((text, seconds, size, position));
        public string? ClipboardText() => "";
        public void SetClipboard(string text) { }
        public Task<string?> Ask(string question, string initial, string[]? choices, CancellationToken token) => Task.FromResult<string?>("cevap");
        public void Notify(string title, string text) { }
        public void Open(string path, string args) => throw new InvalidOperationException("Test başlatmaz.");
        public string? ForegroundApp() => null;
    }
    private static void Check(bool ok, string why) { if (!ok) throw new InvalidOperationException(why); }
    private static AutomationStep Local(string id, params (string, string)[] args) => new(WindowsStepKind.SystemCommand, null, new SystemCommandCall(id, args.ToDictionary(x => x.Item1, x => x.Item2)).ToJson());
    private static AutomationActionResult Exec(AutomationStep step, Host host) => MacroLocalCommands.Execute(step, new MacroValues(() => ""), host, () => { }, () => { }, default).GetAwaiter().GetResult();
    private static bool Throws(Action action, string part) { try { action(); return false; } catch (InvalidDataException ex) { return ex.Message.Contains(part, StringComparison.Ordinal); } }

    internal static void RunCases(Action<string, Action> test) {
        test("block5b_mic_mute_three_modes_and_readback", () => {
            var h = new Host(); AutomationActionResult R(string state) => Exec(Local("audio.micMute", ("state", state)), h);
            var r = R("sessiz"); Check(r.Status == AutomationStatus.Verified && r.Sent && h.Fake.Mic, "mute: " + r.Message);
            r = R("açık"); Check(r.Status == AutomationStatus.Verified && !h.Fake.Mic, "unmute");
            R("değiştir"); Check(h.Fake.Mic, "toggle on"); R("değiştir"); Check(!h.Fake.Mic, "toggle off");
            h.Fake.Writes.Clear(); R("sessiz"); R("sessiz"); Check(h.Fake.Writes.SequenceEqual(new[] { "mic=True", "mic=True" }) && h.Fake.Mic, "idempotent set");
            Check(Exec(Local("audio.micMute"), h).Message.Contains("muted"), "default is sessiz");
            h.Fake.IgnoreMicSet = true; h.Fake.Mic = false; r = R("sessiz"); Check(r.Status == AutomationStatus.Uncertain && r.Sent, "readback mismatch: " + r.Status);
            h.Fake.IgnoreMicSet = false; h.Fake.FailMicRead = true; Check(Throws(() => R("değiştir"), "Could not read"), "toggle needs readable state");
            h.Fake.Writes.Clear(); Check(Throws(() => R("bozuk"), "allowed options"), "bad state"); Check(h.Fake.Writes.Count == 0, "nothing written");
            h.Fake.FailMicRead = false; h.Fake.BrokenWrite.Add("mic"); Check(Throws(() => R("sessiz"), "Could not change"), "write error");
        });
        test("block5b_set_output_device_exact_name_not_found_and_interface_failure", () => {
            var h = new Host(); AutomationActionResult R(string name) => Exec(Local("audio.setOutputDevice", ("deviceName", name)), h);
            var r = R("Kulaklık (USB)"); Check(r.Status == AutomationStatus.Verified && r.Sent && h.Fake.Default == "Kulaklık (USB)", "exact: " + r.Message);
            h.Fake.Writes.Clear(); Check(Throws(() => R("Kulaklık"), "not found"), "partial name must not match"); Check(Throws(() => R("kulaklık (usb)"), "not found"), "case differs");
            Check(h.Fake.Writes.Count == 0 && h.Fake.Default == "Kulaklık (USB)", "nothing written when not found");
            h.Fake.Devices.Add("Kulaklık (USB)"); Check(Throws(() => R("Kulaklık (USB)"), "Multiple"), "duplicate names");
            h.Fake.Devices.RemoveAt(h.Fake.Devices.Count - 1);
            h.Fake.FailSetOutput = true; var before = h.Fake.Default; Check(Throws(() => R("Hoparlörler (Realtek)"), "Could not change"), "interface error is only an error");
            Check(h.Fake.Default == before, "default unchanged"); h.Fake.FailSetOutput = false;
            h.Fake.FailList = true; Check(Throws(() => R("Hoparlörler (Realtek)"), "Could not list"), "list error"); h.Fake.FailList = false;
            h.Fake.IgnoreOutputSet = true; r = R("Hoparlörler (Realtek)"); Check(r.Status == AutomationStatus.Uncertain && r.Sent, "readback mismatch");
            Check(SystemCommandRegistry.Validate(new SystemCommandCall("audio.setOutputDevice", new())) != null, "device name required");
        });
        test("block5b_speech_say_fake_speaker_default_turkish_voice_rate_and_validation", () => {
            var h = new Host(); var r = Exec(Local("speech.say", ("text", "Merhaba")), h);
            Check(r.Status == AutomationStatus.Verified && h.Voice.Spoken.SequenceEqual(new[] { "Merhaba" }) && h.Voice.LastVoice == "Microsoft Tolga" && h.Voice.LastRate == 0, "default voice: " + h.Voice.LastVoice);
            Exec(Local("speech.say", ("text", "Hello"), ("voice", "Microsoft David"), ("rate", "-3")), h); Check(h.Voice.LastVoice == "Microsoft David" && h.Voice.LastRate == -3, "chosen voice/rate");
            Check(Throws(() => Exec(Local("speech.say", ("text", "x"), ("voice", "Yok")), h), "not found"), "unknown voice");
            Check(Throws(() => Exec(Local("speech.say", ("text", "x"), ("rate", "6")), h), "rate"), "rate range");
            Check(Throws(() => Exec(Local("speech.say", ("text", "   ")), h), "empty"), "blank text");
            Check(Throws(() => Exec(Local("speech.say", ("text", new string('a', 5001))), h), "too long"), "long text");
        });
        test("block5b_speech_say_cancellation_silences_the_speaker", () => {
            var h = new Host(); h.Voice.Block = true; using var cts = new CancellationTokenSource();
            var task = MacroLocalCommands.Execute(Local("speech.say", ("text", "uzun bir metin")), new MacroValues(() => ""), h, () => { }, () => { }, cts.Token);
            for (int i = 0; i < 100 && !h.Voice.Started; i++) Thread.Sleep(20);
            Check(h.Voice.Started && !task.IsCompleted, "waits while speaking"); cts.Cancel();
            bool cancelled = false; try { task.GetAwaiter().GetResult(); } catch (OperationCanceledException) { cancelled = true; }
            Check(cancelled && h.Voice.Purged, "cancel must purge and propagate");
        });
        test("block5b_state_save_restore_field_by_field_and_unreadable_skipped", () => {
            var h = new Host(); var save = Exec(Local("state.save"), h); Check(save.Message.Contains("4 field(s)"), save.Message);
            h.Fake.Volume = 90; h.Fake.Mute = true; h.Fake.Mic = true; h.Fake.Brightness = 10; h.Fake.Writes.Clear();
            var restore = Exec(Local("state.restore"), h);
            Check(h.Fake.Volume == 40 && !h.Fake.Mute && !h.Fake.Mic && h.Fake.Brightness == 70 && restore.Message.Contains("4 field(s)") && restore.Sent, restore.Message);
            Check(h.Fake.Writes.Count == 4, "each field written separately");
            h.Fake.BrokenRead.Add("bright"); h.Fake.Mic = true; Exec(Local("state.save", ("name", "toplantı")), h); h.Fake.BrokenRead.Clear();
            h.Fake.Volume = 5; h.Fake.Mic = false; h.Fake.Brightness = 30; h.Fake.Writes.Clear();
            var partial = Exec(Local("state.restore", ("name", "Toplantı")), h);
            Check(h.Fake.Mic && h.Fake.Volume == 40 && h.Fake.Brightness == 30 && partial.Message.Contains("skipped: brightness") && partial.Message.Contains("3 field(s)"), "unreadable field skipped and counted: " + partial.Message);
            h.Fake.BrokenWrite.Add("mute"); h.Fake.Volume = 1; var failedWrite = Exec(Local("state.restore", ("name", "toplantı")), h);
            Check(h.Fake.Volume == 40 && failedWrite.Message.Contains("skipped") && failedWrite.Message.Contains("mute") && failedWrite.Message.Contains("2 field(s)"), "unwritable field skipped: " + failedWrite.Message);
        });
        test("block5b_state_errors_missing_name_shared_store_and_nothing_readable", () => {
            var h = new Host(); Check(Throws(() => Exec(Local("state.restore", ("name", "yok")), h), "No saved"), "restore before save");
            h.Fake.BrokenRead.UnionWith(new[] { "vol", "mute", "mic", "bright" }); Check(Throws(() => Exec(Local("state.save"), h), "Could not read"), "nothing readable"); Check(!h.State.Has("önceki"), "nothing stored");
            h.Fake.BrokenRead.Clear(); Exec(Local("state.save", ("name", "  ")), h); Check(h.State.Has("önceki"), "blank name means önceki");
            var other = new Host { }; var shared = h.State; Check(shared.Restore("önceki", other.Fake).Restored == 4, "store is shared between macros through the service");
            Check(SystemCommandRegistry.Validate(new SystemCommandCall("state.save", new() { ["name"] = new string('x', 65) })) != null, "long name");
            h.Fake.BrokenWrite.UnionWith(new[] { "vol", "mute", "mic", "bright" }); Check(Throws(() => Exec(Local("state.restore"), h), "Could not restore any"), "nothing restorable");
        });
        test("block5b_overlay_command_defaults_validation_and_host_call", () => {
            var h = new Host(); var r = Exec(Local("overlay.show", ("text", "Mikrofon kapalı")), h);
            Check(r.Status == AutomationStatus.Verified && r.Sent && h.Overlays.Single() == ("Mikrofon kapalı", 3, "büyük", "orta"), "defaults");
            Exec(Local("overlay.show", ("text", "x"), ("seconds", "30"), ("size", "çok büyük"), ("position", "alt")), h); Check(h.Overlays.Last() == ("x", 30, "çok büyük", "alt"), "explicit");
            foreach (var bad in new[] { new[] { ("seconds", "0") }, new[] { ("seconds", "31") }, new[] { ("size", "dev") }, new[] { ("position", "sağ") } })
                Check(SystemCommandRegistry.Validate(new SystemCommandCall("overlay.show", new[] { ("text", "x") }.Concat(bad).ToDictionary(p => p.Item1, p => p.Item2))) != null, "accepted " + bad[0]);
            Check(SystemCommandRegistry.Validate(new SystemCommandCall("overlay.show", new() { ["text"] = new string('a', 201) })) != null, "long text");
            Check(SystemCommandRegistry.Validate(new SystemCommandCall("overlay.show", new())) != null, "text required");
        });
        test("block5b_overlay_window_styles_without_showing", () => {
            using var form = new MacroOverlayForm("Mikrofon kapalı", 3, "büyük", "orta", new System.Drawing.Rectangle(0, 0, 1920, 1080));
            int style = form.ExtendedStyles; const int need = MacroOverlayForm.NoActivate | MacroOverlayForm.Transparent | MacroOverlayForm.ToolWindow | MacroOverlayForm.TopMostStyle;
            Check((style & need) == need, $"ex-style 0x{style:X}"); Check(!form.IsHandleCreated && !form.Visible, "must not be shown or created");
            Check(!form.ShowInTaskbar && form.TopMost && form.Opacity < 1, "non-taskbar, topmost, translucent");
            var area = new System.Drawing.Rectangle(100, 50, 1600, 900);
            using var top = new MacroOverlayForm("a", 3, "büyük", "üst", area); using var mid = new MacroOverlayForm("a", 3, "büyük", "orta", area); using var bottom = new MacroOverlayForm("a", 3, "çok büyük", "alt", area);
            Check(top.Top < mid.Top && mid.Top < bottom.Top, "positions: " + top.Top + "/" + mid.Top + "/" + bottom.Top);
            Check(area.Contains(top.Bounds) && area.Contains(bottom.Bounds), "inside work area"); Check(bottom.Height > mid.Height, "very large is bigger");
            Check(Math.Abs(mid.Left + mid.Width / 2 - (area.Left + area.Width / 2)) <= 1, "centred horizontally");
            using var huge = new MacroOverlayForm(new string('W', 200), 3, "çok büyük", "orta", area); Check(area.Contains(huge.Bounds), "long text stays inside the work area");
        });
        test("block5b_overlay_manager_keeps_at_most_one_window", () => {
            var made = new List<FakeWindow>(); var manager = new MacroOverlayManager((t, s, z, p) => { var w = new FakeWindow(t); made.Add(w); return w; });
            manager.Present("bir", 3, "büyük", "orta"); Check(made.Count(w => w.Open) == 1 && manager.Current == made[0], "first");
            manager.Present("iki", 3, "büyük", "orta"); Check(made.Count == 2 && !made[0].Open && made[1].Open && made.Count(w => w.Open) == 1, "new replaces old");
            manager.Closed(made[0]); Check(manager.Current == made[1], "late close of old window keeps the new one"); manager.Closed(made[1]); made[1].Open = false; Check(manager.Current == null, "closed");
            manager.Present("üç", 3, "büyük", "orta"); Check(made.Count(w => w.Open) == 1, "reopens");
        });
        test("block5b_registry_repeat_rules_and_no_background_work_in_local_commands", () => {
            foreach (string id in new[] { "audio.micMute", "audio.setOutputDevice", "speech.say", "state.save", "state.restore", "overlay.show" }) Check(SystemCommandRegistry.Find(id) != null && MacroLocalCommands.IsLocal(id), "registered " + id);
            Check(StepRepetition.Error(WindowsStepKind.SystemCommand, WindowsRepeatable.No, 3, Local("audio.micMute", ("state", "sessiz")).Text) == null, "set mic repeatable");
            Check(StepRepetition.Error(WindowsStepKind.SystemCommand, WindowsRepeatable.No, 3, Local("audio.micMute", ("state", "değiştir")).Text) != null, "toggle mic not repeatable");
            Check(StepRepetition.Error(WindowsStepKind.SystemCommand, WindowsRepeatable.No, 2, Local("speech.say", ("text", "a")).Text) != null, "speech not repeatable");
            Check(StepRepetition.Error(WindowsStepKind.SystemCommand, WindowsRepeatable.No, 2, Local("state.save").Text) != null, "state not repeatable");
        });
        test("block5b_device_commands_refuse_hosts_without_support", () => {
            var bare = new BareHost(); Check(Throws(() => MacroLocalCommands.Execute(Local("audio.micMute"), new MacroValues(() => ""), bare, () => { }, () => { }, default).GetAwaiter().GetResult(), "does not support"), "no audio host");
            Check(Throws(() => MacroLocalCommands.Execute(Local("overlay.show", ("text", "x")), new MacroValues(() => ""), bare, () => { }, () => { }, default).GetAwaiter().GetResult(), "does not support"), "no overlay host");
        });
    }
    private sealed class BareHost : IMacroLocalHost
    {
        public string? ClipboardText() => ""; public void SetClipboard(string text) { }
        public Task<string?> Ask(string question, string initial, string[]? choices, CancellationToken token) => Task.FromResult<string?>("");
        public void Notify(string title, string text) { } public void Open(string path, string args) { } public string? ForegroundApp() => null;
    }
}
