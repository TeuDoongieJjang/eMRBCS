using eMRBCS.Global;
using eMRBCS.Models;
using eMRBCS.Services;

#if ANDROID
using eMRBCS.Platforms.Android;
#endif

namespace eMRBCS.Pages;

public partial class Reports : ContentPage
{
    private IDispatcherTimer? _printerTimer;
    private void UpdatePrintButton()
    {
        bool ok = PrinterGuard.GetUnavailableReason() == null;
        btnPrint.IsEnabled = ok;
        btnPrint.Text = (!ok && PrinterGuard.GetBlockReason() == null) ? "Print (printer offline)" : "Print";
    }
    DBService dbService;

    string profiles;

    //private static string logoBase64ImgStr = null;
    private string? logoBase64ImgStr;

    string imgLogoPath = "";
    public Reports()
    {
        InitializeComponent();
        LoadReports();

    }

    private void OnPrinterStatusChanged(PrinterState s) => MainThread.BeginInvokeOnMainThread(UpdatePrintButton);
    private void OnPrinterTick(object? s, EventArgs e) => UpdatePrintButton();

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        UpdatePrintButton();

        PrinterStatusMonitor.Instance.StatusChanged -= OnPrinterStatusChanged;
        PrinterStatusMonitor.Instance.StatusChanged += OnPrinterStatusChanged;
        PrinterStatusMonitor.Instance.Start();

        _printerTimer ??= Dispatcher.CreateTimer();
        _printerTimer.Interval = TimeSpan.FromSeconds(3);
        _printerTimer.Tick -= OnPrinterTick;
        _printerTimer.Tick += OnPrinterTick;
        _printerTimer.Start();

        await Task.Delay(100);
        string? reason = PrinterGuard.GetBlockReason();   // offline is shown on the button, not as a popup
        if (reason != null) await DisplayAlertAsync("Notice", reason, "Ok");
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        _printerTimer?.Stop();
        PrinterStatusMonitor.Instance.StatusChanged -= OnPrinterStatusChanged;
        PrinterStatusMonitor.Instance.Stop();
    }

    private async void LoadReports()
    {
        lstReports.ItemsSource = new List<string>
        {
            "Consumer List with Remarks",
            "Billed Consumers",
            "Unbilled Consumers"
        };
    }
    private static (string MeterReader, DateTime ReportDate) GetReportHeader(List<Consumers> list)
    {
        string reader = list.Select(c => c.billedby).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n))
                        ?? LoginUser.login_user?.fullname ?? "";
        DateTime date = MOA.ParseBillDate(list[0].billdate);
        return (reader, date);
    }
    private async void TapImgBack(object sender, TappedEventArgs e)
    {
        await Navigation.PopOnceAsync();
    }
    private void SetBusy(bool on, string text = "Please wait...")
    {
        lblBusy.Text = text;
        busyOverlay.IsVisible = on;
    }
    private async void OnPrintClick(object sender, EventArgs e)
    => await UiGuard.RunAsync("report-print", PrintSelectedReportAsync, btnPrint);
    private async Task PrintSelectedReportAsync()
    {
        if (lstReports.SelectedItem == null)
        {
            await DisplayAlertAsync("Notice", "Please select a report to print.", "Ok");
            return;
        }
        string? block = PrinterGuard.GetBlockReason();
        if (block != null) { await DisplayAlertAsync("Notice", block, "Ok"); return; }

        string printStat;
        dbService = new DBService();
        string printItem = lstReports.SelectedItem.ToString()!;

        SetBusy(true, "Printing, please wait...");
        try
        {
            switch (printItem)
            {
                case "Consumer List with Remarks":
                    {
                        var list = await dbService.LoadReportConsumerswithRemarks(1);
                        printStat = list is { Count: > 0 }
                            ? await DoPrintReportConsumerWithRemarks_EscPOS(list[0], list)
                            : "No consumer records with remarks found. Nothing to print.";
                        break;
                    }
                case "Billed Consumers":
                    {
                        var list = await dbService.LoadReportConsumersToList(1);
                        printStat = list is { Count: > 0 }
                            ? await DoPrintBilledSummary_EscPOS(list[0], list)
                            : "No billed consumers found. Nothing to print.";
                        break;
                    }
                case "Unbilled Consumers":
                    {
                        var list = await dbService.LoadReportUnbilledConsumers(1);
                        printStat = list is { Count: > 0 }
                            ? await DoPrintUnbilled_EscPOS(list[0], list)
                            : "No unbilled consumers found. Nothing to print.";
                        break;
                    }
                default:
                    printStat = "Unknown report selection.";
                    break;
            }
        }
        finally { SetBusy(false); }

        if (!string.IsNullOrWhiteSpace(printStat))
            await DisplayAlertAsync("Notice", printStat, "Ok");
    }
    public Task<string> DoPrintUnbilled_EscPOS(Consumers c, List<Consumers> l)
    {
        string? block = PrinterGuard.GetBlockReason();
        return block != null ? Task.FromResult(block) : PrintGate.RunAsync(() => DoPrintUnbilled_EscPOSCore(c, l));
    }
    public async Task<string> DoPrintUnbilled_EscPOSCore(Consumers consumer, List<Consumers> consumers)
    {
        if (consumer == null)
            return "No consumer record selected.";
        if (consumers == null || consumers.Count == 0)
            return "No unbilled consumers found. Nothing to print.";

        string result = "";
        var (meterReader, reportDate) = GetReportHeader(consumers);
        string strHeaderFileName = MOA.GetClientLogo(consumer.parameters);

        // ===== GLOBAL ALIGNMENT =====
        // 32/48 = cols only;  321/482 = cols + align (1=L, 2=C, 3=R)
        // PaperProfile computes OffsetDots -> EscPOScmdPrint sends GS L / GS W
        var paper = PaperProfile.FromLineSpace(MyDeviceInfo.currentPrintConfig.linespacing);

#if ANDROID
        bool hasPermission = await BluetoothPermissionHelper.EnsureBluetoothPermissionsAsync();
        if (!hasPermission)
            return "Bluetooth permission was not granted. Please allow Bluetooth access in Settings and try again.";

        byte[] logoBytes;
        try
        {
            using var stream = await FileSystem.OpenAppPackageFileAsync(strHeaderFileName.Trim());
            using var ms = new MemoryStream();
            await stream.CopyToAsync(ms);
            logoBytes = ms.ToArray();
        }
        catch (Exception ex)
        {
            return "Logo load failed: " + ex.GetType().Name + " - " + ex.Message;
        }

        var printer = new EscPOScmdPrint { Profile = paper };
        try
        {
            string? connErr = await PrinterGuard.TryConnectAsync(printer, MyDeviceInfo.currentPrintConfig.bluetooth_address);
            if (connErr != null) return connErr;
            //await printer.AlignAsync(PrintAlign.Left);   // we do alignment ourselves

            // ---- LOGO ----
            await printer.WriteLogoAsync(logoBytes, widthFraction: 1.0);
            await printer.FeedAsync(1);

            // ---- TITLE ----
            await printer.PrintTextAsync("Summary of", PrintAlign.Center, new PrintStyle(High: true));
            await printer.PrintTextAsync("Unbilled", PrintAlign.Center, new PrintStyle(High: true));
            await printer.PrintTextAsync("Consumers", PrintAlign.Center, new PrintStyle(High: true));

            // ---- MONTH ----
            await printer.PrintTextAsync("For the month of " + DateTime.Now.ToString("MMM yyyy"),
                                         PrintAlign.Center, new PrintStyle(Bold: true));
            await printer.FeedAsync(1);

            // ---- METER READER / DATE ----
            await printer.PrintRowAsync("Meter Reader:", meterReader);
            await printer.PrintRowAsync("Date:", reportDate.ToString("MM/dd/yyyy"));

            await printer.PrintSeparatorAsync(SeparatorStyle.Broken);

            // ---- COLUMN HEADERS ----
            // Widths are based on paper.ColsA (32 / 48 …), not the raw linespacing digit.
            int cols = paper.ColsA;
            int pres_space = cols > 33 ? 8 : 6;
            int usage_space = cols > 33 ? 8 : 6;
            int amount_space = Math.Max(7, cols - 11 - pres_space - usage_space);

            string header = "Acct#".PadRight(11)
                          + "Prev".PadLeft(pres_space)
                          + "Avrge".PadLeft(usage_space)
                          + "Arrears".PadLeft(amount_space);
            await printer.WriteLineAsync(header);
            await printer.PrintSeparatorAsync(SeparatorStyle.Broken);

            // ---- DETAIL ROWS ----
            decimal dTotalAmt = 0.00m;
            long lTotalCnt = 0;
            foreach (Consumers c in consumers)
            {
                string line = c.accountNo.PadRight(11)
                            + c.prevreading.ToString().PadLeft(pres_space)
                            + c.average_usage.ToString().PadLeft(usage_space)
                            + c.arrears.ToString("#,##0.00").PadLeft(amount_space);
                await printer.WriteLineAsync(line);
                lTotalCnt++;
                dTotalAmt += (decimal)c.arrears;
            }

            await printer.PrintSeparatorAsync(SeparatorStyle.Broken);
            await printer.PrintRowAsync("No of Consumers", lTotalCnt.ToString());
            await printer.PrintRowAsync("Total Arrears", dTotalAmt.ToString("#,##0.00"));
            await printer.FeedAsync(3);

            await printer.FlushAsync();
            result = "Done printing.";
        }
        catch (Exception ex)
        {
            result = "Print failed: " + ex.GetType().Name + " - " + ex.Message;
        }
        finally
        {
            await printer.CloseAsync();   // flush + drain + close (replaces Task.Delay + Disconnect)
        }
#else
    result = "Printing is only implemented for Android.";
#endif

        return result;
    }
    public Task<string> DoPrintBilledSummary_EscPOS(Consumers c, List<Consumers> l)
    {
        string? block = PrinterGuard.GetBlockReason();
        return block != null ? Task.FromResult(block) : PrintGate.RunAsync(() => DoPrintBilledSummary_EscPOSCore(c, l));
    }
    public async Task<string> DoPrintBilledSummary_EscPOSCore(Consumers consumer, List<Consumers> consumers)
    {
        if (consumer == null)
            return "No consumer record selected.";
        if (consumers == null || consumers.Count == 0)
            return "No billed consumers found. Nothing to print.";

        string result = "";
        var (meterReader, reportDate) = GetReportHeader(consumers);
        string strHeaderFileName = MOA.GetClientLogo(consumer.parameters);

        // ===== GLOBAL ALIGNMENT =====
        var paper = PaperProfile.FromLineSpace(MyDeviceInfo.currentPrintConfig.linespacing);

#if ANDROID
        bool hasPermission = await BluetoothPermissionHelper.EnsureBluetoothPermissionsAsync();
        if (!hasPermission)
            return "Bluetooth permission was not granted. Please allow Bluetooth access in Settings and try again.";

        byte[] logoBytes;
        try
        {
            using var stream = await FileSystem.OpenAppPackageFileAsync(strHeaderFileName.Trim());
            using var ms = new MemoryStream();
            await stream.CopyToAsync(ms);
            logoBytes = ms.ToArray();
        }
        catch (Exception ex)
        {
            return "Logo load failed: " + ex.GetType().Name + " - " + ex.Message;
        }

        var printer = new EscPOScmdPrint { Profile = paper };
        try
        {
            string? connErr = await PrinterGuard.TryConnectAsync(printer, MyDeviceInfo.currentPrintConfig.bluetooth_address);
            if (connErr != null) return connErr;
            //await printer.AlignAsync(PrintAlign.Left);

            // ---- LOGO ----
            await printer.WriteLogoAsync(logoBytes, widthFraction: 1.0);
            await printer.FeedAsync(1);

            // ---- TITLE ----
            await printer.PrintTextAsync("Summary of", PrintAlign.Center, new PrintStyle(High: true));
            await printer.PrintTextAsync("Billed Consumers", PrintAlign.Center, new PrintStyle(High: true));

            // ---- MONTH ----
            await printer.PrintTextAsync("For the month of " + DateTime.Now.ToString("MMM yyyy"),
                                         PrintAlign.Center, new PrintStyle(Bold: true));
            await printer.FeedAsync(1);

            // ---- METER READER / DATE ----
            await printer.PrintRowAsync("Meter Reader:", meterReader);
            await printer.PrintRowAsync("Date:", reportDate.ToString("MM/dd/yyyy"));

            await printer.PrintSeparatorAsync(SeparatorStyle.Broken);

            // ---- COLUMN HEADERS ----
            int cols = paper.ColsA;
            int pres_space = cols > 33 ? 8 : 6;
            int usage_space = cols > 33 ? 8 : 6;
            int amount_space = Math.Max(7, cols - 11 - pres_space - usage_space);

            string header = "Acct#".PadRight(11)
                          + "Pres".PadLeft(pres_space)
                          + "Usage".PadLeft(usage_space)
                          + "Amnt".PadLeft(amount_space);
            await printer.WriteLineAsync(header);
            await printer.PrintSeparatorAsync(SeparatorStyle.Broken);

            // ---- DETAIL ROWS ----
            decimal dTotalAmt = 0.00m;
            long lTotalCnt = 0;
            foreach (Consumers c in consumers)
            {
                string line = c.accountNo.PadRight(11)
                            + c.presreading.ToString().PadLeft(pres_space)
                            + c.usage.ToString().PadLeft(usage_space)
                            + c.total_bill.ToString("#,##0.00").PadLeft(amount_space);
                await printer.WriteLineAsync(line);
                lTotalCnt++;
                dTotalAmt += (decimal)c.total_bill;
            }

            await printer.PrintSeparatorAsync(SeparatorStyle.Broken);
            await printer.PrintRowAsync("No of Consumers", lTotalCnt.ToString());
            await printer.PrintRowAsync("Total Bill Amount", dTotalAmt.ToString("#,##0.00"));
            await printer.FeedAsync(3);

            await printer.FlushAsync();
            result = "Done printing.";
        }
        catch (Exception ex)
        {
            result = "Print failed: " + ex.GetType().Name + " - " + ex.Message;
        }
        finally
        {
            await printer.CloseAsync();   // flush + drain + close (replaces Task.Delay + Disconnect)
        }
#else
    result = "Printing is only implemented for Android.";
#endif

        return result;
    }
    public Task<string> DoPrintReportConsumerWithRemarks_EscPOS(Consumers c, List<Consumers> l)
    {
        string? block = PrinterGuard.GetBlockReason();
        return block != null ? Task.FromResult(block) : PrintGate.RunAsync(() => DoPrintReportConsumerWithRemarks_EscPOSCore(c, l));
    }
    public async Task<string> DoPrintReportConsumerWithRemarks_EscPOSCore(Consumers consumer, List<Consumers> consumers)
    {
        if (consumer == null)
            return "No consumer record selected.";
        if (consumers == null || consumers.Count == 0)
            return "No consumer records with remarks found. Nothing to print.";

        string result = "";
        var (meterReader, reportDate) = GetReportHeader(consumers);
        string strHeaderFileName = MOA.GetClientLogo(consumer.parameters);

        // ===== GLOBAL ALIGNMENT =====
        var paper = PaperProfile.FromLineSpace(MyDeviceInfo.currentPrintConfig.linespacing);

#if ANDROID
        bool hasPermission = await BluetoothPermissionHelper.EnsureBluetoothPermissionsAsync();
        if (!hasPermission)
            return "Bluetooth permission was not granted. Please allow Bluetooth access in Settings and try again.";

        byte[] logoBytes;
        try
        {
            using var stream = await FileSystem.OpenAppPackageFileAsync(strHeaderFileName.Trim());
            using var ms = new MemoryStream();
            await stream.CopyToAsync(ms);
            logoBytes = ms.ToArray();
        }
        catch (Exception ex)
        {
            return "Logo load failed: " + ex.GetType().Name + " - " + ex.Message;
        }

        var printer = new EscPOScmdPrint { Profile = paper };
        try
        {
            string? connErr = await PrinterGuard.TryConnectAsync(printer, MyDeviceInfo.currentPrintConfig.bluetooth_address);
            if (connErr != null) return connErr;
            //await printer.AlignAsync(PrintAlign.Left);

            // ---- LOGO ----
            await printer.WriteLogoAsync(logoBytes, widthFraction: 1.0);
            await printer.FeedAsync(1);

            // ---- TITLE ----
            await printer.PrintTextAsync("Billed Consumers", PrintAlign.Center, new PrintStyle(High: true));
            await printer.PrintTextAsync("with Remarks", PrintAlign.Center, new PrintStyle(High: true));

            // ---- MONTH ----
            await printer.PrintTextAsync("For the month of " + DateTime.Now.ToString("MMM yyyy"),
                                         PrintAlign.Center, new PrintStyle(Bold: true));
            await printer.FeedAsync(1);

            // ---- METER READER / DATE ----
            await printer.PrintRowAsync("Meter Reader:", meterReader);
            await printer.PrintRowAsync("Date:", reportDate.ToString("MM/dd/yyyy"));

            await printer.PrintSeparatorAsync(SeparatorStyle.Broken);

            // ---- COLUMN HEADERS ----
            // Remarks column has no max-length, so we just left-pad the acct# and append the remarks.
            string header = "Acct#".PadRight(11) + "Remarks";
            await printer.WriteLineAsync(header);
            await printer.PrintSeparatorAsync(SeparatorStyle.Broken);

            // ---- DETAIL ROWS ----
            foreach (Consumers c in consumers)
            {
                // Write raw so any wrapping/truncation is left to the printer hardware, like the original.
                await printer.WriteLineAsync(c.accountNo.PadRight(11) + (c.remarks ?? ""));
            }

            // ---- CLOSING + PAPER FEED ----
            await printer.PrintSeparatorAsync(SeparatorStyle.Broken);
            await printer.FeedAsync(3);

            await printer.FlushAsync();
            result = "Done printing.";
        }
        catch (Exception ex)
        {
            result = "Print failed: " + ex.GetType().Name + " - " + ex.Message;
        }
        finally
        {
            await printer.CloseAsync();   // flush + drain + close (replaces Task.Delay + Disconnect)
        }
#else
    result = "Printing is only implemented for Android.";
#endif

        return result;
    }
    private async void ReadProFile()
    {
        string sourcefilename = "Datafiles/printer_profiles.JSON";
        //Stream stream = assembly.GetManifestResourceStream(resourcePrefix + fileName);
        using Stream stream = await FileSystem.Current.OpenAppPackageFileAsync(sourcefilename);
        profiles = "";
        using (var reader = new System.IO.StreamReader(stream))
        {
            profiles = reader.ReadToEnd();
        }

    }
    //private async void ReadImgToBase64String()
    //{
    //    byte[] imageBytes;
    //    string sourcefilename = "Datafiles/msl_print.bmp";

    //    using (Stream stream = await FileSystem.Current.OpenAppPackageFileAsync(sourcefilename))
    //    {
    //        using (MemoryStream ms = new MemoryStream())
    //        {
    //            await stream.CopyToAsync(ms);
    //            imageBytes = ms.ToArray();
    //        }
    //    }
    //    logoBase64ImgStr = Convert.ToBase64String(imageBytes);

    //}

    private async Task<string> ReadImgToBase64StringAsync()
    {
        const string sourceFilename = "Datafiles/logo_mls.bmp";

        await using Stream stream = await FileSystem.Current.OpenAppPackageFileAsync(sourceFilename);
        using MemoryStream ms = new MemoryStream();
        await stream.CopyToAsync(ms);

        return Convert.ToBase64String(ms.ToArray());
    }
}