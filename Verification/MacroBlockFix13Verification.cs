using System.Drawing;
using System.Windows.Forms;

namespace CustomTouchpad;

// duzeltme-13 A1: kayıtlı hâline dön (RevertToBaseline) ve kapatırken kaydedilmemiş değişiklik uyarısı testleri.
internal static class MacroBlockFix13Verification
{
    private sealed class Driver : IWindowsDriver
    {
        public WindowsInspection Inspect(IntPtr h, CancellationToken t) => throw new NotSupportedException();
        public WindowsInspection InspectPoint(IntPtr h, Point p, CancellationToken t) => throw new NotSupportedException();
        public WindowsInspection Refresh(WindowsWindowTarget h, CancellationToken t) => throw new NotSupportedException();
        public WindowsActionResult Execute(WindowsWindowTarget h, WindowsMacroStep s, CancellationToken t) => throw new InvalidOperationException("Ekransız test göndermez.");
        public void Dispose() { }
    }

    private static void Check(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }

    private static Control Find(Control root, string name)
    {
        foreach (Control c in root.Controls)
        {
            if (c.Name == name) return c;
            foreach (Control child in FindAll(c)) if (child.Name == name) return child;
        }
        throw new InvalidOperationException("Denetim yok: " + name);
    }

    private static IEnumerable<Control> FindAll(Control root)
    {
        foreach (Control c in root.Controls)
        {
            yield return c;
            foreach (var child in FindAll(c)) yield return child;
        }
    }

    private static void ShowOffscreen(Form form)
    {
        form.StartPosition = FormStartPosition.Manual;
        form.Location = new Point(-25000, -25000);
        form.ShowInTaskbar = false;
        form.FormBorderStyle = FormBorderStyle.None;
        form.Show();
        Application.DoEvents();
    }

    internal static void RunCases(Action<string, Action> test, string folder)
    {
        int count = 0;
        string Profile() => Path.Combine(folder, "duzeltme13-a1", (++count) + ".json");

        test("fix13_a1_revert_to_baseline_restores_saved_macro_not_unrelated_previous", () =>
        {
            var draft = new WindowsDraft();
            draft.SetName("Eski kirli yeni");
            Check(draft.Dirty, "new draft should be dirty");

            var plan = WindowsVerification.Plan();
            Check(plan.Steps.Count == 2, "plan fixture should have 2 steps");
            draft.Load(plan);
            Check(!draft.Dirty && !draft.CanRevertToBaseline && draft.CanRestorePrevious, "loaded state wrong");

            draft.Select(1);
            draft.RemoveSelected();
            Check(draft.Dirty && draft.CanRevertToBaseline && draft.Steps.Count == 1, "edited saved macro state wrong");

            draft.RevertToBaseline();
            Check(draft.Id == plan.Id && draft.Name == plan.Name && draft.Steps.Count == 2, "RevertToBaseline changed macro identity or steps");
            Check(!draft.Dirty && !draft.CanRevertToBaseline, "RevertToBaseline kept dirty state");

            Check(draft.CanRestorePrevious, "RestorePrevious should still remain available");
            draft.RestorePrevious();
            Check(draft.Name == "Eski kirli yeni" && draft.Id != plan.Id, "RestorePrevious lost unrelated previous draft");
        });

        test("fix13_a1_close_prompt_guards_dirty_visible_user_closing", () =>
        {
            var plan = WindowsVerification.Plan();

            // 1. Görünmez (ekransız) formda Dirty iken Close() uyarı açmamalı.
            {
                using var service = new WindowsMacroService(Profile(), () => new Driver(), () => true);
                service.Save(plan);
                using var editor = new WindowsMacroPage(service, () => Array.Empty<string>());
                editor.DraftModel.Load(plan);
                editor.DraftModel.SetName("Değişti görünmez");
                int prompts = 0;
                using var form = new MacroBlockForm(editor, service, () => { }, () => { })
                {
                    ClosePromptOverride = () => { prompts++; return DialogResult.Cancel; }
                };
                _ = form.Handle;
                form.Close();
                Check(prompts == 0, "invisible form triggered close prompt");
            }

            // 2. Görünür formda temiz taslakta (Dirty == false) Close() uyarı açmamalı.
            {
                using var service = new WindowsMacroService(Profile(), () => new Driver(), () => true);
                service.Save(plan);
                using var editor = new WindowsMacroPage(service, () => Array.Empty<string>());
                editor.DraftModel.Load(plan);
                int prompts = 0;
                using var form = new MacroBlockForm(editor, service, () => { }, () => { })
                {
                    ClosePromptOverride = () => { prompts++; return DialogResult.Cancel; }
                };
                ShowOffscreen(form);
                form.Close();
                Application.DoEvents();
                Check(prompts == 0 && (form.IsDisposed || !form.Visible), "clean visible form prompted or stayed open");
            }

            // 3. Görünür formda Dirty iken Cancel engellemeli, No kapatmalı.
            {
                using var service = new WindowsMacroService(Profile(), () => new Driver(), () => true);
                service.Save(plan);
                using var editor = new WindowsMacroPage(service, () => Array.Empty<string>());
                editor.DraftModel.Load(plan);
                editor.DraftModel.SetName("İptal ve Hayır testi");
                DialogResult nextResult = DialogResult.Cancel;
                int prompts = 0;
                using var form = new MacroBlockForm(editor, service, () => { }, () => { })
                {
                    ClosePromptOverride = () => { prompts++; return nextResult; }
                };
                ShowOffscreen(form);
                form.Close();
                Application.DoEvents();
                Check(prompts == 1 && !form.IsDisposed && form.Visible, "Cancel did not keep visible dirty form open");

                nextResult = DialogResult.No;
                form.Close();
                Application.DoEvents();
                Check(prompts == 2 && (form.IsDisposed || !form.Visible), "No did not close visible dirty form");
            }

            // 4. Görünür formda Dirty iken Yes önce kaydedip sonra kapatmalı.
            {
                using var service = new WindowsMacroService(Profile(), () => new Driver(), () => true);
                service.Save(plan);
                using var editor = new WindowsMacroPage(service, () => Array.Empty<string>());
                editor.DraftModel.Load(plan);
                editor.DraftModel.SetName("Kaydedilip Kapanacak");
                int prompts = 0;
                using var form = new MacroBlockForm(editor, service, () => { }, () => { })
                {
                    ClosePromptOverride = () => { prompts++; return DialogResult.Yes; }
                };
                ShowOffscreen(form);
                form.Close();
                var deadline = DateTime.UtcNow.AddSeconds(2);
                while (!form.IsDisposed && form.Visible && DateTime.UtcNow < deadline)
                {
                    Application.DoEvents();
                    Thread.Sleep(15);
                }
                Check(prompts == 1, "Yes path did not prompt once");
                Check(form.IsDisposed || !form.Visible, "Yes path did not close form after SaveAsync");
                Check(!editor.DraftModel.Dirty, "Yes path left draft dirty");
                Check(service.FindDefinition(plan.Id)?.Name == "Kaydedilip Kapanacak", "Yes path did not persist updated macro name");
            }

            // 5. "Ayrıntılı düzenleyici" geçişi Dirty iken bile uyarı açmadan kapatmalı.
            {
                using var service = new WindowsMacroService(Profile(), () => new Driver(), () => true);
                service.Save(plan);
                using var editor = new WindowsMacroPage(service, () => Array.Empty<string>());
                editor.DraftModel.Load(plan);
                editor.DraftModel.SetName("Ayrıntılı Geçiş");
                int prompts = 0;
                int detailedCalls = 0;
                using var form = new MacroBlockForm(editor, service, () => { }, () => detailedCalls++)
                {
                    ClosePromptOverride = () => { prompts++; return DialogResult.Cancel; }
                };
                ShowOffscreen(form);
                var more = (Button)Find(form, "blockMore");
                var detailedItem = more.ContextMenuStrip!.Items.Cast<ToolStripItem>().First(i => i.Text == "Ayrıntılı düzenleyici");
                detailedItem.PerformClick();
                Application.DoEvents();
                Check(prompts == 0 && detailedCalls == 1 && (form.IsDisposed || !form.Visible), "detailed editor transition triggered prompt or failed");
            }
        });

        test("fix13_a2_package_reopen_rebinds_unique_and_respects_title_and_ambiguity", () =>
        {
            var target = WindowsFixesVerification.Target with
            {
                ClassName = "ApplicationFrameWindow",
                Title = "Hesap Makinesi",
                Aumid = "fixture_pkg!App",
                HostedContent = new("fixture_pkg!App", "Windows.UI.Core.CoreWindow", 31, 32, 33, @"C:\Apps\Calculator.exe")
            };
            var next = target with
            {
                Handle = 21,
                ProcessId = 22,
                ProcessStartTicks = 23,
                HostedContent = target.HostedContent! with { Handle = 41, ProcessId = 42, ProcessStartTicks = 43 }
            };

            var found = WindowsWindowDiscovery.Resolve(target, h => h == next.Handle ? next : null, (_, _) => new[] { next }, default, requireSingle: false, requireTitle: false);
            Check(found == next, "Unique reopened UWP window did not rebind");

            var sameTitle = WindowsWindowDiscovery.Resolve(target, h => h == next.Handle ? next : null, (_, _) => new[] { next }, default, requireSingle: false, requireTitle: true);
            Check(sameTitle == next, "Unique reopened UWP window with matching title did not rebind");

            var renamed = next with { Title = "Hesap Makinesi — Bilimsel" };
            bool titleMismatch = false;
            try { WindowsWindowDiscovery.Resolve(target, h => h == renamed.Handle ? renamed : null, (_, _) => new[] { renamed }, default, requireSingle: false, requireTitle: true); }
            catch (WindowsOperationException ex)
            {
                titleMismatch = ex.IdentityMismatch == IdentityMismatch.WindowMissing && !ex.NoWindowCandidates;
            }
            Check(titleMismatch, "Changed title with requireTitle=true did not produce WindowMissing");

            bool ambiguous = false;
            var second = next with { Handle = 51, ProcessId = 52 };
            try { WindowsWindowDiscovery.Resolve(target, h => h == next.Handle ? next : h == second.Handle ? second : null, (_, _) => new[] { next, second }, default, requireSingle: false, requireTitle: false); }
            catch (WindowsOperationException ex)
            {
                ambiguous = ex.IdentityMismatch == IdentityMismatch.Ambiguous && !ex.NoWindowCandidates;
            }
            Check(ambiguous, "Multiple matching UWP windows did not produce Ambiguous");
        });

        test("fix13_a2_package_reopen_rejects_different_aumid_and_missing_content", () =>
        {
            var target = WindowsFixesVerification.Target with
            {
                ClassName = "ApplicationFrameWindow",
                Aumid = "fixture_pkg!App",
                HostedContent = new("fixture_pkg!App", "Windows.UI.Core.CoreWindow", 31, 32, 33, @"C:\Apps\Calculator.exe")
            };
            var otherAumid = target with
            {
                Handle = 21,
                Aumid = "other_pkg!App",
                HostedContent = target.HostedContent! with { ApplicationIdentity = "other_pkg!App" }
            };
            var missingContent = target with { Handle = 31, HostedContent = null };

            foreach (var bad in new[] { otherAumid, missingContent })
            {
                bool rejected = false;
                try { WindowsWindowDiscovery.Resolve(target, h => h == bad.Handle ? bad : null, (_, _) => new[] { bad }, default, requireSingle: false, requireTitle: false); }
                catch (WindowsOperationException) { rejected = true; }
                Check(rejected, "Invalid UWP candidate was rebound");
            }
        });

        test("fix13_a3_synchronize_prunes_deleted_unbound_macros_keeps_legacy_and_bound", () =>
        {
            string dir = Path.Combine(folder, "duzeltme13-a3-sync");
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "settings.json");
            File.WriteAllText(path, """{"ozel_sablonlar":{"V":[]},"uygulamalar":{"old-app":{"V":{"genel_ayarlar":{"one_getir":false},"infaz_plani":[{"tip":"kisayol","tus":"^t"}]}}}}""");
            var settings = System.Text.Json.JsonSerializer.Deserialize<JsonVeriModeli>(File.ReadAllText(path))!;
            using var service = new WindowsMacroService(path + ".windows.json", () => new Driver(), () => true);
            var profile = new ProfileStore(path);
            profile.Initialize(settings, service);

            var legacyMacros = profile.Snapshot().Macros.Where(m => m.Kind == ProfileMacroKind.LegacyShortcut).ToArray();
            Check(legacyMacros.Length == 1, "LegacyShortcut seed missing");

            var first = WindowsVerification.Plan(WindowsStepKind.InvokeElement);
            first.Name = "Bağlı Silinecek";
            var second = WindowsVerification.Plan(WindowsStepKind.InvokeElement);
            second.Name = "Bağsız Silinecek";
            service.Save(first);
            service.Save(second);
            profile.Synchronize(settings, service.AutomationDefinitions);

            var docWithBoth = profile.Snapshot();
            var firstRef = docWithBoth.Macros.Single(m => m.StoreId == first.Id);
            var secondRef = docWithBoth.Macros.Single(m => m.StoreId == second.Id);

            var binding = new BindingDefinition
            {
                MacroId = firstRef.Id,
                TriggerRef = TriggerRef.Tap(1, 1),
                ContextCondition = new ContextCondition(),
                Enabled = true
            };
            profile.SaveBinding(binding);

            service.Delete(first.Id);
            service.Delete(second.Id);
            profile.Synchronize(settings, service.AutomationDefinitions);

            var afterDelete = profile.Snapshot();
            Check(!afterDelete.Macros.Any(m => m.Id == secondRef.Id), "Deleted unbound macro leaked in ProfileStore.Macros");
            Check(afterDelete.Macros.Any(m => m.Id == firstRef.Id), "Deleted bound macro should remain while binding references it");
            Check(afterDelete.Macros.Any(m => m.Id == legacyMacros[0].Id && m.Kind == ProfileMacroKind.LegacyShortcut), "LegacyShortcut was pruned");

            profile.DeleteBinding(binding.Id);
            profile.Synchronize(settings, service.AutomationDefinitions);
            var afterUnbind = profile.Snapshot();
            Check(!afterUnbind.Macros.Any(m => m.Id == firstRef.Id), "Deleted macro remained after its binding was removed");
            Check(afterUnbind.Macros.Any(m => m.Kind == ProfileMacroKind.LegacyShortcut), "LegacyShortcut lost after second Synchronize");
        });

        test("fix13_a3_remove_macro_and_bindings_cleans_profile_atomically", () =>
        {
            string dir = Path.Combine(folder, "duzeltme13-a3-remove");
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "settings.json");
            File.WriteAllText(path, """{"ozel_sablonlar":{"V":[]},"uygulamalar":{"old-app":{"V":{"genel_ayarlar":{"one_getir":false},"infaz_plani":[{"tip":"kisayol","tus":"^t"}]}}}}""");
            var settings = System.Text.Json.JsonSerializer.Deserialize<JsonVeriModeli>(File.ReadAllText(path))!;
            using var service = new WindowsMacroService(path + ".windows.json", () => new Driver(), () => true);
            var profile = new ProfileStore(path);
            profile.Initialize(settings, service);

            var plan = WindowsVerification.Plan(WindowsStepKind.InvokeElement);
            plan.Name = "Silinecek Makro";
            service.Save(plan);
            profile.Synchronize(settings, service.AutomationDefinitions);

            var macroRef = profile.Snapshot().Macros.Single(m => m.Kind == ProfileMacroKind.Windows && m.StoreId == plan.Id);
            profile.SaveBinding(new BindingDefinition
            {
                MacroId = macroRef.Id,
                TriggerRef = TriggerRef.Tap(2, 1),
                ContextCondition = new ContextCondition(),
                Enabled = true
            });
            Check(profile.Snapshot().Bindings.Any(b => b.MacroId == macroRef.Id), "Binding was not saved");

            var legacyRef = profile.Snapshot().Macros.Single(m => m.Kind == ProfileMacroKind.LegacyShortcut);
            profile.RemoveMacroAndBindings(ProfileMacroKind.LegacyShortcut, legacyRef.StoreId);
            Check(profile.Snapshot().Macros.Any(m => m.Id == legacyRef.Id), "LegacyShortcut should not be removed by RemoveMacroAndBindings");

            service.Delete(plan.Id);
            profile.RemoveMacroAndBindings(ProfileMacroKind.Windows, plan.Id);

            var reloaded = new ProfileStore(path).Snapshot();
            Check(!reloaded.Bindings.Any(b => b.MacroId == macroRef.Id), "Binding remained after RemoveMacroAndBindings");
            Check(!reloaded.Macros.Any(m => m.Id == macroRef.Id), "Macro remained after RemoveMacroAndBindings");
        });

        test("fix13_a4_foreground_resolves_uwp_corewindow_pid_and_falls_back", () =>
        {
            bool called = false;
            Check(RealSystemInfo.ResolveForegroundPid(100, "Notepad", () => { called = true; return Array.Empty<(uint, string)>(); }) == 100, "Win32 class changed PID");
            Check(!called, "Non-UWP class enumerated child windows");

            uint resolvedCore = RealSystemInfo.ResolveForegroundPid(100, "ApplicationFrameWindow", () => new (uint, string)[]
            {
                (100, "ApplicationFrameInputSinkWindow"),
                (250, "IntermediateClass"),
                (300, "Windows.UI.Core.CoreWindow")
            });
            Check(resolvedCore == 300, "CoreWindow PID was not preferred");

            uint resolvedFallback = RealSystemInfo.ResolveForegroundPid(100, "ApplicationFrameWindow", () => new (uint, string)[]
            {
                (100, "ApplicationFrameTitleBarWindow"),
                (0, "EmptyPid"),
                (450, "CustomHostedContent")
            });
            Check(resolvedFallback == 450, "Fallback different PID was not chosen");

            uint unchanged = RealSystemInfo.ResolveForegroundPid(100, "ApplicationFrameWindow", () => new (uint, string)[]
            {
                (100, "ApplicationFrameInputSinkWindow"),
                (0, "Unknown")
            });
            Check(unchanged == 100, "Empty/same PID did not fall back to topPid");
        });

        test("fix13_a4_path_and_help_controls_unclipped_at_120dpi", () =>
        {
            using var pathInput = new MacroPathInput("", true);
            using var fileInput = new MacroFilePathInput("", Array.Empty<string>(), "file");
            using var deviceInput = new MacroDeviceInput("", () => Array.Empty<string>());

            foreach (var (hostControl, name) in new (Control, string)[]
            {
                (pathInput, "blockSelectPath"),
                (fileInput, "blockSelectFilePath"),
                (deviceInput, "blockDeviceRefresh")
            })
            {
                var button = (Button)Find(hostControl, name);
                var measured = TextRenderer.MeasureText(button.Text, button.Font);
                Check(button.Width >= measured.Width + 16 && button.Height >= measured.Height + 6,
                    $"{name} clipped: size={button.Size}, measured={measured}");
            }

            using var service = new WindowsMacroService(Profile(), () => new Driver(), () => true);
            using var editor = new WindowsMacroPage(service, () => Array.Empty<string>());
            editor.DraftModel.Load(WindowsVerification.Plan());
            using var form = new MacroBlockForm(editor, service, () => { }, () => { }, () => "test14");
            form.StartPosition = FormStartPosition.Manual;
            form.Location = new Point(-25000, -25000);
            form.ShowInTaskbar = false;
            form.FormBorderStyle = FormBorderStyle.None;
            _ = form.Handle;
            form.ClientSize = new Size(1100, 720);
            form.PerformLayout();
            Application.DoEvents();
            using var bmp = new Bitmap(1100, 720);
            form.DrawToBitmap(bmp, new Rectangle(0, 0, 1100, 720));
            var help = Find(form, "blockHelp0");
            Check(help.Width >= 24 && help.Height >= 24, $"blockHelp0 too small: {help.Size}");
        });

        test("fix13_b1_unreadable_typetext_continues_to_next_step_but_mismatch_halts", () =>
        {
            var baseStep = WindowsVerification.Plan().Steps[0] with { Kind = WindowsStepKind.TypeText, Text = "abc" };

            // 1. Geri okuma olmayan alanda (ExpectedText veya ReadText null) temiz gönderim -> Dispatched (Uncertain == false).
            {
                var s1 = new FakeKeyboardSession { Expected = null, Actual = null };
                var r1 = TargetKeyboard.Execute(s1, baseStep, default);
                Check(r1.Sent && !r1.Verified && !r1.Uncertain, "null ExpectedText should dispatch without halting");

                var s2 = new FakeKeyboardSession { Expected = "abc", Actual = null };
                var r2 = TargetKeyboard.Execute(s2, baseStep, default);
                Check(r2.Sent && !r2.Verified && !r2.Uncertain, "null ReadText should dispatch without halting");
            }

            // 2. Geri okuma olan alanda okunan metin beklenenle uyuşmazsa -> Uncertain == true (durmalı).
            {
                var s = new FakeKeyboardSession { Expected = "abc", Actual = "xyz" };
                var r = TargetKeyboard.Execute(s, baseStep, default);
                Check(r.Sent && !r.Verified && r.Uncertain, "mismatched readback must remain Uncertain");
            }

            // 3. ReadSelection pano değişimini okuyamazsa -> Uncertain == true (durmalı).
            {
                var s = new FakeKeyboardSession { Copied = null };
                var r = TargetKeyboard.Execute(s, baseStep with { Kind = WindowsStepKind.ReadSelection, Output = "sel" }, default);
                Check(r.Sent && !r.Verified && r.Uncertain, "failed ReadSelection must remain Uncertain");
            }
        });

        test("fix13_b1_runner_continues_after_dispatched_step_and_halts_on_uncertain", () =>
        {
            var target = AutomationVerification.Target();
            var step1 = new AutomationStep(WindowsStepKind.TypeText, null, "merhaba", 1000) { AvailableActions = new[] { WindowsStepKind.TypeText } };
            var step2 = new AutomationStep(WindowsStepKind.SendShortcut, null, "Ctrl+S", 1000) { AvailableActions = new[] { WindowsStepKind.SendShortcut } };
            var plan = new AutomationMacroDefinition
            {
                Name = "B1 Runner Test",
                Target = target,
                Steps = new() { step1, step2 }
            };

            // 1. Adım Dispatched -> 2. adım da çalışmalı, sonuç Dispatched olmalı.
            {
                var driver = new RunnerDriver((_, _) =>
                    Task.FromResult(driverCallCount(out _) == 1
                        ? new AutomationActionResult(AutomationStatus.Dispatched, "gönderildi (doğrulanamadı)", true)
                        : new AutomationActionResult(AutomationStatus.Verified, "kısayol tamam", true)));
                int calls = 0;
                driver.Handler = (_, _) =>
                {
                    calls++;
                    return Task.FromResult(calls == 1
                        ? new AutomationActionResult(AutomationStatus.Dispatched, "gönderildi (doğrulanamadı)", true)
                        : new AutomationActionResult(AutomationStatus.Verified, "kısayol tamam", true));
                };
                var res = AutomationMacroRunner.ExecuteAsync(driver, plan, () => true, _ => { }, default).GetAwaiter().GetResult();
                Check(res.Status == AutomationStatus.Dispatched && res.Steps.Count == 2 && driver.Calls == 2,
                    $"Dispatched step halted next step: {res.Status}, steps={res.Steps.Count}, calls={driver.Calls}");
            }

            // 2. Adım Uncertain -> 2. adım çalışmamalı, sonuç Uncertain olarak durmalı.
            {
                var driver = new RunnerDriver((_, _) => Task.FromResult(new AutomationActionResult(AutomationStatus.Uncertain, "belirsiz", true)));
                var res = AutomationMacroRunner.ExecuteAsync(driver, plan, () => true, _ => { }, default).GetAwaiter().GetResult();
                Check(res.Status == AutomationStatus.Uncertain && res.Steps.Count == 1 && driver.Calls == 1,
                    $"Uncertain step did not halt next step: {res.Status}, steps={res.Steps.Count}, calls={driver.Calls}");
            }

            static int driverCallCount(out int dummy) { dummy = 0; return 0; }
        });

        test("fix13_b2_new_draft_defaults_to_current_document_while_loaded_keeps_only_listed", () =>
        {
            var draft = new WindowsDraft();
            Check(draft.WindowScope == WindowsWindowScope.CurrentDocument, "new WindowsDraft should default to CurrentDocument");
            Check(new WindowsMacroDefinition().WindowScope == WindowsWindowScope.OnlyListed, "JSON schema model default OnlyListed drifted");

            var savedOnlyListed = WindowsVerification.Plan();
            Check(savedOnlyListed.WindowScope == WindowsWindowScope.OnlyListed, "fixture should start OnlyListed");
            draft.Load(savedOnlyListed);
            Check(draft.WindowScope == WindowsWindowScope.OnlyListed, "Load overwrote saved OnlyListed scope");

            draft.New();
            Check(draft.WindowScope == WindowsWindowScope.CurrentDocument, "WindowsDraft.New should default to CurrentDocument");
        });

        test("fix13_b2_first_save_saves_directly_without_modal_popups", () =>
        {
            using var service = new WindowsMacroService(Profile(), () => new Driver(), () => true);
            using var editor = new WindowsMacroPage(service, () => Array.Empty<string>());
            var element = new WindowsElementInfo("pick", null, 1, "Devam", "Button", new("runtime-go", "go", "Button", "BUTTON", "Devam"), new Rectangle(0, 0, 60, 30), false, false, "Düğme")
            {
                Actions = new() { WindowsStepKind.InvokeElement }
            };
            WindowsContinuityVerification.RecordFixture(editor.DraftModel, WindowsVerification.Plan().Target, element);
            editor.DraftModel.SetName("İlk Kayıt Direkt");
            Check(editor.DraftModel.EditBase == null, "new draft should not have EditBase");
            Check(MacroBlockQuestions.NeedsFirstSave(service, editor.DraftModel), "NeedsFirstSave precondition mismatch");

            using var form = new MacroBlockForm(editor, service, () => { }, () => { });
            _ = form.Handle;
            form.SaveAsync().WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();

            var saved = service.FindDefinition(editor.DraftModel.Id);
            Check(saved != null && saved.Name == "İlk Kayıt Direkt", "first SaveAsync did not persist macro");
            Check(saved!.WindowScope == WindowsWindowScope.CurrentDocument, "first SaveAsync did not persist CurrentDocument default");
            Check(!editor.DraftModel.Dirty, "first SaveAsync left draft dirty");
        });

        test("fix13_b3_relaxed_visual_allows_changed_patch_and_size_but_keeps_safety_guards", () =>
        {
            var strictStep = WindowsVisualVerification.Example();
            string strictJson = System.Text.Json.JsonSerializer.Serialize(strictStep);
            Check(!strictJson.Contains("RelaxedVisual"), "default false RelaxedVisual should be omitted from JSON");

            var relaxedStep = strictStep with { Visual = strictStep.Visual! with { RelaxedVisual = true } };
            string relaxedJson = System.Text.Json.JsonSerializer.Serialize(relaxedStep);
            Check(relaxedJson.Contains("\"RelaxedVisual\":true"), "RelaxedVisual=true did not serialize");
            var roundtrip = System.Text.Json.JsonSerializer.Deserialize<WindowsMacroStep>(relaxedJson)!;
            Check(roundtrip.Visual!.RelaxedVisual, "RelaxedVisual=true lost on deserialize");

            // Çapa boyutu (%20 büyümüş), istemci boyutu, DPI, görünüm ve patch farklı olsa bile gevşek kip temiz göndermeli.
            var session = new FakeVisualSession
            {
                Observation = new VisualObservation(
                    true, 1, true,
                    new Rectangle(100, 100, 480, 360),
                    new Rectangle(-1920, 0, 3840, 1080),
                    96,
                    new WindowsVisualSize(720, 480),
                    new WindowsVisualView(Array.Empty<WindowsVisualValue>(), 42, 77),
                    true, false,
                    new byte[4096],
                    new byte[256],
                    "after")
            };
            var res = VisualMouse.Execute(session, relaxedStep, default);
            Check(res.Sent && !res.Uncertain && session.Downs == 1 && session.Ups == 1 && !session.Held && session.Position == session.Original,
                "Relaxed visual did not send cleanly and restore pointer");

            // Temel korkuluklar (Foreground=false, Anchors!=1, Uncovered=false, KeysDown=true) gevşek kipte de 0 gönderimle reddedilmeli.
            foreach (var bad in new[]
            {
                session.Observation with { Foreground = false },
                session.Observation with { Anchors = 2 },
                session.Observation with { Uncovered = false },
                session.Observation with { KeysDown = true }
            })
            {
                var guardSession = new FakeVisualSession { Observation = bad };
                bool rejected = false;
                try { VisualMouse.Execute(guardSession, relaxedStep, default); }
                catch (WindowsOperationException) { rejected = true; }
                Check(rejected && guardSession.Downs == 0, "Safety guard bypassed in RelaxedVisual");
            }
        });

        test("fix13_b3_visual_card_menu_toggles_relaxed_visual", () =>
        {
            using var service = new WindowsMacroService(Profile(), () => new Driver(), () => true);
            using var editor = new WindowsMacroPage(service, () => Array.Empty<string>());
            var plan = WindowsVerification.Plan();
            plan.Steps.Add(WindowsVisualVerification.Example());
            editor.DraftModel.Load(plan);
            using var form = new MacroBlockForm(editor, service, () => { }, () => { });
            int visualIndex = editor.DraftModel.Steps.Count - 1;
            Check(!editor.DraftModel.Steps[visualIndex].Visual!.RelaxedVisual, "should start strict");

            form.CardAction(visualIndex, "toggleRelaxedVisual", null);
            Check(editor.DraftModel.Steps[visualIndex].Visual!.RelaxedVisual, "toggle did not enable RelaxedVisual");
            Check(MacroBlockCatalog.Text(editor.DraftModel.Steps[visualIndex]).Contains("relaxed"), "card label missing relaxed");

            form.CardAction(visualIndex, "toggleRelaxedVisual", null);
            Check(!editor.DraftModel.Steps[visualIndex].Visual!.RelaxedVisual, "second toggle did not disable RelaxedVisual");
            Check(!MacroBlockCatalog.Text(editor.DraftModel.Steps[visualIndex]).Contains("relaxed"), "card label kept relaxed");
        });

        test("fix13_b4_keyboard_allows_empty_runtime_identity_and_window_level_missing_focus", () =>
        {
            var emptyId = WindowsUiaDriver.EvaluateKeyboardFocus(
                windowLevel: false, hasField: true, isPassword: false, hasKeyboardFocus: true,
                identity: "", previousFocusId: null, sameProcess: true,
                foreground: true, modifiers: false, modal: false);
            Check(emptyId.Error == null, "Empty RuntimeId on focused same-process non-password element should be allowed");

            var windowNoFocus = WindowsUiaDriver.EvaluateKeyboardFocus(
                windowLevel: true, hasField: false, isPassword: false, hasKeyboardFocus: false,
                identity: "", previousFocusId: null, sameProcess: false,
                foreground: true, modifiers: false, modal: false);
            Check(windowNoFocus.Error == null, "Window-level keyboard step with null FocusedElement should be allowed");

            var elementNoFocus = WindowsUiaDriver.EvaluateKeyboardFocus(
                windowLevel: false, hasField: false, isPassword: false, hasKeyboardFocus: false,
                identity: "", previousFocusId: null, sameProcess: false,
                foreground: true, modifiers: false, modal: false);
            Check(!elementNoFocus.Focus && elementNoFocus.Error != null, "Element-level null field must fail Focus");

            var chunkLost = WindowsUiaDriver.EvaluateKeyboardFocus(
                windowLevel: true, hasField: false, isPassword: false, hasKeyboardFocus: false,
                identity: "", previousFocusId: "1.2.3", sameProcess: false,
                foreground: true, modifiers: false, modal: false);
            Check(!chunkLost.Focus && chunkLost.Error != null, "Window-level focus lost after prior RuntimeId must fail Focus");
        });

        test("fix13_b4_keyboard_keeps_password_process_foreground_modifier_modal_guards", () =>
        {
            Check(WindowsUiaDriver.EvaluateKeyboardFocus(false, true, true, true, "1", null, true, true, false, false).Password, "Password not blocked");
            Check(!WindowsUiaDriver.EvaluateKeyboardFocus(false, true, false, true, "1", null, false, true, false, false).Identity, "Foreign PID not blocked");
            Check(!WindowsUiaDriver.EvaluateKeyboardFocus(false, true, false, true, "1", null, true, false, false, false).Foreground, "Background window not blocked");
            Check(WindowsUiaDriver.EvaluateKeyboardFocus(false, true, false, true, "1", null, true, true, true, false).Modifiers, "Held modifiers not blocked");
            Check(WindowsUiaDriver.EvaluateKeyboardFocus(false, true, false, true, "1", null, true, true, false, true).Modal, "Modal window not blocked");
            Check(!WindowsUiaDriver.EvaluateKeyboardFocus(false, true, false, true, "2", "1", true, true, false, false).Focus, "Changed focus runtime id not blocked");
        });

        test("fix13_b5_recycle_allows_cloud_reparse_but_blocks_protected_junction_and_direct_link", () =>
        {
            string cloudRoot = @"C:\Temp\OneDriveMock";
            string fileInCloud = @"C:\Temp\OneDriveMock\Belgeler\rapor.txt";

            // 1. Üst klasörde OneDrive benzeri ReparsePoint var ama hedefi null -> izin verilmeli.
            MacroFileSystem.ValidateReparseChain(fileInCloud,
                at => at.Equals(cloudRoot, StringComparison.OrdinalIgnoreCase),
                _ => null);

            // 2. Üst klasördeki junction güvenli bir klasöre işaret ediyorsa -> izin verilmeli.
            MacroFileSystem.ValidateReparseChain(fileInCloud,
                at => at.Equals(cloudRoot, StringComparison.OrdinalIgnoreCase),
                _ => @"C:\Temp\GercekHedef");

            // 3. Üst klasördeki junction korunan Windows klasörüne işaret ediyorsa -> reddedilmeli.
            bool rejectedProtected = false;
            try
            {
                MacroFileSystem.ValidateReparseChain(fileInCloud,
                    at => at.Equals(cloudRoot, StringComparison.OrdinalIgnoreCase),
                    _ => Environment.GetFolderPath(Environment.SpecialFolder.Windows));
            }
            catch (InvalidDataException) { rejectedProtected = true; }
            Check(rejectedProtected, "Junction pointing to Windows folder was not rejected");

            // 4. Doğrudan silinecek yolun kendisi symlink ise (at == full, hedef != null) -> reddedilmeli.
            bool rejectedDirect = false;
            try
            {
                MacroFileSystem.ValidateReparseChain(fileInCloud,
                    at => at.Equals(fileInCloud, StringComparison.OrdinalIgnoreCase),
                    _ => @"C:\Temp\GercekHedef\rapor.txt");
            }
            catch (InvalidDataException) { rejectedDirect = true; }
            Check(rejectedDirect, "Direct symlink at target file was not rejected");
        });

        test("fix13_b5_trace_does_not_scrub_system_command_args_but_keeps_field_sanitization", () =>
        {
            string logDir = Path.Combine(folder, "duzeltme13-b5-trace");
            try
            {
                MacroTrace.Configure(logDir);
                MacroTrace.ProtectStep(WindowsStepKind.SystemCommand, new SystemCommandCall("overlay.show", new() { ["text"] = "NormalGunlukMetni1234" }).ToJson());
                Check(MacroTrace.Safe("Mesaj: NormalGunlukMetni1234").Contains("NormalGunlukMetni1234"), "SystemCommand arg was scrubbed from global logs");

                MacroTrace.ProtectStep(WindowsStepKind.SetText, "GercekGizliSetText999");
                string scrubbed = MacroTrace.Safe("Örnek GercekGizliSetText999");
                Check(!scrubbed.Contains("GercekGizliSetText999") && scrubbed.Contains("[redacted]"), "SetText secret was not scrubbed");
            }
            finally { MacroTrace.Shutdown(); }
        });

        test("faz2a_status_formatter_and_smart_bring_to_front", () =>
        {
            var macroRef = new ProfileMacroReference("m1", ProfileMacroKind.Windows, "m1", "Not Yaz");
            var selected = new BindingResolution(BindingResolutionKind.Selected, "Seçildi: Not Yaz • Her zaman • öncelik 0. Özgüllük, sonra öncelik uygulandı.", null, macroRef);
            string running = StatusFormatter.FormatResolution(selected);
            Check(running == "Not Yaz running...", "Selected message had developer jargon: " + running);
            Check(!running.Contains("Selected") && !running.Contains("priority"), "Selected message leaked internals");

            string ok = StatusFormatter.FormatRunResult(selected, new AutomationRunResult(AutomationStatus.Verified, "Tamamlandı.", Array.Empty<AutomationStepResult>()));
            Check(ok == "Not Yaz: done.", "Verified result mismatch: " + ok);

            string err = StatusFormatter.FormatRunResult(selected, new AutomationRunResult(AutomationStatus.Failed, "1. adım: Hedef pencere ön planda değil.", Array.Empty<AutomationStepResult>()));
            Check(err == "Not Yaz: 1. adım: Hedef pencere ön planda değil.", "Failed result mismatch: " + err);

            Check(MacroBlockQuestions.NeedsForegroundStep(WindowsStepKind.TypeText), "TypeText needs foreground");
            Check(MacroBlockQuestions.NeedsForegroundStep(WindowsStepKind.SendShortcut), "SendShortcut needs foreground");
            Check(MacroBlockQuestions.NeedsForegroundStep(WindowsStepKind.PointClick), "PointClick needs foreground");
            Check(MacroBlockQuestions.NeedsForegroundStep(WindowsStepKind.PointDrag), "PointDrag needs foreground");
            Check(!MacroBlockQuestions.NeedsForegroundStep(WindowsStepKind.InvokeElement), "InvokeElement does not force foreground");
            Check(!MacroBlockQuestions.NeedsForegroundStep(WindowsStepKind.Delay), "Delay does not force foreground");
            Check(!MacroBlockQuestions.NeedsForegroundStep(WindowsStepKind.SystemCommand), "SystemCommand does not force foreground");
        });
    }

    private sealed class FakeVisualSession : IVisualMouseSession
    {
        public VisualObservation Observation = null!;
        public Point Position = new(50, 50);
        public Point Original = new(50, 50);
        public int Downs, Ups;
        public bool Held;
        public bool Foreground => Observation.Foreground;
        public bool KeysDown => Observation.KeysDown;
        public bool Uncovered(Point point) => Observation.Uncovered;
        public Point Cursor => Position;
        public void Activate(CancellationToken token) => token.ThrowIfCancellationRequested();
        public VisualObservation Observe(WindowsVisual visual, CancellationToken token) { token.ThrowIfCancellationRequested(); return Observation; }
        public void Move(Point point, Rectangle desktop) => Position = point;
        public void Button(string button, bool down) { Held = down; if (down) Downs++; else Ups++; }
        public void Wait(int milliseconds, CancellationToken token) => token.ThrowIfCancellationRequested();
    }

    private sealed class FakeKeyboardSession : ITargetKeyboardSession
    {
        public string? Expected = "abc";
        public string? Actual = "abc";
        public KeyboardClipboardSnapshot? Copied;
        public KeyboardChecks Check(bool mayFocus, CancellationToken token) => new();
        public int Send(IReadOnlyList<KeyboardStroke> strokes) => strokes.Count;
        public string? ExpectedText(string text) => Expected;
        public string? ReadText() => Actual;
        public bool TrySelection(out string selection) { selection = ""; return false; }
        public KeyboardClipboardSnapshot CaptureClipboard() => new(1, new());
        public KeyboardClipboardSnapshot? CopiedClipboard(uint before, CancellationToken token) => Copied;
        public bool RestoreClipboard(KeyboardClipboardSnapshot saved, uint expected) => true;
    }

    private sealed class RunnerDriver : IAutomationDriver
    {
        public int Calls;
        public Func<AutomationStep, CancellationToken, Task<AutomationActionResult>> Handler;
        public RunnerDriver(Func<AutomationStep, CancellationToken, Task<AutomationActionResult>> handler) => Handler = handler;
        public AutomationTechnology Technology => AutomationTechnology.Electron;
        public IReadOnlyList<WindowsStepKind> Capabilities { get; } = new[] { WindowsStepKind.TypeText, WindowsStepKind.SendShortcut };
        public Task<AutomationInspection> InspectAsync(AutomationTarget target, CancellationToken token = default) => Task.FromResult(new AutomationInspection(target, Array.Empty<AutomationElementInfo>(), "ok"));
        public Task<AutomationInspection> InspectPointAsync(AutomationTarget target, Point point, CancellationToken token = default) => InspectAsync(target, token);
        public Task<AutomationActionResult> ExecuteAsync(AutomationTarget target, AutomationStep step, CancellationToken token = default) { Calls++; return Handler(step, token); }
    }
}
