namespace CustomTouchpad;
internal static class WindowsContextMenuVerification
{
    private sealed class Session : IContextMenuSession, ITargetKeyboardSession
    {
        internal KeyboardChecks Checks=new();internal int Keys,Mouse;internal bool Visible=true,MenuFromKey,MenuFromMouse,Partial,MouseBlocked;
        internal List<KeyboardStroke> Strokes=new();
        public ITargetKeyboardSession Keyboard=>this;
        public void Prepare(CancellationToken token)=>token.ThrowIfCancellationRequested();
        public bool WaitForNewMenu(int milliseconds,CancellationToken token){token.ThrowIfCancellationRequested();return Keys>0&&MenuFromKey||Mouse>0&&MenuFromMouse;}
        public bool VisibleAnchor(CancellationToken token)=>Visible;
        public void RightClick(CancellationToken token){token.ThrowIfCancellationRequested();if(MouseBlocked)throw new WindowsOperationException("Fare ön koşulu engeli");Mouse++;}
        public KeyboardChecks Check(bool focus,CancellationToken token)=>Checks;
        public int Send(IReadOnlyList<KeyboardStroke> strokes){Keys++;Strokes.AddRange(strokes);return Partial?1:strokes.Count;}
        public string? ExpectedText(string text)=>null;
        public string? ReadText()=>null;
        public bool TrySelection(out string text){text="";return false;}
        public KeyboardClipboardSnapshot CaptureClipboard()=>throw new NotSupportedException();
        public KeyboardClipboardSnapshot? CopiedClipboard(uint before,CancellationToken token)=>throw new NotSupportedException();
        public bool RestoreClipboard(KeyboardClipboardSnapshot saved,uint expected)=>throw new NotSupportedException();
    }
    private static void Check(bool value,string message){if(!value)throw new InvalidOperationException(message);}
    internal static void RunCases(Action<string,Action> test) {
        var step=WindowsVerification.Plan().Steps[0] with {Kind=WindowsStepKind.ContextMenu,Text=""};
        foreach(var flags in new[]{new KeyboardChecks(Identity:false),new(Foreground:false),new(Focus:false),new(Modifiers:true),new(Modal:true),new(Password:true)})
            test("context_keyboard_guard_"+flags,()=>{var s=new Session{Checks=flags};try{TargetContextMenu.Execute(s,step,default);throw new InvalidOperationException("guard bypassed");}catch(WindowsOperationException){Check(s.Keys==0&&s.Mouse==0,"sent on guard failure");}});
        test("context_keyboard_menu_no_mouse",()=>{var s=new Session{MenuFromKey=true};var result=TargetContextMenu.Execute(s,step,default);Check(result.Verified&&s.Keys==1&&s.Mouse==0&&s.Strokes[0].Key==16&&s.Strokes[1].Key==121&&s.Strokes[^1].Up,"keyboard path");});
        test("context_mouse_fallback_one_plus_one",()=>{var s=new Session{MenuFromMouse=true};var result=TargetContextMenu.Execute(s,step,default);Check(result.Verified&&s.Keys==1&&s.Mouse==1,"fallback count");});
        foreach(bool visible in new[]{true,false})test("context_no_menu_visible_"+visible,()=>{var s=new Session{Visible=visible};try{TargetContextMenu.Execute(s,step,default);throw new InvalidOperationException("missing menu accepted");}catch(WindowsOperationException ex){Check(ex.Message=="Sağ tık menüsü açılmadı"&&s.Keys==1&&s.Mouse==(visible?1:0),"missing menu/count");}});
        test("context_partial_keyboard_never_falls_back",()=>{var s=new Session{Partial=true};try{TargetContextMenu.Execute(s,step,default);}catch(WindowsOperationException ex){Check(ex.MayHaveChangedApplication&&s.Keys==1&&s.Mouse==0,"partial fallback");return;}throw new InvalidOperationException("partial accepted");});
        test("context_mouse_guard_never_retries",()=>{var s=new Session{MouseBlocked=true};try{TargetContextMenu.Execute(s,step,default);}catch(WindowsOperationException ex){Check(ex.MayHaveChangedApplication&&s.Keys==1&&s.Mouse==0,"mouse retry");return;}throw new InvalidOperationException("mouse guard bypassed");});
        test("context_enum_policy_and_repeat",()=>{Check((int)WindowsStepKind.ContextMenu==(int)WindowsStepKind.PointDrag+1,"enum changed");Check(StepRepetition.Error(step.Kind,WindowsRepeatable.Yes,2)==StepRepetition.Once,"repeat allowed");var draft=new WindowsDraft();var plan=WindowsVerification.Plan();plan.Steps=new(){step};draft.Load(plan);Check(draft.Definition().ExecutionPolicy==ExecutionPolicy.ForegroundAllowedExplicitly,"focus permission missing");});
    }
}
