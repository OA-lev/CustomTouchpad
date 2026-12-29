namespace CustomTouchpad;
public sealed partial class WindowsUiaDriver
{
    internal bool? ObserveEnabled(WindowsWindowTarget target, WindowsElementSelector selector, CancellationToken token) {
        EnsureThread(); ValidateTarget(target, token);
        try { var found = Resolve(target, selector, token); return found == null ? false : found.Visibility == WindowsObservation.Visibility.Unknown ? null : found.Visible && ElementEnabled(found.Element); }
        catch (WindowsObservationUnknownException) { return null; }
    }
    internal bool? ObserveVisible(WindowsWindowTarget target, WindowsElementSelector selector, CancellationToken token) {
        EnsureThread(); ValidateTarget(target, token);
        try { var found = Resolve(target, selector, token); return found == null ? false : found.Visibility == WindowsObservation.Visibility.Unknown ? null : found.Visible; }
        catch (WindowsObservationUnknownException) { return null; }
    }
}
