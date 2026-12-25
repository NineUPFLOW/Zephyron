namespace Zephyron.Supervisor;

/// <summary>Серия замеров относится к одному физическому подключению.</summary>
internal sealed class DnsObservation
{
    private int? _adapter;
    private long? _recoveringSince;

    public void Recover(long now)
    {
        Invalidate();
        _recoveringSince = now;
    }
    private bool _confirmedOnce;
    public bool Direct { get; private set; } = true;
    public bool Tcp { get; private set; }
    public bool Spare { get; private set; }
    // До первого замера сбрасываем сохранённый режим прошлого запуска.
    public bool CanApply { get; private set; } = true;

    public void Invalidate()
    {
        _adapter = null;
        _confirmedOnce = false;
        CanApply = false;
    }

    public bool Record(int? start, int? end, bool direct, bool tcp, bool spare, long? now = null)
    {
        if (start is null || start != end)
        {
            Invalidate();
            return false;
        }

        if (_adapter.HasValue && _adapter != end)
            Recover(now ?? Environment.TickCount64);

        if (_recoveringSince is long started && !direct && !tcp && !spare
            && (now ?? Environment.TickCount64) - started < 20_000)
            return false;

        _recoveringSince = null;
        if (_adapter != end)
            _confirmedOnce = false;
        _adapter = end;
        CanApply = true;

        if (direct && !Direct && !_confirmedOnce)
        {
            _confirmedOnce = true;
            return true;
        }

        _confirmedOnce = false;
        Direct = direct;
        Tcp = !direct && tcp;
        Spare = !direct && !tcp && spare;
        return true;
    }
}
