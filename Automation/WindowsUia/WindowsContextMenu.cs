using System.Drawing;
using System.Diagnostics;
using FlaUI.Core.Definitions;
namespace CustomTouchpad;

internal interface IContextMenuSession
{
    ITargetKeyboardSession Keyboard { get; }
    void Prepare(CancellationToken token);
    bool WaitForNewMenu(int milliseconds,CancellationToken token);
    bool VisibleAnchor(CancellationToken token);
    void RightClick(CancellationToken token);
}
internal static class TargetContextMenu
{
    internal static WindowsActionResult Execute(IContextMenuSession session,WindowsMacroStep step,CancellationToken token) {
        bool sent=false;
        try {
            StepRepetition.Validate(step.Kind,step.Repeatable,step.Repeat);
            session.Prepare(token);
            var shortcut=step with {Kind=WindowsStepKind.SendShortcut,Text="Shift+F10"};
            var key=TargetKeyboard.Execute(session.Keyboard,shortcut,token);sent=key.Sent;
            if(session.WaitForNewMenu(1500,token))return new(true,"Sağ tık menüsü açıldı.",sent);
            if(session.VisibleAnchor(token)) {
                if(session.WaitForNewMenu(0,token))return new(true,"Sağ tık menüsü açıldı.",sent);
                session.RightClick(token);sent=true;
                if(session.WaitForNewMenu(1500,token))return new(true,"Sağ tık menüsü açıldı.",true);
            }
            throw new WindowsOperationException("Sağ tık menüsü açılmadı",sent);
        } catch(WindowsOperationException ex) when(sent&&!ex.MayHaveChangedApplication) {throw new WindowsOperationException(ex.Message,true,ex);}
        catch(OperationCanceledException ex) when(sent){throw new WindowsOperationException("Sağ tık adımı iptal edildi; tekrar gönderilmedi.",true,ex);}
    }
}
public sealed partial class WindowsUiaDriver
{
    private sealed class ContextMenuSession : IContextMenuSession
    {
        private readonly WindowsUiaDriver _driver;
        private readonly WindowsWindowTarget _target;
        private readonly WindowsMacroStep _step;
        private readonly VisualSession _visual;
        private HashSet<string> _before=new(StringComparer.Ordinal);
        public ITargetKeyboardSession Keyboard { get; }
        internal ContextMenuSession(WindowsUiaDriver driver,WindowsWindowTarget target,WindowsMacroStep step) {
            _driver=driver;_target=target;_step=step;_visual=new(driver,target,step);Keyboard=new KeyboardSession(driver,target,step);
        }
        public void Prepare(CancellationToken token) {
            _driver.EnsureThread();ValidateTarget(_target,token);_ = _driver.ResolveForAction(_target,_step,token);
            _visual.Activate(token);_before=Menus(token);
        }
        private HashSet<string> Menus(CancellationToken token) {
            ValidateTarget(_target,token);var result=new HashSet<string>(StringComparer.Ordinal);
            foreach(var window in WindowsWindowResolver.OwnedWindows((IntPtr)_target.Handle)) {
                token.ThrowIfCancellationRequested();Native.GetWindowThreadProcessId(window,out uint pid);
                if(pid!=_target.ProcessId&&pid!=_target.HostedContent?.ProcessId)continue;
                string cls=Native.ClassName(window);
                if(window!=(IntPtr)_target.Handle&&(cls=="#32768"||cls.Contains("Popup",StringComparison.OrdinalIgnoreCase)))result.Add("hwnd:"+window);
                var scan=_driver.Walk(_driver._automation.FromHandle(window),token);
                if(!scan.Complete)throw new WindowsObservationUnknownException("Menü ağacı tamamlanamadı.");
                foreach(var node in scan.Nodes) {
                    var element=node.Element;
                    if(TypeOf(element)!=ControlType.Menu||Read(() => element.IsOffscreen, false))continue;
                    int owner=element.Properties.ProcessId.Value;
                    if(owner!=_target.ProcessId&&owner!=_target.HostedContent?.ProcessId)continue;
                    string id=RuntimeIdentity(element);if(id.Length==0)throw new WindowsObservationUnknownException("Menü kimliği okunamadı.");result.Add("uia:"+id);
                }
            }
            return result;
        }
        public bool WaitForNewMenu(int milliseconds,CancellationToken token) {
            var watch=Stopwatch.StartNew();
            do {token.ThrowIfCancellationRequested();if(Menus(token).Except(_before).Any())return true;if(watch.ElapsedMilliseconds>=milliseconds)return false;_visual.Wait(50,token);}while(true);
        }
        private Rectangle Bounds(CancellationToken token) {
            _driver.EnsureThread();ValidateTarget(_target,token);
            var found=_driver.ResolveForAction(_target,_step,token);var e=found.Element;
            if(IsPassword(e))throw new WindowsOperationException("Parola alanına gönderilmedi.");
            var bounds=e.BoundingRectangle;
            if(Read(() => e.IsOffscreen, false)||!ElementEnabled(e)||bounds.Width<=1||bounds.Height<=1||!SystemInformation.VirtualScreen.Contains(bounds))return Rectangle.Empty;
            return bounds;
        }
        public bool VisibleAnchor(CancellationToken token)=>!Bounds(token).IsEmpty;
        public void RightClick(CancellationToken token) {
            bool moved=false,held=false,attempted=false;Point saved=default;
            try {
                _visual.Activate(token);var bounds=Bounds(token);if(bounds.IsEmpty)throw new WindowsOperationException("Öğe ekranda görünür değil.");
                var center=new Point(bounds.Left+bounds.Width/2,bounds.Top+bounds.Height/2);saved=_visual.Cursor;
                void Guard() {token.ThrowIfCancellationRequested();ValidateTarget(_target,token);if(!_visual.Foreground||_visual.KeysDown||!KeyboardNative.IsWindowEnabled((IntPtr)_target.Handle)||!_visual.Uncovered(center)||!VisualNative.Uncovered(bounds,_target.Handle)||Bounds(token)!=bounds)throw new WindowsOperationException("Sağ tık fare ön koşulları sağlanmadı.",attempted);}
                Guard();moved=true;_visual.Move(center,SystemInformation.VirtualScreen);Guard();
                if(!VisualGeometry.Near(_visual.Cursor,center))throw new WindowsOperationException(VisualMouse.Interrupted);
                attempted=true;held=true;_visual.Button("Right",true);_visual.Button("Right",false);held=false;
            } catch(Exception ex) when(attempted){throw new WindowsOperationException("Sağ tık gönderimi belirsiz; tekrar edilmedi.",true,ex);}
            finally {try{if(held)_visual.Button("Right",false);}finally{if(moved)_visual.Move(saved,SystemInformation.VirtualScreen);}}
        }
    }
}
