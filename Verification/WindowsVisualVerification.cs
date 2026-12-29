using System.Drawing;
using System.Text.Json;

namespace CustomTouchpad;

internal static class WindowsVisualVerification
{
    private static void Check(bool condition,string message) {if(!condition)throw new InvalidOperationException(message);}
    internal static byte[] Texture(int seed=73) {var random=new Random(seed);var data=new byte[4096];random.NextBytes(data);return data;}
    internal static WindowsMacroStep Example(bool drag=false) {
        var e=new WindowsElementSelector("anchor","canvas","Pane","Canvas","Tuval");
        return new(drag?WindowsStepKind.PointDrag:WindowsStepKind.PointClick,e,"") { Visual=new(e,
            drag?Enumerable.Range(0,48).Select(i=>new[]{Math.Round(0.2+i*0.01,4),0.4}).ToArray():new[]{new[]{0.4,0.5}},"Left",new(400,300),120,new(600,400),new(Array.Empty<WindowsVisualValue>(),null,null),new(VisualImages.Encode(Texture()),new byte[256])),Palette=true };
    }
    private sealed class Session : IVisualMouseSession
    {
        internal VisualObservation Observation=new(true,1,true,new(100,100,400,300),new(-1920,0,3840,1080),120,new(600,400),new(Array.Empty<WindowsVisualValue>(),null,null),true,false,Texture(),new byte[256],"before");
        internal readonly List<string> Events=new();internal int Reads, Moves;internal bool Held,Released,Change,Interfere,FocusLost,FailDown,FailMove,FailObserveAfter;
        internal int InterfereAt=17;internal Func<int,VisualObservation,VisualObservation>? Read;
        internal CancellationTokenSource? CancelAtMove;
        internal Point Position=new(50,50);internal Point Original=new(50,50);
        public bool Foreground=>!(FocusLost&&Moves>=InterfereAt);
        public bool KeysDown=>false;
        public bool Uncovered(Point p)=>true;
        public Point Cursor=>Interfere&&Moves>=InterfereAt?new(Position.X+10,Position.Y):Position;
        public void Activate(CancellationToken token){Events.Add("activate");token.ThrowIfCancellationRequested();}
        public VisualObservation Observe(WindowsVisual v,CancellationToken token) {
            token.ThrowIfCancellationRequested();Reads++;Events.Add("observe");if(FailObserveAfter&&Released)throw new IOException("after read");
            var s=Observation;
            if(Change&&Released)s=s with { Fingerprint=Enumerable.Repeat((byte)12,256).ToArray() };
            return Read?.Invoke(Reads,s)??s;
        }
        public void Move(Point p,Rectangle desktop){Moves++;Position=p;Events.Add("move");if(FailMove&&Moves==2)throw new IOException("move failed");if(Moves==4)CancelAtMove?.Cancel();}
        public void Button(string button,bool down){Held=down;Released=!down;Events.Add(down?"down":"up");if(down&&FailDown)throw new IOException("partial down");}
        public void Wait(int ms,CancellationToken token){Events.Add("wait:"+ms);token.ThrowIfCancellationRequested();}
    }
    internal static void RunCases(Action<string,Action> test,string folder) {
        byte[] White(int count=4096)=>Enumerable.Repeat((byte)255,count).ToArray();
        WindowsMacroStep FlatStep(byte[]? context=null,byte[]? fingerprint=null) {
            var step=Example(true);return step with {Visual=step.Visual! with {
                Patch=VisualImages.Record(White(),fingerprint??White(256),()=>context??White())}};
        }
        Session FlatSession(byte[]? context=null,byte[]? fingerprint=null) {
            var s=new Session();s.Observation=s.Observation with {Patch=White(),ContextPatch=context??White(),Fingerprint=fingerprint??White(256)};return s;
        }
        test("visual_flat_white_sends_with_anchor_fingerprint",()=> {
            var s=FlatSession();var result=VisualMouse.Execute(s,FlatStep(),default);
            Check(result.Sent&&!result.Verified&&!result.Uncertain&&result.Message.Contains("görsel doğrulama: düz bölge, çapa parmak izi ile"),"flat fallback/result log");
            Check(s.Events.Count(x=>x=="down")==1&&s.Events.Contains("wait:100")&&!s.Held&&s.Position==s.Original,"two frames/cleanup");
        });
        foreach(string mismatch in new[]{"black-patch","gray-patch","black-context","missing-context","fingerprint-seven","fingerprint-ncc"})test("visual_flat_no_send_"+mismatch,()=> {
            var fp=mismatch=="fingerprint-ncc"?Enumerable.Range(0,256).Select(i=>(byte)(128+i%2*2)).ToArray():White(256);
            var step=FlatStep(fingerprint:fp);var s=FlatSession(fingerprint:fp);
            s.Observation=mismatch switch {
                "black-patch"=>s.Observation with {Patch=new byte[4096]},
                "gray-patch"=>s.Observation with {Patch=Enumerable.Repeat((byte)254,4096).ToArray()},
                "black-context"=>s.Observation with {ContextPatch=new byte[4096]},
                "missing-context"=>s.Observation with {ContextPatch=null},
                "fingerprint-seven"=>s.Observation with {Fingerprint=Enumerable.Repeat((byte)248,256).ToArray()},
                _=>s.Observation with {Fingerprint=fp.Select(x=>(byte)(258-x)).ToArray()}
            };
            try{VisualMouse.Execute(s,step,default);throw new InvalidOperationException("accepted");}catch(WindowsOperationException){}
            Check(s.Moves==0&&!s.Events.Contains("down"),"flat fallback leaked input");
        });
        test("visual_flat_fingerprint_mad_six_inclusive",()=> {
            var s=FlatSession(fingerprint:Enumerable.Repeat((byte)249,256).ToArray());
            Check(VisualMouse.Execute(s,FlatStep(),default).Sent,"MAD=6 must pass");
        });
        foreach(bool same in new[]{true,false})test("visual_flat_context_ncc_"+(same?"sends":"blocks"),()=> {
            var s=FlatSession(context:Texture(same?73:17));var step=FlatStep(context:Texture());
            if(same)Check(VisualMouse.Execute(s,step,default).Message.Contains("256 bağlam NCC"),"context path");
            else {try{VisualMouse.Execute(s,step,default);throw new InvalidOperationException("accepted");}catch(WindowsOperationException){}Check(s.Moves==0,"context mismatch input");}
        });
        foreach(int frame in new[]{2,3})test("visual_flat_rechecks_context_frame_"+frame,()=> {
            var s=FlatSession(context:Texture());s.Read=(n,o)=>n==frame?o with {ContextPatch=Texture(17)}:o;
            try{VisualMouse.Execute(s,FlatStep(context:Texture()),default);throw new InvalidOperationException("accepted");}catch(WindowsOperationException){}
            Check(!s.Events.Contains("down")&&s.Position==s.Original,"context frame recheck");
        });
        test("visual_flat_record_context_only_when_needed_and_json_bytes",()=> {
            int captures=0;var old=VisualImages.Record(Texture(),White(256),()=>{captures++;return White();});
            Check(captures==0&&old.ContextPng==null,"textured record captured context");
            string legacy=JsonSerializer.Serialize(Example() with {Visual=Example().Visual! with {Patch=old}});
            Check(!legacy.Contains("ContextPng")&&JsonSerializer.Serialize(JsonSerializer.Deserialize<WindowsMacroStep>(legacy))==legacy,"old Visual JSON bytes");
            var flat=VisualImages.Record(White(),White(256),()=>{captures++;return White();});Check(captures==1&&flat.ContextPng!=null,"flat context missing");
            var plan=WindowsVerification.Plan();plan.ExecutionPolicy=ExecutionPolicy.ForegroundAllowedExplicitly;plan.Steps=new(){FlatStep()};
            string path=Path.Combine(folder,"visual-flat","windows.json");var store=new WindowsMacroStore(path);store.Save(plan);var bytes=File.ReadAllBytes(path);
            var read=new WindowsMacroStore(path);Check(read.Error==null,"new Visual read");read.Save(read.Definitions.Single());Check(bytes.SequenceEqual(File.ReadAllBytes(path)),"new Visual bytes");
            var noContext=FlatStep() with{Visual=FlatStep().Visual! with{Patch=flat with{ContextPng=null}}};
            var s=FlatSession();try{VisualMouse.Execute(s,noContext,default);throw new InvalidOperationException("accepted");}catch(WindowsOperationException){}Check(s.Moves==0,"missing old context accepted");
        });
        test("visual_flat_context_stays_inside_anchor_at_edges",()=> {
            var anchor=new Rectangle(-1200,0,400,300);var r=VisualNative.ContextRect(new(-1199,1),anchor);
            Check(r.Size==new Size(256,256)&&anchor.Contains(r),"context crossed anchor/window boundary");
        });
        test("visual_paint_second_run_synthetic_measurement",()=> {
            using var canvas=new Bitmap(400,300);using(var g=Graphics.FromImage(canvas))g.Clear(Color.White);
            var step=FlatStep();var anchor=new Rectangle(0,0,400,300);var points=step.Visual!.Points.Select(p=>VisualGeometry.Screen(p,anchor)).ToArray();
            byte[] Crop(Rectangle rect){using var crop=canvas.Clone(rect,canvas.PixelFormat);return VisualImages.Gray(crop,64);}
            var patchRect=VisualNative.PatchRect(points[0]);var contextRect=VisualNative.ContextRect(points[0],anchor);
            var saved=VisualImages.Record(Crop(patchRect),VisualImages.Gray(canvas,16),()=>Crop(contextRect));step=step with{Visual=step.Visual with{Patch=saved}};
            var first=FlatSession();Check(VisualMouse.Execute(first,step,default).Sent,"initial flat canvas blocked");
            using(var g=Graphics.FromImage(canvas)){using var pen=new Pen(Color.Black,2);g.DrawLines(pen,points);}
            var after=Crop(patchRect);var afterContext=Crop(contextRect);var afterFingerprint=VisualImages.Gray(canvas,16);
            var second=FlatSession(context:afterContext,fingerprint:afterFingerprint);second.Observation=second.Observation with{Patch=after};
            try{VisualMouse.Execute(second,step,default);}catch(WindowsOperationException){}
            double mean=after.Average(x=>(double)x);double variance=after.Average(x=>(x-mean)*(x-mean));
            var data=new {realPaintTest=false,simulation="400x300 white bitmap, black 2px line, 48 path points",firstSent=true,
                secondSent=second.Events.Contains("down"),primaryNcc=VisualImages.Similarity(VisualImages.Decode(saved.Png),after),primaryVariance=variance,
                contextNcc=VisualImages.Similarity(VisualImages.Decode(saved.ContextPng!),afterContext),fingerprintMad=VisualImages.MeanDifference(saved.Fingerprint,afterFingerprint)};
            Directory.CreateDirectory("audit/yetenek-2");File.WriteAllText("audit/yetenek-2/flat-context-measurement.json",JsonSerializer.Serialize(data));
            Console.WriteLine("VISUAL_SECOND_RUN "+JsonSerializer.Serialize(data));Check(!data.secondSent,"synthetic changed start unexpectedly dispatched");
        });
        foreach(int dpi in new[]{96,120,144}) test("visual_ratio_roundtrip_dpi_"+dpi,()=> {
            var r=new Rectangle(-1800,120,400*dpi/96,300*dpi/96);var p=new Point(r.Left+r.Width/2,r.Top+r.Height/2);
            Check(VisualGeometry.Near(p,VisualGeometry.Screen(VisualGeometry.Relative(p,r),r)),"physical px roundtrip");
            Check(VisualGeometry.Screen(new[]{0.0,0.0},r)==r.Location&&VisualGeometry.Screen(new[]{1.0,1.0},r)==new Point(r.Right-1,r.Bottom-1),"edges");
        });
        test("visual_virtual_desktop_absolute_negative_and_endpoints",()=> {
            var r=new Rectangle(-1920,-1080,5760,3240);
            Check(VisualGeometry.Absolute(r.Location,r)==Point.Empty&&VisualGeometry.Absolute(new(r.Right-1,r.Bottom-1),r)==new Point(65535,65535),"absolute");
        });
        var failures=new Dictionary<string,Func<VisualObservation,VisualObservation>> {
            ["foreground"]=s=>s with{Foreground=false},["missing_anchor"]=s=>s with{Anchors=0},["ambiguous_anchor"]=s=>s with{Anchors=2},["offscreen"]=s=>s with{Visible=false},
            ["outside_screen"]=s=>s with{Bounds=new(-3000,0,400,300)},["dpi"]=s=>s with{Dpi=144},["anchor_size"]=s=>s with{Bounds=new(100,100,405,300)},
            ["client_size"]=s=>s with{Client=new(607,400)},["view"]=s=>s with{View=new(new[]{new WindowsVisualValue(Example().Element,"Value","2")},null,null)},
            ["occluded"]=s=>s with{Uncovered=false},["patch"]=s=>s with{Patch=Texture(17)},["flat_patch"]=s=>s with{Patch=new byte[4096]},["keys"]=s=>s with{KeysDown=true}
        };
        foreach(var failure in failures) test("visual_no_send_"+failure.Key,()=> {
            var session=new Session();session.Observation=failure.Value(session.Observation);
            try{VisualMouse.Execute(session,Example(),default);throw new InvalidOperationException("accepted");}catch(WindowsOperationException ex){Check(!ex.MayHaveChangedApplication,"preflight sent");}
            Check(!session.Events.Contains("down")&&session.Moves==0,"precondition input leak");
        });
        test("visual_second_frame_must_also_match",()=> {
            var s=new Session{Read=(n,o)=>n==2?o with{Patch=Texture(17)}:o};
            try{VisualMouse.Execute(s,Example(),default);throw new InvalidOperationException("accepted");}catch(WindowsOperationException){}
            Check(s.Moves==0&&s.Events.SequenceEqual(new[]{"activate","observe","wait:100","observe"}),"two frames");
        });
        test("visual_press_rechecks_after_pointer_move",()=> {
            var s=new Session{Read=(n,o)=>n==3?o with{Foreground=false}:o};
            try{VisualMouse.Execute(s,Example(),default);throw new InvalidOperationException("accepted");}catch(WindowsOperationException){}
            Check(!s.Events.Contains("down")&&s.Position==s.Original,"press recheck/restore");
        });
        test("visual_ncc_same_shifted_different_flat",()=> {
            var a=Texture();Check(Math.Abs(VisualImages.Similarity(a,a)!.Value-1)<1e-12,"same");
            var shifted=new byte[4096];for(int y=0;y<64;y++)for(int x=0;x<64;x++)shifted[y*64+x]=a[y*64+(x+2)%64];
            double score=VisualImages.Similarity(a,shifted)!.Value;Check(VisualImages.Similarity(a,Texture(17))<0.5&&VisualImages.Similarity(a,new byte[4096])==null,"different/flat");
            Directory.CreateDirectory("audit/yetenek-2");File.WriteAllText("audit/yetenek-2/patch-score.json",JsonSerializer.Serialize(new{same=VisualImages.Similarity(a,a),shift2px=score,different=VisualImages.Similarity(a,Texture(17)),flat=VisualImages.Similarity(a,new byte[4096])}));
        });
        test("visual_sampling_256_endpoints",()=> {var p=Enumerable.Range(0,5000).Select(i=>new Point(i,i)).ToArray();var sampled=VisualGeometry.Sample(p);Check(sampled.Length==256&&sampled[0]==p[0]&&sampled[^1]==p[^1],"bounded path");});
        foreach(bool changed in new[]{false,true})test("visual_postcondition_"+(changed?"verified":"uncertain"),()=> {
            var s=new Session{Change=changed};var result=VisualMouse.Execute(s,Example(),default);
            Check(result.Sent&&result.Verified==changed&&!result.Uncertain&&s.Position==s.Original&&!s.Held,"outcome");
            Check(s.Events.Count(e=>e=="down")==1&&s.Events.Count(e=>e=="up")==1,"repeat");
        });
        foreach(string reason in new[]{"mouse","focus","cancel","down-failure","move-failure","read-failure"})test("visual_drag_cleanup_"+reason,()=> {
            using var cts=new CancellationTokenSource();var s=new Session{Interfere=reason=="mouse",FocusLost=reason=="focus",FailDown=reason=="down-failure",FailMove=reason=="move-failure",FailObserveAfter=reason=="read-failure",CancelAtMove=reason=="cancel"?cts:null};
            try{VisualMouse.Execute(s,Example(true),cts.Token);throw new InvalidOperationException("accepted");}catch(WindowsOperationException ex){Check(ex.MayHaveChangedApplication,"lost sent flag");}
            Check(!s.Held&&s.Released&&s.Position==s.Original&&s.Events.Count(e=>e=="down")==1,"release/restore");
        });
        test("visual_unchanged_drag_uncertain",()=>{var s=new Session();var result=VisualMouse.Execute(s,Example(true),default);Check(result.Sent&&!result.Verified&&!result.Uncertain&&s.Reads>=6&&!s.Held&&s.Position==s.Original,"drag");});
        test("visual_scroll_and_size_tolerance",()=> {
            var v=Example().Visual! with {View=new(Array.Empty<WindowsVisualValue>(),30,50)};
            var s=new Session().Observation with {Bounds=new(100,100,404,303),View=new(Array.Empty<WindowsVisualValue>(),31,49)};
            VisualMouse.Require(v,s);
            try{VisualMouse.Require(v,s with{View=new(Array.Empty<WindowsVisualValue>(),31.01,50)});throw new InvalidOperationException("accepted");}catch(WindowsOperationException){}
        });
        test("visual_json_legacy_bytes_and_visual_roundtrip",()=> {
            var plan=WindowsVerification.Plan();string legacy=JsonSerializer.Serialize(plan);Check(!legacy.Contains("Visual"),"legacy shape changed");
            Check(JsonSerializer.Serialize(JsonSerializer.Deserialize<WindowsMacroDefinition>(legacy))==legacy,"legacy roundtrip bytes");
            plan.Steps=new(){Example(true)};plan.ExecutionPolicy=ExecutionPolicy.ForegroundAllowedExplicitly;WindowsMacroStore.Validate(plan);var mapped=AutomationMapping.ToWindows(AutomationMapping.FromWindows(plan));
            Check(JsonSerializer.Serialize(mapped.Steps[0])==JsonSerializer.Serialize(plan.Steps[0]),"mapping lost Visual");
            string path=Path.Combine(folder,"visual","windows.json");var store=new WindowsMacroStore(path);store.Save(plan);var bytes=File.ReadAllBytes(path);var read=new WindowsMacroStore(path);Check(read.Error==null,"read");read.Save(read.Definitions.Single());Check(bytes.SequenceEqual(File.ReadAllBytes(path)),"store bytes");
        });
        test("visual_never_repeat_or_fallback",()=> {
            var step=Example();Check(StepRepetition.Error(step.Kind,WindowsRepeatable.Yes,2)==StepRepetition.Once,"repeat allowed");
            Check(!WindowsDraft.StepReady(step with{Visual=null})&&!WindowsDraft.StepReady(WindowsVerification.Plan().Steps[0] with{Visual=step.Visual}),"implicit visual fallback");
            Check(WindowsDraft.StepReady(step),"visual not ready");
        });
        test("visual_malformed_record_rejected",()=> {
            var s=Example();foreach(var v in new[]{s.Visual! with{Points=new[]{new[]{double.NaN,0.1}}},s.Visual! with{Button="Middle"},s.Visual! with{Points=Enumerable.Range(0,257).Select(_=>new[]{0.2,0.2}).ToArray()}})
                Check(!WindowsVisual.Valid(v,s.Kind),"invalid accepted");
        });
    }
}
