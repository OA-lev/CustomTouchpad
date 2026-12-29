using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CustomTouchpad.Electron;

internal static partial class ElectronMotorVerification
{
    private sealed record TestResult(string Ad, bool Gecti, string? Hata, object? Kanit, long SureMs);
    private static readonly List<TestResult> Results = new();
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() } };
    private static string Root = "";
    private static BrowserSession Browser = null!;
    private static ElectronAdapter Adapter = null!;
    private static Uri Url = null!;
    private static string Origin = "";
    private const string Harness = """
        function(r) {
            const el=id=>document.getElementById(id);
            if(r.op==='ready') return !!window.__state && document.readyState==='complete';
            if(r.op==='read') return {...window.__state, input:el('input').value, textarea:el('textarea').value,
                editable:el('editable').textContent, controlled:el('controlled').value, normalize:el('normalize').value,
                race:el('race').value, check:el('check').checked, plan:(document.querySelector('input[name=plan]:checked')||{}).value||'', styledCheck:el('styled-check').checked, switchState:el('switch').getAttribute('aria-checked'),
                selected:el('select').value, optionSelected:el('custom-option').getAttribute('aria-selected'),
                listTop:el('list').scrollTop, status:el('status').textContent, injected:window.__injected===true};
            if(r.op==='race') {el('race').value=r.value;return true;}
            if(r.op==='replace') {const old=el('race');const next=old.cloneNode();old.replaceWith(next);return true;}
            if(r.op==='duplicate') {const n=document.createElement('button');n.id='invoke';n.textContent='Çalıştır';n.dataset.duplicate='1';document.body.append(n);return true;}
            if(r.op==='unduplicate') {document.querySelector('[data-duplicate]').remove();return true;}
            if(r.op==='bounds') {
                const e=el(r.id),b=e.getBoundingClientRect();return {x:Math.floor(b.x+b.width/2),y:Math.floor(b.y+b.height/2)};
            }
            if(r.op==='frameBounds') {
                const f=el('frame'),a=f.getBoundingClientRect(),b=f.contentDocument.getElementById('frame-input').getBoundingClientRect();
                return {x:Math.floor(a.x+f.clientLeft+b.x+b.width/2),y:Math.floor(a.y+f.clientTop+b.y+b.height/2)};
            }
            if(r.op==='hugeTree') {const host=document.createElement('div');host.id='huge';const frag=document.createDocumentFragment();for(let i=0;i<10001;i++)frag.append(document.createElement('span'));host.append(frag);document.body.append(host);return true;}
            if(r.op==='clearHuge') {el('huge').remove();return true;}
            if(r.op==='crossFrame') {const f=document.createElement('iframe');f.id='cross';f.src=r.url;document.body.append(f);return true;}
            if(r.op==='clearCross') {el('cross').remove();return true;}
            return null;
        }
        """;

    public static async Task<int> RunAsync(string outputFolder)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        Results.Clear();
        Root = Path.GetFullPath(outputFolder);
        Directory.CreateDirectory(Path.Combine(Root, "sonuc"));
        BrowserIdentity? identity = null; string? cleanup = null;
        try
        {
            await using var server = new FixtureServer(Path.Combine(AppContext.BaseDirectory, "electron-fixture"));
            await using var other = new FixtureServer(Path.Combine(AppContext.BaseDirectory, "electron-fixture"));
            Url = new Uri(server.Origin, "/index.html"); Origin = server.Origin.GetLeftPart(UriPartial.Authority);
            string edge = new[] { @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe", @"C:\Program Files\Microsoft\Edge\Application\msedge.exe" }
                .First(File.Exists);
            Browser = await BrowserSession.LaunchFixtureHeadlessAsync(edge, Path.Combine(Root, "sonuc", "profiller"), Url);
            identity = Browser.Identity;
            await File.WriteAllTextAsync(Path.Combine(Root, "sonuc", "baslatilan-surec.json"), JsonSerializer.Serialize(new {
                identity, Browser.Endpoint, Browser.OwnedProfile, headless = true, userDataDirIsolated = true,
                testRuntime = Environment.Version.ToString(), electronTested = false, testOnlyNoSandbox = true,
                gpuInBrowserProcess = true, singleProcess = false
            }, Json));
            string? targetId = null;
            using (var startup = new CancellationTokenSource(10_000))
            {
                while (targetId == null)
                {
                    var pages = await Browser.ListPagesAsync(startup.Token);
                    targetId = pages.Where(p => p.Url == Url.AbsoluteUri).Select(p => p.TargetId).SingleOrDefault();
                    if (targetId == null) await Task.Delay(50, startup.Token);
                }
            }
            Adapter = await BindReadyAsync(targetId);
            await SuiteAsync(other.Origin);
            await SharedRunnerSuiteAsync();
            await TraceSuiteAsync();
        }
        catch (Exception ex) { Results.Add(new("Test altyapısı", false, ex.ToString(), null, 0)); Console.WriteLine("ALTYAPI HATASI: " + ex); }
        finally
        {
            if (Adapter != null) await Adapter.DisposeAsync();
            if (Browser != null)
            {
                await Browser.DisposeAsync(); cleanup = Browser.CleanupNotice;
                await Test("Yalnız başlatılan süreç kapatıldı ve geçici profil temizlendi", () => {
                    bool alive;
                    try { alive = BrowserSession.ReadProcessIdentity(identity!.Process.ProcessId) == identity.Process; } catch (ArgumentException) { alive = false; }
                    Require(!alive, "Başlatılan süreç hâlâ çalışıyor.");
                    Require(!Directory.Exists(Browser.OwnedProfile), "Geçici profil silinemedi: " + cleanup);
                    return Task.FromResult<object?>(new { alive, cleanup, profileExists = Directory.Exists(Browser.OwnedProfile) });
                });
            }
            var document = new { tarihUtc = DateTimeOffset.UtcNow, framework = ".NET 8", runtime = Environment.Version.ToString(),
                gercekElectronDenendi = false, testteNoSandbox = true, normalSandboxBaslatmaDogrulandi = false, hedef = identity, toplam = Results.Count, gecen = Results.Count(t => t.Gecti),
                kalan = Results.Count(t => !t.Gecti), temizleme = cleanup, kontroller = Results };
            string output = JsonSerializer.Serialize(document, Json);
            await File.WriteAllTextAsync(Path.Combine(Root, "sonuc", "results.json"), output);
            await File.WriteAllTextAsync(Path.Combine(Root, "sonuc", "results-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff") + ".json"), output);
            Console.WriteLine($"SONUÇ: {Results.Count(t => t.Gecti)}/{Results.Count} geçti; {Results.Count(t => !t.Gecti)} kaldı. Gerçek Electron denenmedi.");
        }
        return Results.All(t => t.Gecti) ? 0 : 1;
    }

    private static void Require(bool condition, string error) { if (!condition) throw new Exception(error); }
    private static void Status(RunResult r, RunStatus status) => Require(r.Status == status, $"Beklenen {status}, gelen {r.Status}: {r.Message}");
    private static int N(JsonElement e, string name) => e.GetProperty(name).GetInt32();
    private static string V(JsonElement e, string name) => e.GetProperty(name).GetString()!;
    private static ElementSelector S(string css, string role = "", string name = "") => new(css, role, name, Origin);
    private static MacroStep Step(StepKind kind, string css, string text = "", int ms = 3000, string role = "", string name = "")
        => new(kind, S(css, role, name), text, ms);
    private static async Task Test(string name, Func<Task<object?>> body)
    {
        var watch = Stopwatch.StartNew();
        try { var evidence = await body(); Results.Add(new(name, true, null, evidence, watch.ElapsedMilliseconds)); Console.WriteLine("GEÇTİ • " + name); }
        catch (Exception ex) { Results.Add(new(name, false, ex.ToString(), null, watch.ElapsedMilliseconds)); Console.WriteLine("KALDI • " + name + " • " + ex.Message); }
    }
    private static async Task<JsonElement> HarnessAsync(ElectronAdapter adapter, string op, string? value = null, string? id = null, string? url = null)
    {
        using var timeout = new CancellationTokenSource(5000);
        var global = await Browser.Cdp.SendAsync("Runtime.evaluate", new { expression = "globalThis", returnByValue = false }, adapter.SessionId, timeout.Token);
        string objectId = global.GetProperty("result").GetProperty("objectId").GetString()!;
        try
        {
            var result = await Browser.Cdp.SendAsync("Runtime.callFunctionOn", new { objectId, functionDeclaration = Harness,
                arguments = new[] { new { value = new { op, value, id, url } } }, returnByValue = true }, adapter.SessionId, timeout.Token);
            if (result.TryGetProperty("exceptionDetails", out var error)) throw new Exception("Fixture hatası: " + error);
            return result.GetProperty("result").GetProperty("value").Clone();
        }
        finally { await Browser.Cdp.SendAsync("Runtime.releaseObject", new { objectId }, adapter.SessionId, timeout.Token); }
    }
    private static Task<JsonElement> Read() => HarnessAsync(Adapter, "read");
    private static async Task<ElectronAdapter> BindReadyAsync(string targetId)
    {
        using var timeout = new CancellationTokenSource(10_000);
        while (true)
        {
            timeout.Token.ThrowIfCancellationRequested();
            ElectronAdapter? a = null;
            try
            {
                a = await Browser.BindPageAsync(targetId, timeout.Token);
                if (a.Page.Origin == Origin && (await HarnessAsync(a, "ready")).GetBoolean()) return a;
            }
            catch (Exception) when (!timeout.IsCancellationRequested) { }
            if (a != null) await a.DisposeAsync();
            await Task.Delay(50, timeout.Token);
        }
    }
    private static async Task<ElectronAdapter> NewPage()
    {
        var created = await Browser.Cdp.SendAsync("Target.createTarget", new { url = Url.AbsoluteUri, background = true });
        return await BindReadyAsync(created.GetProperty("targetId").GetString()!);
    }
    private static Task<JsonElement> ClosePage(ElectronAdapter a) => Browser.Cdp.SendAsync("Target.closeTarget", new { targetId = a.Page.TargetId });

    private static async Task SuiteAsync(Uri secondOrigin)
    {
        await Test("OS PID, başlangıç zamanı, exe ve CDP tarayıcı kimliği", async () => {
            Require(Browser.Identity.Process == BrowserSession.ReadProcessIdentity(Browser.Identity.Process.ProcessId), "OS süreç kimliği uyuşmuyor.");
            Require(Browser.Identity.Product.Length > 0 && Browser.Identity.ProtocolVersion.Length > 0, "Tarayıcı sürümü boş.");
            var r = await Adapter.RunAsync(new[] { Step(StepKind.WaitForElement, "#input") }); Status(r, RunStatus.Verified);
            return new { Browser.Identity, Adapter.Page, sonuc = r };
        });
        await Test("file:// belgesinde # rotası kimliği değiştirmez, başka dosya değiştirir", () => {
            string a = BrowserSession.OriginOf("file:///C:/app/dist/index.html#/onboarding");
            Require(a == BrowserSession.OriginOf("file:///C:/app/dist/index.html#/workspace/x"), "Aynı belgedeki hash rotası kimliği değiştirdi.");
            Require(a == BrowserSession.OriginOf("file:///C:/app/dist/index.html"), "Hash'siz adres farklı sayıldı.");
            Require(a != BrowserSession.OriginOf("file:///C:/app/dist/other.html#/onboarding"), "Başka dosya aynı sayıldı.");
            return Task.FromResult<object?>(a);
        });
        await Test("Uzak CDP hostu ağ erişiminden önce reddedilir", async () => {
            foreach (string host in new[] { "192.0.2.1", "example.com", "127.0.0.2", "localhost" }) {
                try { await BrowserSession.AttachAsync(new Uri($"http://{host}:9222"), Browser.Identity.Process, true); throw new Exception("Uzak host kabul edildi."); }
                catch (MotorException ex) { Require(ex.Message.Contains("127.0.0.1"), ex.Message); }
            }
            CdpConnection.ValidateLoopback(new Uri("http://[::1]:9222"), "http"); return new { reddedilen = 4, ipv6LoopbackKabul = true };
        });
        await Test("Mevcut debug hedefine açık izin zorunlu", async () => {
            try { await BrowserSession.AttachAsync(Browser.Endpoint, Browser.Identity.Process, false); throw new Exception("İzinsiz bağlantı kabul edildi."); }
            catch (MotorException ex) { Require(ex.Message.Contains("açık kullanıcı izni"), ex.Message); return ex.Message; }
        });
        await Test("Yanlış süreç başlangıç zamanı reddedilir", async () => {
            try { await BrowserSession.AttachAsync(Browser.Endpoint, Browser.Identity.Process with { StartTimeUtcTicks = 1 }, true); throw new Exception("Yanlış kimlik kabul edildi."); }
            catch (MotorException ex) { Require(ex.Message.Contains("kimliği değişti"), ex.Message); return ex.Message; }
        });
        await Test("Yanlış exe yolu reddedilir", async () => {
            try { await BrowserSession.AttachAsync(Browser.Endpoint, Browser.Identity.Process with { ExecutablePath = @"C:\yanlis.exe" }, true); throw new Exception("Yanlış exe kabul edildi."); }
            catch (MotorException ex) { Require(ex.Message.Contains("kimliği değişti"), ex.Message); return ex.Message; }
        });
        await Test("CDP PID başka süreç olamaz", async () => {
            try { await BrowserSession.AttachAsync(Browser.Endpoint, BrowserSession.ReadProcessIdentity(Environment.ProcessId), true); throw new Exception("Yanlış PID kabul edildi."); }
            catch (MotorException ex) { Require(ex.Message.Contains("PID"), ex.Message); return ex.Message; }
        });
        await Test("İzinli bağlantının kapatılması hedef süreci kapatmaz", async () => {
            var a = await BrowserSession.AttachAsync(Browser.Endpoint, Browser.Identity.Process, true); await a.DisposeAsync();
            Require(BrowserSession.ReadProcessIdentity(Browser.Identity.Process.ProcessId) == Browser.Identity.Process, "Bağlanılan süreç kapatıldı."); return true;
        });
        await Test("İnceleme semantik seçicileri ve belirsizlik bilgisini verir", async () => {
            var inspect = await Adapter.InspectAsync();
            Require(inspect.Elements.Any(e => e.Selector.Css == "#input" && e.Selector.Role == "textbox" && e.Selector.Name == "Metin"), "Metin seçicisi eksik.");
            Require(inspect.Elements.Count(e => e.Selector.Name == "Aynı" && e.Ambiguous) == 2, "Belirsiz seçiciler işaretlenmedi.");
            Require(inspect.Elements.Any(e => e.Selector.Frames.Count == 1), "Iframe öğesi eksik."); return inspect;
        });
        await Test("SetText input: değer ve input/change olayları", async () => {
            var before = await Read(); var r = await Adapter.RunAsync(new[] { Step(StepKind.SetText, "#input", "merhaba Türkçe ıİşğüçö") }); Status(r, RunStatus.Verified);
            var after = await Read(); Require(V(after,"input") == "merhaba Türkçe ıİşğüçö" && N(after,"inputEvents") == N(before,"inputEvents")+1 && N(after,"changeEvents") == N(before,"changeEvents")+1, "Değer veya olay sayısı yanlış."); return new { r, after };
        });
        await Test("AppendText eski değeri korur", async () => {
            string before = V(await Read(),"input"); var r = await Adapter.RunAsync(new[] { Step(StepKind.AppendText,"#input"," + ek") }); Status(r,RunStatus.Verified);
            Require(V(await Read(),"input") == before+" + ek", "Eklenen değer yanlış."); return r;
        });
        await Test("ClearText input alanını temizler", async () => {
            var r=await Adapter.RunAsync(new[] { Step(StepKind.ClearText,"#input") }); Status(r,RunStatus.Verified); Require(V(await Read(),"input")=="","Temizlenmedi."); return r;
        });
        await Test("Textarea SetText, AppendText ve ClearText olayları", async () => {
            var before=await Read(); var r=await Adapter.RunAsync(new[] { Step(StepKind.SetText,"#textarea","bir\niki"),Step(StepKind.AppendText,"#textarea","\nüç"),Step(StepKind.WaitForText,"#textarea","bir\niki\nüç"),Step(StepKind.ClearText,"#textarea") }); Status(r,RunStatus.Verified);
            var after=await Read(); Require(V(after,"textarea")=="" && N(after,"textareaEvents")==N(before,"textareaEvents")+3,"Textarea olay/değer hatası."); return new {r,after};
        });
        await Test("Contenteditable SetText, AppendText ve ClearText", async () => {
            var before=await Read(); var r=await Adapter.RunAsync(new[] { Step(StepKind.SetText,"#editable","düzen"),Step(StepKind.AppendText,"#editable","lendi"),Step(StepKind.WaitForText,"#editable","düzenlendi"),Step(StepKind.ClearText,"#editable") }); Status(r,RunStatus.Verified);
            var after=await Read(); Require(V(after,"editable")=="" && N(after,"editableEvents")==N(before,"editableEvents")+3,"Contenteditable olay/değer hatası."); return new {r,after};
        });
        await Test("React benzeri kontrollü input: native setter ve model olayı", async () => {
            var r=await Adapter.RunAsync(new[] { Step(StepKind.SetText,"#controlled","kontrollü model") }); Status(r,RunStatus.Verified);
            var s=await Read(); Require(V(s,"controlledModel")=="kontrollü model" && V(s,"controlled")=="kontrollü model" && N(s,"controlledEvents")==1 && N(s,"controlledOwnSetter")==0,"Kontrollü model güncellenmedi."); return new {r,s};
        });
        await Test("Kullanıcı metni kod olarak çalıştırılmaz", async () => {
            const string payload="'); window.__injected=true; // \" ` ${x} \\ \nTürkçe";
            var r=await Adapter.RunAsync(new[] { Step(StepKind.SetText,"#textarea",payload) }); Status(r,RunStatus.Verified);
            var s=await Read(); Require(V(s,"textarea")==payload && !s.GetProperty("injected").GetBoolean(),"Veri kod olarak çalıştı."); return r;
        });
        await Test("InvokeElement sonuç koşuluyla geri okunur", async () => {
            int count=N(await Read(),"clicks"); var step=Step(StepKind.InvokeElement,"#invoke") with { After=new(S("#status"),"çalıştı "+(count+1)) };
            var r=await Adapter.RunAsync(new[]{step}); Status(r,RunStatus.Verified); Require(N(await Read(),"clicks")==count+1,"Tıklama sayısı yanlış."); return r;
        });
        await Test("InvokeElement sonuç koşulu yoksa Dispatched", async () => {
            int n=N(await Read(),"clicks");var r=await Adapter.RunAsync(new[]{Step(StepKind.InvokeElement,"#invoke")});Status(r,RunStatus.Dispatched);Require(N(await Read(),"clicks")==n+1,"Tıklama yok.");return r;
        });
        await Test("WaitForText geri okuma", async () => {
            var r=await Adapter.RunAsync(new[]{Step(StepKind.WaitForText,"#status","çalıştı")});Status(r,RunStatus.Verified);return r;
        });
        await Test("ToggleOn ve ToggleOff: aynı durum tekrar gönderilmez", async () => {
            int n=N(await Read(),"checks");var r=await Adapter.RunAsync(new[]{Step(StepKind.ToggleOn,"#check"),Step(StepKind.ToggleOn,"#check"),Step(StepKind.ToggleOff,"#check"),Step(StepKind.ToggleOff,"#check")});Status(r,RunStatus.Verified);
            var s=await Read();Require(!s.GetProperty("check").GetBoolean() && N(s,"checks")==n+2 && !r.Steps[1].Sent && !r.Steps[3].Sent,"Gereksiz toggle gönderildi.");return new {r,s};
        });
        await Test("Gizli (etiketiyle gösterilen) radio: seçim etiketle yapılır, durum girişten okunur", async () => {
            var ins=await Adapter.InspectAsync(); var a=ins.Elements.Single(e=>e.Selector.Name=="Plan A");
            Require(a.Visible && a.Width>0 && a.Selector.Role=="radio","Etiketli gizli radio görünür/boyutlu listelenmedi.");
            int n=N(await Read(),"planChanges");
            var r=await Adapter.RunAsync(new[]{Step(StepKind.SelectItem,"#plan-b",name:"Plan B",role:"radio"),Step(StepKind.SelectItem,"#plan-b",name:"Plan B",role:"radio"),Step(StepKind.ToggleOn,"#plan-a",name:"Plan A",role:"radio")});Status(r,RunStatus.Verified);
            var s=await Read();Require(V(s,"plan")=="a" && N(s,"planChanges")==n+2 && !r.Steps[1].Sent,"Radio seçimi yanlış.");
            var off=await Adapter.RunAsync(new[]{Step(StepKind.ToggleOff,"#plan-a",name:"Plan A",role:"radio")});Status(off,RunStatus.Unsupported);
            var c=await Adapter.RunAsync(new[]{Step(StepKind.ToggleOn,"#styled-check"),Step(StepKind.ToggleOff,"#styled-check")});Status(c,RunStatus.Verified);
            Require(!(await Read()).GetProperty("styledCheck").GetBoolean(),"Gizli onay kutusu yanlış.");
            var hit=await Adapter.InspectPointAsync((int)(a.X+a.Width/2),(int)(a.Y+a.Height/2));
            Require(hit.Selector.Role=="radio" && hit.Selector.Name=="Plan A","Etiket noktası kontrole çözülmedi: "+hit.Selector.Css);
            var orphan=await Adapter.RunAsync(new[]{Step(StepKind.ToggleOn,"#orphan-check",ms:400)});Status(orphan,RunStatus.Failed);
            Require(orphan.Message.Contains("görünür olmadı"),"Gizli öğe mesajı yanıltıcı: "+orphan.Message);
            return new{r,off,c,orphan};
        });
        await Test("confirm açan tıklama Dispatched döner; açıkken işlem reddedilir; diyalog adımı metni doğrular", async () => {
            var sw=System.Diagnostics.Stopwatch.StartNew();
            var r=await Adapter.RunAsync(new[]{Step(StepKind.InvokeElement,"#confirm-btn")});Status(r,RunStatus.Dispatched);
            try{
            Require(r.Steps[0].Message.Contains("confirm") && r.Steps[0].Sent && sw.ElapsedMilliseconds<2500,"Diyalog açan tıklama bekletildi veya tanınmadı: "+r.Steps[0].Message);
            var refuse=System.Diagnostics.Stopwatch.StartNew();
            try{await Adapter.InspectAsync();throw new Exception("Diyalog açıkken inceleme kabul edildi.");}catch(MotorException ex){Require(ex.Message.Contains("diyaloğu açık") && refuse.ElapsedMilliseconds<1000,ex.Message+" ("+refuse.ElapsedMilliseconds+" ms)");}
            var wrong=await Adapter.RunAsync(new[]{new MacroStep(StepKind.AcceptDialog,null,"Kaydedilsin",1000)});Status(wrong,RunStatus.Failed);Require(!wrong.Steps[0].Sent,"Yanlış diyalog yanıtlandı.");
            var no=await Adapter.RunAsync(new[]{new MacroStep(StepKind.DismissDialog,null,"Silinsin",2000),Step(StepKind.WaitForText,"#confirm-out","hayır")});Status(no,RunStatus.Verified);
            var yes=await Adapter.RunAsync(new[]{Step(StepKind.InvokeElement,"#confirm-btn"),new MacroStep(StepKind.AcceptDialog,null,"Silinsin",2000),Step(StepKind.WaitForText,"#confirm-out","evet")});Status(yes,RunStatus.Dispatched);
            Require(yes.Steps.Count==3 && yes.Steps[2].Status==RunStatus.Verified,"Onay zinciri tamamlanmadı: "+yes.Message);
            var none=await Adapter.RunAsync(new[]{new MacroStep(StepKind.AcceptDialog,null,"",400)});Status(none,RunStatus.Failed);
            return new{r,no,yes,none};
            } finally { await Adapter.RunAsync(new[]{new MacroStep(StepKind.DismissDialog,null,"",300)}); }
        });
        await Test("Adım zaman aşımları paylaşılan WebSocket'i kapatmaz", async () => {
            // ClientWebSocket aborts the whole socket when a token cancels an in-flight send; step deadlines must never reach it.
            var missing=Step(StepKind.WaitForElement,"#motor-olmayan",ms:100);
            for(int i=0;i<150;i++){var m=await Adapter.RunAsync(new[]{missing});Status(m,RunStatus.Failed);Require(!m.Message.Contains("bağlantı"),"Bağlantı koptu: "+m.Message);}
            var r=await Adapter.RunAsync(new[]{Step(StepKind.WaitForElement,"#input")});Status(r,RunStatus.Verified);return r;
        });
        await Test("role=switch aç/kapat geri okunur", async () => {
            int n=N(await Read(),"switches");var r=await Adapter.RunAsync(new[]{Step(StepKind.ToggleOn,"#switch"),Step(StepKind.ToggleOn,"#switch"),Step(StepKind.ToggleOff,"#switch")});Status(r,RunStatus.Verified);
            var s=await Read();Require(V(s,"switchState")=="false" && N(s,"switches")==n+2,"Switch yanlış.");return r;
        });
        await Test("Adsız aynı öğeler konumsal seçici alır ama belirsiz işaretli kalır; etiketsiz select seçenek metniyle adlanmaz; aynı seçim tekrar gönderilmez", async () => {
            var ins=await Adapter.InspectAsync();
            var icons=ins.Elements.Where(e=>e.Selector.Css.StartsWith("#icons") && e.Selector.Role is "button" or "combobox").ToArray();
            Require(icons.Length==4 && icons.All(e=>e.Ambiguous) && icons.Select(e=>e.Selector.Css).Distinct().Count()==4,"Konumsal seçici üretilmedi veya belirsizlik işareti kalktı: "+string.Join(" | ",icons.Select(e=>e.Selector.Css)));
            var selects=icons.Where(e=>e.Selector.Role=="combobox").ToArray();
            Require(selects.Length==2 && selects.All(e=>e.Selector.Name==""),"Etiketsiz select seçenek metniyle adlandı.");
            var second=icons.First(e=>e.Selector.Role=="button" && e.Selector.Css.EndsWith("button:nth-of-type(2)"));
            var r=await Adapter.RunAsync(new[]{new MacroStep(StepKind.InvokeElement,second.Selector),new MacroStep(StepKind.SelectItem,selects[1].Selector,"Mavi"),new MacroStep(StepKind.SelectItem,selects[1].Selector,"Mavi")});Status(r,RunStatus.Dispatched);
            var s=await Read();Require(!s.TryGetProperty("icon1",out _) && N(s,"icon2")==1,"Yanlış simge düğmesine tıklandı.");
            Require(r.Steps[1].Sent && !r.Steps[2].Sent && r.Steps[2].Status==RunStatus.Verified,"Aynı seçim tekrar gönderildi.");
            return r;
        });
        await Test("Rolsüz tıklanabilir div (cursor:pointer) listelenir, durum metni adı değiştirmez; gizli input listelenmez", async () => {
            var ins=await Adapter.InspectAsync();
            Require(!ins.Elements.Any(e=>e.Selector.Css.Contains("gizli")),"Gizli input listelendi.");
            var skill=ins.Elements.SingleOrDefault(e=>e.Selector.Role=="clickable" && e.Selector.Name=="Web arama") ?? throw new Exception("Tıklanabilir div listelenmedi: "+string.Join(" | ",ins.Elements.Where(e=>e.Selector.Role=="clickable").Select(e=>e.Selector.Name)));
            var stateSel=new ElementSelector(".skill .st","","",skill.Selector.Origin);
            var r=await Adapter.RunAsync(new[]{new MacroStep(StepKind.InvokeElement,skill.Selector){After=new Postcondition(stateSel,"Açık")},new MacroStep(StepKind.InvokeElement,skill.Selector){After=new Postcondition(stateSel,"Kapalı")}});
            Status(r,RunStatus.Verified);Require(N(await Read(),"skillClicks")==2,"Tıklama sayısı yanlış.");
            var hit=await Adapter.InspectPointAsync((int)(skill.X+3),(int)(skill.Y+skill.Height/2));
            Require(hit.Selector.Role=="clickable" && hit.Selector.Name=="Web arama","Noktadan seçim iç span'e düştü: "+hit.Selector.Css);
            return r;
        });
        await Test("SelectItem yerel select: değer ve olay", async () => {
            int n=N(await Read(),"selections");var r=await Adapter.RunAsync(new[]{Step(StepKind.SelectItem,"#select","İki")});Status(r,RunStatus.Verified);
            var s=await Read();Require(V(s,"selected")=="b" && N(s,"selections")==n+1,"Select yanlış.");return new {r,s};
        });
        await Test("SelectItem role=option: seçilme durumu", async () => {
            int n=N(await Read(),"optionClicks");var r=await Adapter.RunAsync(new[]{Step(StepKind.SelectItem,"#custom-option"),Step(StepKind.SelectItem,"#custom-option")});Status(r,RunStatus.Verified);
            var s=await Read();Require(V(s,"optionSelected")=="true" && N(s,"optionClicks")==n+1,"Özel seçenek yanlış.");return r;
        });
        await Test("SelectItem yerel option öğesini doğrudan seçer", async () => {
            int n=N(await Read(),"selections");var selector=S("#select option[value=c]","option","Üç");
            var r=await Adapter.RunAsync(new[]{new MacroStep(StepKind.SelectItem,selector)});Status(r,RunStatus.Verified);
            var s=await Read();Require(V(s,"selected")=="c" && N(s,"selections")==n+1,"Yerel option seçilemedi.");return new {r,s};
        });
        await Test("Tek satırlı input normalizasyonu Uncertain; tekrar yok", async () => {
            int n=N(await Read(),"inputEvents");var r=await Adapter.RunAsync(new[]{Step(StepKind.SetText,"#input","bir\niki")});Status(r,RunStatus.Uncertain);
            var s=await Read();Require(V(s,"input")=="biriki" && N(s,"inputEvents")==n+1,"Normalizasyon sonrası tekrarlandı veya doğrulanmış sayıldı.");return new {r,s};
        });
        await Test("ScrollIntoView uzun listenin uzak öğesini getirir", async () => {
            var r=await Adapter.RunAsync(new[]{Step(StepKind.ScrollIntoView,"#row-79")});Status(r,RunStatus.Verified);var s=await Read();Require(N(s,"listTop")>0,"Liste kaymadı.");return new {r,listTop=N(s,"listTop")};
        });
        await Test("Delay ve hedef kimliği doğrulaması", async () => {
            var watch=Stopwatch.StartNew();var r=await Adapter.RunAsync(new[]{new MacroStep(StepKind.Delay,Text:"150",TimeoutMs:1000)});Status(r,RunStatus.Verified);Require(watch.ElapsedMilliseconds>=145,"Gecikme uygulanmadı.");return new {r,elapsed=watch.ElapsedMilliseconds};
        });
        await Test("Unsupported açık sonuç döner", async () => {var r=await Adapter.RunAsync(new[]{new MacroStep(StepKind.Unsupported)});Status(r,RunStatus.Unsupported);return r;});
        await Test("Belirsiz seçici reddedilir; iki düğmeye de tıklanmaz", async () => {
            int n=N(await Read(),"ambiguousClicks");var r=await Adapter.RunAsync(new[]{Step(StepKind.InvokeElement,"button",role:"button",name:"Aynı")});Status(r,RunStatus.Failed);
            Require(r.Message.Contains("Seçici birden fazla öğeyle eşleşiyor") && !r.Steps[0].Sent && N(await Read(),"ambiguousClicks")==n,"Belirsiz seçici gönderildi.");return r;
        });
        await Test("Adlı bölümler aynı adlı düğmeleri ayırır", async () => {
            var inspect=await Adapter.InspectAsync();var left=inspect.Elements.Single(e=>e.Selector.Name=="Uygula" && e.Selector.Css.Contains("Sol bölüm"));var right=inspect.Elements.Single(e=>e.Selector.Name=="Uygula" && e.Selector.Css.Contains("Sağ bölüm"));
            var before=await Read();var r=await Adapter.RunAsync(new[]{new MacroStep(StepKind.InvokeElement,left.Selector),new MacroStep(StepKind.InvokeElement,right.Selector)});Status(r,RunStatus.Dispatched);
            var after=await Read();Require(N(after,"left")==N(before,"left")+1 && N(after,"right")==N(before,"right")+1,"Yanlış bölüme gidildi.");return new {left,right,r};
        });
        await Test("Kayıttan sonra çoğalan seçici yeniden tekil çözülür", async () => {
            var saved=(await Adapter.InspectAsync()).Elements.Single(e=>e.Selector.Css=="#invoke").Selector;int n=N(await Read(),"clicks");await HarnessAsync(Adapter,"duplicate");
            try {var r=await Adapter.RunAsync(new[]{new MacroStep(StepKind.InvokeElement,saved)});Status(r,RunStatus.Failed);Require(r.Message.Contains("birden fazla") && N(await Read(),"clicks")==n,"Çoğalan seçici kabul edildi.");return r;}
            finally {await HarnessAsync(Adapter,"unduplicate");}
        });
        await Test("1,5 saniye sonra gelen öğe beklenir ve bir kez tıklanır", async () => {
            int n=N(await Read(),"lateClicks");var watch=Stopwatch.StartNew();var r=await Adapter.RunAsync(new[]{Step(StepKind.InvokeElement,"#late-start"),Step(StepKind.WaitForElement,"#late",ms:4000),Step(StepKind.InvokeElement,"#late")});Status(r,RunStatus.Dispatched);
            Require(N(await Read(),"lateClicks")==n+1 && watch.ElapsedMilliseconds>=1400,"Geç öğe beklenmedi.");return new {r,elapsed=watch.ElapsedMilliseconds};
        });
        await Test("WaitForElementGone kaldırılan öğeyi doğrular", async () => {
            var r=await Adapter.RunAsync(new[]{Step(StepKind.InvokeElement,"#remove"),Step(StepKind.WaitForElementGone,"#late")});Status(r,RunStatus.Dispatched);Require(r.Steps[1].Status==RunStatus.Verified,"Kaybolma doğrulanmadı.");return r;
        });
        await Test("Bekleme zaman aşımı Failed; sonraki adım çalışmaz", async () => {
            int n=N(await Read(),"clicks");var r=await Adapter.RunAsync(new[]{Step(StepKind.WaitForElement,"#never",ms:250),Step(StepKind.InvokeElement,"#invoke")});Status(r,RunStatus.Failed);
            Require(r.Message.Contains("250 ms") && r.Steps.Count==1 && N(await Read(),"clicks")==n,"Timeout iptal sayıldı veya makro sürdü.");return r;
        });
        await Test("WaitForText zaman aşımı Failed", async () => {var r=await Adapter.RunAsync(new[]{Step(StepKind.WaitForText,"#status","asla gelmez",200)});Status(r,RunStatus.Failed);Require(r.Message.Contains("200 ms"),"Süre mesajda yok.");return r;});
        await Test("WaitForElementGone zaman aşımı Failed", async () => {var r=await Adapter.RunAsync(new[]{Step(StepKind.WaitForElementGone,"#input",ms:200)});Status(r,RunStatus.Failed);return r;});
        await Test("Eylem kendi süresinde geç öğeyi bekler", async () => {
            int n=N(await Read(),"lateClicks");var r=await Adapter.RunAsync(new[]{Step(StepKind.InvokeElement,"#late-start"),Step(StepKind.InvokeElement,"#late",ms:4000)});Status(r,RunStatus.Dispatched);Require(N(await Read(),"lateClicks")==n+1,"Eylem öğeyi beklemedi.");return r;
        });
        await Test("Eksik eylem hedefi: Failed ve gönderilmedi", async () => {var r=await Adapter.RunAsync(new[]{Step(StepKind.InvokeElement,"#never",ms:200)});Status(r,RunStatus.Failed);Require(!r.Steps[0].Sent,"Gönderilmiş sayıldı.");return r;});
        await Test("Gönderim sonrası değişen değer: Uncertain, sayaç 1, devam ve tekrar yok", async () => {
            var before=await Read();var r=await Adapter.RunAsync(new[]{Step(StepKind.SetText,"#normalize","makro değeri"),Step(StepKind.InvokeElement,"#invoke")});Status(r,RunStatus.Uncertain);
            await Task.Delay(150);var after=await Read();Require(N(after,"normalizeWrites")==N(before,"normalizeWrites")+1 && N(after,"clicks")==N(before,"clicks") && r.Steps.Count==1 && V(after,"normalize")=="uygulama değiştirdi","Tekrar veya sonraki adım çalıştı.");return new {r,before,after};
        });
        await Test("Son okuma ile yazma arasında değişen değer gönderilmez", async () => {
            int n=N(await Read(),"raceWrites");Adapter.BeforeMutationForTest=async()=>{await HarnessAsync(Adapter,"race","kullanıcı yazdı");};
            try {var r=await Adapter.RunAsync(new[]{Step(StepKind.SetText,"#race","makro")});Status(r,RunStatus.Failed);var s=await Read();Require(!r.Steps[0].Sent && V(s,"race")=="kullanıcı yazdı" && N(s,"raceWrites")==n,"Yarışan değer ezildi.");return new {r,s};}
            finally {Adapter.BeforeMutationForTest=null;}
        });
        await Test("Yazmadan önce aynı seçiciyle değiştirilen DOM düğümü reddedilir", async () => {
            Adapter.BeforeMutationForTest=async()=>{await HarnessAsync(Adapter,"replace");};
            try {var r=await Adapter.RunAsync(new[]{Step(StepKind.SetText,"#race","ezme")});Status(r,RunStatus.Failed);Require(!r.Steps[0].Sent && r.Message.Contains("kimliği değişti"),"Yeni düğüme yazıldı.");return r;}
            finally {Adapter.BeforeMutationForTest=null;}
        });
        await Test("Iframe seçicisiyle metin yazma ve olay geri okuması", async () => {
            var selector=(await Adapter.InspectAsync()).Elements.Single(e=>e.Selector.Css=="#frame-input").Selector;var before=await Read();
            var r=await Adapter.RunAsync(new[]{new MacroStep(StepKind.SetText,selector,"çerçeveye yazıldı")});Status(r,RunStatus.Verified);var after=await Read();Require(V(after,"frameInput")=="çerçeveye yazıldı" && N(after,"frameEvents")==N(before,"frameEvents")+1,"Iframe modeli değişmedi.");return new {r,selector};
        });
        await Test("Iframe içindeki düğme çağrılır", async () => {
            var selector=(await Adapter.InspectAsync()).Elements.Single(e=>e.Selector.Css=="#frame-button").Selector;int n=N(await Read(),"frameClicks");var r=await Adapter.RunAsync(new[]{new MacroStep(StepKind.InvokeElement,selector)});Status(r,RunStatus.Dispatched);Require(N(await Read(),"frameClicks")==n+1,"Iframe tıklanmadı.");return r;
        });
        await Test("DOM.getNodeForLocation ile ana sayfadan noktadan seçim", async () => {
            Status(await Adapter.RunAsync(new[]{Step(StepKind.ScrollIntoView,"#invoke")}),RunStatus.Verified);var point=await HarnessAsync(Adapter,"bounds",id:"invoke");var selected=await Adapter.InspectPointAsync(N(point,"x"),N(point,"y"));
            Require(selected.Selector.Css=="#invoke" && selected.Selector.Role=="button" && selected.Selector.Name=="Çalıştır","Noktadan yanlış öğe alındı: "+JsonSerializer.Serialize(new {point,selected}));return selected;
        });
        await Test("DOM.getNodeForLocation iframe içinden seçici üretir", async () => {
            Status(await Adapter.RunAsync(new[]{Step(StepKind.ScrollIntoView,"#frame")}),RunStatus.Verified);var point=await HarnessAsync(Adapter,"frameBounds");var selected=await Adapter.InspectPointAsync(N(point,"x"),N(point,"y"));
            Require(selected.Selector.Css=="#frame-input" && selected.Selector.Frames.Count==1,"Iframe nokta seçimi yanlış: "+JsonSerializer.Serialize(new {point,selected}));return selected;
        });
        await Test("Salt okunur alana yazma reddedilir", async () => {var r=await Adapter.RunAsync(new[]{Step(StepKind.SetText,"#readonly","ezme")});Status(r,RunStatus.Failed);Require(!r.Steps[0].Sent,"Salt okunur alana gönderildi.");return r;});
        await Test("Pasif düğmeye tıklama reddedilir", async () => {var r=await Adapter.RunAsync(new[]{Step(StepKind.InvokeElement,"#locked")});Status(r,RunStatus.Failed);Require(!r.Steps[0].Sent,"Pasif düğmeye gönderildi.");return r;});
        await Test("Gizli öğe yok sayılır", async () => {var r=await Adapter.RunAsync(new[]{Step(StepKind.WaitForElementGone,"#hidden")});Status(r,RunStatus.Verified);return r;});
        await Test("Adım süre sınırları 100–30000 ms", async () => {
            foreach(int ms in new[]{99,30001}){var r=await Adapter.RunAsync(new[]{Step(StepKind.SetText,"#input","yanlış",ms)});Status(r,RunStatus.Failed);Require(!r.Steps[0].Sent,"Sınır dışı süre gönderildi.");}return new[]{99,30001};
        });
        await Test("Metin ve makro adım sayısı sınırları", async () => {
            var r=await Adapter.RunAsync(new[]{Step(StepKind.SetText,"#input",new string('x',65537))});Status(r,RunStatus.Failed);
            var many=await Adapter.RunAsync(Enumerable.Repeat(new MacroStep(StepKind.Delay,Text:"0"),65).ToArray());Status(many,RunStatus.Failed);return new {r,many};
        });
        await Test("DOM ağaç tarama sınırı kısmi hedef seçmeden reddeder", async () => {
            await HarnessAsync(Adapter,"hugeTree");try{var r=await Adapter.RunAsync(new[]{Step(StepKind.InvokeElement,"#invoke")});Status(r,RunStatus.Failed);Require(r.Message.Contains("10000") && !r.Steps[0].Sent,"Tarama sınırı işlemedi.");return r;}finally{await HarnessAsync(Adapter,"clearHuge");}
        });
        await Test("Yalnız kullanıcı iptali Cancelled; sonraki adım çalışmaz", async () => {
            int n=N(await Read(),"clicks");using var cts=new CancellationTokenSource(180);var r=await Adapter.RunAsync(new[]{Step(StepKind.WaitForElement,"#never",ms:5000),Step(StepKind.InvokeElement,"#invoke")},cts.Token);Status(r,RunStatus.Cancelled);Require(r.Steps.Count==1 && !r.Steps[0].Sent && N(await Read(),"clicks")==n,"İptalden sonra çalıştı.");return r;
        });
        await Test("Tek eşzamanlı makro: ikinci istek Busy", async () => {
            var pending=Adapter.RunAsync(new[]{new MacroStep(StepKind.Delay,Text:"300",TimeoutMs:1500)});var r=await Adapter.RunAsync(new[]{Step(StepKind.InvokeElement,"#invoke")});Status(r,RunStatus.Busy);Status(await pending,RunStatus.Verified);return r;
        });
        await Test("Farklı sayfa adaptörleri de aynı makro kilidini paylaşır", async () => {
            await using var other=await NewPage();var pending=Adapter.RunAsync(new[]{new MacroStep(StepKind.Delay,Text:"300",TimeoutMs:1500)});
            var r=await other.RunAsync(new[]{Step(StepKind.InvokeElement,"#invoke")});Status(r,RunStatus.Busy);Status(await pending,RunStatus.Verified);
            Require(N(await HarnessAsync(other,"read"),"clicks")==0,"Diğer adaptör eşzamanlı tıkladı.");await ClosePage(other);return r;
        });
        await Test("Sınırlı inceleme kuyruğu ve kuyruk iptali", async () => {
            var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Adapter.BeforeMutationForTest=async()=>{entered.TrySetResult();await release.Task;};
            var macro=Adapter.RunAsync(new[]{Step(StepKind.SetText,"#input","kuyruk",5000)});await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            using var cts=new CancellationTokenSource();var waits=Enumerable.Range(0,3).Select(_=>Adapter.InspectAsync(cts.Token)).ToArray();
            string rejection="";
            try {try{await Adapter.InspectAsync();throw new Exception("Dolu kuyruk kabul edildi.");}catch(MotorException ex){rejection=ex.Message;Require(rejection.Contains("kuyruğu dolu"),rejection);}cts.Cancel();foreach(var w in waits){try{await w;throw new Exception("Kuyruk iptal olmadı.");}catch(OperationCanceledException){}}}
            finally{release.TrySetResult();Adapter.BeforeMutationForTest=null;}
            Status(await macro,RunStatus.Verified);return new {capacity=ElectronAdapter.QueueCapacity,rejection};
        });
        await Test("Kapanan sayfa yerine açık kardeş sekmeye kayılmaz", async () => {
            await using var closed=await NewPage();await using var sibling=await NewPage();await ClosePage(closed);
            var r=await closed.RunAsync(new[]{Step(StepKind.SetText,"#input","YANLIŞ HEDEF")});Status(r,RunStatus.Failed);var s=await HarnessAsync(sibling,"read");Require(V(s,"input")=="" && N(s,"inputEvents")==0,"Kardeş sekmeye yazıldı.");await ClosePage(sibling);return new {r,s};
        });
        await Test("Aynı sekme başka origin'e gidince mutasyon gönderilmez", async () => {
            await using var a=await NewPage();await Browser.Cdp.SendAsync("Page.navigate",new{url=new Uri(secondOrigin,"/index.html").AbsoluteUri},a.SessionId);
            using var deadline=new CancellationTokenSource(5000);while(true){var info=await Browser.Cdp.SendAsync("Target.getTargetInfo",new{targetId=a.Page.TargetId},token:deadline.Token);if(info.GetProperty("targetInfo").GetProperty("url").GetString()!.StartsWith(secondOrigin.GetLeftPart(UriPartial.Authority),StringComparison.Ordinal))break;await Task.Delay(30,deadline.Token);}
            var r=await a.RunAsync(new[]{Step(StepKind.SetText,"#input","origin ihlali")});Status(r,RunStatus.Failed);Require(!r.Steps[0].Sent && r.Message.Contains("origin"),"Origin değişimi yakalanmadı.");await Task.Delay(100);var s=await HarnessAsync(a,"read");Require(V(s,"input")=="" && N(s,"inputEvents")==0,"Yeni origin'e yazıldı.");await ClosePage(a);return new {r,s};
        });
        await Test("Aynı origin'de yeni belgeye sessiz yeniden bağlanılmaz", async () => {
            await using var a=await NewPage();await Browser.Cdp.SendAsync("Page.reload",sessionId:a.SessionId);await Task.Delay(200);
            var r=await a.RunAsync(new[]{Step(StepKind.SetText,"#input","yeni belge")});Status(r,RunStatus.Failed);Require(!r.Steps[0].Sent,"Yeni belgeye yazıldı.");await ClosePage(a);return r;
        });
        await Test("Yanlış iframe origin kaydı reddedilir", async () => {
            var s=(await Adapter.InspectAsync()).Elements.Single(e=>e.Selector.Css=="#frame-input").Selector;s=s with{Frames=new[]{s.Frames[0] with{Origin=secondOrigin.GetLeftPart(UriPartial.Authority)}}};
            var r=await Adapter.RunAsync(new[]{new MacroStep(StepKind.SetText,s,"yanlış çerçeve")});Status(r,RunStatus.Failed);Require(!r.Steps[0].Sent,"Yanlış çerçeveye yazıldı.");return r;
        });
        await Test("Farklı origin iframe açıkça Unsupported", async () => {
            await HarnessAsync(Adapter,"crossFrame",url:new Uri(secondOrigin,"/frame.html").AbsoluteUri);await Task.Delay(200);
            try{var s=S("#frame-input","textbox","Çerçeve metni") with{Origin=secondOrigin.GetLeftPart(UriPartial.Authority),Frames=new[]{new FrameSelector("#cross",secondOrigin.GetLeftPart(UriPartial.Authority))}};var r=await Adapter.RunAsync(new[]{new MacroStep(StepKind.SetText,s,"reddet")});Status(r,RunStatus.Unsupported);Require(!r.Steps[0].Sent,"Farklı origin frame gönderildi.");return r;}
            finally{await HarnessAsync(Adapter,"clearCross");}
        });
        await Test("WebSocket gönderim öncesi koparsa Failed", async () => {
            await using var b=await BrowserSession.AttachAsync(Browser.Endpoint,Browser.Identity.Process,true);await using var a=await b.BindPageAsync(Adapter.Page.TargetId);b.Cdp.AbortForTest();
            var r=await a.RunAsync(new[]{Step(StepKind.SetText,"#input","kopuk")});Status(r,RunStatus.Failed);Require(!r.Steps[0].Sent,"Kopuk bağlantı gönderilmiş sayıldı.");return r;
        });
        await Test("Çıkış CDP mesaj boyutu sınırı gönderim öncesi reddeder", async () => {
            string message="";try{await Browser.Cdp.SendAsync("Runtime.evaluate",new{expression=new string('x',CdpConnection.MaxMessageBytes)});throw new Exception("Büyük mesaj gönderildi.");}
            catch(MotorException ex){Require(ex.Message.Contains("mesaj boyutu"),ex.Message);message=ex.Message;}
            Status(await Adapter.RunAsync(new[]{Step(StepKind.WaitForElement,"#input")}),RunStatus.Verified);return new {limit=CdpConnection.MaxMessageBytes,message};
        });
        // Claude, 27 ekim: an oversized message is drained without being stored; only the command it answers fails and
        // the connection survives (was: whole connection aborted → 12-check cascade in a flaky 53/65 run).
        await Test("Giriş CDP yanıt boyutu sınırı yalnız o komutu düşürür, bağlantı sürer", async () => {
            await using var b=await BrowserSession.AttachAsync(Browser.Endpoint,Browser.Identity.Process,true);await using var a=await b.BindPageAsync(Adapter.Page.TargetId);
            string message="";try{await b.Cdp.SendAsync("Runtime.evaluate",new{expression="'x'.repeat(1048576)",returnByValue=true},a.SessionId);throw new Exception("Büyük yanıt kabul edildi.");}
            catch(MotorException ex){Require(ex.Message.Contains("yanıt boyutu"),ex.Message);message=ex.Message;}
            var r=await a.RunAsync(new[]{Step(StepKind.WaitForElement,"#input")});Status(r,RunStatus.Verified);return new {message,r};
        });
        await Test("Sınırı aşan DOM olayı paylaşılan bağlantıyı öldürmez", async () => {
            int dropped=Browser.Cdp.DroppedOversizedForTest;bool cleared=false;
            await HarnessAsync(Adapter,"hugeTree");
            try{
                var doc=await Browser.Cdp.SendAsync("DOM.getDocument",new{depth=1},Adapter.SessionId);
                var host=await Browser.Cdp.SendAsync("DOM.querySelector",new{nodeId=doc.GetProperty("root").GetProperty("nodeId").GetInt32(),selector="#huge"},Adapter.SessionId);
                // Chromium answers {} and pushes one DOM.setChildNodes event with 10001 children (> 1 MiB).
                await Browser.Cdp.SendAsync("DOM.requestChildNodes",new{nodeId=host.GetProperty("nodeId").GetInt32(),depth=1},Adapter.SessionId);
                await Task.Delay(800);
                Require(Browser.Cdp.DroppedOversizedForTest>dropped,"Test sınırı aşan bir olay üretemedi; kanıt geçersiz.");
                await HarnessAsync(Adapter,"clearHuge");cleared=true;
                // Same shared connection must still carry commands (the old code had aborted it here).
                var r=await Adapter.RunAsync(new[]{Step(StepKind.WaitForElement,"#input")});Status(r,RunStatus.Verified);return new{droppedEvents=Browser.Cdp.DroppedOversizedForTest-dropped,r};
            }finally{if(!cleared)await HarnessAsync(Adapter,"clearHuge");}
        });
        await Test("Gönderim sonrası kullanıcı iptali Uncertain, sonraki adım çalışmaz", async () => {
            using var cts=new CancellationTokenSource();int clicks=N(await Read(),"clicks");Browser.Cdp.AfterMutationSentForTest=cts.Cancel;
            try{var r=await Adapter.RunAsync(new[]{Step(StepKind.SetText,"#input","iptal anı"),Step(StepKind.InvokeElement,"#invoke")},cts.Token);Status(r,RunStatus.Uncertain);
                Require(r.Steps.Count==1 && r.Steps[0].Sent && N(await Read(),"clicks")==clicks,"İptal sonrası makro sürdü.");return r;}
            finally{Browser.Cdp.AfterMutationSentForTest=null;}
        });
        await Test("WebSocket gönderimden sonra koparsa Uncertain ve tekrar yok", async () => {
            await using var b=await BrowserSession.AttachAsync(Browser.Endpoint,Browser.Identity.Process,true);await using var a=await b.BindPageAsync(Adapter.Page.TargetId);var before=await Read();
            b.Cdp.AfterMutationSentForTest=b.Cdp.AbortForTest;var r=await a.RunAsync(new[]{Step(StepKind.SetText,"#input","yanıt kayıp"),Step(StepKind.InvokeElement,"#invoke")});Status(r,RunStatus.Uncertain);
            await Task.Delay(150);var after=await Read();Require(r.Steps.Count==1 && r.Steps[0].Sent && N(after,"inputEvents")-N(before,"inputEvents") is >=0 and <=1 && N(after,"clicks")==N(before,"clicks"),"Tekrar veya sonraki adım çalıştı.");return new {r,olayFarki=N(after,"inputEvents")-N(before,"inputEvents")};
        });
    }
}
