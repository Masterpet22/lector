namespace NebulaReader.Services;

/// <summary>
/// Compuerta asíncrona de prioridad sin espera activa: pausa tareas en segundo plano
/// (como el escaneo de proporciones PDF) mientras haya renderizados interactivos activos.
/// </summary>
public sealed class AsyncRenderPriorityGate
{
    private readonly object _sync = new();
    private int _activeCount;
    private TaskCompletionSource _idleTcs = CreateCompletedTcs();

    public int ActiveCount
    {
        get
        {
            lock (_sync)
            {
                return _activeCount;
            }
        }
    }

    public IDisposable EnterHighPriority()
    {
        lock (_sync)
        {
            if (_activeCount == 0)
            {
                _idleTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }

            _activeCount++;
        }

        return new Scope(this);
    }

    public async Task WaitForIdleAsync(CancellationToken ct = default)
    {
        while (true)
        {
            Task idleTask;
            lock (_sync)
            {
                if (_activeCount == 0)
                {
                    return;
                }

                idleTask = _idleTcs.Task;
            }

            await idleTask.WaitAsync(ct).ConfigureAwait(false);
        }
    }

    private void ExitHighPriority()
    {
        TaskCompletionSource? toComplete = null;
        lock (_sync)
        {
            if (_activeCount <= 0) return;
            _activeCount--;
            if (_activeCount == 0)
            {
                toComplete = _idleTcs;
            }
        }

        toComplete?.TrySetResult();
    }

    private static TaskCompletionSource CreateCompletedTcs()
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        tcs.TrySetResult();
        return tcs;
    }

    private sealed class Scope(AsyncRenderPriorityGate gate) : IDisposable
    {
        private AsyncRenderPriorityGate? _gate = gate;

        public void Dispose()
        {
            Interlocked.Exchange(ref _gate, null)?.ExitHighPriority();
        }
    }
}
