namespace NebulaReader.Services;

public sealed record OcrLanguageOption(string Code, string Label, string Description);

/// <summary>Catálogo compartido de idiomas OCR para el visor PDF normal y adaptable.</summary>
public static class OcrLanguageCatalog
{
    public const string DefaultCode = "auto";

    public static IReadOnlyList<OcrLanguageOption> Options { get; } =
    [
        new("auto", "Automático", "Detecta español e inglés según la página"),
        new("es", "Español", "Prioriza acentos y vocabulario en español"),
        new("en", "Inglés", "Prioriza texto en inglés")
    ];

    public static string Normalize(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return DefaultCode;
        var trimmed = code.Trim();
        foreach (var option in Options)
        {
            if (string.Equals(option.Code, trimmed, StringComparison.OrdinalIgnoreCase))
                return option.Code;
        }
        return DefaultCode;
    }

    public static OcrLanguageOption Get(string? code)
    {
        var normalized = Normalize(code);
        return Options.First(option => option.Code == normalized);
    }

    public static string GetLabel(string? code) => Get(code).Label;
}

/// <summary>
/// Coordina en orden LIFO el cierre de diálogos y superposiciones modales propios al pulsar Atrás o Escape.
/// </summary>
public sealed class ModalDismissCoordinator
{
    private readonly object _sync = new();
    private readonly List<Entry> _entries = [];

    private sealed class Entry(Action dismiss)
    {
        public Action Dismiss { get; } = dismiss;
        public bool Active { get; set; } = true;
    }

    public bool HasActive
    {
        get
        {
            lock (_sync)
                return _entries.Count > 0;
        }
    }

    public IDisposable Push(Action dismiss)
    {
        ArgumentNullException.ThrowIfNull(dismiss);
        var entry = new Entry(dismiss);
        lock (_sync)
            _entries.Add(entry);
        return new Registration(this, entry);
    }

    public bool TryDismissTop()
    {
        Entry? top = null;
        lock (_sync)
        {
            for (var i = _entries.Count - 1; i >= 0; i--)
            {
                if (_entries[i].Active)
                {
                    top = _entries[i];
                    top.Active = false;
                    _entries.RemoveAt(i);
                    break;
                }
            }
        }

        if (top == null) return false;
        top.Dismiss();
        return true;
    }

    private void Remove(Entry entry)
    {
        lock (_sync)
        {
            entry.Active = false;
            _entries.Remove(entry);
        }
    }

    private sealed class Registration(ModalDismissCoordinator owner, Entry entry) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
                owner.Remove(entry);
        }
    }
}
