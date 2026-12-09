using SQLite;

namespace NebulaReader.Models;

/// <summary>
/// Sesión local ligera de lectura activa (sin contar periodos de inactividad), 100 % local y privada.
/// </summary>
[Table("ReadingSessions")]
public sealed class ReadingSession
{
    [PrimaryKey]
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    [Indexed(Name = "IX_ReadingSessions_BookId")]
    public string BookId { get; set; } = string.Empty;

    [Indexed(Name = "IX_ReadingSessions_StartedAtUtc")]
    public DateTime StartedAtUtc { get; set; } = DateTime.UtcNow;

    /// <summary>Duración activa de lectura en segundos.</summary>
    public int ActiveSeconds { get; set; }

    /// <summary>Páginas o capítulos avanzados durante la sesión.</summary>
    public int PagesRead { get; set; }

    /// <summary>Incremento fraccional del progreso total del documento [0..1].</summary>
    public double ProgressDelta { get; set; }
}
