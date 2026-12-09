using NebulaReader.Models;

namespace NebulaReader.Services;

public sealed record ReadingStatsSummary(
    int CurrentStreakDays,
    int TodayActiveSeconds,
    int WeekActiveSeconds,
    double AveragePagesPerHour,
    int TotalSessions)
{
    public string TodayFormatted => ReadingStatsService.FormatDuration(TodayActiveSeconds);
    public string WeekFormatted => ReadingStatsService.FormatDuration(WeekActiveSeconds);
    public string StreakFormatted => CurrentStreakDays == 1 ? "1 día" : $"{CurrentStreakDays} días";
    public bool HasAnyActivity => TodayActiveSeconds > 0 || WeekActiveSeconds > 0 || CurrentStreakDays > 0;
}

/// <summary>
/// Cálculo 100 % local y privado de racha diaria, tiempo activo leído y tiempo restante estimado.
/// </summary>
public static class ReadingStatsService
{
    public const int MinimumStreakDaySeconds = 30;

    public static ReadingStatsSummary ComputeSummary(IEnumerable<ReadingSession> sessions, DateTime? nowLocal = null)
    {
        var list = sessions.Where(s => s.ActiveSeconds > 0).ToArray();
        if (list.Length == 0)
        {
            return new ReadingStatsSummary(0, 0, 0, 0, 0);
        }

        var reference = nowLocal ?? DateTime.Now;
        var today = reference.Date;
        var weekStart = today.AddDays(-6);

        var secondsByDay = new Dictionary<DateTime, int>();
        var todaySeconds = 0;
        var weekSeconds = 0;
        long totalPaceSeconds = 0;
        long totalPacePages = 0;

        foreach (var s in list)
        {
            var localDay = (s.StartedAtUtc.Kind == DateTimeKind.Utc ? s.StartedAtUtc.ToLocalTime() : s.StartedAtUtc).Date;
            secondsByDay[localDay] = secondsByDay.GetValueOrDefault(localDay) + s.ActiveSeconds;

            if (localDay == today)
            {
                todaySeconds += s.ActiveSeconds;
            }
            if (localDay >= weekStart && localDay <= today)
            {
                weekSeconds += s.ActiveSeconds;
            }
            if (s.PagesRead > 0 && s.ActiveSeconds >= 5)
            {
                totalPaceSeconds += s.ActiveSeconds;
                totalPacePages += s.PagesRead;
            }
        }

        // Calcular racha consecutiva terminando hoy (o ayer si aún no se leyó hoy).
        var streak = 0;
        var cursor = secondsByDay.GetValueOrDefault(today) >= MinimumStreakDaySeconds
            ? today
            : today.AddDays(-1);

        while (secondsByDay.GetValueOrDefault(cursor) >= MinimumStreakDaySeconds)
        {
            streak++;
            cursor = cursor.AddDays(-1);
        }

        var pagesPerHour = totalPaceSeconds > 0
            ? (totalPacePages * 3600.0) / totalPaceSeconds
            : 0.0;

        return new ReadingStatsSummary(streak, todaySeconds, weekSeconds, pagesPerHour, list.Length);
    }

    public static TimeSpan? EstimateRemainingTime(BookItem book, IEnumerable<ReadingSession>? allSessions = null)
    {
        if (book == null || book.TotalPages <= 0) return null;

        var progress = LibraryBrowseService.GetProgress(book);
        if (progress >= 0.999) return null;

        var remainingFraction = Math.Clamp(1.0 - progress, 0.0, 1.0);
        var remainingUnits = Math.Max(0.25, remainingFraction * book.TotalPages);

        var sessions = allSessions?.Where(s => s.ActiveSeconds > 0).ToArray() ?? Array.Empty<ReadingSession>();

        // 1. Ritmo específico del propio libro (por progreso fraccional o páginas).
        var bookSessions = sessions.Where(s => string.Equals(s.BookId, book.Id, StringComparison.Ordinal)).ToArray();
        var bookSeconds = bookSessions.Sum(s => (long)s.ActiveSeconds);
        var bookPages = bookSessions.Sum(s => (long)s.PagesRead);
        var bookDelta = bookSessions.Sum(s => s.ProgressDelta);

        if (bookSeconds >= 30 && bookDelta >= 0.005)
        {
            var secondsPerFullBook = bookSeconds / bookDelta;
            var estSeconds = Math.Clamp(secondsPerFullBook * remainingFraction, 15, 3600 * 500);
            return TimeSpan.FromSeconds(estSeconds);
        }

        if (bookSeconds >= 20 && bookPages >= 1)
        {
            var secondsPerUnit = (double)bookSeconds / bookPages;
            return TimeSpan.FromSeconds(Math.Clamp(secondsPerUnit * remainingUnits, 15, 3600 * 500));
        }

        // 2. Ritmo promedio global del usuario.
        var allPaceSeconds = sessions.Where(s => s.PagesRead > 0).Sum(s => (long)s.ActiveSeconds);
        var allPacePages = sessions.Where(s => s.PagesRead > 0).Sum(s => (long)s.PagesRead);
        if (allPaceSeconds >= 60 && allPacePages >= 3)
        {
            var secondsPerUnit = (double)allPaceSeconds / allPacePages;
            return TimeSpan.FromSeconds(Math.Clamp(secondsPerUnit * remainingUnits, 15, 3600 * 500));
        }

        // 3. Estimación conservadora inicial según formato.
        var fallbackSecPerUnit = book.Format switch
        {
            BookFormat.Epub => 300.0, // ~5 min por capítulo
            BookFormat.Pdf => 90.0,   // ~1.5 min por página
            _ => 35.0                 // ~35 s por página de cómic/manga
        };
        return TimeSpan.FromSeconds(Math.Clamp(fallbackSecPerUnit * remainingUnits, 15, 3600 * 500));
    }

    public static string FormatDuration(int totalSeconds)
    {
        if (totalSeconds <= 0) return "0 min";
        if (totalSeconds < 60) return "< 1 min";
        var totalMinutes = (int)Math.Round(totalSeconds / 60.0);
        if (totalMinutes < 60) return $"{totalMinutes} min";
        var hours = totalMinutes / 60;
        var minutes = totalMinutes % 60;
        return minutes == 0 ? $"{hours} h" : $"{hours} h {minutes} min";
    }

    public static string? FormatRemainingTime(TimeSpan? remaining)
    {
        if (remaining is not { } span || span.TotalSeconds <= 0) return null;
        if (span.TotalMinutes < 1) return "< 1 min restante";
        var totalMinutes = (int)Math.Round(span.TotalMinutes);
        if (totalMinutes < 60) return $"~{totalMinutes} min restantes";
        var hours = totalMinutes / 60;
        var minutes = totalMinutes % 60;
        return minutes == 0 ? $"~{hours} h restantes" : $"~{hours} h {minutes} min restantes";
    }
}

/// <summary>
/// Registra duración activa de lectura descartando pausas prolongadas de inactividad (&gt; 2 min).
/// </summary>
public sealed class ReadingSessionTracker
{
    public const int MaxActiveGapSeconds = 120;

    private readonly string _bookId;
    private readonly DateTime _startedAtUtc;
    private DateTime _lastActivityUtc;
    private double _activeSeconds;
    private int _lastPage;
    private int _pagesRead;
    private double _startProgress;
    private double _maxProgress;

    public ReadingSessionTracker(string bookId, int initialPage, double initialProgress, DateTime? startedAtUtc = null)
    {
        _bookId = bookId;
        var now = startedAtUtc ?? DateTime.UtcNow;
        _startedAtUtc = now;
        _lastActivityUtc = now;
        _lastPage = Math.Max(1, initialPage);
        _startProgress = Math.Clamp(initialProgress, 0, 1);
        _maxProgress = _startProgress;
    }

    public void RecordActivity(int currentPage, double currentProgress, DateTime? utcNow = null)
    {
        var now = utcNow ?? DateTime.UtcNow;
        var gap = (now - _lastActivityUtc).TotalSeconds;
        if (gap is > 0 and <= MaxActiveGapSeconds)
        {
            _activeSeconds += gap;
        }
        _lastActivityUtc = now;

        if (currentPage > _lastPage)
        {
            _pagesRead += currentPage - _lastPage;
        }
        _lastPage = Math.Max(1, currentPage);

        var clamped = Math.Clamp(currentProgress, 0, 1);
        if (clamped > _maxProgress)
        {
            _maxProgress = clamped;
        }
    }

    public ReadingSession? BuildSession(DateTime? utcNow = null, int minActiveSeconds = 10)
    {
        var now = utcNow ?? DateTime.UtcNow;
        var gap = (now - _lastActivityUtc).TotalSeconds;
        if (gap is > 0 and <= MaxActiveGapSeconds)
        {
            _activeSeconds += gap;
        }
        _lastActivityUtc = now;

        var totalSeconds = (int)Math.Round(_activeSeconds);
        if (totalSeconds < minActiveSeconds || string.IsNullOrWhiteSpace(_bookId))
        {
            return null;
        }

        return new ReadingSession
        {
            Id = Guid.NewGuid().ToString("N"),
            BookId = _bookId,
            StartedAtUtc = _startedAtUtc,
            ActiveSeconds = totalSeconds,
            PagesRead = Math.Max(0, _pagesRead),
            ProgressDelta = Math.Clamp(_maxProgress - _startProgress, 0, 1)
        };
    }
}
