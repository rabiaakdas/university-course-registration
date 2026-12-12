namespace UniversityRegistration.Application;

// Owned by singleton CatalogCache, disposed after host requests drain.
public sealed class CatalogLoadCoordinator : IDisposable
{
    public const int GateCount = 32;
    readonly SemaphoreSlim[] gates = Enumerable.Range(0, GateCount).Select(_ => new SemaphoreSlim(1, 1)).ToArray();
    public int GateIndex(CatalogCacheKey key) => (int)((uint)HashCode.Combine(key) % GateCount);
    public SemaphoreSlim Gate(CatalogCacheKey key) => gates[GateIndex(key)];
    public void Dispose() { foreach (var gate in gates) gate.Dispose(); }
}