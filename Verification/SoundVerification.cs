using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace CustomTouchpad;

// --sound-self-test: yalnız sahte ses arka ucu; gerçek aygıta çalmaz, mikrofonu açmaz, pencere açmaz,
// gerçek ayar dosyasına / AppData'ya dokunmaz (geçici klasör).
internal static class SoundVerification
{
    private static int _failures;
    private static int _total;

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Case(string name, Action test)
    {
        _total++;
        try
        {
            test();
            Console.WriteLine("PASS " + name);
        }
        catch (Exception ex)
        {
            _failures++;
            Console.WriteLine("FAIL " + name + ": " + ex.Message);
        }
    }

    private sealed class Sandbox : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "ses-self-test-" + Guid.NewGuid().ToString("N"));
        public string Sources => Path.Combine(Root, "kaynak");
        public string Catalog => Path.Combine(Root, "profil", "ayarlar.json.sounds.json");
        public string SoundsDir => Path.Combine(Root, "profil", "sesler");

        public Sandbox() { Directory.CreateDirectory(Sources); }

        public SoundLibrary Library() => new(Catalog, SoundsDir);

        public string Source(string fileName, int bytes = 64)
        {
            string path = Path.Combine(Sources, fileName);
            File.WriteAllBytes(path, Enumerable.Range(0, bytes).Select(i => (byte)i).ToArray());
            return path;
        }

        public void Dispose()
        {
            try { Directory.Delete(Root, true); } catch (Exception) { }
        }
    }

    private sealed class Rig
    {
        public readonly List<FakeSoundOutput> Monitors = new();
        public readonly List<FakeSoundOutput> Broadcasts = new();
        public List<SoundDevice> Devices = new()
        {
            new("dev-speaker", "Hoparlör (Senary Audio)"),
            new("dev-cable16", "CABLE In 16 Ch (VB-Audio Virtual Cable)"),
            new("dev-cable", "Hoparlör (VB-Audio Virtual Cable)")
        };
        public string? MonitorInitError;
        public string? BroadcastWarning;
        public SoundBoard Board = null!;
        public SoundLibrary Library = null!;

        public static Rig Create(SoundLibrary library)
        {
            var rig = new Rig { Library = library };
            rig.Board = new SoundBoard(() => rig.Library, broadcast =>
            {
                var output = new FakeSoundOutput(broadcast ? null : rig.MonitorInitError) { Warning = broadcast ? rig.BroadcastWarning : null };
                (broadcast ? rig.Broadcasts : rig.Monitors).Add(output);
                return output;
            }, () => Task.FromResult<IReadOnlyList<SoundDevice>>(rig.Devices));
            return rig;
        }

        public FakeSoundOutput Monitor => Monitors.Last();
    }

    private static AutomationActionResult Play(SoundBoard board, string id, bool monitorOnly = false)
        => board.PlayAsync(id, monitorOnly).GetAwaiter().GetResult();

    private static AutomationMacroDefinition SystemMacro(params AutomationStep[] steps) => new()
    {
        Id = "s-store",
        Name = "Ses",
        ExecutionPolicy = ExecutionPolicy.ForegroundForbidden,
        Target = new AutomationTarget(AutomationTechnology.System),
        Steps = steps.ToList()
    };

    private static AutomationStep Command(string id, string? sound = null)
        => new(WindowsStepKind.SystemCommand, null, new SystemCommandCall(id, sound == null ? new() : new() { ["sound"] = sound }).ToJson());

    private static AutomationStep Delay(int ms) => new(WindowsStepKind.Delay, null, ms.ToString(System.Globalization.CultureInfo.InvariantCulture));

    public static int Run()
    {
        _failures = 0;
        _total = 0;

        Case("library_add_copies_file_and_persists_without_source_path", () =>
        {
            using var box = new Sandbox();
            var library = box.Library();
            string source = box.Source("Alkış.wav");
            var result = library.Add(source);
            Check(result.Error == null && result.Item != null, "Ekleme başarısız: " + result.Error);
            var item = result.Item!;
            Check(item.Name == "Alkış", "Ad dosya adından gelmeli: " + item.Name);
            Check(item.FileName == item.Id + ".wav", "Kopya adı kimlik + uzantı olmalı.");
            Check(File.Exists(Path.Combine(box.SoundsDir, item.FileName)), "Dosya sesler klasörüne kopyalanmalı.");
            Check(File.Exists(source), "Özgün dosya yerinde kalmalı.");
            string catalog = File.ReadAllText(box.Catalog, Encoding.UTF8);
            Check(!catalog.Contains("kaynak", StringComparison.OrdinalIgnoreCase) && !catalog.Contains(box.Root, StringComparison.OrdinalIgnoreCase), "Katalog özgün yolu saklamamalı.");
            Check(!Directory.GetFiles(Path.GetDirectoryName(box.Catalog)!, "*.tmp").Any(), "Geçici katalog dosyası kalmamalı.");
            var reloaded = box.Library();
            Check(reloaded.Error == null && reloaded.Items.Count == 1 && reloaded.Items[0].Name == "Alkış" && reloaded.Items[0].Mode == SoundRepeatMode.Restart
                && Math.Abs(reloaded.Items[0].Gain - 1.0) < 1e-9, "Katalog yeniden okunamadı.");
        });

        Case("library_same_name_gets_numbered_suffix", () =>
        {
            using var box = new Sandbox();
            var library = box.Library();
            string source = box.Source("bom.mp3");
            var a = library.Add(source).Item; var b = library.Add(source).Item; var c = library.Add(box.Source("BOM.flac")).Item;
            Check(a?.Name == "bom" && b?.Name == "bom (2)" && c?.Name == "BOM (3)", $"Adlar beklenmiyor: {a?.Name}, {b?.Name}, {c?.Name}");
            Check(library.FindByName("Bom (2)")?.Id == b!.Id, "Ad araması büyük/küçük harf duyarsız olmalı.");
        });

        Case("library_rejects_bad_extension_oversize_and_limit", () =>
        {
            using var box = new Sandbox();
            var library = box.Library();
            var ogg = library.Add(box.Source("ses.ogg"));
            Check(ogg.Item == null && ogg.Error != null && ogg.Error.Contains("unsupported format"), "ogg reddedilmeli.");
            string big = Path.Combine(box.Sources, "büyük.wav");
            using (var fs = new FileStream(big, FileMode.Create)) fs.SetLength(SoundLibrary.MaxFileBytes + 1);
            var tooBig = library.Add(big);
            Check(tooBig.Item == null && tooBig.Error != null && tooBig.Error.Contains("25 MB"), "25 MB üstü reddedilmeli.");
            Check(!tooBig.Error!.Contains(box.Root, StringComparison.OrdinalIgnoreCase), "Hata metni dosya yolunu içermemeli.");
            Check(library.Items.Count == 0 && (!Directory.Exists(box.SoundsDir) || Directory.GetFiles(box.SoundsDir).Length == 0), "Reddedilen dosya kopyalanmamalı.");
            string small = box.Source("k.wav", 8);
            for (int i = 0; i < SoundLibrary.MaxSounds; i++) Check(library.Add(small).Item != null, "Sınır altında ekleme başarısız: " + i);
            var over = library.Add(small);
            Check(over.Item == null && over.Error != null && over.Error.Contains("200"), "201. ses reddedilmeli.");
            Check(library.Items.Count == SoundLibrary.MaxSounds && Directory.GetFiles(box.SoundsDir).Length == SoundLibrary.MaxSounds, "Sınırda dosya sayısı tutmuyor.");
        });

        Case("library_delete_removes_entry_and_copied_file", () =>
        {
            using var box = new Sandbox();
            var library = box.Library();
            var a = library.Add(box.Source("a.wav")).Item!; var b = library.Add(box.Source("b.wav")).Item!;
            string copied = library.FilePath(a);
            string? error = library.Remove(a.Id, out string? warning);
            Check(error == null && warning == null, "Silme başarısız: " + (error ?? warning));
            Check(!File.Exists(copied), "Kopyalanan dosya silinmeli.");
            Check(library.Items.Count == 1 && library.Items[0].Id == b.Id, "Katalogdan yalnız silinen çıkmalı.");
            Check(box.Library().Items.Select(i => i.Id).SequenceEqual(new[] { b.Id }), "Silme kalıcı olmalı.");
            Check(library.Remove("yok", out _) == "Sound not found.", "Bilinmeyen kimlik hatası beklenir.");
        });

        Case("library_corrupt_catalog_is_not_overwritten", () =>
        {
            using var box = new Sandbox();
            Directory.CreateDirectory(Path.GetDirectoryName(box.Catalog)!);
            byte[] corrupt = Encoding.UTF8.GetBytes("{ \"sesler\": [ bozuk");
            File.WriteAllBytes(box.Catalog, corrupt);
            var library = box.Library();
            Check(library.Error != null && library.Items.Count == 0, "Bozuk katalog Error vermeli.");
            var add = library.Add(box.Source("a.wav"));
            Check(add.Item == null && add.Error == library.Error, "Bozuk katalogda ekleme reddedilmeli.");
            Check(File.ReadAllBytes(box.Catalog).SequenceEqual(corrupt), "Bozuk katalogun üzerine yazılmamalı.");
            Check(!Directory.Exists(box.SoundsDir) || Directory.GetFiles(box.SoundsDir).Length == 0, "Bozuk katalogda dosya kopyalanmamalı.");
        });

        Case("board_restart_mode_fades_previous_and_restarts", () =>
        {
            using var box = new Sandbox();
            var rig = Rig.Create(box.Library());
            var item = rig.Library.Add(box.Source("a.wav")).Item!;
            var r1 = Play(rig.Board, item.Id);
            Check(r1.Status == AutomationStatus.Dispatched && r1.Sent && r1.Message == "Played: a", "İlk çalma: " + r1.Message);
            var first = rig.Monitor.Voices.Single();
            Play(rig.Board, item.Id);
            Check(rig.Monitor.Voices.Count == 2, "Yeniden başlatma yeni ses açmalı.");
            Check(!first.Playing && first.StopCalls == 1 && Math.Abs(first.LastFadeMs - SoundBoard.FadeMs) < 1e-9, "Önceki ses 10 ms fade ile durmalı.");
            Check(rig.Board.ActiveCount == 1, "Restart sonrası tek ses çalmalı.");
            Check(rig.Monitors.Count == 1 && rig.Monitor.InitializedDevice == null, "Monitor tek kez, varsayılan aygıtla açılmalı.");
        });

        Case("board_overlap_mode_caps_at_16_voices", () =>
        {
            using var box = new Sandbox();
            var rig = Rig.Create(box.Library());
            var item = rig.Library.Add(box.Source("a.wav")).Item!;
            Check(rig.Library.Update(item with { Mode = SoundRepeatMode.Overlap, Gain = 0.5 }) == null, "Mod güncellenemedi.");
            for (int i = 0; i < SoundBoard.MaxVoices; i++) Play(rig.Board, item.Id);
            Check(rig.Board.ActiveCount == 16 && rig.Monitor.Voices.All(v => v.Playing), "16 ses üst üste çalmalı.");
            Check(rig.Monitor.Voices.All(v => Math.Abs(v.Gain - 0.5) < 1e-9), "Düzey çıkışa iletilmeli.");
            Play(rig.Board, item.Id);
            Check(rig.Monitor.Voices.Count == 17 && rig.Board.ActiveCount == 16, "Sınır aşılınca toplam 16 kalmalı.");
            Check(!rig.Monitor.Voices[0].Playing && rig.Monitor.Voices.Skip(1).All(v => v.Playing), "En eski ses durdurulmalı.");
        });

        Case("board_toggle_mode_stops_then_plays", () =>
        {
            using var box = new Sandbox();
            var rig = Rig.Create(box.Library());
            var item = rig.Library.Add(box.Source("döngü.wav")).Item!;
            rig.Library.Update(item with { Mode = SoundRepeatMode.Toggle, Loop = true });
            Play(rig.Board, item.Id);
            Check(rig.Monitor.Voices.Single().Loop && rig.Board.IsPlaying(item.Id), "Döngülü ses çalmalı.");
            var stop = Play(rig.Board, item.Id);
            Check(stop.Status == AutomationStatus.Dispatched && stop.Message.Contains("Stopped") && !rig.Board.IsPlaying(item.Id), "İkinci basış durdurmalı.");
            Check(rig.Monitor.Voices.Count == 1, "Durdururken yeni ses açılmamalı.");
            Play(rig.Board, item.Id);
            Check(rig.Monitor.Voices.Count == 2 && rig.Board.IsPlaying(item.Id), "Üçüncü basış yeniden çalmalı.");
        });

        Case("board_finished_voice_is_pruned", () =>
        {
            using var box = new Sandbox();
            var rig = Rig.Create(box.Library());
            var item = rig.Library.Add(box.Source("a.wav")).Item!;
            Play(rig.Board, item.Id);
            rig.Monitor.Voices[0].Complete();
            Check(rig.Board.ActiveCount == 0 && !rig.Board.IsPlaying(item.Id), "Biten ses listeden düşmeli.");
        });

        Case("board_stop_all_and_stop_one", () =>
        {
            using var box = new Sandbox();
            var rig = Rig.Create(box.Library());
            var a = rig.Library.Add(box.Source("a.wav")).Item!; var b = rig.Library.Add(box.Source("b.wav")).Item!;
            Play(rig.Board, a.Id); Play(rig.Board, b.Id);
            var one = rig.Board.Stop(a.Id);
            Check(one.Message == "Stopped: a" && !rig.Board.IsPlaying(a.Id) && rig.Board.IsPlaying(b.Id), "Tek ses durdurma hatalı.");
            Play(rig.Board, a.Id);
            var all = rig.Board.StopAll();
            Check(all.Status == AutomationStatus.Dispatched && rig.Board.ActiveCount == 0, "StopAll bütün sesleri durdurmalı.");
            Check(rig.Monitor.Voices.All(v => !v.Playing) && rig.Monitor.StopAllCalls == 1, "Çıkışa da StopAll gitmeli.");
        });

        Case("board_broadcast_on_plays_both_outputs_off_only_monitor", () =>
        {
            using var box = new Sandbox();
            var rig = Rig.Create(box.Library());
            var item = rig.Library.Add(box.Source("a.wav")).Item!;
            rig.Board.ApplyAsync(new JsonVeriModeli { ses_yayin = true }).GetAwaiter().GetResult();
            Check(rig.Broadcasts.Count == 1 && rig.Broadcasts[0].InitializedDevice == "dev-cable", "Yayın 16 Ch olmayan VB-Cable aygıtında açılmalı.");
            Check(rig.Board.BroadcastStatus == SoundBoard.StatusOn && rig.Board.BroadcastActive, "Yayın durumu: " + rig.Board.BroadcastStatus);
            Play(rig.Board, item.Id);
            Check(rig.Monitor.Voices.Count == 1 && rig.Broadcasts[0].Voices.Count == 1, "Yayın açıkken iki çıkışta çalmalı.");
            Play(rig.Board, item.Id, monitorOnly: true);
            Check(rig.Monitor.Voices.Count == 2 && rig.Broadcasts[0].Voices.Count == 1, "Dene yalnız Monitor'da çalmalı.");
            Check(!rig.Broadcasts[0].Voices[0].Playing, "Restart yayındaki eski sesi de durdurmalı.");
            rig.Board.ApplyAsync(new JsonVeriModeli { ses_yayin = false }).GetAwaiter().GetResult();
            Check(rig.Broadcasts[0].Disposed && rig.Board.BroadcastStatus == SoundBoard.StatusOff && !rig.Board.BroadcastActive, "Yayın kapanınca grafik bırakılmalı.");
            Play(rig.Board, item.Id);
            Check(rig.Monitor.Voices.Count == 3 && rig.Broadcasts[0].Voices.Count == 1 && rig.Broadcasts.Count == 1, "Yayın kapalıyken yalnız Monitor çalmalı.");
        });

        Case("board_broadcast_without_cable_reports_missing", () =>
        {
            using var box = new Sandbox();
            var rig = Rig.Create(box.Library());
            rig.Devices = new() { new("dev-speaker", "Hoparlör (Senary Audio)") };
            var item = rig.Library.Add(box.Source("a.wav")).Item!;
            rig.Board.ApplyAsync(true).GetAwaiter().GetResult();
            Check(rig.Board.BroadcastStatus == SoundBoard.StatusMissing && rig.Broadcasts.Count == 0, "VB-Cable yokken yayın açılmamalı.");
            Play(rig.Board, item.Id);
            Check(rig.Monitor.Voices.Count == 1, "Yalnız Monitor çalmalı.");
        });

        Case("board_broadcast_device_enumeration_error_is_not_masked_as_missing", () =>
        {
            using var box = new Sandbox();
            var library = box.Library();
            using var board = new SoundBoard(
                () => library,
                _ => new FakeSoundOutput(null),
                () => Task.FromException<IReadOnlyList<SoundDevice>>(new InvalidOperationException("WinRT aygıt hatası")));
            board.ApplyAsync(true).GetAwaiter().GetResult();
            Check(board.BroadcastStatus != SoundBoard.StatusMissing, "Aygıt listeleme hatası VB-Cable yok gibi gösterilmemeli.");
            Check(board.BroadcastStatus.StartsWith("Broadcast failed to start:", StringComparison.Ordinal),
                "Aygıt listeleme hatası yayın başlatılamadı mesajı vermeli: " + board.BroadcastStatus);
        });

        Case("board_microphone_denied_keeps_broadcast_ready_with_warning", () =>
        {
            using var box = new Sandbox();
            var rig = Rig.Create(box.Library());
            rig.BroadcastWarning = SoundBoard.MicrophoneDenied;
            rig.Board.ApplyAsync(true).GetAwaiter().GetResult();
            Check(rig.Board.BroadcastActive && rig.Board.BroadcastStatus.StartsWith(SoundBoard.StatusOn) && rig.Board.BroadcastStatus.Contains("Microphone access denied"),
                "Mikrofon reddinde yayın hazır kalıp uyarı vermeli: " + rig.Board.BroadcastStatus);
            rig.Board.Dispose();
            Check(rig.Broadcasts[0].Disposed, "Kapanışta yayın grafiği bırakılmalı.");
        });

        Case("board_broadcast_mic_passthrough_flag_rebuilds_without_opening_mic_by_default", () =>
        {
            using var box = new Sandbox();
            var library = box.Library();
            var devices = new List<SoundDevice> { new("dev-cable", "Hoparlör (VB-Audio Virtual Cable)") };
            var created = new List<(bool IsBroadcast, bool WithMic, FakeSoundOutput Output)>();
            using var board = new SoundBoard(
                () => library,
                (isBroadcast, withMic) =>
                {
                    var output = new FakeSoundOutput(null);
                    created.Add((isBroadcast, withMic, output));
                    return output;
                },
                () => Task.FromResult<IReadOnlyList<SoundDevice>>(devices));

            board.ApplyAsync(new JsonVeriModeli { ses_yayin = true }).GetAwaiter().GetResult();
            Check(created.Count == 1 && created[0].IsBroadcast && !created[0].WithMic,
                "Varsayılan ses_yayin=true mikrofonu açmamalı.");
            Check(board.BroadcastStatus == SoundBoard.StatusOn && board.BroadcastActive,
                "Yayın durumu: " + board.BroadcastStatus);

            board.ApplyAsync(new JsonVeriModeli { ses_yayin = true, ses_yayin_mikrofon = true }).GetAwaiter().GetResult();
            Check(created.Count == 2 && created[0].Output.Disposed && created[1].IsBroadcast && created[1].WithMic,
                "ses_yayin_mikrofon=true eski yayını kapatıp mikrofonlu çıkışı açmalı.");

            board.ApplyAsync(new JsonVeriModeli { ses_yayin = true, ses_yayin_mikrofon = false }).GetAwaiter().GetResult();
            Check(created.Count == 3 && created[1].Output.Disposed && created[2].IsBroadcast && !created[2].WithMic,
                "ses_yayin_mikrofon=false mikrofonlu yayını kapatıp mikrofonsuz çıkışı açmalı.");
        });

        Case("board_monitor_failure_returns_turkish_error", () =>
        {
            using var box = new Sandbox();
            var rig = Rig.Create(box.Library());
            rig.MonitorInitError = "Ses grafiği oluşturulamadı (DeviceNotAvailable).";
            var item = rig.Library.Add(box.Source("a.wav")).Item!;
            var r = Play(rig.Board, item.Id);
            Check(r.Status == AutomationStatus.Failed && r.Message.Contains("not ready") && r.Message.Contains("DeviceNotAvailable"), "Hata: " + r.Message);
            Check(rig.Monitors.All(m => m.Disposed), "Başarısız çıkış bırakılmalı.");
            Check(Play(rig.Board, "yok").Message == "Sound not found.", "Bilinmeyen kimlik hatası beklenir.");
        });

        Case("find_cable_render_name_prefers_non_16ch", () =>
        {
            Check(SoundBoard.FindCableRenderName(new[] { "Hoparlör (VB-Audio Virtual Cable)", "CABLE In 16 Ch (VB-Audio Virtual Cable)", "Hoparlör (Senary Audio)" })
                == "Hoparlör (VB-Audio Virtual Cable)", "İlk (16 Ch olmayan) seçilmeli.");
            Check(SoundBoard.FindCableRenderName(new[] { "CABLE In 16 Ch (VB-Audio Virtual Cable)", "CABLE Input (VB-Audio Virtual Cable)" })
                == "CABLE Input (VB-Audio Virtual Cable)", "Sıra fark etmeksizin 16 Ch olmayan seçilmeli.");
            Check(SoundBoard.FindCableRenderName(new[] { "Hoparlör (Senary Audio)", "CABLE In 16 Ch (VB-Audio Virtual Cable)" })
                == "CABLE In 16 Ch (VB-Audio Virtual Cable)", "Yalnız 16 Ch varsa o seçilmeli.");
            Check(SoundBoard.FindCableRenderName(new[] { "Hoparlör (Senary Audio)", "Kulaklık (USB)" }) == null, "VB-Cable yoksa null.");
            Check(SoundBoard.FindCableRenderName(Array.Empty<string>()) == null, "Boş liste null.");
        });

        Case("is_sound_only_macro", () =>
        {
            Check(SoundEngine.IsSoundOnlyMacro(SystemMacro(Command("sound.play", "a"), Delay(100), Command("sound.stopAll"))), "sound.* + Delay izinli olmalı.");
            Check(!SoundEngine.IsSoundOnlyMacro(SystemMacro(Command("sound.play", "a"), Command("media.playPause"))), "Araya başka sistem komutu girince izin yok.");
            Check(!SoundEngine.IsSoundOnlyMacro(SystemMacro(Command("clipboard.clearAll"))), "Pano komutu ses değil.");
            Check(SoundEngine.IsSoundOnlyMacro(SystemMacro(Delay(100))), "Yalnız bekleme zararsızdır (izinli sayılır).");
            Check(!SoundEngine.IsSoundOnlyMacro(SystemMacro()), "Boş makro izinli olmamalı.");
            Check(!SoundEngine.IsSoundOnlyMacro(SystemMacro(new AutomationStep(WindowsStepKind.SystemCommand, null, "bozuk"))), "Bozuk JSON izinli olmamalı.");
            var windows = SystemMacro(Command("sound.play", "a"));
            windows.Target = new AutomationTarget(AutomationTechnology.Windows);
            Check(!SoundEngine.IsSoundOnlyMacro(windows), "Windows makrosu izinli olmamalı.");
        });

        Case("dispatcher_allow_gate_blocks_without_running", () =>
        {
            var trigger = TriggerRef.Gesture("g1");
            var context = new TriggerContext(1, 2, 3, @"C:\Apps\A.exe", "", IdentityReadState.Known, IdentityReadState.Absent);
            var doc = new ProfileDocument
            {
                MigrationComplete = true,
                Gestures = new() { new("g1", "V") },
                Bindings = new() { new BindingDefinition { TriggerRef = trigger, MacroId = "m1" } },
                Macros = new() { new("m1", ProfileMacroKind.System, "s-store", "Ses") }
            };
            var gestures = new HashSet<string> { "g1" };
            var sound = SystemMacro(Command("sound.play", "a"));
            var other = SystemMacro(Command("media.playPause"));
            int calls = 0;
            Task<AutomationRunResult> Run(AutomationMacroDefinition _) { calls++; return Task.FromResult(new AutomationRunResult(AutomationStatus.Verified, "ok", Array.Empty<AutomationStepResult>())); }
            var denied = ProfileDispatcher.DispatchAsync(doc, trigger, context, gestures, new[] { other }, Run, SoundEngine.IsSoundOnlyMacro).GetAwaiter().GetResult();
            Check(denied.Denied && denied.Run == null && calls == 0, "Ses dışı makro oyunda çalışmamalı: " + denied.Resolution.Message);
            var allowed = ProfileDispatcher.DispatchAsync(doc, trigger, context, gestures, new[] { sound }, Run, SoundEngine.IsSoundOnlyMacro).GetAwaiter().GetResult();
            Check(!allowed.Denied && allowed.Run?.Status == AutomationStatus.Verified && calls == 1, "Ses makrosu çalışmalı: " + allowed.Resolution.Message);
            var legacy = ProfileDispatcher.DispatchAsync(doc, trigger, context, gestures, new[] { other }, Run).GetAwaiter().GetResult();
            Check(!legacy.Denied && calls == 2, "allow verilmezse eski davranış sürmeli.");
        });

        Case("provider_catalog_uses_library_names_and_results", () =>
        {
            using var box = new Sandbox();
            var rig = Rig.Create(box.Library());
            var provider = new SoundCommandProvider(() => rig.Library, () => rig.Board);
            Check(provider.Commands.Select(c => c.Id).SequenceEqual(new[] { "sound.play", "sound.stop", "sound.stopAll" }), "Komut kimlikleri beklenmiyor.");
            Check(provider.Commands.All(c => c.Category == "Soundboard"), "Kategori 'Soundboard' olmalı.");
            Check(provider.Commands[0].Params.Single().Choices!.Count == 0, "Boş kütüphanede seçenek olmamalı.");
            rig.Library.Add(box.Source("Korna.wav")); rig.Library.Add(box.Source("Zil.mp3"));
            var param = provider.Commands[0].Params.Single();
            Check(param.Name == "sound" && param.Kind == "choice" && param.Required && param.Choices!.SequenceEqual(new[] { "Korna", "Zil" }), "Seçenekler güncel ses adları olmalı.");
            Check(provider.Commands[1].Params.Single().Choices!.SequenceEqual(new[] { "Korna", "Zil" }) && provider.Commands[2].Params.Count == 0, "stop/stopAll parametreleri hatalı.");
            var unknown = provider.ExecuteAsync(new SystemCommandCall("sound.play", new() { ["sound"] = "Yok" }), CancellationToken.None).GetAwaiter().GetResult();
            Check(unknown.Status == AutomationStatus.Failed && unknown.Message == "Sound not found.", "Bilinmeyen ad Failed olmalı.");
            var ok = provider.ExecuteAsync(new SystemCommandCall("sound.play", new() { ["sound"] = "korna" }), CancellationToken.None).GetAwaiter().GetResult();
            Check(ok.Status == AutomationStatus.Dispatched && ok.Sent && ok.Message == "Played: Korna", "Çalma sonucu: " + ok.Message);
            var stop = provider.ExecuteAsync(new SystemCommandCall("sound.stop", new() { ["sound"] = "Korna" }), CancellationToken.None).GetAwaiter().GetResult();
            Check(stop.Message == "Stopped: Korna", "Durdurma sonucu: " + stop.Message);
            var all = provider.ExecuteAsync(new SystemCommandCall("sound.stopAll", new()), CancellationToken.None).GetAwaiter().GetResult();
            Check(all.Status == AutomationStatus.Dispatched, "stopAll Dispatched olmalı.");
        });

        Case("library_update_rename_and_duplicate_check", () =>
        {
            using var box = new Sandbox();
            var lib = box.Library();
            var a = lib.Add(box.Source("Bir.wav")).Item!;
            var b = lib.Add(box.Source("Iki.wav")).Item!;

            string? errDup = lib.Update(a with { Name = "iki" }, out _);
            Check(errDup != null && errDup.Contains("already exists"), "Çakışan ad reddedilmeli: " + errDup);

            string? errOk = lib.Update(a with { Name = "Alarmsesi", Gain = 1.4, Mode = SoundRepeatMode.Toggle, Loop = true }, out string? oldName);
            Check(errOk == null && oldName == "Bir", "Yeniden adlandırma ve özellik güncelleme başarılı olmalı: " + errOk);

            var reloaded = box.Library().Items.Single(i => i.Id == a.Id);
            Check(reloaded.Name == "Alarmsesi" && Math.Abs(reloaded.Gain - 1.4) < 0.001 && reloaded.Mode == SoundRepeatMode.Toggle && reloaded.Loop,
                "Güncellenmiş ses özellikleri diske kaydedilmeli.");
            Check(b.Name == "Iki", "Diğer ses etkilenmemeli.");
        });

        Case("p1_16_sound_board_dispose_during_async_init_disposes_output_without_deadlock", () =>
        {
            using var box = new Sandbox();
            var library = box.Library();
            var item = library.Add(box.Source("async.wav")).Item!;
            var devices = new List<SoundDevice> { new("dev-cable", "Hoparlör (VB-Audio Virtual Cable)") };

            // 1) Broadcast init beklerken Dispose deadlock yaratmamalı ve oluşan çıkış bırakılmalı
            var bcastTcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var bcastOutputs = new List<FakeSoundOutput>();
            var bcastBoard = new SoundBoard(
                () => library,
                (_, _) =>
                {
                    var o = new FakeSoundOutput(null, _ => bcastTcs.Task);
                    bcastOutputs.Add(o);
                    return o;
                },
                () => Task.FromResult<IReadOnlyList<SoundDevice>>(devices));
            var applyTask = bcastBoard.ApplyAsync(true);
            Check(SpinWait.SpinUntil(() => bcastOutputs.Count == 1, 2000), "Broadcast çıkışı oluşturulmalı.");
            bcastBoard.Dispose();
            bcastTcs.SetResult(null);
            Check(applyTask.Wait(2000), "ApplyAsync Dispose sonrası tamamlanmalı.");
            Check(bcastOutputs[0].Disposed && !bcastBoard.BroadcastActive, "Dispose sırasında açılan broadcast çıkışı bırakılmalı.");

            // 2) InitializeAsync istisna fırlattığında çıkış bırakılmalı
            var errOutputs = new List<FakeSoundOutput>();
            using (var errBoard = new SoundBoard(
                () => library,
                (_, _) =>
                {
                    var o = new FakeSoundOutput(null, _ => Task.FromException<string?>(new InvalidOperationException("init boom")));
                    errOutputs.Add(o);
                    return o;
                },
                () => Task.FromResult<IReadOnlyList<SoundDevice>>(devices)))
            {
                errBoard.ApplyAsync(true).GetAwaiter().GetResult();
                Check(errOutputs.Count == 1 && errOutputs[0].Disposed && !errBoard.BroadcastActive,
                    "InitializeAsync hata yolunda çıkış bırakılmalı.");
            }

            // 3) Monitor init beklerken Dispose deadlock yaratmamalı, monitor bırakılmalı ve PlayAsync Failed dönmeli
            var monTcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var monOutputs = new List<FakeSoundOutput>();
            var monBoard = new SoundBoard(
                () => library,
                (_, _) =>
                {
                    var o = new FakeSoundOutput(null, _ => monTcs.Task);
                    monOutputs.Add(o);
                    return o;
                },
                () => Task.FromResult<IReadOnlyList<SoundDevice>>(devices));
            var playTask = monBoard.PlayAsync(item.Id);
            Check(SpinWait.SpinUntil(() => monOutputs.Count == 1, 2000), "Monitor çıkışı oluşturulmalı.");
            monBoard.Dispose();
            monTcs.SetResult(null);
            Check(playTask.Wait(2000), "PlayAsync Dispose sonrası tamamlanmalı.");
            Check(monOutputs[0].Disposed && playTask.Result.Status == AutomationStatus.Failed,
                "Dispose sonrası monitor bırakılmalı ve PlayAsync Failed dönmeli.");
        });

        Case("subwave_3d_broadcast_disconnect_late_fault_and_mic_warning_states_fix15_18", () =>
        {
            using var box = new Sandbox();
            var library = box.Library();
            var devices = new List<SoundDevice> { new("dev-cable", "Hoparlör (VB-Audio Virtual Cable)") };
            var created = new List<FakeSoundOutput>();
            FakeSoundOutput? nextCfg = null;
            using var board = new SoundBoard(
                () => library,
                (_, _) =>
                {
                    var o = nextCfg ?? new FakeSoundOutput(null);
                    nextCfg = null;
                    created.Add(o);
                    return o;
                },
                () => Task.FromResult<IReadOnlyList<SoundDevice>>(devices));

            int statusEvents = 0;
            board.StatusChanged += () => Interlocked.Increment(ref statusEvents);

            // 1) Connect -> Disconnect -> Reconnect + stale fault from old output must not break new output
            var out1 = new FakeSoundOutput(null) { MicrophoneAttachedFlag = true };
            nextCfg = out1;
            board.ApplyAsync(broadcast: true, withMicrophone: true).GetAwaiter().GetResult();
            Check(board.BroadcastActive && board.GetBroadcastState() is { OutputReady: true, MicrophoneRequested: true, MicrophoneConnected: true, Warning: null },
                "Connected state with mic should report OutputReady + MicrophoneConnected.");

            int beforeFaultEvents = statusEvents;
            out1.SimulateFault("Audio device became unavailable (DeviceNotFound).");
            Check(!board.BroadcastActive && board.BroadcastStatus.StartsWith("Broadcast stopped:", StringComparison.Ordinal),
                $"Disconnect must update BroadcastStatus immediately; got={board.BroadcastStatus}");
            Check(!board.GetBroadcastState().OutputReady && statusEvents > beforeFaultEvents,
                "Disconnect must clear OutputReady and raise StatusChanged.");

            var out2 = new FakeSoundOutput(null) { MicrophoneAttachedFlag = true };
            nextCfg = out2;
            board.ApplyAsync(broadcast: true, withMicrophone: true).GetAwaiter().GetResult();
            Check(board.BroadcastActive && board.GetBroadcastState().OutputReady, "Reconnect must succeed.");

            out1.SimulateFault("Stale old output fault");
            Check(board.BroadcastActive && board.GetBroadcastState().OutputReady && board.BroadcastStatus.StartsWith(SoundBoard.StatusOn, StringComparison.Ordinal),
                "Late fault from old disposed output must not disrupt active new broadcast.");

            // 2) #15 distinct microphone states
            // a) Intentionally off
            var outNoMic = new FakeSoundOutput(null);
            nextCfg = outNoMic;
            board.ApplyAsync(broadcast: true, withMicrophone: false).GetAwaiter().GetResult();
            var stOff = board.GetBroadcastState();
            Check(stOff.OutputReady && !stOff.MicrophoneRequested && !stOff.MicrophoneConnected && stOff.Warning == null,
                "Effects-only (mic off) state must have Warning=null.");

            // b) Microphone permission denied
            var outDenied = new FakeSoundOutput(null) { Warning = SoundBoard.MicrophoneDenied, MicrophoneAttachedFlag = false };
            nextCfg = outDenied;
            board.ApplyAsync(broadcast: false, withMicrophone: false).GetAwaiter().GetResult();
            board.ApplyAsync(broadcast: true, withMicrophone: true).GetAwaiter().GetResult();
            var stDenied = board.GetBroadcastState();
            Check(stDenied.OutputReady && stDenied.MicrophoneRequested && !stDenied.MicrophoneConnected && stDenied.Warning == SoundBoard.MicrophoneDenied,
                "Denied mic state must preserve Warning while OutputReady=true.");

            // c) Default recording device is VB-Cable (feedback guard)
            var outCable = new FakeSoundOutput(null) { Warning = "Default recording device is VB-Cable; microphone skipped to prevent feedback.", MicrophoneAttachedFlag = false };
            nextCfg = outCable;
            board.ApplyAsync(broadcast: false, withMicrophone: false).GetAwaiter().GetResult();
            board.ApplyAsync(broadcast: true, withMicrophone: true).GetAwaiter().GetResult();
            var stCable = board.GetBroadcastState();
            Check(stCable.OutputReady && stCable.MicrophoneRequested && !stCable.MicrophoneConnected && stCable.Warning!.Contains("VB-Cable", StringComparison.Ordinal),
                "VB-Cable feedback guard state must expose Warning.");
        });

        Console.WriteLine($"SOUND SELF-TEST: {_total - _failures}/{_total} PASS");
        return _failures == 0 ? 0 : 1;
    }

    private sealed class FakeSoundOutput : ISoundOutput
    {
        private readonly string? _initError;
        private readonly Func<string?, Task<string?>>? _initOverride;
        public FakeSoundOutput(string? initError, Func<string?, Task<string?>>? initOverride = null)
        {
            _initError = initError;
            _initOverride = initOverride;
        }
        public readonly List<FakeVoice> Voices = new();
        public string? InitializedDevice;
        public int StopAllCalls;
        public bool Disposed;
        public bool Ready { get; private set; }
        public bool MicrophoneAttachedFlag { get; set; }
        public bool MicrophoneAttached => MicrophoneAttachedFlag;
        public string? Warning { get; set; }
        public event Action<ISoundVoice>? VoiceEnded;
        public event Action? OutputFaulted;

        internal void SimulateFault(string warning)
        {
            Ready = false;
            Warning = warning;
            OutputFaulted?.Invoke();
        }

        public async Task<string?> InitializeAsync(string? deviceId)
        {
            InitializedDevice = deviceId;
            string? err = _initOverride != null ? await _initOverride(deviceId).ConfigureAwait(false) : _initError;
            Ready = err == null;
            return err;
        }

        public ISoundVoice Play(string soundId, string filePath, double gain, bool loop)
        {
            if (!Ready || Disposed) throw new InvalidOperationException("Hazır olmayan sahte çıkış.");
            if (!File.Exists(filePath)) throw new InvalidOperationException("Sahte çıkışa olmayan dosya verildi.");
            var voice = new FakeVoice(this, soundId, gain, loop);
            Voices.Add(voice);
            return voice;
        }

        public void StopAll(double fadeMs)
        {
            StopAllCalls++;
            foreach (var v in Voices.ToArray()) v.Stop(fadeMs);
        }

        public void Dispose()
        {
            Disposed = true;
            Ready = false;
        }

        internal void RaiseEnded(FakeVoice voice) => VoiceEnded?.Invoke(voice);
    }

    private sealed class FakeVoice : ISoundVoice
    {
        private readonly FakeSoundOutput _owner;
        public FakeVoice(FakeSoundOutput owner, string soundId, double gain, bool loop) { _owner = owner; SoundId = soundId; Gain = gain; Loop = loop; }
        public string SoundId { get; }
        public double Gain { get; }
        public bool Loop { get; }
        public bool Playing { get; private set; } = true;
        public int StopCalls;
        public double LastFadeMs = -1;

        public void Stop(double fadeMs)
        {
            StopCalls++;
            LastFadeMs = fadeMs;
            if (!Playing) return;
            Playing = false;
            _owner.RaiseEnded(this); // eşzamanlı olay: SoundBoard'un yeniden girişe dayanıklılığını da sınar
        }

        public void Complete()
        {
            if (!Playing) return;
            Playing = false;
            _owner.RaiseEnded(this);
        }
    }
}
