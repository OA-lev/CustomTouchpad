namespace CustomTouchpad;

internal static class WindowsCalibrationCapabilities
{
    internal static WindowsElementInfo Match(WindowsInspection inspection, WindowsElementSelector selector)
    {
        var matches = inspection.Elements.Where(e => WindowsSelectorMatching.Element(selector, e.Selector)).ToArray();
        var check = WindowsRecording.Match(inspection.Target, selector, inspection.Elements.Select(e => e.Selector), inspection.Complete);
        if (!check.Unique || matches.Length != 1) throw new WindowsOperationException("Dene için öğe tekil olarak doğrulanamadı. " + check.Message);
        return matches[0];
    }
}
