using System.Drawing;

namespace CustomTouchpad;

public sealed record WindowsVisualCapture(long Window, Point[] Points, string Button);
public sealed record WindowsVisualRecording(WindowsWindowTarget Target, WindowsMacroStep Step);

internal static class VisualRecordingPolicy
{
    internal static bool AnchorType(string type)=>type is "Document" or "Pane" or "Image" or "Custom";
    internal static void Require(int processId,bool password) {
        if(processId==Environment.ProcessId)throw new WindowsOperationException("N kendi penceresini hedefleyemez.");
        if(password)throw new WindowsOperationException("Parola alanı görsel hedef olamaz.");
    }
}

// Same event state machine is fed by WH_MOUSE_LL in production and synthetic events in tests.
internal sealed class VisualCaptureState
{
    private readonly List<Point> _points=new();
    private long _lastTime,_window;
    private bool _cancelled;
    internal bool SuppressUp {get;private set;}
    internal string Button {get;private set;}="Left";
    internal bool Capturing=>SuppressUp&&!_cancelled;
    internal void Begin(long window,Point point,string button,long time,bool eligible) {
        if(SuppressUp)return;
        _window=window;Button=button;_cancelled=!eligible;SuppressUp=true;_points.Clear();_points.Add(point);_lastTime=time;
    }
    internal void Move(Point point,long time) {
        if(!Capturing)return;
        var last=_points[^1];long dx=point.X-(long)last.X,dy=point.Y-(long)last.Y;
        if(time-_lastTime<8&&dx*dx+dy*dy<4)return;
        if(_points.Count>=512){var sampled=VisualGeometry.Sample(_points);_points.Clear();_points.AddRange(sampled);}
        _points.Add(point);_lastTime=time;
    }
    internal WindowsVisualCapture? Release(Point point,long time) {
        if(!SuppressUp)return null;
        bool valid=!_cancelled;Move(point,time);if(valid&&_points[^1]!=point)_points.Add(point);
        SuppressUp=false;
        return valid?new(_window,VisualGeometry.Sample(_points),Button):null;
    }
    internal void Cancel()=>_cancelled=true; // The paired release is still swallowed after Esc/disposal.
    internal void LostRelease(){Cancel();Release(Point.Empty,0);}
    internal static bool Drag(IReadOnlyList<Point> points)=>points.Any(p=>Math.Pow(p.X-(double)points[0].X,2)+Math.Pow(p.Y-(double)points[0].Y,2)>=16);
}

public sealed partial class WindowsDraft
{
    internal void RecordVisual(WindowsVisualRecording recording,int insertion,int? replace=null) {
        var step=recording.Step;WindowsVisual.Validate(step.Visual,step.Kind);
        if(recording.Target.ProcessId==Environment.ProcessId)throw new InvalidOperationException("N kendi penceresini hedefleyemez.");
        insertion=Math.Clamp(insertion,0,_steps.Count);
        var active=_steps.Take(replace??insertion).LastOrDefault(s=>s.Kind==WindowsStepKind.WaitForNewWindow)?.NewWindow??Target;
        if(active!=null&&!SameTarget(active,recording.Target))throw new InvalidOperationException("Görsel adımı bu bölümün kayıtlı penceresinde kaydedin.");
        var binding=_steps.Take(replace??insertion).LastOrDefault(s=>s.Kind==WindowsStepKind.WaitForNewWindow)?.WindowBinding;
        step=step with{WindowBinding=binding,Palette=true};
        if(replace.HasValue) {
            if(replace<0||replace>=_steps.Count||!WindowsVisual.Kind(_steps[replace.Value].Kind))throw new InvalidOperationException("Yeniden kaydedilecek görsel kart bulunamadı.");
            step=step with{Skip=_steps[replace.Value].Skip};_steps[replace.Value]=step;SelectedIndex=replace.Value;
        }else{
            if(_steps.Count>=64)throw new InvalidOperationException("Bir makro en fazla 64 adım içerebilir.");
            _steps.Insert(insertion,step);SelectedIndex=insertion;
        }
        Target??=recording.Target;Stale=false;Edit();
    }
}

public sealed partial class WindowsUiaDriver
{
    public WindowsVisualRecording CaptureVisual(WindowsVisualCapture request,CancellationToken cancellationToken) {
        EnsureThread();using var deadline=Deadline(cancellationToken,7000);var token=deadline.Token;
        if(request.Points==null||request.Points.Length==0||request.Points.Length>256||request.Button is not("Left" or "Right"))throw new WindowsOperationException("Görsel kayıt yolu geçersiz.");
        IntPtr main=(IntPtr)request.Window;
        Native.GetWindowThreadProcessId(main,out uint pid);
        VisualRecordingPolicy.Require(checked((int)pid),false);
        if(Win32SharedNative.GetAncestor(main,2)!=main)throw new WindowsOperationException("Tam hedef pencere seçilmedi.");
        var target=CaptureTarget(main);target=target with{HostedContent=CaptureHostedContent(main,target.ProcessId,out _)};ValidateTarget(target,token);
        var first=request.Points[0];
        if(request.Points.Any(p=>!VisualNative.ExactRoot(p,target.Handle)))throw new WindowsOperationException("Pencerenin önünde başka pencere var");
        var selected=_automation.FromPoint(first)??throw new WindowsOperationException("Noktanın altında UIA çapa bulunamadı.");
        var walker=_automation.TreeWalkerFactory.GetRawViewWalker();
        VisualRecordingPolicy.Require(selected.Properties.ProcessId.Value,IsPassword(selected));
        IntPtr scope=main;
        int selectedPid=selected.Properties.ProcessId.Value;
        if(selectedPid!=target.ProcessId) {
            if(target.HostedContent==null||selectedPid!=target.HostedContent.ProcessId)throw new WindowsOperationException("Çapa hedef sürecin dışında.");
            scope=(IntPtr)target.HostedContent.Handle;
        }
        FlaUI.Core.AutomationElements.AutomationElement? anchor=null;
        for(int depth=0;selected!=null&&depth<32;depth++,selected=walker.GetParent(selected)) {
            token.ThrowIfCancellationRequested();
            if(selected.Properties.ProcessId.Value!=selectedPid)break;
            VisualRecordingPolicy.Require(selected.Properties.ProcessId.Value,IsPassword(selected));
            PathToScope(selected,scope,token);
            if(VisualRecordingPolicy.AnchorType(SelectorType(selected))) {
                var rect=selected.BoundingRectangle;
                if(!selected.IsOffscreen&&selected.IsEnabled&&request.Points.All(rect.Contains)){anchor=selected;break;}
            }
            if(RuntimeIdentity(selected)==RuntimeIdentity(_automation.FromHandle(scope)))break;
        }
        if(anchor==null)throw new WindowsOperationException("Kalıcı tuval/belge çapasına ulaşılamadı; kayıt yapılmadı.");
        var bounds=anchor.BoundingRectangle;var patchRect=VisualNative.PatchRect(first);
        if(!VisualNative.Uncovered(Rectangle.Union(bounds,patchRect),target.Handle))throw new WindowsOperationException("Pencerenin önünde başka pencere var");
        var mainScan=Walk(_automation.FromHandle(main),token);var context=ScanContext(mainScan,target,main,token);
        var selector=CaptureSelector(anchor,target,scope,context,token);
        var resolved=Resolve(target,selector,token);
        if(resolved==null||!resolved.Visible||RuntimeIdentity(resolved.Element)!=RuntimeIdentity(anchor))throw new WindowsOperationException("Çapa tekil olarak yeniden bulunamadı.");
        var view=CaptureVisualView(target,anchor,mainScan,context,token);
        var points=VisualCaptureState.Drag(request.Points)?request.Points:new[]{first};
        var visual=new WindowsVisual(selector,points.Select(p=>VisualGeometry.Relative(p,bounds)).ToArray(),request.Button,
            new(bounds.Width,bounds.Height),checked((int)VisualNative.GetDpiForWindow(main)),VisualNative.Client(main),view,
            VisualImages.Record(VisualNative.Capture(target.Handle,patchRect,64),VisualNative.Capture(target.Handle,bounds,16),
                ()=>VisualNative.Capture(target.Handle,VisualNative.ContextRect(first,bounds),64)));
        var again=Resolve(target,selector,token);
        if(again==null||again.Element.BoundingRectangle!=bounds||again.Element.IsOffscreen||!VisualImages.SameView(view,ReadVisualView(target,again.Element,view,null,token))
            || checked((int)VisualNative.GetDpiForWindow(main))!=visual.Dpi || VisualNative.Client(main)!=visual.ClientSize
            || !VisualNative.Uncovered(Rectangle.Union(bounds,patchRect),target.Handle))throw new WindowsOperationException("Görünüm kayıt sırasında değişti; yeniden kaydedin.");
        ValidateTarget(target,token);WindowsVisual.Validate(visual,points.Length==1?WindowsStepKind.PointClick:WindowsStepKind.PointDrag);
        var kind=points.Length==1?WindowsStepKind.PointClick:WindowsStepKind.PointDrag;
        return new(target,new WindowsMacroStep(kind,selector,""){Visual=visual,Palette=true,TimeoutMs=10000,AvailableActions=new(){kind},SupportReason="Bu adım pencereyi öne getirir ve fareyi kısa süre kullanır"});
    }
    private WindowsVisualView CaptureVisualView(WindowsWindowTarget target,FlaUI.Core.AutomationElements.AutomationElement anchor,Scan scan,Context context,CancellationToken token) {
        var values=new List<WindowsVisualValue>();
        foreach(var node in scan.Nodes) {
            if(values.Count>=16)break;token.ThrowIfCancellationRequested();
            try {
                var e=node.Element;
                if(IsPassword(e)||e.IsOffscreen)continue;
                string name=(e.Name+" "+e.AutomationId).ToLowerInvariant();
                if(!new[]{"page","sayfa","zoom","yakınlaş"}.Any(name.Contains))continue;
                string pattern,text;
                if(e.Patterns.RangeValue.PatternOrDefault is {} range){pattern="RangeValue";text=range.Value.Value.ToString("R",System.Globalization.CultureInfo.InvariantCulture);}
                else if(e.Patterns.Value.PatternOrDefault is {} value){pattern="Value";text=value.Value.Value;}
                else continue;
                if(text.Length>2048)continue;
                var selector=CaptureSelector(e,target,(IntPtr)target.Handle,context,token,node.Key);
                var found=Resolve(target,selector,token);
                if(found!=null&&RuntimeIdentity(found.Element)==RuntimeIdentity(e))values.Add(new(selector,pattern,text));
            }catch(OperationCanceledException){throw;}catch{/* Unreadable fields remain empty in this explicit recording. */}
        }
        double? horizontal=null,vertical=null;
        try{if(anchor.Patterns.Scroll.PatternOrDefault is {} scroll){horizontal=scroll.HorizontalScrollPercent.Value;vertical=scroll.VerticalScrollPercent.Value;}}catch{ }
        return new(values,horizontal,vertical);
    }
}
