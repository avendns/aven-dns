using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Collections.ObjectModel;
using static Nexus.TrafficHistory;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;

namespace Nexus;

internal sealed partial class Dashboard
{
    private CancellationTokenSource? trafficCancellation;
    private Process? trafficHelper;
    private TrafficHistory trafficHistory = new();
    private readonly Queue<(double Down, double Up)> trafficTrend = new();
    private string trafficStatus = "Start monitoring to see live network usage.";
    private Action? renderTraffic;

    private sealed record WindowChoice(int Id, long Start, string Title);

    private void NetworkUsage()
    {
        var top = Card("");
        var topRow = new DockPanel();
        var actions = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        var start = AsyncButton("Start monitoring", StartTraffic, true);
        var stop = ActionButton("Stop", StopTraffic);
        actions.Children.Add(start);
        actions.Children.Add(stop);
        DockPanel.SetDock(actions, Dock.Right);
        topRow.Children.Add(actions);
        var summary = new StackPanel();
        var total = Label("Application traffic", 20, "Text", 3);
        var stats = Label("", 12, "Muted", 0);
        summary.Children.Add(total);
        summary.Children.Add(stats);
        topRow.Children.Add(summary);
        top.Children.Add(topRow);
        var status = Label("", 12, "Muted", 0);
        status.Margin = new Thickness(0, 9, 0, 0);
        top.Children.Add(status);

        var tiles = MetricTiles("Download speed", "Upload speed", "Session data", "Apps observed");
        var chartRow = SplitCards(2);
        var chart = Card("Network traffic", chartRow.Main);
        var chartScale = Label("Download / upload · waiting for samples", 12, "Muted", 8);
        chart.Children.Add(chartScale);
        var plot = new Canvas { Width = 480, Height = 115, ClipToBounds = true };
        for (int line = 0; line < 5; line++)
        {
            var rule = new System.Windows.Shapes.Line { X2 = 480, Y1 = line * 28, Y2 = line * 28, StrokeThickness = 1 };
            rule.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "Border");
            plot.Children.Add(rule);
        }
        var downLine = TrendLine("AuroraCyan");
        var upLine = TrendLine("AuroraViolet");
        chart.Children.Add(new Viewbox { Height = 140, Stretch = System.Windows.Media.Stretch.Fill, Child = plot });
        var distribution = Card("Traffic distribution", chartRow.Side);

        System.Windows.Shapes.Polyline TrendLine(string color)
        {
            var line = new System.Windows.Shapes.Polyline { StrokeThickness = 2,
                StrokeStartLineCap = System.Windows.Media.PenLineCap.Round,
                StrokeEndLineCap = System.Windows.Media.PenLineCap.Round };
            line.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, color);
            plot.Children.Add(line);
            return line;
        }
        var shares = new StackPanel();
        distribution.Children.Add(shares);
        var shareLabels = new TextBlock[5];
        var shareBars = new ProgressBar[5];
        for (int i = 0; i < shareLabels.Length; i++)
        {
            shareLabels[i] = Label("", 12, "Text", 4);
            shareBars[i] = new ProgressBar { Height = 6, Maximum = 100, Margin = new Thickness(0, 0, 0, 11) };
            shareBars[i].SetResourceReference(Control.ForegroundProperty, i % 2 == 0 ? "AuroraCyan" : "AuroraViolet");
            shares.Children.Add(shareLabels[i]);
            shares.Children.Add(shareBars[i]);
        }
        var distributionEmpty = Label("Start monitoring to see which apps use the most data.", 13, "Muted", 0);
        distribution.Children.Add(distributionEmpty);
        var columns = SplitCards(2.4);
        var appCard = Card("Application usage", columns.Main);
        var tools = Row(appCard);
        var search = new TextBox { Width = 200, MinHeight = 38, Margin = new Thickness(0, 0, 8, 8),
            ToolTip = "Search apps by name" };
        AutomationProperties.SetName(search, "Search network apps");
        var searchBox = new Grid();
        searchBox.Children.Add(search);
        var placeholder = Label("Search apps", 13, "Muted", 0);
        placeholder.VerticalAlignment = VerticalAlignment.Center;
        placeholder.Margin = new Thickness(8, 0, 0, 8);
        placeholder.IsHitTestVisible = false;
        searchBox.Children.Add(placeholder);
        tools.Children.Add(searchBox);
        var order = Choice("Sort apps by network usage", ["Live speed", "Session data", "Download speed", "Upload speed"]);
        tools.Children.Add(order);
        var visibleCount = Label("", 12, "Muted", 5);
        appCard.Children.Add(visibleCount);
        var displayedRows = new ObservableCollection<AppUsage>();
        var table = new DataGrid
        {
            AutoGenerateColumns = false, IsReadOnly = true, SelectionMode = DataGridSelectionMode.Single,
            MinHeight = 290, MaxHeight = 460, HeadersVisibility = DataGridHeadersVisibility.Column,
            CanUserAddRows = false, CanUserReorderColumns = false, CanUserSortColumns = false,
            BorderThickness = new Thickness(0), GridLinesVisibility = DataGridGridLinesVisibility.None,
            Background = System.Windows.Media.Brushes.Transparent, RowHeight = 32,
            ItemsSource = displayedRows
        };
        table.SetResourceReference(Control.ForegroundProperty, "Text");
        table.SetResourceReference(DataGrid.RowBackgroundProperty, "Sidebar");
        table.SetResourceReference(DataGrid.AlternatingRowBackgroundProperty, "Raised");
        var headers = new Style(typeof(System.Windows.Controls.Primitives.DataGridColumnHeader));
        headers.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(9, 6, 9, 6)));
        headers.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension("Muted")));
        headers.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension("Surface")));
        table.ColumnHeaderStyle = headers;
        foreach (var column in new[] { ("App", "App"), ("Download", "Download"), ("Upload", "Upload"), ("Session data", "Total") })
            table.Columns.Add(new DataGridTextColumn { Header = column.Item1, Binding = new Binding(column.Item2),
                MinWidth = 64, Width = new DataGridLength(column.Item2 == "App" ? 1.65 : 1, DataGridLengthUnitType.Star) });
        var endColumn = new DataGridTemplateColumn { Header = "Action", Width = new DataGridLength(84) };
        var endButton = new FrameworkElementFactory(typeof(Button));
        endButton.SetValue(ContentControl.ContentProperty, "End task");
        endButton.SetValue(FrameworkElement.MarginProperty, new Thickness(4, 2, 4, 2));
        endButton.SetValue(FrameworkElement.ToolTipProperty, "End this app's processes after confirmation");
        endButton.AddHandler(Button.ClickEvent, new RoutedEventHandler((sender, _) =>
        {
            if (sender is Button { DataContext: AppUsage app }) EndApp(app.App);
        }));
        endColumn.CellTemplate = new DataTemplate { VisualTree = endButton };
        table.Columns.Add(endColumn);
        AutomationProperties.SetName(table, "Apps ranked by network speed");
        appCard.Children.Add(table);

        var detail = Card("Selected app", columns.Side);
        var peers = Label("Select an app to see its remote addresses.", 13, "Muted", 10);
        detail.Children.Add(peers);
        var windows = new ComboBox { DisplayMemberPath = nameof(WindowChoice.Title), MinWidth = 210, Margin = new Thickness(0, 0, 8, 8),
            HorizontalAlignment = HorizontalAlignment.Left };
        AutomationProperties.SetName(windows, "App window to close");
        var row = Row(detail);
        row.Children.Add(windows);
        var close = ActionButton("Close selected window", CloseSelectedWindow);
        row.Children.Add(close);
        detail.Children.Add(Label("A browser can share one connection across many tabs. Remote IPs are shown when Windows reports them. Closing a browser window can close several tabs.", 12, "Muted"));

        var displaying = false;
        void Selection()
        {
            if (displaying) return;
            if (table.SelectedItem is not AppUsage app)
            {
                peers.Text = "Select an app to see its remote addresses.";
                windows.ItemsSource = Array.Empty<WindowChoice>();
                close.IsEnabled = false;
                return;
            }
            peers.Text = app.Peers.Length == 0 ? "No remote addresses recorded for this app." :
                "Top remote addresses this session\n" + string.Join("\n", app.Peers.Select(peer =>
                    $"{peer.Endpoint}  ·  ↓ {FormatBytes(peer.Received)}  ·  ↑ {FormatBytes(peer.Sent)}"));
            var old = windows.SelectedItem as WindowChoice;
            var choices = ClosableWindows(app.App);
            if (windows.ItemsSource is not WindowChoice[] previous || !previous.SequenceEqual(choices))
            {
                windows.ItemsSource = choices;
                windows.SelectedItem = choices.FirstOrDefault(item => item == old) ?? choices.FirstOrDefault();
            }
            close.IsEnabled = windows.SelectedItem is WindowChoice;
        }

        void CloseSelectedWindow()
        {
            if (windows.SelectedItem is not WindowChoice window ||
                !Confirm("Close app window", $"Close “{window.Title}”? The app may ask you to save your work.")) return;
            _ = Guard(() =>
            {
                using var process = Process.GetProcessById(window.Id);
                if (process.StartTime.ToUniversalTime().Ticks != window.Start || process.SessionId != CurrentSession ||
                    process.Id == Environment.ProcessId || !process.CloseMainWindow())
                    throw new InvalidOperationException("The selected window is no longer available to close.");
                trafficStatus = "Asked the app to close. Check the app if it prompts to save.";
                renderTraffic?.Invoke();
                return Task.CompletedTask;
            });
        }

        void EndApp(string name)
        {
            if (name == "Windows / unattributed" ||
                new[] { "System", "Idle", "svchost", "services", "lsass", "winlogon", "csrss", "dwm", "explorer" }
                    .Contains(name, StringComparer.OrdinalIgnoreCase) ||
                name.Equals(Process.GetCurrentProcess().ProcessName, StringComparison.OrdinalIgnoreCase))
            {
                trafficStatus = "This entry cannot be ended from Aven.";
                renderTraffic?.Invoke();
                return;
            }
            var matches = ClosableProcesses(name);
            if (matches.Length == 0)
            {
                trafficStatus = "That app is no longer running, or Windows does not allow Nexus to end it.";
                renderTraffic?.Invoke();
                return;
            }
            if (!Confirm("End app", $"End {name} ({matches.Length} process{(matches.Length == 1 ? "" : "es")})? Unsaved work may be lost.")) return;
            _ = Guard(() =>
            {
                int ended = 0;
                foreach (var match in matches)
                {
                    try
                    {
                        using var process = Process.GetProcessById(match.Id);
                        if (process.Id == Environment.ProcessId || process.SessionId != CurrentSession ||
                            process.StartTime.ToUniversalTime().Ticks != match.Start) continue;
                        process.Kill();
                        ended++;
                    }
                    catch (Exception error) when (error is InvalidOperationException or Win32Exception) { }
                }
                trafficStatus = ended > 0 ? $"Ended {ended} {name} process{(ended == 1 ? "" : "es")}." :
                    $"Could not end {name}. Windows may require administrator access.";
                renderTraffic?.Invoke();
                return Task.CompletedTask;
            });
        }

        table.SelectionChanged += (_, _) => Selection();
        windows.SelectionChanged += (_, _) => close.IsEnabled = windows.SelectedItem is WindowChoice;
        renderTraffic = () =>
        {
            status.Text = trafficStatus;
            start.IsEnabled = trafficCancellation is null;
            stop.IsEnabled = trafficCancellation is not null;
            var old = (table.SelectedItem as AppUsage)?.App;
            var all = trafficHistory.Read();
            var filtered = all.Where(item => item.App.Contains(search.Text.Trim(), StringComparison.OrdinalIgnoreCase));
            var apps = (order.SelectedIndex switch
            {
                1 => filtered.OrderByDescending(app => app.SessionBytes),
                2 => filtered.OrderByDescending(app => app.Down),
                3 => filtered.OrderByDescending(app => app.Up),
                _ => filtered.OrderByDescending(app => app.Down + app.Up)
            }).ThenByDescending(app => app.SessionBytes).ThenBy(app => app.App, StringComparer.OrdinalIgnoreCase).ToArray();

            var trend = trafficTrend.ToArray();
            double peak = Math.Max(1, trend.Select(point => Math.Max(point.Down, point.Up)).DefaultIfEmpty().Max());
            chartScale.Text = trend.Length == 0 ? "Download / upload · waiting for samples" :
                $"Download / upload · peak {Rate((long)peak)} · last {trend.Length} samples";
            downLine.Points = new System.Windows.Media.PointCollection(trend.Select((point, index) =>
                new System.Windows.Point(2 + 475d * index / Math.Max(1, trend.Length - 1), 111 - 107 * point.Down / peak)));
            upLine.Points = new System.Windows.Media.PointCollection(trend.Select((point, index) =>
                new System.Windows.Point(2 + 475d * index / Math.Max(1, trend.Length - 1), 111 - 107 * point.Up / peak)));
            tiles[0].Text = trafficHistory.HasSamples ? Rate(all.Sum(app => app.Down)) : "—";
            tiles[1].Text = trafficHistory.HasSamples ? Rate(all.Sum(app => app.Up)) : "—";
            tiles[2].Text = trafficHistory.HasSamples ? FormatBytes(trafficHistory.Bytes) : "—";
            tiles[3].Text = trafficHistory.HasSamples ? all.Length.ToString() : "—";
            var ranked = all.OrderByDescending(app => app.SessionBytes).Take(shareBars.Length).ToArray();
            distributionEmpty.Visibility = ranked.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            for (int i = 0; i < shareBars.Length; i++)
            {
                bool hasRow = i < ranked.Length && trafficHistory.Bytes > 0;
                shareLabels[i].Visibility = shareBars[i].Visibility = hasRow ? Visibility.Visible : Visibility.Collapsed;
                if (!hasRow) continue;
                double percent = 100d * ranked[i].SessionBytes / trafficHistory.Bytes;
                shareLabels[i].Text = $"{ranked[i].App} · {percent:F1}%";
                shareBars[i].Value = percent;
            }
            stats.Text = trafficHistory.HasSamples
                ? $"{(trafficCancellation is null ? "Last reading" : "10-second average")} · ↓ {Rate(all.Sum(app => app.Down))}   ↑ {Rate(all.Sum(app => app.Up))}   ·   {FormatBytes(trafficHistory.Bytes)} this session" +
                    (trafficHistory.EventsLost > 0 ? " · Windows dropped some trace events." : "")
                : "Download and upload rates appear after the first sample.";
            visibleCount.Text = all.Length == 0 ? "No app traffic measured yet." :
                $"{apps.Length} of {all.Length} apps • Idle apps stay visible at 0 B/s.";

            displaying = true;
            var wanted = apps.Select(app => app.App).ToHashSet(StringComparer.OrdinalIgnoreCase);
            for (int i = displayedRows.Count - 1; i >= 0; i--)
                if (!wanted.Contains(displayedRows[i].App)) displayedRows.RemoveAt(i);

            for (int index = 0; index < apps.Length; index++)
            {
                var app = apps[index];
                int existing = index;
                while (existing < displayedRows.Count &&
                    !string.Equals(displayedRows[existing].App, app.App, StringComparison.OrdinalIgnoreCase)) existing++;
                if (existing == displayedRows.Count) displayedRows.Insert(index, app);
                else
                {
                    if (existing != index) displayedRows.Move(existing, index);
                    var current = displayedRows[index];
                    if (current.Down != app.Down || current.Up != app.Up || current.SessionBytes != app.SessionBytes ||
                        !current.Peers.SequenceEqual(app.Peers)) displayedRows[index] = app;
                }
            }
            if (old is not null)
                table.SelectedItem = displayedRows.FirstOrDefault(item => string.Equals(item.App, old, StringComparison.OrdinalIgnoreCase));
            displaying = false;
            Selection();
        };
        search.TextChanged += (_, _) =>
        {
            placeholder.Visibility = search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            renderTraffic?.Invoke();
        };
        order.SelectionChanged += (_, _) => renderTraffic?.Invoke();
        paint = renderTraffic;
    }

    private static int CurrentSession
    {
        get { using var process = Process.GetCurrentProcess(); return process.SessionId; }
    }

    private static WindowChoice[] ClosableWindows(string name)
    {
        if (name == "Windows / unattributed") return [];
        var sessionId = CurrentSession;
        var choices = new List<WindowChoice>();
        foreach (var process in Process.GetProcessesByName(name))
        {
            using (process)
            {
                try
                {
                    if (process.Id != Environment.ProcessId && process.SessionId == sessionId &&
                        process.MainWindowHandle != IntPtr.Zero && !string.IsNullOrWhiteSpace(process.MainWindowTitle))
                        choices.Add(new WindowChoice(process.Id, process.StartTime.ToUniversalTime().Ticks, process.MainWindowTitle));
                }
                catch (Exception error) when (error is InvalidOperationException or Win32Exception) { }
            }
        }
        return choices.OrderBy(item => item.Title).ThenBy(item => item.Id).ToArray();
    }

    private static WindowChoice[] ClosableProcesses(string name)
    {
        var choices = new List<WindowChoice>();
        foreach (var process in Process.GetProcessesByName(name))
        {
            using (process)
            {
                try
                {
                    if (process.Id != Environment.ProcessId && process.SessionId == CurrentSession)
                        choices.Add(new WindowChoice(process.Id, process.StartTime.ToUniversalTime().Ticks, process.ProcessName));
                }
                catch (Exception error) when (error is InvalidOperationException or Win32Exception) { }
            }
        }
        return choices.ToArray();
    }

    private async Task StartTraffic()
    {
        if (trafficCancellation is not null) return;
        using var cancel = new CancellationTokenSource();
        trafficCancellation = cancel;
        trafficHistory = new TrafficHistory();
        trafficTrend.Clear();
        trafficStatus = "Waiting for Windows administrator approval…";
        renderTraffic?.Invoke();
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
                    renderTraffic?.Invoke();
                    continue;
                }
                trafficHistory.Add(data);
                if (double.IsFinite(data.Seconds) && data.Seconds > 0)
                {
                    trafficTrend.Enqueue((data.Processes.Sum(p => (double)p.Received) / data.Seconds,
                        data.Processes.Sum(p => (double)p.Sent) / data.Seconds));
                    if (trafficTrend.Count > 60) trafficTrend.Dequeue();
                }
                trafficStatus = "Live · IPv4 and IPv6 TCP/UDP · local loopback excluded";
                renderTraffic?.Invoke();
            }
            trafficStatus = "Monitoring stopped.";
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { trafficStatus = "Monitoring stopped."; }
        catch (OperationCanceledException) { trafficStatus = "The monitoring helper did not connect."; }
        catch (Win32Exception error) when (error.NativeErrorCode == 1223) { trafficStatus = "Windows approval was canceled."; }
        catch (Exception error) when (error is IOException or Win32Exception or UnauthorizedAccessException or JsonException)
        { trafficStatus = error.Message; }
        finally
        {
            trafficHelper?.Dispose();
            trafficHelper = null;
            trafficCancellation = null;
            renderTraffic?.Invoke();
        }
    }

    private static string HelperExitMessage(int code) => code == 2
        ? "The monitor needs approval from the same Windows account that opened Aven."
        : $"The monitoring helper exited (code 0x{code:X8}).";

    private void StopTraffic() => trafficCancellation?.Cancel();
}
