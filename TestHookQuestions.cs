namespace CustomTouchpad;

// All access is confined to the UI thread, including the fake questions used by verification.
internal static class TestHookQuestions
{
    internal sealed record Question(string Id, string Text, string[] Buttons, Action<int> Click);
    private static readonly List<Question> Open = new();
    internal static IDisposable Register(string text, string[] buttons, Action<int> click)
    {
        var question = new Question(Guid.NewGuid().ToString("N"), text, buttons.ToArray(), click);
        Open.Add(question); return new Registration(question);
    }
    private sealed class Registration(Question question) : IDisposable { public void Dispose() => Open.Remove(question); }
    internal static bool IsOpen => Open.Count != 0;
    internal static object[] Snapshot() => Open.Select(q => (object)new { id = q.Id, text = q.Text, buttons = q.Buttons }).ToArray();
    internal static TestHookResponse Answer(string answer)
    {
        var question = Open.LastOrDefault();
        if (question == null) return TestHookResponse.Error("Açık soru yok.");
        int index;
        if (int.TryParse(answer, out int number)) index = number - 1;
        else {
            var matches = question.Buttons.Select((text, i) => (text, i)).Where(b => b.text.Equals(answer, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length != 1) return TestHookResponse.Error("Düğme metni bulunamadı veya belirsiz.");
            index = matches[0].i;
        }
        if (index < 0 || index >= question.Buttons.Length) return TestHookResponse.Error("Düğme sırası 1 ile düğme sayısı arasında olmalı.");
        question.Click(index); return TestHookResponse.Success("Soru cevaplandı.");
    }
}

internal static class TestHookActivity
{
    private static int _selecting;
    internal static bool IsSelecting => Volatile.Read(ref _selecting) != 0;
    internal static IDisposable EnterSelection() { Interlocked.Increment(ref _selecting); return new Selection(); }
    private sealed class Selection : IDisposable { public void Dispose() => Interlocked.Decrement(ref _selecting); }
}
