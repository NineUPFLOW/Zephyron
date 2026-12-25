using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Zephyron.Core;

namespace Zephyron.Supervisor;

/// <summary>События питания без привязки к окну. Сетевые вызовы выполняются только в цикле надзора.</summary>
internal sealed class ConnectionLifecycle : IDisposable
{
    private static readonly ConcurrentDictionary<nint, ConnectionLifecycle> Active = new();
    private static readonly Notification Callback = Dispatch;
    private static int _next;
    private readonly nint _id = Interlocked.Increment(ref _next);
    private nint _registration;
    private int _suspended;
    private int _resume;
    private string? _lastNetwork;

    internal bool Listening => _registration != 0;
    internal bool Sleeping => Volatile.Read(ref _suspended) != 0;

    internal ConnectionLifecycle(string? initial) => _lastNetwork = initial;

    internal void Listen()
    {
        if (!OperatingSystem.IsWindows() || !Active.TryAdd(_id, this))
            return;

        try
        {
            var parameters = new Subscription { Function = Marshal.GetFunctionPointerForDelegate(Callback), Context = _id };
            if (PowerRegisterSuspendResumeNotification(2, ref parameters, out var registration) == 0)
                _registration = registration;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // На старых системах остаётся проверка интервала между тактами.
        }
        finally
        {
            if (!Listening)
                Active.TryRemove(_id, out _);
        }
    }

    private static uint Dispatch(nint context, uint kind, nint data)
    {
        if (Active.TryGetValue(context, out var watcher))
            watcher.Signal(kind);
        return 0;
    }

    internal void Signal(uint kind)
    {
        switch (kind)
        {
            case 4: // PBT_APMSUSPEND
                Volatile.Write(ref _suspended, 1);
                break;
            case 18: // PBT_APMRESUMEAUTOMATIC
            case 6: // PBT_APMRESUMECRITICAL
                Interlocked.Exchange(ref _resume, 1);
                Volatile.Write(ref _suspended, 0);
                break;
            case 7 when Sleeping: // PBT_APMRESUMESUSPEND после автоматического события не дублируем
                Interlocked.Exchange(ref _resume, 1);
                Volatile.Write(ref _suspended, 0);
                break;
        }
    }

    internal bool Changed(string? network)
    {
        bool resumed = Interlocked.Exchange(ref _resume, 0) != 0;
        bool changed = network is not null && network != _lastNetwork;
        _lastNetwork = network;
        return resumed || changed;
    }

    public void Dispose()
    {
        Active.TryRemove(_id, out _);
        var registration = Interlocked.Exchange(ref _registration, 0);
        if (registration != 0)
            PowerUnregisterSuspendResumeNotification(registration);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Subscription { public nint Function; public nint Context; }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate uint Notification(nint context, uint kind, nint data);

    [DllImport("powrprof.dll", ExactSpelling = true)]
    private static extern uint PowerRegisterSuspendResumeNotification(uint flags, ref Subscription recipient, out nint registration);

    [DllImport("powrprof.dll", ExactSpelling = true)]
    private static extern uint PowerUnregisterSuspendResumeNotification(nint registration);
}
