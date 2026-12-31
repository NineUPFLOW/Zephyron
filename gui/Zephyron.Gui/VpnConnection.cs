using Zephyron.Proxy;

namespace Zephyron.Gui;

// Общий опрос для окна и трея. Смена сервера отменяет достоверность старых ответов.
internal sealed class VpnConnection(Func<Task<(string? Server, bool Automatic)>> poll)
{
    internal static readonly VpnConnection Shared = new(() =>
        TunnelStatus.CurrentExitAsync(CancellationToken.None));

    private readonly object _gate = new();
    private readonly SemaphoreSlim _changes = new(1, 1);
    private Task<(string? Server, bool Automatic)>? _pending;
    private long _until;
    private int _revision;
    private bool _changing;
    internal int Revision { get { lock (_gate) return _revision; } }
    internal bool Changing { get { lock (_gate) return _changing; } }

    internal Task<(string? Server, bool Automatic)> ReadAsync() => ReadAsync(CancellationToken.None);

    internal async Task<(string? Server, bool Automatic)> ReadAsync(CancellationToken cancellationToken)
    {
        Task<(string? Server, bool Automatic)> request;
        lock (_gate)
        {
            if (_changing) return (null, false);
            if (_pending is null || (_pending.IsCompleted && Environment.TickCount64 >= _until))
            {
                _until = Environment.TickCount64 + 750;
                _pending = poll();
            }
            request = _pending;
        }
        var result = await request.WaitAsync(cancellationToken).ConfigureAwait(false);
        lock (_gate) return request == _pending ? result : (null, false);
    }

    internal async Task<string?> ServerAsync(CancellationToken token) =>
        (await ReadAsync().WaitAsync(token).ConfigureAwait(false)).Server;

    internal async Task<bool> SwitchAsync(Func<Task<bool>> apply)
    {
        await _changes.WaitAsync().ConfigureAwait(false);
        try
        {
            lock (_gate) { _changing = true; _revision++; _pending = null; }
            return await apply().ConfigureAwait(false);
        }
        finally
        {
            lock (_gate) { _changing = false; _revision++; }
            _changes.Release();
        }
    }

    internal static string Display(string? tag, bool changing) =>
        changing ? "Переключение…" : tag switch
        {
            null => "Нет данных",
            "direct" => "Мимо VPN",
            _ when tag.StartsWith("auto", StringComparison.OrdinalIgnoreCase) => "Подключение…",
            _ => TunnelStatus.NameOf(tag),
        };
}
