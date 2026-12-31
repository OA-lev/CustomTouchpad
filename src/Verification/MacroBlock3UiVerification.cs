using System.Diagnostics;
using System.Drawing;
namespace CustomTouchpad;
internal static class MacroBlock3UiVerification
{
    private sealed class NoDesktop : IWindowsDriver
    {
        public WindowsInspection Inspect(IntPtr h,CancellationToken t)=>throw new InvalidOperationException("Ekransız test masaüstünü okumaz.");
        public WindowsInspection InspectPoint(IntPtr h,Point p,CancellationToken t)=>throw new NotSupportedException();
        public WindowsInspection Refresh(WindowsWindowTarget w,CancellationToken t)=>throw new NotSupportedException();
        public WindowsActionResult Execute(WindowsWindowTarget w,WindowsMacroStep s,CancellationToken t)=>throw new InvalidOperationException("Ekransız test göndermez.");
        public void Dispose(){}
    }
    private static void Check(bool ok,string message){if(!ok)throw new InvalidOperationException(message);}
    internal static void RunCases(Action<string,Action> test) {
        test("block3_examples_values_edge_and_no_script_cookies",()=>{
            var draft=new WindowsDraft();draft.Load(WindowsVerification.Plan());int count=draft.Steps.Count;
            MacroBlockExamples.Insert(draft,"shutdown",count);var shutdown=draft.Steps[count];
            Check(SystemCommandCall.TryParse(shutdown.Text,out var call,out _)&&call.Id=="power.shutdown"&&call.Args["delayMin"]=="10","shutdown example");
            MacroBlockExamples.Insert(draft,"pdf",draft.Steps.Count);Check(MacroFlow.Error(draft.Steps.Select(AutomationMapping.Step))==null,"example references");
            var edge=WindowsVerification.Plan();edge.Target=edge.Target with{ExecutablePath=@"C:\Applications\msedge.exe"};draft.Load(edge);count=draft.Steps.Count;MacroBlockExamples.Insert(draft,"edge",count);
            Check(draft.Steps.Skip(count).Select(s=>s.Kind).SequenceEqual(new[]{WindowsStepKind.FocusWindow,WindowsStepKind.Delay,WindowsStepKind.SendShortcut})&&draft.Steps[^1].Text=="Ctrl+Shift+Delete"&&draft.Steps[^1].SupportReason.Contains("Ctrl+Click"),"edge UI example");
            Check(!draft.Steps.Skip(count).Any(s=>s.Kind==WindowsStepKind.SystemCommand),"cookie script example");
            var other=edge.Target with {ExecutablePath=@"C:\Applications\other.exe"};edge.Steps=new(){new(WindowsStepKind.WaitForNewWindow,edge.Steps[0].Element,""){NewWindow=other}};draft.Load(edge);
            bool refused=false;try{MacroBlockExamples.Insert(draft,"edge",draft.Steps.Count);}catch(InvalidOperationException){refused=true;}Check(refused&&draft.Steps.Count==1,"Edge example crossed application section");
        });
        test("block3_palette_category_and_accessible_names",()=>{
            Check(!MacroBlockCatalog.Categories.Contains("Bildirim ve dosya")&&MacroBlockCatalog.All.Where(s=>s.Command=="file.appendText").Single().Category=="Files","category");
            Check(MacroBlockCatalog.All.Single(s=>s.Command=="notify.show").Title=="Show notification"&&MacroBlockCatalog.All.Single(s=>s.Command=="file.appendText").Title=="Append line to file","accessible captions changed");
        });
        test("block3_bitmap_120dpi_two_artifacts",()=>{
            string root=Path.GetFullPath("audit/test-alani/blok-3/bitmap-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
            try {
                var info=new ProcessStartInfo(Path.ChangeExtension(typeof(MacroBlock3UiVerification).Assembly.Location,".exe")){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};info.ArgumentList.Add("--block3-bitmap-test");info.ArgumentList.Add(root);
                using var p=Process.Start(info)??throw new IOException("Bitmap işçisi başlamadı.");var stdout=p.StandardOutput.ReadToEndAsync();var stderr=p.StandardError.ReadToEndAsync();
                if(!p.WaitForExit(60000)){p.Kill(true);throw new TimeoutException("blok-3 DrawToBitmap süre aşımı");}
                string log=stdout.GetAwaiter().GetResult()+stderr.GetAwaiter().GetResult();Console.Write(log);Check(p.ExitCode==0,log);
            } finally {Directory.Delete(root,true);}
        });
    }
    internal static int BitmapWorker(string root) {
        try {
            Check(Path.GetFullPath(root).StartsWith(Path.GetFullPath("audit/test-alani/blok-3")+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase),"isolated folder required");
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);Application.EnableVisualStyles();
            SystemCommandRegistry.Register(new MediaSystemProvider());SystemCommandRegistry.Register(new OsSystemProvider());
            using var service=new WindowsMacroService(Path.Combine(root,"settings.windows.json"),()=>new NoDesktop(),()=>true);
            using var editor=new WindowsMacroPage(service,()=>Array.Empty<string>());
            var plan=WindowsVerification.Plan();plan.Steps.Clear();editor.DraftModel.Load(plan);
            using var form=new MacroBlockForm(editor,service,()=>{},()=>{});
            void Prepare(Form f,Size size) {
                f.StartPosition=FormStartPosition.Manual;f.Location=new(-25000,-25000);f.ShowInTaskbar=false;f.FormBorderStyle=FormBorderStyle.None;_ = f.Handle;f.ClientSize=size;
                void Layout(Control c){_ = c.Handle;c.PerformLayout();foreach(Control child in c.Controls)Layout(child);}Layout(f);f.PerformLayout();Application.DoEvents();
                Check(f.DeviceDpi>=96,"Geçersiz DPI: "+f.DeviceDpi);Check(!f.Visible,"Pencere gösterildi.");
            }
            form.AddExample("shutdown");form.SetPaletteSearch("Dosyalar");Prepare(form,new(1100,720));
            var palette=form.Controls.Find("blockPalette",true).Single();
            foreach(Control c in palette.Controls) {
                int height=TextRenderer.MeasureText(c.Text,c.Font,new Size(Math.Max(1,c.Width-c.Padding.Horizontal-8),int.MaxValue),TextFormatFlags.WordBreak|TextFormatFlags.NoPrefix).Height;
                Check(c.Height>=height+c.Padding.Vertical+12,"Palet yazısı kesiliyor: "+c.Text);
                Check(c.Width+c.Margin.Horizontal+palette.Padding.Horizontal+2<=palette.ClientSize.Width,"Palette width overflow");
            }
            var search=(TextBox)form.Controls.Find("blockPaletteSearch",true).Single();Check(search.PlaceholderText=="Blok ara…","search hint");
            string output=Path.GetFullPath("audit/blok-3/ekran");Directory.CreateDirectory(output);
            using(var bitmap=new Bitmap(1100,720)){bitmap.SetResolution(120,120);form.DrawToBitmap(bitmap,new Rectangle(0,0,1100,720));bitmap.Save(Path.Combine(output,"dosya-sistem-120.png"));}
            var draft=editor.DraftModel;var spec=MacroBlockCatalog.All.Single(s=>s.Command=="script.powershell");var script=MacroBlockCatalog.Create(draft,spec);
            script=script with{Text=new SystemCommandCall("script.powershell",new(){["script"]="Write-Output $tarih\r\nWrite-Output 'Türkçe çıktı'\r\nWrite-Output $N['pano']",["timeoutSec"]="30",["window"]="gizli"}).ToJson()};draft.InsertPalette(script,draft.Steps.Count);form.SetPaletteSearch("PowerShell");Prepare(form,new(1100,720));
            form.Sequence.SetTrialOutput(draft.Steps.Count-1,"Örnek çıktı: Türkçe çıktı");
            using var parameters=new BlockParameterForm(script,draft:draft);Prepare(parameters,new(700,480));
            var scriptInput=(MacroScriptInput)parameters.Controls.Find("blockParam_script",true).Single();Check(scriptInput.Editor.Multiline&&scriptInput.Editor.Font.Name=="Consolas","monospace multiline");Check(parameters.Controls.Find("blockParam_window",true).Single().Text=="gizli","hidden window default");
            using(var bitmap=new Bitmap(1100,720))using(var dialog=new Bitmap(700,480)) {
                bitmap.SetResolution(120,120);dialog.SetResolution(120,120);form.DrawToBitmap(bitmap,new Rectangle(0,0,1100,720));parameters.DrawToBitmap(dialog,new Rectangle(0,0,700,480));
                using(var g=Graphics.FromImage(bitmap))g.DrawImageUnscaled(dialog,200,120);bitmap.Save(Path.Combine(output,"powershell-duzenleme-120.png"));
            }
            Check(Directory.GetFiles(output,"*.png").Length<=3,"En fazla 3 PNG");Console.WriteLine("BLOCK3_BITMAP two 1100x720 dpi=120; hidden DrawToBitmap, dialog composited");return 0;
        }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
    }
}
