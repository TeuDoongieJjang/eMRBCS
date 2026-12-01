using eMRBCS.Global;
#if ANDROID
using eMRBCS.Platforms.Android;
#endif

namespace eMRBCS.Services;

public enum PrinterState { Unknown, Online, Offline }

internal sealed class PrinterStatusMonitor
{
    public static PrinterStatusMonitor Instance { get; } = new();
    private PrinterStatusMonitor() { }

    /// Set false to turn background probing off completely (buttons then only use the config/Bluetooth checks).
    public static bool Enabled = true;

    private const int OnlineEverySec = 5;      // was 15
    private const int OfflineEverySec = 3;     // was 6
    private const int SettleMs = 800;
    private const int ProbeTimeoutSec = 6;     // was 25
    private const int ProbeConnectSec = 3;     // NEW

    public event Action<PrinterState>? StatusChanged;   // raised on a background thread
    public PrinterState State { get; private set; } = PrinterState.Unknown;

    private readonly object _gate = new();
    private readonly SemaphoreSlim _radio = new(1, 1);   // only one of: probe / print touches Bluetooth
    private readonly SemaphoreSlim _wake = new(0, 1);
    private CancellationTokenSource? _cts;
    private int _users, _printing;
    private long _lastProbeEnd;
    private string _mac = "";

    /// Call from OnAppearing (ref-counted).
    public void Start()
    {
        lock (_gate)
        {
            _users++;
            if (_users > 1) return;
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;
            _ = Task.Run(() => LoopAsync(ct));
        }
    }

    /// Call from OnDisappearing.
    public void Stop()
    {
        lock (_gate)
        {
            if (_users == 0) return;
            _users--;
            if (_users > 0) return;
            _cts?.Cancel();
            _cts = null;
        }
    }

    public void RequestCheck()
    {
        try { _wake.Release(); } catch (SemaphoreFullException) { }
    }

    // ---------- used by PrintGate ----------
    public async Task BeginPrintAsync()
    {
        Interlocked.Increment(ref _printing);
        await _radio.WaitAsync();                 // waits for a running probe to finish
        try
        {
            long since = Environment.TickCount64 - Interlocked.Read(ref _lastProbeEnd);
            if (since < SettleMs) await Task.Delay((int)(SettleMs - since));
        }
        finally { _radio.Release(); }
    }

    public void EndPrint()
    {
        Interlocked.Exchange(ref _lastProbeEnd, Environment.TickCount64);
        Interlocked.Decrement(ref _printing);
    }

    public void ReportPrintResult(string result)
    {
        if (result.StartsWith("Done", StringComparison.OrdinalIgnoreCase)) Publish(PrinterState.Online);
        else if (result.StartsWith("Cannot connect", StringComparison.OrdinalIgnoreCase)) Publish(PrinterState.Offline);
    }

    // ---------- loop ----------
    private async Task LoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            PrinterState next = State;
            try { next = await CheckOnceAsync(ct); }
            catch (OperationCanceledException) { break; }
            catch { }

            if (ct.IsCancellationRequested) break;
            Publish(next);

            int sec = next == PrinterState.Offline ? OfflineEverySec : OnlineEverySec;
            try { await _wake.WaitAsync(TimeSpan.FromSeconds(sec), ct); }
            catch (OperationCanceledException) { break; }
        }
    }
    public async Task<PrinterState> CheckNowAsync()
    {
        PrinterState result;

        try
        {
            result = await CheckOnceAsync(CancellationToken.None);
        }
        catch
        {
            result = PrinterState.Offline;
        }

        Publish(result);
        return result;
    }

    private async Task<PrinterState> CheckOnceAsync(CancellationToken ct)
    {
        if (!Enabled || PrinterGuard.GetBlockReason() != null) return PrinterState.Unknown;

        string mac = MyDeviceInfo.currentPrintConfig?.bluetooth_address ?? "";
        if (mac != _mac) { _mac = mac; Publish(PrinterState.Unknown); }   // other printer: forget old result

#if ANDROID
        if (!BluetoothPermissionHelper.HasBluetoothPermissions()) return PrinterState.Unknown;   // never prompt from here
#endif
        if (_printing > 0) return State;

        await _radio.WaitAsync(ct);
        try
        {
            if (_printing > 0) return State;      // a print started while we were waiting
            bool ok = await ProbeAsync(mac).WaitAsync(TimeSpan.FromSeconds(ProbeTimeoutSec), ct);
            return ok ? PrinterState.Online : PrinterState.Offline;
        }
        catch (TimeoutException) { return PrinterState.Offline; }
        finally
        {
            Interlocked.Exchange(ref _lastProbeEnd, Environment.TickCount64);
            _radio.Release();
        }
    }

    private static async Task<bool> ProbeAsync(string mac)
    {
#if ANDROID
        var p = new EscPOScmdPrint { ConnectTimeoutSeconds = ProbeConnectSec, FastProbe = true };
        try
        {
            await p.ConnectAsync(EscPOScmdPrint.NormalizeMacAddress(mac));   // connect only, nothing is sent
            return true;
        }
        catch { return false; }
        finally { p.Disconnect(); }
#else
    await Task.CompletedTask;
    return false;
#endif
    }

    private void Publish(PrinterState s)
    {
        if (State == s) return;
        State = s;
        StatusChanged?.Invoke(s);
    }
}