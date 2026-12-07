namespace SmartFarm.Infrastructure.Control;

internal static class ControlExecutionGate
{
    private static readonly SemaphoreSlim Gate = new(1);

    public static async Task<IDisposable> EnterAsync(CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        return new Lease();
    }

    private sealed class Lease : IDisposable
    {
        public void Dispose() => Gate.Release();
    }
}
