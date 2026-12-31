using System.Diagnostics;
using System.Drawing;
using System.Reflection;
using System.Text.Json;
namespace CustomTouchpad;
internal static class MacroBlock2Verification
{
    private sealed class Driver : IWindowsDriver {
        public WindowsInspection Inspect(IntPtr h,CancellationToken t)=>throw new NotSupportedException();
        public WindowsInspection InspectPoint(IntPtr h,Point p,CancellationToken t)=>throw new NotSupportedException();
        public WindowsInspection Refresh(WindowsWindowTarget h,CancellationToken t)=>throw new NotSupportedException();
        public WindowsActionResult Execute(WindowsWindowTarget h,WindowsMacroStep s,CancellationToken t)=>throw new InvalidOperationException("Ekransız test göndermez.");
        public void Dispose(){}
    }
    private static void Check(bool b,string message){if(!b)throw new InvalidOperationException(message);}
    private static WindowsMacroDefinition Example() {
        var p=WindowsVerification.Plan();var e=p.Steps[0].Element;p.Name="PDF alıntısı";p.ExecutionPolicy=ExecutionPolicy.ForegroundAllowedExplicitly;
        WindowsMacroStep Local(string id,string? output,params(string,string)[] args)=>new(WindowsStepKind.SystemCommand,e,new SystemCommandCall(id,args.ToDictionary(x=>x.Item1,x=>x.Item2)).ToJson()){Palette=true,Output=output};
        p.Steps=new(){new(WindowsStepKind.ReadSelection,e,""){Palette=true,Output="metin1"},new(WindowsStepKind.IfBegin,e,JsonSerializer.Serialize(new MacroCondition("empty","metin1"))){Palette=true},
            Local("ask.text","yanıt1",("soru","Alıntı bulunamadı. Metni gir:")),new(WindowsStepKind.Else,e,""){Palette=true},
            Local("text.clean","metin2",("value","{{metin1}}"),("mode","hepsi")),Local("notify.show",null,("başlık","PDF alıntısı"),("metin","{{metin2}}")),new(WindowsStepKind.EndIf,e,""){Palette=true}};
        return p;
    }
    internal static void RunCases(Action<string,Action> test,string folder) {
        int count=0;string Profile()=>Path.Combine(folder,"blok2",(++count)+".json");
        test("block2_palette_turkish_search_category_and_order",()=>{
            Check(MacroBlockCatalog.All.Select(s=>s.Category).Distinct().SequenceEqual(MacroBlockCatalog.Categories),"order");
            Check(MacroBlockCatalog.Search("notification").Any(s=>s.Command=="notify.show")&&MacroBlockCatalog.Search("clipboard").All(s=>s.Category is "Windows Clipboard" or "Multi-Clipboard (1–6)"),"search");
        });
        test("block2_palette_collapse_session_search_opens_matches",()=>{
            using var service=new WindowsMacroService(Profile(),()=>new Driver(),()=>true);using var editor=new WindowsMacroPage(service,()=>Array.Empty<string>());editor.DraftModel.Load(Example());
            using var form=new MacroBlockForm(editor,service,()=>{},()=>{});
            int Buttons()=>form.Controls.Find("blockPalette",true).Single().Controls.Cast<Control>().Count(c=>c.Name.StartsWith("blockPalette_",StringComparison.Ordinal));
            int all=Buttons();form.ToggleCategory("Windows Clipboard");Check(Buttons()<all,"collapse");form.SetPaletteSearch("clipboard");Check(Buttons()==MacroBlockCatalog.Search("clipboard").Count,"search did not open");form.SetPaletteSearch("");form.ToggleCategory("Windows Clipboard");Check(Buttons()==all,"restore");
        });
        test("block2_value_chip_insert_and_rename_all_references",()=>{
            using var input=new MacroValueInput("önce ",new[]{"metin1"});input.Editor.SelectionStart=input.Text.Length;input.InsertValue("metin1");Check(input.Text=="önce {{metin1}}","insert");
            var d=new WindowsDraft();d.Load(Example());d.RenameOutput(0,"alıntı");Check(d.Steps[0].Output=="alıntı"&&MacroCondition.Parse(d.Steps[1].Text).value=="alıntı"&&d.Steps[4].Text.Contains("alıntı")&&!d.Steps.Any(s=>s.Text.Contains("metin1")),"rename");
        });
        test("block2_balanced_if_triple_and_group_movement",()=>{
            var d=new WindowsDraft();d.Load(WindowsVerification.Plan(WindowsStepKind.InvokeElement,WindowsStepKind.InvokeElement));
            var header=new WindowsMacroStep(WindowsStepKind.IfBegin,d.Steps[0].Element,JsonSerializer.Serialize(new MacroCondition("empty","pano"))){Palette=true};
            d.InsertIfGroup(header,0);Check(d.Steps.Take(3).Select(s=>s.Kind).SequenceEqual(new[]{WindowsStepKind.IfBegin,WindowsStepKind.Else,WindowsStepKind.EndIf}),"triple");
            var recorded=d.Steps.Where(s=>!s.Palette).ToArray();Check(d.MoveBlock(3,1),"recorded cannot enter group");Check(recorded.SequenceEqual(d.Steps.Where(s=>!s.Palette)),"recorded order");Check(!d.MoveBlock(4,1),"recorded reorder allowed");
            Check(MacroFlow.Error(d.Steps.Select(AutomationMapping.Step))==null,"balance");
        });
        test("block2_available_values_follow_branch_scope",()=>{var d=Example();Check(MacroFlow.AvailableAt(d.Steps,5).Contains("metin2")&&!MacroFlow.AvailableAt(d.Steps,5).Contains("yanıt1")&&!MacroFlow.AvailableAt(d.Steps,7).Contains("metin2"),"scope");});
        test("block2_group_fold_excludes_hidden_drop_positions",()=>{
            using var service=new WindowsMacroService(Profile(),()=>new Driver(),()=>true);using var editor=new WindowsMacroPage(service,()=>Array.Empty<string>());editor.DraftModel.Load(Example());using var form=new MacroBlockForm(editor,service,()=>{},()=>{});_ = form.Handle;
            form.Sequence.ToggleGroup(1);Check(form.Sequence.Cards[2].FlowHidden&&form.Sequence.Cards[4].FlowHidden&&!form.Sequence.Cards[1].FlowHidden,"children not folded");form.Sequence.ToggleGroup(1);Check(!form.Sequence.Cards[2].FlowHidden&&!form.Sequence.Cards[4].FlowHidden,"children not unfolded");
        });
        test("block2_rename_does_not_change_escaped_literal",()=>Check(MacroValues.RenameReferences("{{metin1}} {{{{metin1}}","metin1","alıntı")=="{{alıntı}} {{{{metin1}}","escaped literal renamed"));
        test("block2_focus_block_section_window_not_button",()=>{var d=new WindowsDraft();d.Load(WindowsVerification.Plan(WindowsStepKind.InvokeElement));d.Select(0);var step=MacroBlockCatalog.Create(d,MacroBlockCatalog.All.Single(s=>s.Kind==WindowsStepKind.FocusWindow));Check(step.Element.ControlType=="Window"&&step.Element.Name==d.Target!.Title&&step.Element.Ancestors.Count==0,"element copied");});
        foreach(string reason in new[]{"outside","escape","capture","mouseup","close"})test("block2_drag_cleanup_"+reason,()=>{
            using var service=new WindowsMacroService(Profile(),()=>new Driver(),()=>true);using var editor=new WindowsMacroPage(service,()=>Array.Empty<string>());editor.DraftModel.Load(Example());using var form=new MacroBlockForm(editor,service,()=>{},()=>{});_ = form.Handle;
            var sequence=form.Sequence;int drops=0;sequence.PaletteDropped+=(_,_)=>drops++;sequence.BeginPaletteDrag(MacroBlockCatalog.All.Single(s=>s.Kind==WindowsStepKind.Unsupported),sequence.PointToScreen(new Point(-20,20)));sequence.UpdateDrag(new Point(40,40));
            Check(sequence.DragActive&&sequence.HasGhost&&!form.Visible,"drag/headless");
            if(reason=="outside")sequence.CompleteDrag(new Point(-5,-5));else if(reason=="mouseup")sequence.CompleteDrag(new Point(40,40));else if(reason=="capture")typeof(MacroBlockSequence).GetMethod("OnMouseCaptureChanged",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(sequence,new object[]{EventArgs.Empty});else if(reason=="close")form.Dispose();else sequence.CancelDrag();
            Check(!sequence.DragActive&&!sequence.HasGhost&&sequence.Insertion==-1&&drops==(reason=="mouseup"?1:0),"cleanup");
        });
        test("block2_bitmap_120dpi_three_artifacts",()=>{
            var start=new ProcessStartInfo(Path.ChangeExtension(typeof(MacroBlock2Verification).Assembly.Location,".exe")){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,WorkingDirectory=Environment.CurrentDirectory};
            start.ArgumentList.Add("--block2-bitmap-test");start.ArgumentList.Add(folder);
            using var process=Process.Start(start)??throw new InvalidOperationException("Bitmap işçisi başlamadı.");var output=process.StandardOutput.ReadToEndAsync();var error=process.StandardError.ReadToEndAsync();
            if(!process.WaitForExit(60000)){process.Kill(true);throw new TimeoutException("DrawToBitmap süre aşımı");}string text=output.GetAwaiter().GetResult()+error.GetAwaiter().GetResult();Console.Write(text);Check(process.ExitCode==0,text);
        });
    }
    internal static int BitmapWorker(string folder) {
        try {
            Check(Path.GetFullPath(folder).StartsWith(Path.GetFullPath("audit")+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase),"isolated audit required");
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);Application.EnableVisualStyles();SystemCommandRegistry.Register(new MediaSystemProvider());SystemCommandRegistry.Register(new OsSystemProvider());
            using var service=new WindowsMacroService(Path.Combine(folder,"blok2-bitmap","windows.json"),()=>new Driver(),()=>true);
            string output=Path.GetFullPath("audit/blok-2/ekran");Directory.CreateDirectory(output);
            void Prepare(Form form) {
                form.StartPosition=FormStartPosition.Manual;form.Location=new(-25000,-25000);form.ShowInTaskbar=false;form.FormBorderStyle=FormBorderStyle.None;_ = form.Handle;form.ClientSize=new(1100,720);
                void Handles(Control c){foreach(Control child in c.Controls){_ = child.Handle;child.PerformLayout();Handles(child);}}Handles(form);form.PerformLayout();Application.DoEvents();Check(form.DeviceDpi>=96,"Geçersiz DPI: "+form.DeviceDpi);Check(!form.Visible,"Pencere gösterildi.");
            }
            void Save(Form form,string name){using var b=new Bitmap(1100,720);b.SetResolution(120,120);form.DrawToBitmap(b,new Rectangle(0,0,1100,720));b.Save(Path.Combine(output,name));Console.WriteLine("BLOCK2_BITMAP "+name+" dpi="+form.DeviceDpi);}
            using(var editor=new WindowsMacroPage(service,()=>Array.Empty<string>())) {
                editor.DraftModel.Load(Example());using var form=new MacroBlockForm(editor,service,()=>{},()=>{});Prepare(form);
                foreach(Control button in form.Controls.Find("blockPalette",true).Single().Controls) {
                    int measured=TextRenderer.MeasureText(button.Text,button.Font,new Size(Math.Max(1,button.Width-16),int.MaxValue),TextFormatFlags.WordBreak|TextFormatFlags.NoPrefix).Height;
                    Check(measured+12<=button.Height,"Palette caption clipped: "+button.Text);
                }
                Save(form,"pdf-alintisi-120.png");form.SetPaletteSearch("pano");Prepare(form);Check(form.Controls.Find("blockPalette",true).Single().Controls.Cast<Control>().All(c=>c.IsHandleCreated),"Search controls not prepared for DrawToBitmap");Save(form,"pano-arama-120.png");
            }
            using(var question=new BlockQuestionForm(0,false)){Prepare(question);
                var no=(BlockAnswerButton)question.Controls.Find("blockAnswerNo",true).Single();
                int titleHeight=no.Font.Height+12;var measured=TextRenderer.MeasureText(no.Description,no.Font,new Size(no.Width-24,int.MaxValue),TextFormatFlags.WordBreak|TextFormatFlags.NoPrefix);
                Check(measured.Height<=no.Height-titleHeight-12,"Hayır açıklaması kesiliyor: "+measured+" / "+no.Size);Save(question,"ilk-kayit-120.png");
            }
            Check(Directory.GetFiles(output,"*.png").Length<=4,"En çok 4 PNG");return 0;
        }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
    }
    internal static int MeasureDrag() {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2); Application.EnableVisualStyles();
        using var service = new WindowsMacroService(Path.GetFullPath("audit/test-alani/blok-2-measure/settings.windows.json"), () => new Driver(), () => true);
        using var editor = new WindowsMacroPage(service, () => Array.Empty<string>());
        var plan = WindowsVerification.Plan(Enumerable.Repeat(WindowsStepKind.InvokeElement, 18).ToArray()); editor.DraftModel.Load(plan);
        using var form = new MacroBlockForm(editor,service,()=>{},()=>{}); _ = form.Handle; form.ClientSize = new(1100,720);
        void Layout(Control c) { _ = c.Handle; c.PerformLayout(); foreach(Control child in c.Controls) Layout(child); }
        Layout(form); var sequence = form.Sequence;
        typeof(MacroBlockSequence).GetField("_insertion",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(sequence,1);
        int AccentCount() {
            using var b = new Bitmap(sequence.Width,sequence.Height); sequence.DrawToBitmap(b,sequence.ClientRectangle);
            int count=0; for(int y=0;y<b.Height;y++) for(int x=0;x<b.Width;x++) if(b.GetPixel(x,y).ToArgb()==UiTheme.Accent.ToArgb())count++;
            return count;
        }
        int visible=AccentCount(); sequence.AutoScrollPosition=new(0,400); int stale=AccentCount();
        var data=new { dpi=form.DeviceDpi, visibleAccentPixels=visible, scrolledStaleAccentPixels=stale, scrollY=sequence.AutoScrollPosition.Y, shown=form.Visible, note="Hidden DrawToBitmap draws the insertion line; hidden scrolling stayed at zero. Live missing-line cause was not reproduced." };
        Directory.CreateDirectory("audit/blok-2"); File.WriteAllText("audit/blok-2/drag-measurement.json",JsonSerializer.Serialize(data,new JsonSerializerOptions{WriteIndented=true}));
        Console.WriteLine(JsonSerializer.Serialize(data));return 0;
    }
}
