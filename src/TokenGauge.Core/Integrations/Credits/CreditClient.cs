namespace TokenGauge.Core;

public abstract class CreditClient(CreditProvider provider, HttpMessageHandler? handler = null) : ICreditClient
{
    protected readonly CreditHttp Http = new(provider, handler);
    public CreditProvider Provider { get; } = provider;
    public CreditSession? Session { get; private set; }
    public event Func<CreditSession, Task>? SessionChanged;
    public void SetSession(CreditSession? session) { session?.Validate(Provider); Session = session; }
    protected CreditSession RequireSession() => Session ?? throw new CreditException("请先连接账号。");
    protected async Task RenewAsync(CancellationToken ct)
    {
        var current = RequireSession();
        var renewed = await CreditAuthentication.RefreshAsync(Http, current, ct);
        ct.ThrowIfCancellationRequested();
        if (!ReferenceEquals(current, Session)) throw new OperationCanceledException(ct);
        if (SessionChanged is { } save) await save(renewed);
        ct.ThrowIfCancellationRequested(); Session = renewed;
    }
    public async Task<CreditSnapshot> FetchAsync(CancellationToken ct)
    {
        if (RequireSession().ExpiresAt is { } expiry && expiry <= DateTimeOffset.UtcNow.AddMinutes(1) && Provider != CreditProvider.Doubao) await RenewAsync(ct);
        try { return await FetchCoreAsync(ct); }
        catch (CreditException ex) when (ex.StatusCode == 401 && Provider != CreditProvider.Doubao && RequireSession().RefreshToken.Length > 0)
        { await RenewAsync(ct); return await FetchCoreAsync(ct); }
    }
    protected abstract Task<CreditSnapshot> FetchCoreAsync(CancellationToken ct);
    public abstract Task ClaimAsync(CreditSnapshot snapshot, CancellationToken ct);
    public virtual void Dispose() => Http.Dispose();
}
