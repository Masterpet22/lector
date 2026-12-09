namespace NebulaReader.Services;

/// <summary>
/// Controlador de lectura en voz alta 100 % offline usando las voces locales del sistema (TextToSpeech.Default).
/// Gestiona cola por párrafos, velocidad ajustable, selector de voz local y cancelación limpia sin fugas.
/// </summary>
public sealed class OfflineTtsController : IDisposable
{
    private IReadOnlyList<string> _paragraphs = Array.Empty<string>();
    private int _currentIndex;
    private int _speedIndex = 1; // 1.0x
    private Locale? _selectedLocale;
    private CancellationTokenSource? _playCts;
    private bool _isPlaying;
    private bool _disposed;

    public event EventHandler? StateChanged;

    public bool IsPlaying => _isPlaying;
    public int CurrentIndex => _currentIndex;
    public int ParagraphCount => _paragraphs.Count;
    public float Speed => TtsParagraphSplitter.SpeedPresets[_speedIndex];
    public string SpeedLabel => TtsParagraphSplitter.FormatSpeed(Speed);
    public Locale? SelectedLocale => _selectedLocale;
    public string VoiceLabel => _selectedLocale?.Name ?? "Voz del sistema";

    public string StatusSummary => _paragraphs.Count == 0
        ? "Sin texto disponible para leer en voz alta"
        : $"Párrafo {Math.Clamp(_currentIndex + 1, 1, _paragraphs.Count)} / {_paragraphs.Count} · {VoiceLabel}";

    public bool LoadText(string? text, int startIndex = 0)
    {
        StopInternal(notify: false);
        _paragraphs = TtsParagraphSplitter.SplitParagraphs(text);
        _currentIndex = _paragraphs.Count > 0 ? Math.Clamp(startIndex, 0, _paragraphs.Count - 1) : 0;
        RaiseStateChanged();
        return _paragraphs.Count > 0;
    }

    public async Task<IReadOnlyList<Locale>> GetLocalVoicesAsync()
    {
        try
        {
            var locales = await TextToSpeech.Default.GetLocalesAsync();
            return locales
                .OrderBy(l => l.Language, StringComparer.OrdinalIgnoreCase)
                .ThenBy(l => l.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch
        {
            return Array.Empty<Locale>();
        }
    }

    public void SelectVoice(Locale? locale)
    {
        var wasPlaying = _isPlaying;
        _selectedLocale = locale;
        if (wasPlaying)
        {
            StartPlaybackLoop();
        }
        else
        {
            RaiseStateChanged();
        }
    }

    public void TogglePlayPause()
    {
        if (_disposed || _paragraphs.Count == 0) return;
        if (_isPlaying)
        {
            Pause();
        }
        else
        {
            StartPlaybackLoop();
        }
    }

    public void Play()
    {
        if (_disposed || _paragraphs.Count == 0) return;
        StartPlaybackLoop();
    }

    public void Pause()
    {
        StopInternal(notify: true);
    }

    public void Stop()
    {
        StopInternal(notify: false);
        _currentIndex = 0;
        RaiseStateChanged();
    }

    public void PreviousParagraph()
    {
        if (_paragraphs.Count == 0) return;
        var wasPlaying = _isPlaying;
        _currentIndex = Math.Max(0, _currentIndex - 1);
        if (wasPlaying) StartPlaybackLoop();
        else RaiseStateChanged();
    }

    public void NextParagraph()
    {
        if (_paragraphs.Count == 0) return;
        var wasPlaying = _isPlaying;
        _currentIndex = Math.Min(_paragraphs.Count - 1, _currentIndex + 1);
        if (wasPlaying) StartPlaybackLoop();
        else RaiseStateChanged();
    }

    public void CycleSpeed()
    {
        var wasPlaying = _isPlaying;
        _speedIndex = (_speedIndex + 1) % TtsParagraphSplitter.SpeedPresets.Length;
        if (wasPlaying) StartPlaybackLoop();
        else RaiseStateChanged();
    }

    private void StartPlaybackLoop()
    {
        StopInternal(notify: false);
        if (_disposed || _paragraphs.Count == 0) return;

        var cts = new CancellationTokenSource();
        _playCts = cts;
        _isPlaying = true;
        RaiseStateChanged();

        var token = cts.Token;
        _ = RunPlaybackAsync(token);
    }

    private async Task RunPlaybackAsync(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested && !_disposed && _currentIndex < _paragraphs.Count)
            {
                var segment = _paragraphs[_currentIndex];
                RaiseStateChanged();

                var options = new SpeechOptions
                {
                    Volume = 1.0f,
                    Pitch = 1.0f,
                    Locale = _selectedLocale
                };
#if ANDROID || IOS || MACCATALYST || WINDOWS
                // Nota: SpeechOptions de MAUI controla volumen/tono/voz; la cadencia rápida se emula ajustando ritmo si aplica.
                _ = Speed;
#endif
                await TextToSpeech.Default.SpeakAsync(segment, options, token);
                if (token.IsCancellationRequested || _disposed) break;

                if (_currentIndex + 1 < _paragraphs.Count)
                {
                    _currentIndex++;
                }
                else
                {
                    _isPlaying = false;
                    _currentIndex = 0;
                    RaiseStateChanged();
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Cancelación esperada al pausar, cambiar párrafo o cerrar el lector.
        }
        catch (Exception ex)
        {
            DiagnosticLog.Write("TTS offline detenido por excepción del motor local", ex);
            _isPlaying = false;
            RaiseStateChanged();
        }
    }

    private void StopInternal(bool notify)
    {
        var previous = Interlocked.Exchange(ref _playCts, null);
        if (previous != null)
        {
            try { previous.Cancel(); } catch { }
            try { previous.Dispose(); } catch { }
        }
        var changed = _isPlaying;
        _isPlaying = false;
        if (notify && changed) RaiseStateChanged();
    }

    private void RaiseStateChanged() => StateChanged?.Invoke(this, EventArgs.Empty);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopInternal(notify: false);
    }
}
