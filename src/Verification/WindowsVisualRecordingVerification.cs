using System.Diagnostics;
using System.Drawing;
using System.Reflection;
using System.Text.Json;
namespace CustomTouchpad;

internal static class WindowsVisualRecordingVerification
{
    private static void Check(bool value,string message){if(!value)throw new InvalidOperationException(message);}
    private sealed class Driver : IWindowsDriver {
        public WindowsInspection Inspect(IntPtr h,CancellationToken t)=>throw new NotSupportedException();
        public WindowsInspection InspectPoint(IntPtr h,Point p,CancellationToken t)=>throw new NotSupportedException();
        public WindowsInspection Refresh(WindowsWindowTarget h,CancellationToken t)=>throw new NotSupportedException();
        public WindowsActionResult Execute(WindowsWindowTarget h,WindowsMacroStep s,CancellationToken t)=>throw new InvalidOperationException("Ekransız test göndermez.");
        public WindowsVisualRecording CaptureVisual(WindowsVisualCapture request,CancellationToken token) {
            token.ThrowIfCancellationRequested();var step=WindowsVisualVerification.Example(VisualCaptureState.Drag(request.Points));
            return new(WindowsVerification.Plan().Target,step);
        }
        public void Dispose(){}
    }
    private static WindowsMacroDefinition Paint() {
        var plan=WindowsVerification.Plan(WindowsStepKind.InvokeElement);plan.Name="Paint çizgi";
        plan.Steps[0]=plan.Steps[0] with{Element=plan.Steps[0].Element with{Name="Kalem"},Text=""};
        plan.Steps.Add(WindowsVisualVerification.Example(true));return plan;
    }
    internal static void RunCases(Action<string,Action> test,string folder) {
        test("visual_record_password_and_own_window_refused",()=> {
            foreach(var input in new[]{(456,true),(Environment.ProcessId,false)}) {
                try{VisualRecordingPolicy.Require(input.Item1,input.Item2);throw new InvalidOperationException("accepted");}catch(WindowsOperationException){}
            }
            Check(VisualRecordingPolicy.AnchorType("Document")&&VisualRecordingPolicy.AnchorType("Pane")&&!VisualRecordingPolicy.AnchorType("Button"),"stable anchor preference");
        });
        test("visual_record_altgr_click_under_four_pixels",()=> {
            var state=new VisualCaptureState();state.Begin(123,new(100,100),"Left",0,true);state.Move(new(102,101),1);var captured=state.Release(new(102,101),2);
            Check(captured!=null&&captured.Window==123&&captured.Button=="Left"&&!VisualCaptureState.Drag(captured.Points)&&!state.SuppressUp,"click");
        });
        test("visual_record_drag_and_sample_bound",()=> {
            var state=new VisualCaptureState();state.Begin(123,new(100,100),"Right",0,true);
            for(int i=1;i<6000;i++)state.Move(new(100+i,100+i%40),i*8);
            var captured=state.Release(new(6100,100),48000)!;
            Check(captured.Button=="Right"&&VisualCaptureState.Drag(captured.Points)&&captured.Points.Length<=256&&captured.Points[0]==new Point(100,100)&&captured.Points[^1]==new Point(6100,100),"drag bound/endpoints");
        });
        test("visual_record_out_and_back_is_drag",()=> {
            var state=new VisualCaptureState();state.Begin(123,new(100,100),"Left",0,true);state.Move(new(120,120),8);var c=state.Release(new(100,100),16)!;Check(VisualCaptureState.Drag(c.Points),"out-and-back click");
        });
        test("visual_record_sampling_time_or_distance",()=> {
            var state=new VisualCaptureState();state.Begin(123,new(100,100),"Left",0,true);state.Move(new(101,100),1);state.Move(new(102,100),2);state.Move(new(102,101),10);var c=state.Release(new(102,101),11)!;
            Check(c.Points.Length==3&&c.Points[1]==new Point(102,100),"8ms or 2px sampling");
        });
        foreach(string reason in new[]{"escape","altgr-release","close","invalid-own-window"})test("visual_record_cancel_"+reason,()=> {
            var state=new VisualCaptureState();state.Begin(123,new(1,1),"Left",0,reason!="invalid-own-window");state.Move(new(8,8),8);state.Cancel();Check(state.SuppressUp&&!state.Capturing,"paired up lost");Check(state.Release(new(9,9),16)==null&&!state.SuppressUp,"cancel produced record");
        });
        test("visual_record_lost_release_cleans_debt",()=> {
            var state=new VisualCaptureState();state.Begin(123,new(1,1),"Right",0,true);state.LostRelease();Check(!state.SuppressUp&&!state.Capturing,"stale button");
        });
        test("visual_record_model_add_replace_reject_own_and_foreign",()=> {
            var target=WindowsVerification.Plan().Target;var draft=new WindowsDraft();var step=WindowsVisualVerification.Example();draft.RecordVisual(new(target,step),0);Check(draft.Ready&&draft.Steps.Count==1,"first visual");
            draft.RecordVisual(new(target,WindowsVisualVerification.Example(true)),0,0);Check(draft.Steps.Count==1&&draft.Steps[0].Kind==WindowsStepKind.PointDrag,"rerecord");
            var before=JsonSerializer.Serialize(draft.Definition());
            foreach(var bad in new[]{target with{ProcessId=Environment.ProcessId},target with{Handle=999}}) {
                try{draft.RecordVisual(new(bad,step),1);throw new InvalidDataException("accepted");}catch(InvalidOperationException){}
                Check(JsonSerializer.Serialize(draft.Definition())==before,"failed capture changed draft");
            }
        });
        test("visual_record_service_worker_and_page_insert",()=> {
            using var service=new WindowsMacroService(Path.Combine(folder,"visual-record","windows.json"),()=>new Driver(),()=>true);
            using var page=new WindowsMacroPage(service,()=>Array.Empty<string>());page.DraftModel.Load(WindowsVerification.Plan(WindowsStepKind.InvokeElement));
            var pending=page.CaptureVisualAtAsync(new(123,new[]{new Point(100,100),new Point(120,120)},"Left"));
            var clock=Stopwatch.StartNew();while(!pending.IsCompleted&&clock.ElapsedMilliseconds<5000){Application.DoEvents();Thread.Sleep(1);}
            pending.WaitAsync(TimeSpan.FromSeconds(1)).GetAwaiter().GetResult();
            Check(page.DraftModel.Steps.Count==2&&page.DraftModel.Selected?.Kind==WindowsStepKind.PointDrag&&page.DraftModel.Ready,"page capture insertion");
        });
        test("visual_card_palette_category_preview_menu_and_notice",()=> {
            Check(Array.IndexOf(MacroBlockCatalog.Categories,"Screen & Vision")>=0,"category position");
            Check(MacroBlockCatalog.All.Count(b=>WindowsVisual.Kind(b.Kind))==2,"palette");
            using var card=new MacroBlockCard(WindowsVisualVerification.Example(),0);card.Size=new(700,88);_ = card.Handle;
            typeof(MacroBlockCard).GetMethod("BuildMenu",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(card,null);
            Check(card.ContextMenuStrip!.Items.Cast<ToolStripItem>().Any(i=>i.Text=="Yeniden kaydet")&&card.ContextMenuStrip.Items.Cast<ToolStripItem>().Any(i=>i.Text=="Dene"),"menu");
            Check(MacroBlockCatalog.Text(card.Step).StartsWith("Click point · inside Tuval")&&MacroBlockCatalog.Text(WindowsVisualVerification.Example(true)).StartsWith("Drag · 48 points"),"labels");
        });
        test("visual_bitmap_120dpi_paint_line",()=> {
            var start=new ProcessStartInfo(Path.ChangeExtension(typeof(WindowsVisualRecordingVerification).Assembly.Location,".exe")){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,WorkingDirectory=Environment.CurrentDirectory};
            start.ArgumentList.Add("--visual-bitmap-test");start.ArgumentList.Add(folder);
            using var process=Process.Start(start)??throw new InvalidOperationException("Bitmap işçisi başlamadı.");var output=process.StandardOutput.ReadToEndAsync();var error=process.StandardError.ReadToEndAsync();
            if(!process.WaitForExit(60000)){process.Kill(true);throw new TimeoutException("DrawToBitmap süre aşımı");}
            string text=output.GetAwaiter().GetResult()+error.GetAwaiter().GetResult();Console.Write(text);Check(process.ExitCode==0,text);
        });
    }
    internal static int BitmapWorker(string folder) {
        try {
            Check(Path.GetFullPath(folder).StartsWith(Path.GetFullPath("audit")+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase),"isolated audit required");
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);Application.EnableVisualStyles();
            using var service=new WindowsMacroService(Path.Combine(folder,"visual-bitmap","windows.json"),()=>new Driver(),()=>true);
            using var page=new WindowsMacroPage(service,()=>Array.Empty<string>());page.DraftModel.Load(Paint());
            using var form=new MacroBlockForm(page,service,()=>{},()=>{});
            form.StartPosition=FormStartPosition.Manual;form.Location=new(-25000,-25000);form.ShowInTaskbar=false;form.FormBorderStyle=FormBorderStyle.None;_=form.Handle;form.ClientSize=new(1100,720);
            void Handles(Control c){foreach(Control child in c.Controls){_=child.Handle;child.PerformLayout();Handles(child);}}Handles(form);form.PerformLayout();Application.DoEvents();
            Check(form.DeviceDpi>=96&&form.ClientSize==new Size(1100,720)&&!form.Visible,"DPI / hidden / size");
            var visual=form.Sequence.Cards.Single(c=>WindowsVisual.Kind(c.Step.Kind));Check(visual.Height>=100,"visual note clipped");
            using var bitmap=new Bitmap(1100,720);bitmap.SetResolution(120,120);form.DrawToBitmap(bitmap,new Rectangle(0,0,1100,720));
            string output=Path.GetFullPath("audit/yetenek-2/ekran");Directory.CreateDirectory(output);bitmap.Save(Path.Combine(output,"paint-cizgi-120.png"));
            Check(Directory.GetFiles(output,"*.png").Length<=2,"PNG limit");Console.WriteLine("VISUAL_BITMAP paint-cizgi-120.png dpi="+form.DeviceDpi+" shown="+form.Visible);return 0;
        }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
    }
}
