using System.Drawing;
using System.Globalization;
using System.Runtime.InteropServices;
using FlaUI.Core.AutomationElements;

namespace CustomTouchpad;

public sealed partial class WindowsUiaDriver
{
    private sealed class VisualSession(WindowsUiaDriver driver, WindowsWindowTarget target, WindowsMacroStep step) : IVisualMouseSession
    {
        private string? _held;
        public bool Foreground => Win32SharedNative.GetForegroundWindow()==(IntPtr)target.Handle;
        public bool KeysDown => VisualNative.Keys(_held);
        public bool Uncovered(Point p)=>VisualNative.ExactRoot(p,target.Handle);
        public Point Cursor => VisualNative.Cursor();
        public void Activate(CancellationToken token) {
            driver.EnsureThread();ValidateTarget(target,token);
            if(target.ProcessId==Environment.ProcessId) throw new WindowsOperationException("N kendi penceresini hedefleyemez.");
            IntPtr h=(IntPtr)target.Handle;
            if(Native.IsIconic(h)) Native.ShowWindow(h,9);
            if(!Foreground) {
                uint current=Win32SharedNative.GetCurrentThreadId(), other=Native.GetWindowThreadProcessId(Win32SharedNative.GetForegroundWindow(),out _);
                bool attached=other!=0&&other!=current&&Native.AttachThreadInput(current,other,true);
                try { Native.BringWindowToTop(h);Native.SetForegroundWindow(h); }
                finally { if(attached)Native.AttachThreadInput(current,other,false); }
            }
            for(int i=0;i<20&&!Foreground;i++) Wait(25,token);
            ValidateTarget(target,token);
            if(!Foreground)throw new WindowsOperationException("Hedef pencere öne getirilemedi; gönderim yok.");
        }
        public VisualObservation Observe(WindowsVisual visual,CancellationToken token) {
            driver.EnsureThread();ValidateTarget(target,token);
            var anchor=driver.Resolve(target,visual.Anchor with { TabGuard=step.Element.TabGuard },token);
            if(anchor==null)throw new WindowsOperationException("Görsel çapa bulunamadı; gönderim yok.");
            if(IsPassword(anchor.Element))throw new WindowsOperationException("Parola alanı görsel hedef olamaz.");
            var bounds=anchor.Element.BoundingRectangle;
            bool visible=!anchor.Element.IsOffscreen && anchor.Element.IsEnabled;
            var client=VisualNative.Client((IntPtr)target.Handle);
            bool uncovered=visible && visual.Points.All(p=>VisualNative.ExactRoot(VisualGeometry.Screen(p,bounds),target.Handle));
            var patchRect=VisualNative.PatchRect(VisualGeometry.Screen(visual.Points[0],bounds));
            uncovered &= VisualNative.Uncovered(Rectangle.Union(bounds,patchRect),target.Handle);
            byte[] patch=Array.Empty<byte>(), fingerprint=Array.Empty<byte>();
            byte[]? context=null;
            if(uncovered && bounds.Width>1 && bounds.Height>1 && System.Windows.Forms.SystemInformation.VirtualScreen.Contains(bounds)) {
                patch=VisualNative.Capture(target.Handle,patchRect,64); fingerprint=VisualNative.Capture(target.Handle,bounds,16);
                if(visual.Patch.ContextPng!=null) context=VisualNative.Capture(target.Handle,VisualNative.ContextRect(VisualGeometry.Screen(visual.Points[0],bounds),bounds),64);
            }
            var view=driver.ReadVisualView(target,anchor.Element,visual.View,step.Element.TabGuard,token);
            string state=RuntimeIdentity(anchor.Element)+"|"+anchor.Element.Properties.HasKeyboardFocus.Value+"|"+driver.VisualFocusState();
            ValidateTarget(target,token);
            return new(Foreground,1,visible,bounds,System.Windows.Forms.SystemInformation.VirtualScreen,
                checked((int)VisualNative.GetDpiForWindow((IntPtr)target.Handle)),client,view,uncovered && VisualNative.Uncovered(Rectangle.Union(bounds,patchRect),target.Handle),KeysDown,patch,fingerprint,state) { ContextPatch=context };
        }
        public void Move(Point p,Rectangle desktop)=>VisualNative.Move(p,desktop);
        public void Button(string button,bool down) {
            // Set before dispatch: a partial/failed native call still needs a release attempt.
            if(down)_held=button;
            VisualNative.Button(button,down);
            if(!down)_held=null;
        }
        public void Wait(int ms,CancellationToken token) { if(token.WaitHandle.WaitOne(ms))token.ThrowIfCancellationRequested(); }
    }
    private string VisualFocusState() {
        var focus=_automation.FocusedElement();return focus==null?"none":RuntimeIdentity(focus);
    }
    private WindowsVisualView ReadVisualView(WindowsWindowTarget target,AutomationElement anchor,WindowsVisualView saved,
        WindowsTabGuardOptions? guard,CancellationToken token)
    {
        var values=new List<WindowsVisualValue>();
        foreach(var value in saved.Values) {
            var selector=value.Element with { TabGuard=guard, RuntimeId="", SelectedTabRuntimeIds=new() };
            var found=Resolve(target,selector,token)??throw new WindowsOperationException("Görünüm değeri okunamadı.");
            if(IsPassword(found.Element))throw new WindowsOperationException("Korumalı görünüm alanı okunmadı.");
            string text=value.Pattern=="Value" ? found.Element.Patterns.Value.Pattern.Value.Value
                : found.Element.Patterns.RangeValue.Pattern.Value.Value.ToString("R",CultureInfo.InvariantCulture);
            values.Add(value with { Value=text });
        }
        double? horizontal=null,vertical=null;
        if(saved.HorizontalScroll.HasValue||saved.VerticalScroll.HasValue) {
            var scroll=anchor.Patterns.Scroll.Pattern;
            if(saved.HorizontalScroll.HasValue)horizontal=scroll.HorizontalScrollPercent.Value;
            if(saved.VerticalScroll.HasValue)vertical=scroll.VerticalScrollPercent.Value;
        }
        return new(values,horizontal,vertical);
    }
}

internal static class VisualNative
{
    internal static bool Keys(string? held=null) => new[]{1,2,4,5,6,0x10,0x11,0x12,0x5b,0x5c}.Any(k=>
        !(held=="Left"&&k==1 || held=="Right"&&k==2) && (Win32SharedNative.GetAsyncKeyState(k)&0x8000)!=0);
    internal static Point Cursor() { if(!GetCursorPos(out var p))throw new WindowsOperationException("İmleç konumu okunamadı.");return p; }
    internal static WindowsVisualSize Client(IntPtr window) {
        if(!GetClientRect(window,out var r))throw new WindowsOperationException("İstemci boyutu okunamadı.");return new(r.Right-r.Left,r.Bottom-r.Top);
    }
    internal static Rectangle PatchRect(Point p)=>new(p.X-32,p.Y-32,64,64);
    internal static Rectangle ContextRect(Point p,Rectangle anchor) {
        if(anchor.Width<256||anchor.Height<256)throw new WindowsOperationException("256×256 bağlam çapanın içine sığmıyor; görsel adımı yeniden kaydedin.");
        return new(Math.Clamp(p.X-128,anchor.Left,anchor.Right-256),Math.Clamp(p.Y-128,anchor.Top,anchor.Bottom-256),256,256);
    }
    internal static bool ExactRoot(Point p,long target)=>Win32SharedNative.GetAncestor(WindowFromPoint(p),2)==(IntPtr)target;
    internal static bool ExactRootOrOwnedPopup(Point p, long target)
    {
        IntPtr targetHwnd = (IntPtr)target;
        IntPtr hit = WindowFromPoint(p);
        if (hit == IntPtr.Zero) return false;
        IntPtr root = Win32SharedNative.GetAncestor(hit, 2);
        if (root == targetHwnd) return true;
        IntPtr enabledPopup = Win32SharedNative.GetWindow(targetHwnd, 6); // GW_ENABLEDPOPUP
        if (enabledPopup != IntPtr.Zero && root == enabledPopup) return true;
        if (root != IntPtr.Zero && Win32SharedNative.GetAncestor(root, 3) == targetHwnd) return true; // GA_ROOTOWNER
        return root != IntPtr.Zero && WindowsWindowResolver.Resolve(root) == targetHwnd;
    }
    internal static bool IsOccludingWindow(bool visible, bool iconic, long exStyle, uint cloak)
        => visible && !iconic && cloak == 0 && (exStyle & 0x00080020L) != 0x00080020L; // WS_EX_LAYERED | WS_EX_TRANSPARENT
    private static long ExStyle(IntPtr window) => (IntPtr.Size == 8 ? GetWindowLongPtr(window, -20) : (IntPtr)GetWindowLong(window, -20)).ToInt64();
    internal static bool Uncovered(Rectangle area,long target) {
        if(area.Width<=0||area.Height<=0||!System.Windows.Forms.SystemInformation.VirtualScreen.Contains(area))return false;
        for(IntPtr h=GetTopWindow(IntPtr.Zero);h!=IntPtr.Zero;h=Win32SharedNative.GetWindow(h,2)) {
            if(h==(IntPtr)target)return true;
            if(!IsOccludingWindow(IsWindowVisible(h),IsIconic(h),ExStyle(h),WindowsPreflight.ReadCloakState(h)))continue;
            if(!GetWindowRect(h,out var r))return false;
            var rect=Rectangle.FromLTRB(r.Left,r.Top,r.Right,r.Bottom);
            if(rect.IntersectsWith(area))return false; // Owned windows are deliberately NOT an exception.
        }
        return false;
    }
    // Capture via PW_RENDERFULLCONTENT first so Win11 DWM/DirectComposition windows don't return black frames.
    // Fall back to GetWindowDC + BitBlt only if PrintWindow returns false.
    internal static byte[] Capture(long target,Rectangle area,int output) {
        IntPtr h=(IntPtr)target;
        if(!Uncovered(area,target) || !GetWindowRect(h,out var r))throw new WindowsOperationException("Pencerenin önünde başka pencere var");
        var window=Rectangle.FromLTRB(r.Left,r.Top,r.Right,r.Bottom);
        if(!window.Contains(area)||area.Width*(long)area.Height>32000000)throw new WindowsOperationException("Görüntü hedef pencerenin dışında veya çok büyük.");
        using var bitmap=new Bitmap(area.Width,area.Height);
        bool captured=false;
        if(window.Width>0 && window.Height>0 && window.Width*(long)window.Height<=32000000) {
            using var full=new Bitmap(window.Width,window.Height);
            using(var fg=Graphics.FromImage(full)) {
                IntPtr hdc=fg.GetHdc();
                try { captured=Win32SharedNative.PrintWindow(h,hdc,2); } // PW_RENDERFULLCONTENT
                finally { fg.ReleaseHdc(hdc); }
            }
            if(captured) {
                using var g=Graphics.FromImage(bitmap);
                g.DrawImage(full,new Rectangle(0,0,area.Width,area.Height),
                    new Rectangle(area.X-window.X,area.Y-window.Y,area.Width,area.Height),GraphicsUnit.Pixel);
            }
        }
        if(!captured) {
            IntPtr dc=Win32SharedNative.GetWindowDC(h);if(dc==IntPtr.Zero)throw new WindowsOperationException("Hedef görüntüsü okunamadı.");
            try {
                using(var g=Graphics.FromImage(bitmap)) {
                    IntPtr destination=g.GetHdc();
                    try { if(!BitBlt(destination,0,0,area.Width,area.Height,dc,area.X-window.X,area.Y-window.Y,0x00CC0020))throw new WindowsOperationException("Hedef görüntüsü alınamadı."); }
                    finally {g.ReleaseHdc(destination);}
                }
            } finally {Win32SharedNative.ReleaseDC(h,dc);}
        }
        if(!Uncovered(area,target))throw new WindowsOperationException("Pencerenin önünde başka pencere var");
        return VisualImages.Gray(bitmap,output);
    }
    [StructLayout(LayoutKind.Sequential)] private struct Input { public uint Type; public Union Data; }
    [StructLayout(LayoutKind.Explicit)] private struct Union { [FieldOffset(0)] public Mouse Mouse; [FieldOffset(0)] public Keyboard Keyboard; }
    [StructLayout(LayoutKind.Sequential)] private struct Mouse { public int X,Y; public uint Data,Flags,Time; public UIntPtr Extra; }
    [StructLayout(LayoutKind.Sequential)] private struct Keyboard { public ushort Key,Scan;public uint Flags,Time;public UIntPtr Extra; }
    private static void Send(uint flags,Point p=default) {
        var input=new[]{new Input{Type=0,Data=new Union{Mouse=new Mouse{X=p.X,Y=p.Y,Flags=flags}}}};
        if(SendInput(1,input,Marshal.SizeOf<Input>())!=1)throw new WindowsOperationException("Fare gönderimi tamamlanmadı; tekrar edilmedi.",true);
    }
    internal static void Move(Point p,Rectangle desktop)=>Send(0x0001|0x8000|0x4000,VisualGeometry.Absolute(p,desktop));
    internal static void Button(string button,bool down)=>Send(button=="Left"?(down?2u:4u):(down?8u:16u));
    internal static void Wheel(bool horizontal, int wheelDelta)
    {
        var input = new[] { new Input { Type = 0, Data = new Union { Mouse = new Mouse { Data = unchecked((uint)wheelDelta), Flags = horizontal ? 0x1000u : 0x0800u } } } };
        if (SendInput(1, input, Marshal.SizeOf<Input>()) != 1)
            throw new WindowsOperationException("Kaydırma gönderimi tamamlanmadı; tekrar edilmedi.", true);
    }
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left,Top,Right,Bottom; }
    [DllImport("user32.dll")] private static extern uint SendInput(uint count,Input[] input,int size);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point p);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point p);
    [DllImport("user32.dll")] private static extern IntPtr GetTopWindow(IntPtr h);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr window, int index);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h,out Rect rect);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr h,out Rect rect);
    [DllImport("user32.dll")] internal static extern uint GetDpiForWindow(IntPtr h);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr destination,int x,int y,int w,int h,IntPtr source,int sx,int sy,uint operation);
}
