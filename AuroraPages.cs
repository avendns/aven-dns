using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Nexus.Aurora;

public partial class Shell
{
    private readonly DispatcherTimer monitorTimer = new() { Interval = TimeSpan.FromSeconds(10) };
    private AppOptions appOptions = new();
    private System.Windows.Forms.NotifyIcon? trayIcon;
    private System.Drawing.Icon? trayArtwork;
    private bool syncingProfiles;
    private Link[]? displayedLinks;
    private bool tickInFlight;
    private bool closing;
    private Process? trafficHelper;
    private CancellationTokenSource? trafficCancellation;
    private TrafficHistory trafficHistory = new();
    private readonly Queue<(DateTimeOffset At, double Down, double Up)> trafficTrend = new();
    private string trafficStatus = "Start monitoring to measure application traffic.";
    private bool additionalReady;
    private sealed record UsageShare(string Label, double Percent, Visibility Bar);

    private void InitializeAdditional()
    {
        MonitorRange.ItemsSource = new[] { "Last 15 minutes", "Last hour", "Last 24 hours" };
        MonitorRange.SelectedIndex = 1;
        UsageOrder.ItemsSource = new[] { "Live speed", "Session data", "Download", "Upload" };
        UsageOrder.SelectedIndex = 0;
        OperatingModeChoice.ItemsSource = new[] { "Monitoring only", "Manual selection", "Automatic optimization" };
        try { appOptions = LocalStore.Read<AppOptions>(System.IO.Path.Combine(Program.Data, "application.json")) ?? new(); }
        catch (Exception error) when (error is IOException or JsonException or InvalidDataException)
        { SettingsStatus.Text = "Preferences could not be read."; }
        session.AutoDetect = appOptions.AutoDetect;
        monitorTimer.Tick += async (_, _) =>
        {
            if (tickInFlight || closing) return;
            tickInFlight = true;
            try
            {
                await session.Tick();
                if (closing || !IsVisible || WindowState == WindowState.Minimized) return;
                SyncProfiles();
                if (ReferenceEquals(shown, DashboardView)) ReadState(refreshLink: false);
                else RenderAdditional();
            }
            finally { tickInFlight = false; }
        };
        if (connected)
        {
            monitorTimer.Start();
            InitializeTray();
        }
        Closed += (_, _) =>
        {
            closing = true;
            monitorTimer.Stop();
            trafficCancellation?.Cancel();
            session.Stop();
            trayIcon?.Dispose();
            trayArtwork?.Dispose();
        };
        foreach (var box in new[] { NormalInterval, GamingInterval, HourlyBudget, Cooldown, Improvement })
            box.TextChanged += (_, _) => MarkSettingsChanged();
        foreach (var toggle in new[] { StartupSetting, TraySetting, AutoGaming, OfferRecommendation })
        {
            toggle.Checked += (_, _) => MarkSettingsChanged();
            toggle.Unchecked += (_, _) => MarkSettingsChanged();
        }
        OperatingModeChoice.SelectionChanged += (_, _) => MarkSettingsChanged();
        additionalReady = true;
        SyncProfiles();
        PopulateSettings();
        RenderAdditional();
    }

    private void InitializeTray()
    {
        trayArtwork = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
        trayIcon = new System.Windows.Forms.NotifyIcon
        {
            Icon = trayArtwork ?? System.Drawing.SystemIcons.Application,
            Text = "Aven DNS",
            Visible = appOptions.Tray
        };
        var menu = new System.Windows.Forms.ContextMenuStrip();
        void Open()
        {
            Show();
            WindowState = WindowState.Normal;
            Activate();
        }
        menu.Items.Add("Open Aven DNS", null, (_, _) => Open());
        menu.Items.Add("Pause or resume monitoring", null, (_, _) => ToggleMonitoring(this, new RoutedEventArgs()));
        menu.Items.Add("Toggle Gaming Mode", null, (_, _) => ToggleGamingMode(this, new RoutedEventArgs()));
        menu.Items.Add("Exit", null, (_, _) => Close());
        trayIcon.ContextMenuStrip = menu;
        trayIcon.DoubleClick += (_, _) => Open();
        StateChanged += (_, _) => { if (WindowState == WindowState.Minimized && appOptions.Tray) Hide(); };
        Closed += (_, _) => menu.Dispose();
    }

    private FrameworkElement PageFor(int index) => index switch
    {
        0 => DashboardView, 1 => ExplorerView, 2 => MonitorView, 3 => UsageView,
        4 => GamingView, 5 => DiagnosticsView, 6 => ProfilesView, 7 => SettingsView, 8 => SpeedView,
        _ => DashboardView
    };

    private void SyncProfiles()
    {
        syncingProfiles = true;
        if (!ReferenceEquals(displayedLinks, session.Links))
        {
            displayedLinks = session.Links;
            ProfileAdapter.ItemsSource = displayedLinks;
        }
        ProfileAdapter.SelectedItem = session.Selected;
        syncingProfiles = false;
    }

    private void ChangeAdapter(object sender, SelectionChangedEventArgs e)
    {
        if (syncingProfiles || !additionalReady || session.Busy || ProfileAdapter.SelectedItem is not Link link) return;
        session.Refresh(session.Links, link.Id);
        ReadState(refreshLink: false);
        PopulateSettings();
        FilterProviders(this, new RoutedEventArgs());
        UpdateCommands();
        RenderAdditional();
    }

    private void RefreshAdditional(object sender, RoutedEventArgs e) => RenderAdditional();

    private void ToggleMonitoring(object sender, RoutedEventArgs e)
    {
        if (!connected || session.Changing) return;
        session.Paused = !session.Paused;
        if (session.Paused) session.Cancel();
        RenderAdditional();
    }

    private void ToggleGamingMode(object sender, RoutedEventArgs e)
    {
        if (!connected || session.Changing) return;
        session.ForceGaming = !session.ForceGaming;
        session.ScheduleAfterGamingChange();
        if (session.Gaming) session.Cancel();
        RenderAdditional();
    }

    private bool loadingSettings;
    private void MarkSettingsChanged()
    {
        BudgetReadout.Text = int.TryParse(HourlyBudget.Text, out int bytes) && bytes >= 0
            ? $"{bytes / 1024d:N1} KiB per hour ({bytes:N0} bytes)" : "Enter an exact byte value.";
        if (!loadingSettings && connected) SettingsStatus.Text = "Unsaved changes";
    }

    private void PopulateSettings()
    {
        loadingSettings = true;
        var p = session.Profile.Preferences;
        OperatingModeChoice.SelectedIndex = (int)p.Mode;
        OfferRecommendation.IsChecked = p.OfferApply;
        NormalInterval.Text = p.IntervalSeconds.ToString();
        GamingInterval.Text = p.GamingSeconds.ToString();
        HourlyBudget.Text = p.HourlyBytes.ToString();
        Cooldown.Text = p.CooldownMinutes.ToString();
        Improvement.Text = p.ImprovementPercent.ToString();
        StartupSetting.IsChecked = appOptions.Startup;
        TraySetting.IsChecked = appOptions.Tray;
        LightSetting.IsChecked = appOptions.Light;
        AutoGaming.IsChecked = appOptions.AutoDetect;
        MarkSettingsChanged();
        loadingSettings = false;
        if (connected) SettingsStatus.Text = "Saved preferences";
    }

    private void ClearProfileHistoryClick(object sender, RoutedEventArgs e)
    {
        if (!connected || session.Busy || session.Selected is null ||
            !ConfirmAurora("Clear saved measurements", "Delete measurements for the selected connection profile?")) return;
        session.ClearHistory();
        ReadState();
        FilterProviders(this, new RoutedEventArgs());
        RenderAdditional();
    }

    private void SaveSettingsClick(object sender, RoutedEventArgs e)
    {
        if (!connected || session.Busy || session.Selected is null) return;
        try
        {
            var p = new Preferences((OperatingMode)OperatingModeChoice.SelectedIndex,
                Parse(NormalInterval), Parse(GamingInterval), Parse(HourlyBudget), Parse(Cooldown), Parse(Improvement),
                OfferRecommendation.IsChecked == true, session.Profile.Preferences.Preferred);
            p.Validate();
            var options = new AppOptions(TraySetting.IsChecked == true, StartupSetting.IsChecked == true,
                LightSetting.IsChecked == true, AutoGaming.IsChecked == true);
            session.Configure(p);
            LocalStore.Write(System.IO.Path.Combine(Program.Data, "application.json"), options);
            if (options.Startup != appOptions.Startup)
            {
                using var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
                key.DeleteValue("Nexus DNS", false);
                if (options.Startup)
                {
                    var installed = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "Programs", "Nexus DNS", "Aven.Dns.exe");
                    key.SetValue("Aven DNS", $"\"{(File.Exists(installed) ? installed : Environment.ProcessPath)}\"");
                }
                else key.DeleteValue("Aven DNS", false);
            }
            appOptions = options;
            if (trayIcon is not null) trayIcon.Visible = options.Tray;
            session.AutoDetect = options.AutoDetect;
            SettingsStatus.Text = "Settings saved.";
        }
        catch (Exception error) when (error is FormatException or OverflowException or ArgumentException or IOException or UnauthorizedAccessException)
        { SettingsStatus.Text = error.Message; }

        static int Parse(TextBox field) => int.Parse(field.Text, CultureInfo.InvariantCulture);
    }

    private void RenderAdditional()
    {
        if (!additionalReady) return;
        var range = MonitorRange.SelectedIndex switch { 0 => TimeSpan.FromMinutes(15), 2 => TimeSpan.FromDays(1), _ => TimeSpan.FromHours(1) };
        var points = session.Profile.Points.Where(p => p.At >= DateTimeOffset.UtcNow - range).OrderBy(p => p.At).ToArray();
        int measured = points.Count(p => p.DnsStatus.HasValue);
        int failed = points.Count(p => p.DnsStatus.HasValue && p.DnsStatus != QueryStatus.Success);
        MonitorMetric0.Text = Ms(points.LastOrDefault()?.Dns);
        MonitorMetric1.Text = Ms(points.LastOrDefault()?.Gateway);
        MonitorMetric2.Text = measured == 0 ? "—" : ((double)(measured - failed) / measured).ToString("P0");
        MonitorMetric3.Text = measured == 0 ? "—" : failed.ToString();
        PauseMonitor.Content = session.Paused ? "Resume monitoring" : "Pause monitoring";
        PauseMonitor.IsEnabled = connected && !session.Changing;
        MonitorHealth.Text = $"{(session.Paused ? "Monitoring paused" : "Monitoring running")}\n\n{(session.Paused ? "Showing saved measurements" : "Showing recent measurements")} · {session.MeasuredBytes(range):N0} B estimated";
        MonitorFailures.ItemsSource = points.Where(p => p.DnsStatus.HasValue && p.DnsStatus != QueryStatus.Success)
            .Reverse().Take(5).Select(p => $"{p.At.LocalDateTime:t} · {p.DnsStatus}").DefaultIfEmpty("No DNS failures in this range.");
        GamingState.Text = session.Gaming ? "Gaming mode active" : "Gaming mode idle";
        GamingToggle.Content = session.ForceGaming ? "Disable manual activation" : "Activate gaming mode";
        GamingToggle.IsEnabled = connected && !session.Changing;
        DetectedGames.ItemsSource = session.Games.DefaultIfEmpty("No supported game detected");
        var gaming = Samples();
        var router = gaming.Where(p => p.Gateway.HasValue).Select(p => p.Gateway!.Value).ToArray();
        int unanswered = gaming.Count(p => p.GatewayTimeout);
        GameMetric0.Text = Ms(gaming.LastOrDefault()?.Gateway);
        GameMetric1.Text = Ms(router.Zip(router.Skip(1), (a, b) => (double?)Math.Abs(a - b)).Average());
        GameMetric2.Text = router.Length + unanswered == 0 ? "—" : $"{unanswered} / {router.Length + unanswered}";
        GameMetric3.Text = $"{session.Profile.Preferences.GamingSeconds} s";
        ProfileSamples.Text = session.Selected is null ? "—" : session.Profile.Points.Count.ToString("N0");
        ProfileBenchmarks.Text = session.Selected is null ? "—" : session.Profile.History.Count.ToString("N0");
        ProfileDetails.Text = session.Selected is not { } link ? "No connection selected." :
            $"{link.Name}\n\n{(link.Network == Guid.Empty ? "Temporary connection profile" : "Saved connection profile")}\n\n{session.Profile.Points.Count} saved samples · {session.Profile.History.Count} saved benchmarks";
        SaveAuroraSettings.IsEnabled = connected && !session.Busy && session.Selected is not null;
        ClearProfileHistory.IsEnabled = SaveAuroraSettings.IsEnabled &&
            (session.Profile.Points.Count != 0 || session.Profile.History.Count != 0);
        if (!connected) SettingsStatus.Text = "Read-only mode. Preferences are shown for review.";
        if (MonitorPlot.IsVisible) PlotSeries(MonitorPlot, points.Select(p => (p.Dns, p.Gateway)).ToArray(), "ms", points.Select(p => p.At).ToArray());
        if (GamingPlot.IsVisible) PlotSeries(GamingPlot, gaming.Select(p => (p.Dns, p.Gateway)).ToArray(), "ms", gaming.Select(p => p.At).ToArray());
        if (UsageView.IsVisible) RenderUsage();
    }

    private static void PlotSeries(Canvas canvas, (double? A, double? B)[] values, string unit, DateTimeOffset[]? times = null)
    {
        canvas.Children.Clear();
        double width = canvas.ActualWidth, height = canvas.ActualHeight;
        if (width < 80 || height < 42) return;
        const double plotLeft = 83;
        const double plotRight = 30;
        double plotWidth = width - plotLeft - plotRight;
        if (plotWidth < 30) return;
        double graphBottom = height - 37;
        if (times is { Length: > 1 })
        {
            for (int i = 0; i < 3; i++)
            {
                var t = times[0] + TimeSpan.FromTicks((times[^1] - times[0]).Ticks * i / 2);
                var tick = new TextBlock { Text = t.LocalDateTime.ToString("HH:mm"), Foreground = Brushes.LightSteelBlue, FontSize = 14 };
                tick.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                Canvas.SetLeft(tick, plotLeft + plotWidth * i / 2 - tick.DesiredSize.Width / 2);
                Canvas.SetTop(tick, height - 20);
                canvas.Children.Add(tick);
            }
        }
        else if (values.Length == 0)
        {
            var empty = new TextBlock { Text = "No measurements in this view", Foreground = Brushes.LightSteelBlue, FontSize = 15 };
            Canvas.SetLeft(empty, 70);
            Canvas.SetTop(empty, height / 2);
            Panel.SetZIndex(empty, 1);
            canvas.Children.Add(empty);
        }
        double max = Math.Max(1, values.SelectMany(p => new[] { p.A, p.B }).OfType<double>().DefaultIfEmpty().Max());
        for (int i = 0; i < 5; i++)
        {
            double y = 9 + i * graphBottom / 4;
            canvas.Children.Add(new Line { X1 = plotLeft, X2 = plotLeft + plotWidth, Y1 = y, Y2 = y, Stroke = Brushes.SlateGray, Opacity = .38 });
            var tick = new TextBlock { Text = $"{max * (4 - i) / 4:0.#} {unit}", Foreground = Brushes.LightSteelBlue, FontSize = 14 };
            Canvas.SetTop(tick, y - 7);
            canvas.Children.Add(tick);
        }
        Draw(p => p.A, Brushes.DeepSkyBlue, unit == "ms" ? "DNS response" : "Download");
        Draw(p => p.B, Brushes.Violet, unit == "ms" ? "Router response" : "Upload");

        void Draw(Func<(double? A, double? B), double?> value, Brush brush, string series)
        {
            Polyline? line = null;
            for (int i = 0; i < values.Length; i++)
            {
                if (value(values[i]) is not double y) { line = null; continue; }
                if (line is null) { line = new Polyline { Stroke = brush, StrokeThickness = 2 }; canvas.Children.Add(line); }
                double fraction = times is { Length: > 1 } && times[^1] > times[0]
                    ? (times[i] - times[0]).TotalSeconds / (times[^1] - times[0]).TotalSeconds
                    : (double)i / Math.Max(1, values.Length - 1);
                double x = plotLeft + plotWidth * fraction;
                double plotY = 9 + graphBottom * (1 - y / max);
                line.Points.Add(new System.Windows.Point(x, plotY));
                if (values.Length > 90 && i % ((values.Length + 89) / 90) != 0) continue;
                var point = new Ellipse { Width = 12, Height = 12, Fill = Brushes.Transparent,
                    ToolTip = $"{series} · {y:0.##} {unit}" };
                Canvas.SetLeft(point, x - 6);
                Canvas.SetTop(point, plotY - 6);
                Panel.SetZIndex(point, 1);
                canvas.Children.Add(point);
            }
        }
    }

    private void RenderUsage()
    {
        var all = trafficHistory.Read();
        var selected = (UsageTable.SelectedItem as AppUsage)?.App;
        var filtered = all.Where(a => a.App.Contains(UsageSearch.Text.Trim(), StringComparison.OrdinalIgnoreCase));
        var ordered = (UsageOrder.SelectedIndex switch
        {
            1 => filtered.OrderByDescending(a => a.SessionBytes),
            2 => filtered.OrderByDescending(a => a.Down),
            3 => filtered.OrderByDescending(a => a.Up),
            _ => filtered.OrderByDescending(a => a.Down + a.Up)
        }).ThenBy(a => a.App).ToArray();
        UsageTable.ItemsSource = ordered;
        UsageTable.SelectedItem = ordered.FirstOrDefault(a => a.App == selected);
        TrafficMetric0.Text = trafficHistory.HasSamples ? TrafficHistory.Rate(all.Sum(a => a.Down)) : "—";
        TrafficMetric1.Text = trafficHistory.HasSamples ? TrafficHistory.Rate(all.Sum(a => a.Up)) : "—";
        TrafficMetric2.Text = trafficHistory.HasSamples ? TrafficHistory.FormatBytes(trafficHistory.Bytes) : "—";
        TrafficMetric3.Text = trafficHistory.HasSamples ? all.Length.ToString() : "—";
        UsageShares.ItemsSource = all.Where(a => a.SessionBytes > 0).OrderByDescending(a => a.SessionBytes).Take(5)
            .Select(a =>
            {
                double share = 100d * a.SessionBytes / Math.Max(1, trafficHistory.Bytes);
                return new UsageShare($"{a.App}  ·  {share:F1}%", share, Visibility.Visible);
            }).DefaultIfEmpty(new UsageShare("Start capture to see usage by app.", 0, Visibility.Collapsed));
        if (UsagePlot.IsVisible) PlotSeries(UsagePlot, trafficTrend.Select(p => ((double?)(p.Down / 1024), (double?)(p.Up / 1024))).ToArray(),
            "KiB/s", trafficTrend.Select(p => p.At).ToArray());
        StartUsage.IsEnabled = connected && trafficCancellation is null;
        StopUsage.IsEnabled = trafficCancellation is not null;
        UsageStatus.Text = connected ? trafficStatus : "Read-only mode. Monitoring is disabled.";
        UsageSelection(this, null!);
    }

    private void UsageSelection(object sender, SelectionChangedEventArgs e)
    {
        if (UsageDetail is null) return;
        var row = UsageTable.SelectedItem as AppUsage;
        UsageDetail.Text = row is null ? "Select an app to see remote addresses." :
            $"{row.App}\n\n" + string.Join("\n", row.Peers.Take(5).Select(p => p.Endpoint));
        EndUsage.IsEnabled = connected && row is not null;
    }

    private async void StartUsageClick(object sender, RoutedEventArgs e)
    {
        if (connected) await StartTraffic();
    }
    private void StopUsageClick(object sender, RoutedEventArgs e) => StopTraffic();
    private void EndUsageClick(object sender, RoutedEventArgs e)
    {
        if (!connected || UsageTable.SelectedItem is not AppUsage row) return;
        using var current = Process.GetCurrentProcess();
        string[] protectedNames = ["System", "Idle", "svchost", "services", "lsass", "winlogon", "csrss",
            "dwm", "explorer", "Aven.Dns", "Aven.Aurora.Preview", "Windows / unattributed"];
        if (protectedNames.Contains(row.App, StringComparer.OrdinalIgnoreCase) ||
            row.App.Equals(current.ProcessName, StringComparison.OrdinalIgnoreCase))
        {
            trafficStatus = "This entry is protected.";
            RenderUsage();
            return;
        }

        var identities = new List<(int Id, DateTime Started)>();
        foreach (var process in Process.GetProcessesByName(row.App))
        {
            using (process)
            {
                try
                {
                    if (process.Id != current.Id && process.SessionId == current.SessionId)
                        identities.Add((process.Id, process.StartTime.ToUniversalTime()));
                }
                catch (Exception error) when (error is InvalidOperationException or Win32Exception) { }
            }
        }
        if (identities.Count == 0)
        {
            trafficStatus = "No matching process is available in this Windows session.";
            RenderUsage();
            return;
        }
        if (!ConfirmAurora("End selected task", $"End {identities.Count} process(es) for {row.App}? Unsaved work may be lost.")) return;
        int ended = 0;
        foreach (var identity in identities)
        {
            try
            {
                using var process = Process.GetProcessById(identity.Id);
                if (process.Id == current.Id || process.SessionId != current.SessionId ||
                    process.StartTime.ToUniversalTime() != identity.Started ||
                    !process.ProcessName.Equals(row.App, StringComparison.OrdinalIgnoreCase)) continue;
                process.Kill();
                ended++;
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or Win32Exception) { }
        }
        trafficStatus = $"Ended {ended} of {identities.Count} matching processes.";
        RenderUsage();
    }

    private async Task StartTraffic()
    {
        if (trafficCancellation is not null) return;
        using var cancel = new CancellationTokenSource();
        trafficCancellation = cancel;
        trafficHistory = new TrafficHistory();
        trafficTrend.Clear();
        trafficStatus = "Waiting for Windows administrator approval…";
        RenderUsage();
        var token = Guid.NewGuid().ToString("N");
        try
        {
            using var pipe = TrafficCapture.OpenServer(token);
            var launch = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas",
                WorkingDirectory = AppContext.BaseDirectory, WindowStyle = ProcessWindowStyle.Hidden };
            launch.ArgumentList.Add("--traffic");
            launch.ArgumentList.Add(token);
            using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            launch.ArgumentList.Add(identity.User!.Value);
            launch.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            trafficHelper = await Task.Run(() => Process.Start(launch));
            if (trafficHelper is null) throw new IOException("Windows did not launch the monitoring helper.");
            using var connect = CancellationTokenSource.CreateLinkedTokenSource(cancel.Token);
            connect.CancelAfter(TimeSpan.FromSeconds(15));
            var connection = pipe.WaitForConnectionAsync(connect.Token);
            var exited = trafficHelper.WaitForExitAsync(connect.Token);
            if (await Task.WhenAny(connection, exited) == exited && trafficHelper.HasExited && !pipe.IsConnected)
                throw new IOException(HelperExitMessage(trafficHelper.ExitCode));
            await connection;
            connect.Cancel();
            TrafficCapture.CheckClient(pipe, trafficHelper.Id);
            using var reader = new StreamReader(pipe);
            while (!cancel.IsCancellationRequested)
            {
                string? json = await reader.ReadLineAsync(cancel.Token);
                if (json is null)
                {
                    if (cancel.IsCancellationRequested) break;
                    await trafficHelper.WaitForExitAsync(cancel.Token);
                    throw new IOException(HelperExitMessage(trafficHelper.ExitCode));
                }
                var data = JsonSerializer.Deserialize<TrafficSample>(json) ?? throw new IOException("No trace sample was received.");
                if (data.Error is not null) throw new IOException(data.Error);
                if (data.Seconds == 0)
                {
                    trafficStatus = "Windows network trace started. Waiting for the first sample…";
                    RenderUsage();
                    continue;
                }
                trafficHistory.Add(data);
                if (double.IsFinite(data.Seconds) && data.Seconds > 0)
                {
                    trafficTrend.Enqueue((DateTimeOffset.Now, data.Processes.Sum(p => (double)p.Received) / data.Seconds,
                        data.Processes.Sum(p => (double)p.Sent) / data.Seconds));
                    if (trafficTrend.Count > 60) trafficTrend.Dequeue();
                }
                trafficStatus = "Live · IPv4 and IPv6 TCP/UDP · local loopback excluded";
                RenderUsage();
            }
            trafficStatus = trafficHistory.HasSamples ? "Capture stopped · showing the last recorded rates and totals." : "Monitoring stopped.";
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { trafficStatus = trafficHistory.HasSamples ? "Capture stopped · showing the last recorded rates and totals." : "Monitoring stopped."; }
        catch (OperationCanceledException) { trafficStatus = "The monitoring helper did not connect."; }
        catch (Win32Exception error) when (error.NativeErrorCode == 1223) { trafficStatus = "Windows approval was canceled."; }
        catch (Exception error) when (error is IOException or Win32Exception or UnauthorizedAccessException or JsonException)
        { trafficStatus = error.Message; }
        finally
        {
            trafficHelper?.Dispose();
            trafficHelper = null;
            trafficCancellation = null;
            RenderUsage();
        }
    }

    private static string HelperExitMessage(int code) => code == 2
        ? "The monitor needs approval from the same Windows account that opened Aven."
        : $"The monitoring helper exited (code 0x{code:X8}).";

    private void StopTraffic() => trafficCancellation?.Cancel();
}
