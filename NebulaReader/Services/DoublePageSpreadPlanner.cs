namespace NebulaReader.Services;

/// <summary>
/// Planificador determinista de pliegos para lectura a doble página.
/// Soporta portada individual (Cover Solo) y páginas panorámicas a ancho completo (aspect &lt; 1.0).
/// </summary>
public readonly record struct PageSpread(int PrimaryPageIndex, int? SecondaryPageIndex)
{
    public bool IsDouble => SecondaryPageIndex.HasValue;
}

public static class DoublePageSpreadPlanner
{
    /// <summary>
    /// Relación alto/ancho por debajo de la cual una página se considera panorámica (más ancha que alta).
    /// </summary>
    public const float PanoramicAspectRatioThreshold = 1.0f;

    public static bool IsPanoramic(float? aspectRatio) =>
        aspectRatio is > 0f and < PanoramicAspectRatioThreshold;

    /// <summary>
    /// Resuelve el pliego que contiene <paramref name="requestedPageIndex"/> respetando portada individual
    /// y páginas panorámicas sin aplastarlas junto a otra página.
    /// </summary>
    public static PageSpread ResolveSpread(
        int requestedPageIndex,
        int totalPages,
        bool coverSolo,
        Func<int, float?> getAspectRatio)
    {
        if (totalPages <= 0)
        {
            return new PageSpread(0, null);
        }

        var target = Math.Clamp(requestedPageIndex, 0, totalPages - 1);
        var index = 0;

        while (index < totalPages)
        {
            var spread = BuildSpreadAt(index, totalPages, coverSolo, getAspectRatio);
            var end = spread.SecondaryPageIndex ?? spread.PrimaryPageIndex;
            if (target >= spread.PrimaryPageIndex && target <= end)
            {
                return spread;
            }
            index = end + 1;
        }

        return new PageSpread(target, null);
    }

    public static int GetNextSpreadStart(
        int currentPageIndex,
        int totalPages,
        bool coverSolo,
        Func<int, float?> getAspectRatio)
    {
        if (totalPages <= 1) return 0;
        var current = ResolveSpread(currentPageIndex, totalPages, coverSolo, getAspectRatio);
        var next = (current.SecondaryPageIndex ?? current.PrimaryPageIndex) + 1;
        return Math.Clamp(next, 0, totalPages - 1);
    }

    public static int GetPreviousSpreadStart(
        int currentPageIndex,
        int totalPages,
        bool coverSolo,
        Func<int, float?> getAspectRatio)
    {
        if (totalPages <= 1) return 0;
        var current = ResolveSpread(currentPageIndex, totalPages, coverSolo, getAspectRatio);
        if (current.PrimaryPageIndex <= 0) return 0;
        var previous = ResolveSpread(current.PrimaryPageIndex - 1, totalPages, coverSolo, getAspectRatio);
        return previous.PrimaryPageIndex;
    }

    private static PageSpread BuildSpreadAt(
        int index,
        int totalPages,
        bool coverSolo,
        Func<int, float?> getAspectRatio)
    {
        if (coverSolo && index == 0)
        {
            return new PageSpread(0, null);
        }

        if (IsPanoramic(getAspectRatio(index)))
        {
            return new PageSpread(index, null);
        }

        var nextIndex = index + 1;
        if (nextIndex >= totalPages || IsPanoramic(getAspectRatio(nextIndex)))
        {
            return new PageSpread(index, null);
        }

        return new PageSpread(index, nextIndex);
    }
}
