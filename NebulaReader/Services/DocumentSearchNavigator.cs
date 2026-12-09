namespace NebulaReader.Services;

/// <summary>
/// Cálculo puro de índice cíclico para la minibarra de navegación continua de resultados de búsqueda.
/// </summary>
public static class DocumentSearchNavigator
{
    public static int StepIndex(int currentIndex, int delta, int totalCount)
    {
        if (totalCount <= 0) return -1;
        if (currentIndex < 0 || currentIndex >= totalCount)
        {
            return delta < 0 ? totalCount - 1 : 0;
        }

        var next = (currentIndex + delta) % totalCount;
        return next < 0 ? next + totalCount : next;
    }
}
