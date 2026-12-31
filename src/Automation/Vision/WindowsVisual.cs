using System.Drawing;
using System.Drawing.Imaging;

namespace CustomTouchpad;

public sealed record WindowsVisualSize(int Width, int Height);
public sealed record WindowsVisualValue(WindowsElementSelector Element, string Pattern, string Value);
public sealed record WindowsVisualView(IReadOnlyList<WindowsVisualValue> Values, double? HorizontalScroll, double? VerticalScroll);
public sealed record WindowsVisualPatch(string Png, byte[] Fingerprint)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? ContextPng { get; init; }
}
public sealed record WindowsVisual(WindowsElementSelector Anchor, double[][] Points, string Button,
    WindowsVisualSize AnchorSize, int Dpi, WindowsVisualSize ClientSize, WindowsVisualView View, WindowsVisualPatch Patch)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool RelaxedVisual { get; init; }
    internal static bool Kind(WindowsStepKind kind) => kind is WindowsStepKind.PointClick or WindowsStepKind.PointDrag;
    internal static bool Valid(WindowsVisual? visual, WindowsStepKind kind) {
        try { Validate(visual, kind); return true; } catch { return false; }
    }
    internal static void Validate(WindowsVisual? v, WindowsStepKind kind) {
        if (!Kind(kind) || v == null || v.Anchor == null || v.Points == null
            || v.Points.Length < (kind == WindowsStepKind.PointClick ? 1 : 2) || v.Points.Length > (kind == WindowsStepKind.PointClick ? 1 : 256)
            || v.Points.Any(p => p == null || p.Length != 2 || p.Any(x => !double.IsFinite(x) || x < 0 || x > 1 || Math.Abs(x - Math.Round(x,4)) > 0.00000001))
            || v.Button is not ("Left" or "Right") || v.AnchorSize is not { Width: > 0 and <= 65536, Height: > 0 and <= 65536 }
            || v.ClientSize is not { Width: > 0 and <= 65536, Height: > 0 and <= 65536 } || v.Dpi is < 48 or > 960
            || v.View == null || v.View.Values == null || v.View.Values.Count > 16 || v.Patch == null
            || v.Patch.Png == null || v.Patch.Png.Length > 50000 || v.Patch.Fingerprint is not { Length: 256 })
            throw new InvalidDataException("Görsel kayıt eksik veya geçersiz; yeniden kaydedin.");
        WindowsMacroStore.ValidateSelector(v.Anchor);
        foreach (var value in v.View.Values) {
            if (value == null || value.Pattern is not ("Value" or "RangeValue") || value.Value == null || value.Value.Length > 2048)
                throw new InvalidDataException("Görünüm kaydı geçersiz.");
            WindowsMacroStore.ValidateSelector(value.Element);
        }
        foreach (var scroll in new[] { v.View.HorizontalScroll, v.View.VerticalScroll })
            if (scroll.HasValue && (!double.IsFinite(scroll.Value) || scroll < -1 || scroll > 100)) throw new InvalidDataException("Kaydırma kaydı geçersiz.");
        try {
            _ = VisualImages.Decode(v.Patch.Png);
            if (v.Patch.ContextPng != null) {
                if (v.Patch.ContextPng.Length > 50000) throw new InvalidDataException("Bağlam PNG boyut sınırını aşıyor.");
                _ = VisualImages.Decode(v.Patch.ContextPng);
            }
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or System.Runtime.InteropServices.ExternalException) { throw new InvalidDataException("Patch PNG geçersiz.",ex); }
    }
}

internal static class VisualGeometry
{
    internal static double[] Relative(Point p, Rectangle anchor) {
        if (anchor.Width <= 1 || anchor.Height <= 1 || !anchor.Contains(p)) throw new InvalidDataException("Nokta çapanın dışında.");
        return new[] { Math.Round((p.X-anchor.X)/(double)(anchor.Width-1),4), Math.Round((p.Y-anchor.Y)/(double)(anchor.Height-1),4) };
    }
    internal static Point Screen(double[] p, Rectangle anchor) => new(anchor.X + (int)Math.Round(p[0]*(anchor.Width-1)), anchor.Y + (int)Math.Round(p[1]*(anchor.Height-1)));
    internal static Point Absolute(Point p, Rectangle desktop) {
        if (desktop.Width < 2 || desktop.Height < 2 || !desktop.Contains(p)) throw new InvalidDataException("Nokta sanal masaüstünün dışında.");
        return new((int)Math.Round((p.X-desktop.X)*65535.0/(desktop.Width-1)), (int)Math.Round((p.Y-desktop.Y)*65535.0/(desktop.Height-1)));
    }
    internal static bool Size(WindowsVisualSize saved, WindowsVisualSize live) => Math.Abs(live.Width-saved.Width) <= saved.Width*0.01 && Math.Abs(live.Height-saved.Height) <= saved.Height*0.01;
    internal static bool Near(Point a, Point b) => Math.Abs(a.X-b.X)<=2 && Math.Abs(a.Y-b.Y)<=2;
    internal static Point[] Sample(IReadOnlyList<Point> points) {
        if (points.Count <= 256) return points.ToArray();
        return Enumerable.Range(0,256).Select(i=>points[(int)Math.Round(i*(points.Count-1)/255.0)]).ToArray();
    }
}

internal enum VisualMatch { None, Patch, Context, FlatAnchor }

internal static class VisualImages
{
    internal static byte[] Gray(Bitmap b, int size) {
        using var small = new Bitmap(size,size); using (var g=Graphics.FromImage(small)) g.DrawImage(b,new Rectangle(0,0,size,size));
        var bytes=new byte[size*size];
        for(int y=0;y<size;y++) for(int x=0;x<size;x++) { var c=small.GetPixel(x,y); bytes[y*size+x]=(byte)((299*c.R+587*c.G+114*c.B+500)/1000); }
        return bytes;
    }
    internal static string Encode(byte[] gray) {
        if(gray.Length!=4096) throw new InvalidDataException("Patch 64×64 olmalı.");
        using var b=new Bitmap(64,64); for(int y=0;y<64;y++)for(int x=0;x<64;x++){int c=gray[y*64+x];b.SetPixel(x,y,Color.FromArgb(c,c,c));}
        using var stream=new MemoryStream();b.Save(stream,ImageFormat.Png);return Convert.ToBase64String(stream.ToArray());
    }
    internal static byte[] Decode(string png) {
        var bytes=Convert.FromBase64String(png);
        if(bytes.Length>35000 || bytes.Length<24 || !bytes.AsSpan(0,8).SequenceEqual(new byte[]{137,80,78,71,13,10,26,10})
            || System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(16,4))!=64
            || System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(20,4))!=64) throw new InvalidDataException("Patch PNG 64×64 olmalı.");
        using var stream=new MemoryStream(bytes);using var b=new Bitmap(stream);return Gray(b,64);
    }
    internal static double? Similarity(byte[] a, byte[] b) {
        if(a.Length is not (256 or 4096)||b.Length!=a.Length) return null;
        double ma=a.Average(x=>(double)x),mb=b.Average(x=>(double)x),aa=0,bb=0,ab=0;
        for(int i=0;i<a.Length;i++){double x=a[i]-ma,y=b[i]-mb;aa+=x*x;bb+=y*y;ab+=x*y;}
        if(aa/a.Length<1 || bb/b.Length<1) return null;
        return Math.Clamp(ab/Math.Sqrt(aa*bb),-1,1);
    }
    internal static bool Flat(byte[] data) {
        if(data.Length is not (256 or 4096)) return false;
        double mean=data.Average(x=>(double)x);
        return data.Average(x=>(x-mean)*(x-mean))<1;
    }
    private static bool SameFlatColor(byte[] a,byte[] b) => Flat(a)&&Flat(b)
        && Math.Round(a.Average(x=>(double)x))==Math.Round(b.Average(x=>(double)x));
    internal static double MeanDifference(byte[] a,byte[] b) => a.Length==b.Length&&a.Length>0
        ? a.Zip(b).Average(p=>Math.Abs((double)p.First-p.Second)) : double.PositiveInfinity;
    internal static WindowsVisualPatch Record(byte[] patch,byte[] fingerprint,Func<byte[]> context) =>
        new(Encode(patch),fingerprint) { ContextPng=Flat(patch)?Encode(context()):null };
    internal static VisualMatch Match(WindowsVisualPatch recorded,byte[] patch,byte[]? context,byte[] fingerprint) {
        var expected=Decode(recorded.Png);
        if(!Flat(expected)) return Similarity(expected,patch) is >=0.90 ? VisualMatch.Patch : VisualMatch.None;
        // Null NCC alone never authorizes fallback: both images must actually be flat and the same gray.
        if(!SameFlatColor(expected,patch) || recorded.ContextPng==null || context is not {Length:4096}) return VisualMatch.None;
        var expectedContext=Decode(recorded.ContextPng);
        if(!Flat(expectedContext)) return Similarity(expectedContext,context) is >=0.90 ? VisualMatch.Context : VisualMatch.None;
        if(!SameFlatColor(expectedContext,context) || recorded.Fingerprint.Length!=256 || fingerprint.Length!=256
            || MeanDifference(recorded.Fingerprint,fingerprint)>6) return VisualMatch.None;
        var score=Similarity(recorded.Fingerprint,fingerprint);
        return score==null||score>=0.90 ? VisualMatch.FlatAnchor : VisualMatch.None;
    }
    internal static bool SameView(WindowsVisualView recorded, WindowsVisualView current) {
        bool Scroll(double? a,double? b)=>a==null||b.HasValue&&Math.Abs(a.Value-b.Value)<=1;
        return recorded.Values.Count==current.Values.Count && recorded.Values.Zip(current.Values).All(p=>p.First.Pattern==p.Second.Pattern && p.First.Value==p.Second.Value)
            && Scroll(recorded.HorizontalScroll,current.HorizontalScroll) && Scroll(recorded.VerticalScroll,current.VerticalScroll);
    }
}

// The production adapter owns UIA and native calls; tests implement this boundary without a desktop.
internal sealed record VisualObservation(bool Foreground, int Anchors, bool Visible, Rectangle Bounds, Rectangle Desktop,
    int Dpi, WindowsVisualSize Client, WindowsVisualView View, bool Uncovered, bool KeysDown, byte[] Patch, byte[] Fingerprint, string State)
{
    internal byte[]? ContextPatch { get; init; }
}
internal interface IVisualMouseSession
{
    void Activate(CancellationToken token);
    VisualObservation Observe(WindowsVisual visual, CancellationToken token);
    bool Foreground { get; }
    bool KeysDown { get; }
    bool Uncovered(Point point);
    Point Cursor { get; }
    void Move(Point point, Rectangle desktop);
    void Button(string button, bool down);
    void Wait(int milliseconds, CancellationToken token);
}
internal static class VisualMouse
{
    internal const string SizeChanged="Pencere/görünüm boyutu değişti; görsel adım ancak kayıttaki boyutta çalışır";
    internal const string Interrupted="kullanıcı müdahalesiyle kesildi";
    internal static void Require(WindowsVisual v, VisualObservation s) {
        if(!s.Foreground) throw new WindowsOperationException("Hedef pencere önde değil; gönderim yok.");
        if(s.Anchors!=1 || !s.Visible || s.Bounds.Width<=1 || s.Bounds.Height<=1 || !s.Desktop.Contains(s.Bounds)) throw new WindowsOperationException("Çapa tekil, görünür ve ekran içinde olmalı; gönderim yok.");
        if(!v.RelaxedVisual) {
            if(s.Dpi!=v.Dpi) throw new WindowsOperationException("DPI değişti; görsel adımı yeniden kaydedin.");
            if(!VisualGeometry.Size(v.AnchorSize,new(s.Bounds.Width,s.Bounds.Height)) || !VisualGeometry.Size(v.ClientSize,s.Client)) throw new WindowsOperationException(SizeChanged);
            if(!VisualImages.SameView(v.View,s.View)) throw new WindowsOperationException("Sayfa, yakınlaştırma veya kaydırma değişti; gönderim yok.");
        }
        if(!s.Uncovered) throw new WindowsOperationException("Pencerenin önünde başka pencere var");
        if(s.KeysDown) throw new WindowsOperationException("Fare düğmesi veya değiştirici tuş basılı; gönderim yok.");
    }
    internal static WindowsActionResult Execute(IVisualMouseSession session, WindowsMacroStep step, CancellationToken token) {
        WindowsVisual.Validate(step.Visual,step.Kind); StepRepetition.Validate(step.Kind,step.Repeatable,step.Repeat);
        if(!WindowsMethods.Compatible(step.Kind,step.Method)) throw new WindowsOperationException("Görsel yöntem uyumsuz.");
        var v=step.Visual!;
        bool moved=false,held=false,attempted=false; Point saved=default; Rectangle desktop=default;
        try {
            token.ThrowIfCancellationRequested();session.Activate(token);
            VisualObservation before;
            string validation;
            if(v.RelaxedVisual) {
                before=session.Observe(v,token); Require(v,before);
                validation="görsel doğrulama: gevşek kip (çapa + örtüsüzlük)";
            } else {
                VisualObservation first=session.Observe(v,token); Require(v,first);
                var match=VisualImages.Match(v.Patch,first.Patch,first.ContextPatch,first.Fingerprint);
                if(match==VisualMatch.None) throw new WindowsOperationException("Görüntü doğrulanamadı; gönderim yok.");
                session.Wait(100,token);
                before=session.Observe(v,token); Require(v,before);
                match=VisualImages.Match(v.Patch,before.Patch,before.ContextPatch,before.Fingerprint);
                if(match==VisualMatch.None || before.Bounds!=first.Bounds) throw new WindowsOperationException("Görüntü iki karede doğrulanamadı; gönderim yok.");
                validation=match==VisualMatch.FlatAnchor ? "görsel doğrulama: düz bölge, çapa parmak izi ile"
                    : match==VisualMatch.Context ? "görsel doğrulama: 256 bağlam NCC" : "görsel doğrulama: 64 patch NCC";
            }
            var points=v.Points.Select(p=>VisualGeometry.Screen(p,before.Bounds)).ToArray();
            saved=session.Cursor; desktop=before.Desktop;
            void Guard(Point? expectedCursor=null) {
                token.ThrowIfCancellationRequested();
                if(!session.Foreground || session.KeysDown || expectedCursor.HasValue&&!VisualGeometry.Near(session.Cursor,expectedCursor.Value)) throw new WindowsOperationException(Interrupted,attempted);
            }
            Guard(); if(!session.Uncovered(points[0]))throw new WindowsOperationException("Pencerenin önünde başka pencere var");
            moved=true;session.Move(points[0],desktop);Guard(points[0]);
            // Resolve again immediately before pressing, after moving the pointer; no cached foreground/geometry proof.
            var press=session.Observe(v,token);Require(v,press);
            if(press.Bounds!=before.Bounds || (!v.RelaxedVisual && VisualImages.Match(v.Patch,press.Patch,press.ContextPatch,press.Fingerprint)==VisualMatch.None))
                throw new WindowsOperationException("Görünüm gönderimden önce değişti; gönderim yok.");
            MacroTrace.Info("driver","visual.validation",validation);
            Guard(points[0]);attempted=true;held=true;session.Button(v.Button,true);
            if(step.Kind==WindowsStepKind.PointDrag) for(int i=1;i<points.Length;i++) {
                // Native key checks exclude only our injected button while it is held.
                Guard(points[i-1]);
                if(i%16==0) {
                    var live=session.Observe(v,token);Require(v,live);
                    if(live.Bounds!=before.Bounds) throw new WindowsOperationException(Interrupted,true);
                }
                if(!session.Uncovered(points[i]))throw new WindowsOperationException(Interrupted,true);
                session.Move(points[i],desktop);session.Wait(8,token);
            }
            Guard(points[^1]); if(!session.Uncovered(points[^1]))throw new WindowsOperationException(Interrupted,true);
            session.Button(v.Button,false);held=false;
            session.Wait(100,token);var after=session.Observe(v,token);
            bool changed=after.Foreground && after.Anchors==1 && after.Visible && after.Uncovered && after.Bounds==before.Bounds
                && (after.Fingerprint.Length==256 && !before.Fingerprint.SequenceEqual(after.Fingerprint) || after.State!=before.State);
            return new(changed,validation+" • "+(changed?"Görsel işlem gönderildi; çapa değişimi doğrulandı.":"gönderildi, etkisi görülmedi"),true);
        } catch(Exception ex) when(attempted) { throw new WindowsOperationException(ex is OperationCanceledException?"Görsel adım iptal edildi; tekrar edilmedi.":ex.Message,true,ex); }
        finally {
            // Cleanup ignores cancellation. Always attempt both release and pointer restoration.
            try { if(held) session.Button(v.Button,false); }
            finally { if(moved) session.Move(saved,desktop); }
        }
    }
}
