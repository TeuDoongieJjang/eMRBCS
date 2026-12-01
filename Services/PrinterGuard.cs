using eMRBCS.Global;
#if ANDROID
using eMRBCS.Platforms.Android;
#endif

namespace eMRBCS.Services;

internal static class PrinterGuard
{
    /// null = usable. Also false when the last background probe says the printer cannot be reached.
    /// Use this for enabling buttons / skipping the print prompt.
    /// Keep GetBlockReason() in the DoPrint wrappers so a manual attempt can still correct a stale status.
    public static string? GetUnavailableReason()
    {
        string? r = GetBlockReason();
        if (r != null) return r;
        if (PrinterStatusMonitor.Instance.State == PrinterState.Offline)
            return "The printer cannot be reached.\nMake sure it is turned on, in range and paired with this device.";
        return null;
    }
    /// null = printer can be used. Otherwise the reason (cheap, safe to call often).
    public static string? GetBlockReason()
    {
        var cfg = MyDeviceInfo.currentPrintConfig;
        if (cfg == null || string.IsNullOrWhiteSpace(cfg.bluetooth_address))
            return "No printer configuration is loaded.\nPlease load a printer under Utilities > Printer Config.";
#if ANDROID
        try { _ = EscPOScmdPrint.NormalizeMacAddress(cfg.bluetooth_address); }
        catch { return "The printer's Bluetooth address is invalid.\nPlease check Printer Config."; }

        try
        {
            var adapter = global::Android.Bluetooth.BluetoothAdapter.DefaultAdapter;
            if (adapter == null) return "This device has no Bluetooth.";
            if (!adapter.IsEnabled)
                return "Bluetooth is turned off.\nPlease turn on Bluetooth and make sure the printer is on.";
        }
        catch { }
        return null;
#else
        return "Printing is only implemented for Android.";
#endif
    }

#if ANDROID
    /// null = connected. Otherwise a friendly message (nothing was printed).
    public static async Task<string?> TryConnectAsync(EscPOScmdPrint printer, string rawMac)
    {
        try
        {
            await printer.ConnectAndPrepareAsync(EscPOScmdPrint.NormalizeMacAddress(rawMac));
            return null;
        }
        catch (Exception ex)
        {
            return "Cannot connect to the printer.\nMake sure it is turned on, in range and paired with this device.\n\nDetails: " + ex.Message;
        }
    }
#endif
}