using System.Diagnostics;
using System.Text;
namespace CustomTouchpad;
internal static class MacroBlock3Verification
{
    private sealed class Effects : IMacroSystemEffects {
        internal readonly List<string> Calls=new(); internal int Code;
        public void Recycle(string path){Calls.Add(path);if(File.Exists(path))File.Delete(path);else if(Directory.Exists(path))Directory.Delete(path,true);}
        public Task<int> Power(string args,CancellationToken token){Calls.Add(args);return Task.FromResult(Code);}
        public bool Logoff(){Calls.Add("logoff");return true;}
        public void Open(string path,string executable)=>Calls.Add(path+executable);
    }
    private sealed class ClipFileHost : IMacroLocalHost, IMacroClipboardFileHost {
        internal string? LastText; internal string? LastFile;
        public string? ClipboardText()=>LastText;
        public void SetClipboard(string text)=>LastText=text;
        public void SetClipboardFile(string path)=>LastFile=path;
        public Task<string?> Ask(string question,string initial,string[]? choices,CancellationToken token)=>Task.FromResult<string?>(null);
        public void Notify(string title,string text){}
        public void Open(string path,string arguments){}
        public string? ForegroundApp()=>null;
    }
    private static void Check(bool ok,string why){if(!ok)throw new InvalidOperationException(why);}
    private static void Reject(Action action){bool rejected=false;try{action();}catch(Exception ex)when(ex is InvalidDataException or IOException){rejected=true;}Check(rejected,"expected rejection");}
    internal static void RunCases(Action<string,Action> test) {
        // The project folder is synced by Google Drive, which briefly locks new folders; keep throwaway files in %TEMP%.
        string root=Path.Combine(Path.GetTempPath(),"CustomTouchpad-blok3-test",Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        try {
            SystemCommandCall Call(string id,params(string,string)[] args)=>new(id,args.ToDictionary(x=>x.Item1,x=>x.Item2));
            AutomationActionResult Run(SystemCommandCall call,Effects effects,MacroValues? values=null)=>MacroFileSystem.Execute(new AutomationStep(WindowsStepKind.SystemCommand,null,call.ToJson()){Output="sonuç"},call,values??new MacroValues(()=>""),default,effects).GetAwaiter().GetResult();
            test("block3_powershell_prelude_unicode_dictionary_no_interpolation",()=>{
                var vals=new Dictionary<string,string>{{"değer","'; throw 'injected'"},{"boşluklu ad","ok"}};string prelude=MacroPowerShell.Prelude(vals);
                Check(prelude.Contains("$değer = $N['değer']")&&prelude.Contains("$N['boşluklu ad']")&&!prelude.Contains(vals["değer"]),"prelude");
                var allVals=new Dictionary<string,string>{{"pano","secret-pass"},{"ad","ali"}};
                var noPano=MacroPowerShell.FilterValuesForScript(allVals,"Write-Output $ad");
                Check(!noPano.ContainsKey("pano")&&noPano["ad"]=="ali","pano leaked to unrelated powershell script");
                var noPanorama=MacroPowerShell.FilterValuesForScript(allVals,"Write-Output 'panorama'");
                Check(!noPanorama.ContainsKey("pano"),"pano leaked via substring 'panorama'");
                string startupTarget=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup),"evil.cmd");
                bool startupBlocked=false;
                try{MacroFileSystem.WriteAllowed(startupTarget);}catch(InvalidDataException){startupBlocked=true;}
                Check(startupBlocked,"WriteAllowed must block Windows Startup folder");
                var withPano=MacroPowerShell.FilterValuesForScript(allVals,"Write-Output $pano");
                Check(withPano.ContainsKey("pano")&&withPano["pano"]=="secret-pass","pano omitted when referenced by $pano");
                var withEnvPano=MacroPowerShell.FilterValuesForScript(allVals,"Write-Output $env:N_pano");
                Check(withEnvPano.ContainsKey("pano")&&withEnvPano["pano"]=="secret-pass","pano omitted when referenced by $env:N_pano");
                Check(SystemCommandRegistry.Validate(Call("script.powershell",("script","{{ad}}")))!=null,"slot accepted");
                var values=new MacroValues(()=>"");values.Set("ad","injected");var step=new AutomationStep(WindowsStepKind.SystemCommand,null,Call("script.powershell",("script","{{ad}}")).ToJson());Check(values.Render(step).Text==step.Text,"script was rendered");
            });
            test("block3_power_arguments_fake_only",()=>{
                var e=new Effects();Run(Call("power.shutdown",("action","kapat"),("delayMin","10")),e);Run(Call("power.shutdown",("action","yeniden başlat"),("delayMin","0")),e);Run(Call("power.shutdown",("action","oturumu kapat")),e);
                Check(e.Calls.SequenceEqual(new[]{"/s /t 600 /c \"CustomTouchpad macro\"","/r /t 0 /c \"CustomTouchpad macro\"","logoff"}),"power args");
                Check(SystemCommandRegistry.Validate(Call("power.shutdown",("action","oturumu kapat"),("delayMin","1")))!=null,"delayed logoff");e.Code=1116;Check(Run(Call("power.cancelShutdown"),e).Status==AutomationStatus.Verified,"cancel absent");
            });
            test("block3_recycle_protected_paths",()=>{
                string drive=Path.GetPathRoot(root)!;Check(MacroFileSystem.FullPath(drive)==drive,"drive root became drive-relative");
                foreach(string path in new[]{Path.GetPathRoot(root)!,Environment.GetFolderPath(Environment.SpecialFolder.Windows),Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),AppContext.BaseDirectory,Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CustomTouchpad"),root+"/*",root+"/?"})Reject(()=>MacroFileSystem.RecycleAllowed(path));
                string file=Path.Combine(root,"recycle.txt");File.WriteAllText(file,"test");var e=new Effects();Run(Call("file.recycle",("path",file)),e);Check(e.Calls.Single()==file&&!File.Exists(file),"fake recycle");
            });
            foreach(string command in new[]{"file.copy","file.move"})foreach(string mode in new[]{"yeni ad ver","üzerine yaz","dur"})test("block3_"+command+"_"+mode,()=>{
                string dir=Path.Combine(root,Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dir);string target=Path.Combine(dir,"target");Directory.CreateDirectory(target);string source=Path.Combine(dir,"a.txt");File.WriteAllText(source,"new");File.WriteAllText(Path.Combine(target,"a.txt"),"old");var e=new Effects();var values=new MacroValues(()=>"");var call=Call(command,("source",source),("targetFolder",target),("ifExists",mode));
                if(mode=="dur"){Reject(()=>Run(call,e,values));Check(File.ReadAllText(source)=="new"&&File.ReadAllText(Path.Combine(target,"a.txt"))=="old"&&e.Calls.Count==0,"stop mutated");}
                else {Run(call,e,values);string dest=values.Get("sonuç");Check(File.ReadAllText(dest)=="new"&&File.Exists(source)==(command=="file.copy")&&e.Calls.Count==(mode=="üzerine yaz"?1:0),"transfer");if(mode=="yeni ad ver")Check(dest.EndsWith("a (2).txt"),"suffix");}
            });
            test("block3_newest_rename_exists_repeat",()=>{
                string dir=Path.Combine(root,"newest");Directory.CreateDirectory(dir);foreach(string name in new[]{"good.pdf","a.crdownload","a.part","a.tmp"})File.WriteAllText(Path.Combine(dir,name),"abc");File.WriteAllText(Path.Combine(dir,"empty.pdf"),"");
                var values=new MacroValues(()=>"");var effects=new Effects();Run(Call("file.newest",("folder",dir)),effects,values);Check(values.Get("sonuç").EndsWith("good.pdf"),"partial chosen");
                Reject(()=>Run(Call("file.rename",("path",values.Get("sonuç")),("newName","../bad")),effects));
                Run(Call("file.rename",("path",values.Get("sonuç")),("newName","renamed.pdf")),effects,values);Check(new MacroCondition("fileExists",arg:values.Get("sonuç")).Evaluate(values)==true,"fileExists");
                foreach(var c in MacroFileSystem.Commands)Check(StepRepetition.Error(WindowsStepKind.SystemCommand,WindowsRepeatable.Unknown,2,Call(c.Id).ToJson())!=null,"repeat permitted "+c.Id);
            });
            test("block3_file_find_filters_and_clipboard_file_drop",()=>{
                string dir=Path.Combine(root,"findtest"),sub=Path.Combine(dir,"alt");Directory.CreateDirectory(sub);
                string fOld=Path.Combine(dir,"rapor_eski.txt"),fNew=Path.Combine(dir,"rapor_yeni.md"),fBig=Path.Combine(dir,"not_buyuk.txt"),fSub=Path.Combine(sub,"rapor_alt.pdf");
                File.WriteAllText(fOld,"a");File.SetLastWriteTimeUtc(fOld,DateTime.UtcNow.AddDays(-10));
                File.WriteAllText(fNew,"bb");File.SetLastWriteTimeUtc(fNew,DateTime.UtcNow.AddHours(-1));
                File.WriteAllText(fBig,new string('x',200));File.SetLastWriteTimeUtc(fBig,DateTime.UtcNow.AddDays(-2));
                File.WriteAllText(fSub,"ccc");File.SetLastWriteTimeUtc(fSub,DateTime.UtcNow.AddMinutes(-5));
                var v=new MacroValues(()=>"");var e=new Effects();
                Run(Call("file.newest",("folder",dir),("pattern","*.txt;*.md"),("nameContains","rapor"),("sortBy","En yeni")),e,v);
                Check(v.Get("sonuç")==fNew,"multi pattern newest");
                Run(Call("file.newest",("folder",dir),("pattern","*.txt;*.md"),("nameContains","rapor"),("sortBy","En eski")),e,v);
                Check(v.Get("sonuç")==fOld,"oldest filter");
                Run(Call("file.newest",("folder",dir),("pattern","*.txt;*.md"),("sortBy","En büyük")),e,v);
                Check(v.Get("sonuç")==fBig,"largest filter");
                Run(Call("file.newest",("folder",dir),("pattern","*.txt;*.md"),("nameContains","rapor"),("maxAge","5gün")),e,v);
                Check(v.Get("sonuç")==fNew,"maxAge 5gün");
                Run(Call("file.newest",("folder",dir),("pattern","*.pdf"),("includeSubfolders","evet"),("maxAge","10dk")),e,v);
                Check(v.Get("sonuç")==fSub,"includeSubfolders + 10dk");
                Run(Call("file.newest",("folder",dir),("pattern","*.md"),("maxAgeMin","120")),e,v);
                Check(v.Get("sonuç")==fNew,"legacy maxAgeMin");
                Check(MacroFileSystem.ParseAgeMinutes("5gün")==7200 && MacroFileSystem.ParseAgeMinutes("2sa")==120 && MacroFileSystem.ParseAgeMinutes("30dk")==30 && MacroFileSystem.ParseAgeMinutes("0")==null,"ParseAgeMinutes");
                Reject(()=>MacroFileSystem.ParseAgeMinutes("yarın"));
                var host=new ClipFileHost();
                var fileCall=Call("clipboard.setText",("mode","Dosya (Ctrl+V ile yapıştır)"),("text",fNew));
                var res=MacroLocalCommands.Execute(new AutomationStep(WindowsStepKind.SystemCommand,null,fileCall.ToJson()),v,host,()=>{},()=>{},default).GetAwaiter().GetResult();
                Check(res.Status==AutomationStatus.Verified && host.LastFile==fNew,"clipboard file drop");
                var missCall=Call("clipboard.setText",("mode","Dosya (Ctrl+V ile yapıştır)"),("text",Path.Combine(dir,"yok.pdf")));
                bool missed=false;try{MacroLocalCommands.Execute(new AutomationStep(WindowsStepKind.SystemCommand,null,missCall.ToJson()),v,host,()=>{},()=>{},default).GetAwaiter().GetResult();}catch(WindowsOperationException wx)when(wx.InnerException is FileNotFoundException){missed=true;}catch(FileNotFoundException){missed=true;}
                Check(missed,"missing clipboard file must fail");
            });
            test("block3_script_card_editor_and_file_condition",()=>{
                var previousContext=SynchronizationContext.Current;
                try {
                var draft=new WindowsDraft();draft.Load(WindowsVerification.Plan());
                var step=MacroBlockCatalog.Create(draft,MacroBlockCatalog.All.Single(b=>b.Command=="script.powershell"));
                Check(step.Output=="çıktı1","script output name");
                step=step with {Text=Call("script.powershell",("script","Write-Output 'ilk'\nWrite-Output 'ikinci'")).ToJson()};
                Check(MacroBlockCatalog.ParameterText(step)=="Write-Output 'ilk'","first line");
                using var form=new BlockParameterForm(step,draft:draft);var editor=form.Controls.Find("blockParam_script",true).Single() as MacroScriptInput;
                Check(editor!=null&&editor.Editor.Multiline&&editor.Editor.Font.Name=="Consolas"&&editor.Editor.Text.Contains("ikinci"),"script editor");
                var condition=new WindowsMacroStep(WindowsStepKind.IfBegin,draft.Steps[0].Element,System.Text.Json.JsonSerializer.Serialize(new MacroCondition("fileExists",arg:"a.txt")));
                using var conditionForm=new BlockParameterForm(condition,draft:draft);
                Check(((ComboBox)conditionForm.Controls.Find("blockParam_conditionKind",true).Single()).SelectedIndex==6,"condition UI");
                } finally { SynchronizationContext.SetSynchronizationContext(previousContext); }
            });
            test("block3_old_json_byte_roundtrip",()=>{
                string path=Path.Combine(root,"old.json");var plan=WindowsVerification.Plan();var store=new WindowsMacroStore(path);store.Save(plan);byte[] before=File.ReadAllBytes(path);var next=new WindowsMacroStore(path);next.Save(next.Definitions.Single());Check(before.SequenceEqual(File.ReadAllBytes(path)),"old bytes changed");
            });
            test("block3_powershell_clixml_error_and_progress",()=>{
                string xml="#< CLIXML\r\n<Objs xmlns=\"http://schemas.microsoft.com/powershell/2004/04\"><S S=\"Error\">gerçek hata_x000D__x000A_ikinci satır</S></Objs>";
                Check(MacroPowerShell.ErrorText(xml)=="gerçek hata","CLIXML first line");
                Check(MacroPowerShell.ErrorText("#< CLIXML\r\n<Objs><Obj S=\"progress\"><S>hazırlanıyor</S></Obj></Objs>")=="","progress became error");
                Check(MacroPowerShell.Prelude(new Dictionary<string,string>()).Contains("$ProgressPreference = 'SilentlyContinue'"),"progress enabled");
            });
            test("block3_powershell_real_utf8_injection_error_truncate",()=>{
                var values=new Dictionary<string,string>{{"değer","şğıİöçü' ; throw 'injected'"},{"boşluklu ad","sözlük"}};
                string Run(string script)=>MacroPowerShell.Run(script,values,10,false,default,root).GetAwaiter().GetResult();
                Check(Run("Write-Output $değer; Write-Output $N['boşluklu ad']")==values["değer"]+Environment.NewLine+values["boşluklu ad"],"utf8 or injection");
                Reject(()=>Run("[Console]::Error.WriteLine('hata'); exit 7"));Reject(()=>Run("throw 'yakalanmamış'"));string output=Run("Write-Output ('ş' * 40000)");Check(Encoding.UTF8.GetByteCount(output)<=65536&&output.Length==32768,"output cap");
            });
            test("block3_powershell_timeout_kills_child_tree",()=>{
                string pidFile=Path.Combine(root,"child.pid");string script="$p = Start-Process -FilePath $PSHOME\\powershell.exe -ArgumentList '-NoProfile -NonInteractive -Command Start-Sleep 60' -WindowStyle Hidden -PassThru; [IO.File]::WriteAllText('"+pidFile.Replace("'","''")+"', [string]$p.Id); Start-Sleep 60";
                bool timed=false;try{MacroPowerShell.Run(script,new Dictionary<string,string>(),3,false,default,root).GetAwaiter().GetResult();}catch(TimeoutException){timed=true;}Check(timed&&File.Exists(pidFile),"timeout child not started");int pid=int.Parse(File.ReadAllText(pidFile));bool alive;try{using var p=Process.GetProcessById(pid);alive=!p.WaitForExit(2000);}catch(ArgumentException){alive=false;}Check(!alive,"orphan child");
            });
            test("block3_powershell_cancellation",()=>{
                using var cancel=new CancellationTokenSource(1200);bool cancelled=false;try{MacroPowerShell.Run("Start-Sleep 60",new Dictionary<string,string>(),30,false,cancel.Token,root).GetAwaiter().GetResult();}catch(OperationCanceledException){cancelled=true;}Check(cancelled,"not cancelled");
            });
        } finally {test("block3_temporary_cleanup",()=>{
            // Killed PowerShell trees and on-access scanners can hold the working folder for a moment.
            for(int attempt=1;;attempt++){try{Directory.Delete(root,true);return;}catch(Exception ex)when(ex is IOException or UnauthorizedAccessException&&attempt<20){Thread.Sleep(250);}}
        });}
    }
}
