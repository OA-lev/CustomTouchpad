namespace CustomTouchpad;

public sealed partial class WindowsMacroPage
{
    private int? _visualReplace;
    internal bool VisualSelecting=>_picker.IsArmed&&_picker.VisualMode;
    internal void BeginVisualSelection(int insertion,int? replace=null) {
        if(_busy||_service.IsBusy) {Status("Önce süren işlemi bitirin.");return;}
        CancelWork();BlockEditorActive=true;_blockInsertion=Math.Clamp(insertion,0,_draft.Steps.Count);_visualReplace=replace;
        _picker.Arm(visual:true);SyncPresentation();_presentation.Finish();Status(AltGrWindowPicker.VisualHint);
    }
    private async void PickedVisual(WindowsVisualCapture capture) {
        try {await CaptureVisualAtAsync(capture);}catch(Exception ex){Failure("Görsel kayıt",ex);}
    }
    internal async Task CaptureVisualAtAsync(WindowsVisualCapture capture) {
        if(_disposed||_busy)return;
        _hoverOperation?.Cancel();_busy=true;int version=++_version;
        int insertion=_blockInsertion??_draft.Steps.Count;int? replace=_visualReplace;
        var cancellation=new CancellationTokenSource();_operation=cancellation;
        RefreshDraft();_presentation.Begin(WindowsEditorPhase.Inspecting);
        try {
            var recording=await _service.CaptureVisualAsync(capture,cancellation.Token);
            await UiAsync(()=> {
                if(version!=_version)return;
                _draft.RecordVisual(recording,insertion,replace);_visualReplace=null;_blockInsertion=null;
                if(!_draft.BringToFrontBeforeRun)_draft.SetBringToFront(true);
                Status("Görsel adım kaydedildi; 'Öne getir' otomatik açıldı (pencereyi öne getirir ve fareyi kısa süre kullanır).");
            });
        }catch(Exception ex){await UiAsync(()=>{if(version==_version)Failure("Görsel kayıt",ex);});}
        finally {
            await UiAsync(()=> {if(ReferenceEquals(_operation,cancellation))_operation=null;if(version==_version){_busy=false;SyncPresentation();if(_presentation.Phase!=WindowsEditorPhase.Error)_presentation.Finish();RefreshDraft();}});
            cancellation.Dispose();
        }
    }
}
