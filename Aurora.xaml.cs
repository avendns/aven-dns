using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Nexus.Aurora;

internal static class Entry
{
    [STAThread]
    public static void Main(string[] args)
    {
        if (args is ["--configure" or "--traffic", ..]) { Environment.ExitCode = Program.Main(args); return; }
        bool connected = args.Length == 0 || args is ["--connected"];
        string sid = System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value;
        using var exclusive = connected ? new Mutex(false, @"Local\Nexus.DNS.App." + sid) : null;
        if (exclusive is not null)
        {
            try { if (!exclusive.WaitOne(0))
                {
                    MessageBox.Show("Close the existing Aven instance from its system tray menu before opening this candidate.",
                        "Aven", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                } }
            catch (AbandonedMutexException) { }
        }
        try
        {
            var app = new Application();
            var shell = new Shell(connected);
            if (args is ["--capture", var path, ..])
            {
                shell.ShowInTaskbar = false;
                shell.Left = shell.Top = -20000;
                shell.Width = args.Length > 4 && int.TryParse(args[3], out int w) ? w : 1672;
                shell.Height = args.Length > 4 && int.TryParse(args[4], out int h) ? h : 941;
                shell.Loaded += (_, _) => shell.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,
                    new Action(() => { if (args is ["--capture", _, "custom", ..]) shell.EditProviderDialogForCapture(path); else { if (args.Length >= 3) shell.SelectCapturePage(args[2]); shell.Capture(path); } shell.Close(); }));
            }
            if (args is ["--verify-presentation", var report])
            {
                shell.ShowInTaskbar = false;
                shell.Left = shell.Top = -20000;
                shell.Loaded += async (_, _) =>
                {
                    try { await shell.VerifyPresentation(report); await shell.TestHub(report); if(Environment.GetEnvironmentVariable("AVEN_TEST_STORE")=="1") await shell.VerifySteam(report); }
                    catch (Exception error) { File.WriteAllText(report, error.ToString()); Environment.ExitCode = 1; }
                    finally { shell.Close(); }
                };
            }
            app.Run(shell);
        }
        finally { exclusive?.ReleaseMutex(); }
    }
}

public partial class Shell : Window
{
    private readonly Session session = new() { Paused = true };
    private readonly bool connected;
    private bool diagnosticsRunning;
    private FrameworkElement shown;
    private sealed record ProviderRow(Resolver Resolver, string Name, string Filter, string Median, string Reliability,
        string Icon, string Addresses, string Badges, Recorded? History, SavedProvider? Custom, ImageSource? Artwork);

    public Shell(bool connected)
    {
        this.connected = connected;
        InitializeComponent();
        if (connected)
        {
            Title = "Aven Aurora";
            PreviewLabel.Text = "Aurora · Monitoring paused";
        }

        shown = DashboardView;
        StartSpeedButton.IsEnabled = connected;
        Closed += (_, _) => speedCancellation?.Cancel();
        AboutVersion.Text = "Version " + (typeof(Shell).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false).OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion ?? typeof(Shell).Assembly.GetName().Version?.ToString());
        Loaded += (_, _) =>
        {
            LoadProviders();
            ProviderFilter.ItemsSource = new[] { "All Providers", "Favorites", "Custom DNS" };
            ProviderSort.ItemsSource = new[] { "Name", "Response time", "Reliability" };
            ProviderFilter.SelectedIndex = 0;
            ProviderSort.SelectedIndex = 0;
            ReadState();
            FilterProviders(this, new RoutedEventArgs());
            InitializeAdditional();
            UpdateCommands();
            if (connected) StartHub();
            if (connected) Notice.Text = "Monitoring paused at startup. Resume it from Live Monitor when ready.";
        };
        session.Changed += UpdateCommands;
        Closing += (_, args) => { if (session.Changing) args.Cancel = true; else session.Cancel(); };
        Plot.SizeChanged += (_, _) => DrawPlot();
        AddHandler(FrameworkElement.LoadedEvent, new RoutedEventHandler((sender, _) =>
        {
            if (hub != null) return; foreach (var control in VisualDescendants(this))
            {
                if (control is Button button) WireButton(button);
                if (control is CheckBox toggle) WireToggle(toggle);
            }
        }));
    }

    private static System.Collections.Generic.IEnumerable<DependencyObject> VisualDescendants(DependencyObject parent)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            yield return child;
            foreach (var nested in VisualDescendants(child)) yield return nested;
        }
    }

    private readonly System.Collections.Generic.HashSet<Button> wired = new();
    private void WireButton(Button button)
    {
        if (wired.Contains(button)) return;
        button.ApplyTemplate();
        if (button.Template.FindName("Face", button) is not Border face ||
            face.RenderTransform is not ScaleTransform scale ||
            button.Template.FindName("Light", button) is not Border light) return;
        if (scale.IsFrozen) { scale = scale.Clone(); face.RenderTransform = scale; }
        wired.Add(button);
        var pressed = System.ComponentModel.DependencyPropertyDescriptor.FromProperty(Button.IsPressedProperty, typeof(Button));
        void Update()
        {
            bool down = button.IsPressed && button.IsEnabled;
            Move(scale, ScaleTransform.ScaleXProperty, down ? .97 : 1, down ? 80 : 220);
            Move(scale, ScaleTransform.ScaleYProperty, down ? .97 : 1, down ? 80 : 220);
            Move(light, OpacityProperty, down ? .32 : (button.IsMouseOver || button.IsKeyboardFocused) && button.IsEnabled ? .2 : 0, down ? 65 : 195);
        }
        EventHandler changed = (_, _) => Update();
        pressed.AddValueChanged(button, changed);
        button.MouseEnter += (_, _) => Update();
        button.MouseLeave += (_, _) => Update();
        button.GotKeyboardFocus += (_, _) => Update();
        button.LostKeyboardFocus += (_, _) => Update();
        Closed += (_, _) => pressed.RemoveValueChanged(button, changed);
    }

    private readonly System.Collections.Generic.HashSet<CheckBox> wiredToggles = new();

    private void ToggleLoaded(object sender, RoutedEventArgs e) { if (sender is CheckBox toggle) WireToggle(toggle); }
    private void WireToggle(CheckBox toggle)
    {
        if (wiredToggles.Contains(toggle)) return;
        toggle.ApplyTemplate();
        if (toggle.Template.FindName("SwitchKnob", toggle) is not FrameworkElement knob ||
            knob.RenderTransform is not TranslateTransform offset ||
            toggle.Template.FindName("SwitchOn", toggle) is not Border on) return;
        if (offset.IsFrozen) { offset = offset.Clone(); knob.RenderTransform = offset; }
        wiredToggles.Add(toggle);
        void Update(bool animated)
        {
            double destination = toggle.IsChecked == true ? 20 : 0;
            if (animated)
            {
                Move(offset, TranslateTransform.XProperty, destination, 160);
                Move(on, OpacityProperty, destination == 0 ? 0 : 1, 150);
            }
            else
            {
                offset.X = destination;
                on.Opacity = destination == 0 ? 0 : 1;
            }
        }
        toggle.Checked += (_, _) => Update(true);
        toggle.Unchecked += (_, _) => Update(true);
        toggle.Indeterminate += (_, _) => Update(true);
        Update(false);
    }

    private void DropdownClosed(object sender, EventArgs e)
    {
        if (sender is not Popup { PlacementTarget: FrameworkElement control }) return;
        // The popup has closed and returned keyboard focus. Fade the selection surface back to rest.
        if (!MotionEnabled) return;
        control.Opacity = .82;
        Move(control, OpacityProperty, 1, 150);
    }

    private void DropdownOpened(object sender, EventArgs e)
    {
        if (sender is not System.Windows.Controls.Primitives.Popup { Child: FrameworkElement panel }) return;
        var motion = panel.RenderTransform as TranslateTransform;
        if (motion is null)
        {
            motion = new TranslateTransform();
            panel.RenderTransform = motion;
        }
        panel.Opacity = MotionEnabled ? .65 : 1;
        motion.Y = MotionEnabled ? -4 : 0;
        Move(panel, OpacityProperty, 1, 140);
        Move(motion, TranslateTransform.YProperty, 0, 170);
    }

    private static void Move(IAnimatable target, DependencyProperty property, double value, int ms)
    {
        var control = (DependencyObject)target;
        double current = (double)control.GetValue(property);
        target.BeginAnimation(property, null);
        control.SetValue(property, value);
        if (!MotionEnabled || current == value) return;
        target.BeginAnimation(property, new DoubleAnimation(current, value, TimeSpan.FromMilliseconds(ms))
        { FillBehavior = FillBehavior.Stop, EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } },
        HandoffBehavior.SnapshotAndReplace);
    }

    private void Navigate(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && int.TryParse(button.Tag?.ToString(), out int index)) { if(index==4 && connected) OpenGaming(); else ShowPage(index); }
    }

    private void ShowPage(int index)
    {
        Move((TranslateTransform)Indicator.RenderTransform, TranslateTransform.YProperty, (index==4?695:(index>4?index-1:index)*55), 260);
        var next = PageFor(index);
        if (ReferenceEquals(next, shown)) return;
        var old = shown;
        shown = next;
        old.IsHitTestVisible = false;
        if (next.Visibility != Visibility.Visible)
        {
            next.Opacity = 0;
            ((TranslateTransform)next.RenderTransform).X = 12;
        }
        next.Visibility = Visibility.Visible;
        next.IsHitTestVisible = true;
        foreach (var control in VisualDescendants(next))
        {
            if (control is Button button) WireButton(button);
            if (control is CheckBox toggle) WireToggle(toggle);
        }
        if (ReferenceEquals(next, DashboardView)) ReadState(refreshLink: false);
        Move(next, OpacityProperty, 1, 260);
        Move((TranslateTransform)next.RenderTransform, TranslateTransform.XProperty, 0, 260);
        Move(old, OpacityProperty, 0, 220);
        if (!MotionEnabled) { old.Visibility = Visibility.Collapsed; return; }
        var finish = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(225) };
        finish.Tick += (_, _) => { finish.Stop(); if (!ReferenceEquals(old, shown)) old.Visibility = Visibility.Collapsed; };
        finish.Start();
        RenderAdditional();
    }

    private void FilterProviders(object sender, RoutedEventArgs e)
    {
        if (ProviderResults is null || ProviderFilter is null || ProviderSearch is null) return;
        var previous = (ProviderResults.SelectedItem as ProviderRow)?.Resolver.Id;
        string search = ProviderSearch.Text.Trim();
        if (ProviderPlaceholder is not null) ProviderPlaceholder.Visibility = search.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        int filter = ProviderFilter.SelectedIndex;
        var favorites = library.Favorites.ToHashSet(StringComparer.Ordinal);
        var custom = library.Providers.ToDictionary(p => p.Id, StringComparer.Ordinal);
        var rowsQuery = Resolver.Catalog.Concat(custom.Values.Select(p => p.Resolver()))
            .Where(r => (filter != 1 || favorites.Contains(r.Id)) && (filter != 2 || custom.ContainsKey(r.Id)) &&
                (r.Name.Contains(search, StringComparison.OrdinalIgnoreCase) || r.V4.Concat(r.V6).Any(ip => ip.ToString().Contains(search))))
            .Select(r =>
            {
                var history = session.Profile.History.FirstOrDefault(x => x.Resolver == r.Id);
                custom.TryGetValue(r.Id, out var saved);
                bool active = session.Selected is { } link && r.V4.Length > 0 && r.V4.All(link.Dns.Contains);
                var flags = new[] { active ? "Active" : "", saved is not null ? "Custom" : "", favorites.Contains(r.Id) ? "Favorite" : "" };
                return new ProviderRow(r, r.Name, r.Filter, history is null ? "Untested" : Ms(history.Performance.Median),
                    history?.Performance is { Count: > 0 } result ? ((double)result.Successes / result.Count).ToString("P0") : "—",
                    saved?.Icon == "Bolt" ? "ϟ" : saved?.Icon == "Globe" ? "◎" : "◇",
                    string.Join("  /  ", r.V4.Select(ip => ip.ToString())),
                    string.Join(" · ", flags.Where(flag => flag.Length != 0)), history, saved, saved is null ? ProviderBrand.Get(r.Id) : ReadProviderImage(saved.Id));
            });
        var rows = (ProviderSort?.SelectedIndex switch
        {
            1 => rowsQuery.OrderBy(r => r.History?.Performance.Median ?? double.PositiveInfinity),
            2 => rowsQuery.OrderByDescending(r => r.History?.Performance is { Count: > 0 } p ? (double)p.Successes / p.Count : -1),
            _ => rowsQuery.OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)
        }).ToArray();
        ProviderResults.ItemsSource = rows;
        ProviderResults.SelectedItem = rows.FirstOrDefault(r => r.Resolver.Id == previous) ?? rows.FirstOrDefault();
    }

    private void ProviderSelected(object sender, SelectionChangedEventArgs e)
    {
        if (ProviderName is null) return;
        var row = ProviderResults.SelectedItem as ProviderRow;
        var resolver = row?.Resolver;
        ProviderName.Text = resolver?.Name ?? "Choose a provider";
        ProviderArtwork.Source = row is null ? null : row.Artwork ?? ProviderBrand.Get(null);
        ProviderArtwork.Visibility = row is null ? Visibility.Collapsed : Visibility.Visible;
        ProviderIPv4.Text = resolver is null ? "" : string.Join(Environment.NewLine,
            resolver.V4.Select((ip, i) => $"{(i == 0 ? "Primary" : "Secondary")} IPv4   {ip}")
                .Concat(resolver.V6.Select((ip, i) => $"{(i == 0 ? "Primary" : "Secondary")} IPv6   {ip}")));
        ProviderPolicy.Text = row is null ? "" : string.Join(Environment.NewLine,
            row.Filter, row.Custom?.Description ?? resolver!.FilteringDescription, "",
            row.History is null ? "Untested on this connection." :
                $"Saved benchmark · {row.History.At.LocalDateTime:g} · {row.Median} · {row.Reliability}");
        UpdateProviderActions(row);
        UpdateCommands();
    }

    private void UpdateCommands()
    {
        bool selected = ProviderResults.SelectedItem is ProviderRow;
        bool ready = connected && !session.Busy && session.Selected?.Connected == true;
        OptimizeButton.IsEnabled = ready && session.Selected!.Writable && !session.Gaming;
        RestoreButton.IsEnabled = connected && !session.Busy && session.Selected is { } adapter && File.Exists(Program.JournalPath(adapter.Id));
        TestProvider.IsEnabled = ready && selected;
        ApplyProvider.IsEnabled = ready && selected && session.Selected!.Writable && !session.Gaming &&
            session.Profile.Preferences.Mode != OperatingMode.MonitorOnly;
        RunDiagnostics.IsEnabled = ready;
        ExportDiagnostics.IsEnabled = session.Report is not null && !diagnosticsRunning;
        DiagnosticProgress.Visibility = diagnosticsRunning && MotionEnabled ? Visibility.Visible : Visibility.Collapsed;
        var diagnostic = session.Report;
        DiagnosticDns.Text = Result(diagnostic?.Dns is { } dns ? dns == QueryStatus.Success : null);
        DiagnosticGateway.Text = Result(diagnostic?.Gateway is { } gateway ? gateway == System.Net.NetworkInformation.IPStatus.Success : null);
        DiagnosticHttps.Text = Result(diagnostic?.Https);
        string Result(bool? passed) => diagnosticsRunning ? "Testing…" : passed is true ? "Passed" :
            passed is false ? "Failed" : diagnostic is null ? "Not tested" : "Unavailable";
        if (connected) ShowNotice(session.Status);
        if (diagnosticsRunning) DiagnosticResult.Text = "Checking DNS, router reachability, and HTTPS…";
        else if (session.Report is { } report)
            DiagnosticResult.Text = $"DNS: {report.Dns}    Router: {report.Gateway}    HTTPS: {report.Https}\n\n{report.Conclusion}";
    }

    private void ShowNotice(string message)
    {
        if (Notice.Text == message) return;
        Notice.Text = message;
        Notice.Opacity = MotionEnabled ? .65 : 1;
        Move(Notice, OpacityProperty, 1, 150);
    }

    private bool ConfirmAurora(string title, string message)
    {
        var dialog = new Window
        {
            Owner = this, Title = title, Width = 458, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false, Background = new SolidColorBrush(Color.FromRgb(20, 28, 54)),
            Foreground = Brushes.White
        };
        dialog.Resources.MergedDictionaries.Add(Resources);
        var body = new StackPanel { Margin = new Thickness(22) };
        body.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, FontSize = 17, Margin = new Thickness(0,0,0,16) });
        var actions = new UniformGrid { Columns = 2 };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Height = 42, Margin = new Thickness(0,0,5,0) };
        var confirm = new Button { Content = "Continue", Height = 42, Margin = new Thickness(5,0,0,0) };
        confirm.Click += (_, _) => dialog.DialogResult = true;
        actions.Children.Add(cancel);
        actions.Children.Add(confirm);
        body.Children.Add(actions);
        dialog.Content = body;
        dialog.Loaded += (_, _) =>
        {
            cancel.Focus();
            WireButton(cancel);
            WireButton(confirm);
            if (!MotionEnabled) return;
            body.Opacity = .55;
            var slide = new TranslateTransform(0, 7);
            body.RenderTransform = slide;
            Move(body, OpacityProperty, 1, 150);
            Move(slide, TranslateTransform.YProperty, 0, 170);
        };
        return dialog.ShowDialog() == true;
    }

    private void ExportDiagnosticsClick(object sender, RoutedEventArgs e)
    {
        if (session.Report is null) return;
        var dialog = new Microsoft.Win32.SaveFileDialog { FileName = "Aven Diagnostics.txt", Filter = "Text report (*.txt)|*.txt" };
        if (dialog.ShowDialog(this) != true) return;
        try { File.WriteAllText(dialog.FileName, DiagnosticResult.Text); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { ShowNotice(error.Message); }
    }

    private async void NetworkCommand(object sender, RoutedEventArgs e)
    {
        if (sender is Button button) await RunCommand(button.Tag as string);
    }

    private async Task RunCommand(string? command)
    {
        if (!connected || session.Busy || session.Selected is not { } link || (!link.Connected && command != "restore")) return;
        var chosen = (ProviderResults.SelectedItem as ProviderRow)?.Resolver;
        if (command is "optimize" or "restore" or "apply")
        {
            if (!ConfirmAurora("Confirm DNS operation", $"Continue on {link.Name}? Windows will ask before changing DNS.")) return;
        }
        diagnosticsRunning = command == "diagnose";
        if (diagnosticsRunning) UpdateCommands();
        try
        {
            bool handled = await DispatchCommand(command, chosen, session.Optimize, session.Apply, session.Benchmark, session.Diagnose);
            if (!handled) return;
            if (MotionEnabled)
            {
                Notice.Opacity = .55;
                Move(Notice, OpacityProperty, 1, 190);
            }
            ReadState();
            FilterProviders(this, new RoutedEventArgs());
        }
        catch (Exception error) { Notice.Text = error.Message; }
        finally { diagnosticsRunning = false; UpdateCommands(); }
    }

    internal static async Task<bool> DispatchCommand(string? command, Resolver? chosen,
        Func<string?, Task> optimize, Func<Resolver?, Task> apply,
        Func<Resolver[], Task> benchmark, Func<Task> diagnose)
    {
        switch (command)
        {
            case "optimize": await optimize(null); return true;
            case "restore": await apply(null); return true;
            case "apply" when chosen is not null: await apply(chosen); return true;
            case "test" when chosen is not null: await benchmark([chosen]); return true;
            case "diagnose": await diagnose(); return true;
            default: return false;
        }
    }

    private async void Action(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button) return;
        if (button.Tag is string command) { await RunCommand(command); return; }
        string label = button.Content?.ToString() ?? "";
        if (label.Contains("Gaming", StringComparison.Ordinal)) { if(connected) OpenGaming(); else ShowPage(4); }
        else if (label.Contains("Monitor", StringComparison.Ordinal)) ShowPage(2);
        else if (label.Contains("Diagnostics", StringComparison.Ordinal)) ShowPage(5);
    }

    private Point[] Samples() => session.Profile.Points.Where(p => p.At >= DateTimeOffset.UtcNow.AddHours(-1)).OrderBy(p => p.At).ToArray();

    private void ReadState(bool refreshLink = true)
    {
        if (refreshLink) try
        {
            var links = Link.Read();
            session.Refresh(links, session.Selected?.Id ?? links.FirstOrDefault(l => l.Connected)?.Id);
        }
        catch (Exception error) { Notice.Text = $"Network data unavailable: {error.Message}"; }
        var link = session.Selected;
        bool online = link?.Connected == true;
        var builtIn = link?.V4Provider ?? link?.Provider;
        var activeCustom = builtIn is null && link is not null ? library.Providers.FirstOrDefault(saved =>
            saved.IPv4.Length > 0 && saved.IPv4.All(address => link.Dns.Any(ip => ip.ToString() == address))) : null;
        string provider = builtIn?.Name ?? activeCustom?.Name ?? "System DNS";
        DashboardProviderArtwork.Source = activeCustom is null ? ProviderBrand.Get(builtIn?.Id) :
            ReadProviderImage(activeCustom.Id) ?? ProviderBrand.Get(null);
        Adapter.Text = "Active adapter · " + (link?.Name ?? "Unavailable");
        Headline.Text = online ? "Connection Active" : "No active connection";
        StatusIcon.Text = online ? "✓" : "–";
        HeroProvider.Text = online ? $"Using {provider}" : "Connect an adapter to see your DNS";
        var dns = link?.Dns.Where(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork).ToArray() ?? [];
        Provider.ItemsSource = new[] { provider, "Primary IPv4   " + (dns.ElementAtOrDefault(0)?.ToString() ?? "—"),
            "Secondary IPv4   " + (dns.ElementAtOrDefault(1)?.ToString() ?? "—") };
        var points = Samples();
        var last = points.LastOrDefault();
        var gateway = points.Where(p => p.Gateway.HasValue).Select(p => p.Gateway!.Value).ToArray();
        Metric0.Text = Ms(last?.Dns);
        Metric1.Text = Ms(last?.Gateway);
        Metric2.Text = Ms(gateway.Zip(gateway.Skip(1), (a,b) => (double?)Math.Abs(a-b)).Average());
        int failed = points.Count(p => p.GatewayTimeout);
        Metric3.Text = gateway.Length + failed == 0 ? "—" : $"{failed} / {gateway.Length + failed}";
        var records = session.Profile.History.Where(r => r.Performance.Median.HasValue && r.Resolver != "current")
            .GroupBy(r => r.Resolver).Select(g => g.OrderByDescending(r => r.At).First())
            .OrderBy(r => r.Performance.Median).Take(3).ToArray();
        Ranking.ItemsSource = records.Length == 0 ? new[] { new { Name = "No saved provider benchmarks", Value = "", Artwork = (ImageSource?)null } } :
            records.Select(r =>
            {
                var saved = library.Providers.FirstOrDefault(p => p.Id == r.Resolver);
                return new
                {
                    Name = Resolver.Catalog.FirstOrDefault(p => p.Id == r.Resolver)?.Name ?? saved?.Name ?? r.Resolver,
                    Value = Ms(r.Performance.Median),
                    Artwork = (ImageSource?)(saved is null ? ProviderBrand.Get(r.Resolver) : ReadProviderImage(saved.Id) ?? ProviderBrand.Get(null))
                };
            });
        Activity.ItemsSource = session.Profile.History.OrderByDescending(r => r.At).Take(3)
            .Select(r => $"{r.At.LocalDateTime:t}   ·   DNS benchmark saved").DefaultIfEmpty("No saved activity");
        DrawPlot();
    }

    private static string Ms(double? value) => value.HasValue ? $"{value:F1} ms" : "—";

    private void DrawPlot()
    {
        var values = Samples().Select(p => (p.Dns, p.Gateway)).ToArray();
        ChartEmpty.Visibility = values.Length < 2 ? Visibility.Visible : Visibility.Collapsed;
        PlotSeries(Plot, values, "ms", Samples().Select(p => p.At).ToArray());
    }

    internal async Task VerifyPresentation(string report)
    {
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        if (connected || OptimizeButton.IsEnabled || RestoreButton.IsEnabled || SaveAuroraSettings.IsEnabled)
            throw new InvalidOperationException("Read-only command guard failed.");
        for (int i = 0; i < 9; i++) ShowPage(i);
        ShowPage(2);
        ShowPage(7);
        ShowPage(1);
        await Task.Delay(350);
        if (!ReferenceEquals(shown, ExplorerView) || !ExplorerView.IsHitTestVisible ||
            Enumerable.Range(0, 9).Count(i => PageFor(i).Visibility == Visibility.Visible) != 1)
            throw new InvalidOperationException("Rapid navigation left the wrong page active.");

        ProviderSearch.Text = "Shecan";
        if (ProviderResults.Items.Count != 1 || ProviderResults.SelectedItem is not ProviderRow row ||
            !row.Name.Contains("Shecan", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Provider search or selection failed.");
        ProviderSearch.Clear();
        ShowPage(7);
        SettingsCategories.SelectedIndex = 0;
        await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
        WireToggle(TraySetting);
        TraySetting.IsChecked = false;
        TraySetting.IsChecked = true;
        await Task.Delay(200);
        if (TraySetting.Template.FindName("SwitchKnob", TraySetting) is not FrameworkElement knob ||
            knob.RenderTransform is not TranslateTransform offset || Math.Abs(offset.X - 20) > .1)
            throw new InvalidOperationException("Switch did not settle to its checked position.");
        TraySetting.IsChecked = false;
        await Task.Delay(200);
        if (Math.Abs(offset.X) > .1) throw new InvalidOperationException("Switch did not return to its unchecked position.");
        foreach (var size in new[] { (1260,820), (1672,941), (1920,1080) })
        {
            Width = size.Item1;
            Height = size.Item2;
            await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
            if (((FrameworkElement)Content).ActualWidth <= 0 || ((FrameworkElement)Content).ActualHeight <= 0)
                throw new InvalidOperationException("Invalid viewport size.");
        }

        var calls = new System.Collections.Generic.List<string>();
        var provider = Resolver.Catalog.First();
        Task Optimize(string? policy) { calls.Add(policy is null ? "optimize" : "unexpected policy"); return Task.CompletedTask; }
        Task Apply(Resolver? target) { calls.Add(target is null ? "restore" : "apply:" + target.Id); return Task.CompletedTask; }
        Task Benchmark(Resolver[] targets) { calls.Add("test:" + targets.Single().Id); return Task.CompletedTask; }
        Task Diagnose() { calls.Add("diagnose"); return Task.CompletedTask; }
        foreach (string command in new[] { "optimize", "restore", "apply", "test", "diagnose" })
            if (!await DispatchCommand(command, provider, Optimize, Apply, Benchmark, Diagnose))
                throw new InvalidOperationException("Command could not be dispatched: " + command);
        if (await DispatchCommand("apply", null, Optimize, Apply, Benchmark, Diagnose) ||
            !calls.SequenceEqual(new[] { "optimize", "restore", "apply:" + provider.Id, "test:" + provider.Id, "diagnose" }))
            throw new InvalidOperationException("Incorrect isolated command dispatch.");

        string libraryPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"aven-library-test-{Guid.NewGuid():N}.json");
        try
        {
            var id = "custom-" + Guid.NewGuid().ToString("N");
            var custom = ProviderLibrary.Validate(id, "QA custom resolver", ["192.0.2.9", "192.0.2.10"], ["2001:db8::9"], "QA sample", "Globe", []);
            LocalStore.Write(libraryPath, new ProviderLibrary(1, [custom], [id]));
            var reloaded = ProviderLibrary.Read(libraryPath);
            if (reloaded.Providers.Single().Resolver().V6.Length != 1 || reloaded.Favorites.Single() != id)
                throw new InvalidOperationException("Provider persistence failed.");
            try { ProviderLibrary.Validate(id, "Bad IP", ["999.1.1.1"], [], "", "", []); throw new InvalidOperationException("Invalid address accepted."); }
            catch (InvalidDataException) { }
            try { ProviderLibrary.Validate("different", "Duplicate addresses", custom.IPv4, custom.IPv6, "", "", [custom]); throw new InvalidOperationException("Duplicate provider accepted."); }
            catch (InvalidDataException) { }
            var edited = ProviderLibrary.Validate(id, "Edited QA provider", custom.IPv4, custom.IPv6, "", "Bolt", [custom]);
            LocalStore.Write(libraryPath, reloaded with { Providers = [edited] });
            if (ProviderLibrary.Read(libraryPath).Providers.Single().Name != "Edited QA provider")
                throw new InvalidOperationException("Provider edit persistence failed.");
            LocalStore.Write(libraryPath, ProviderLibrary.Empty);
            if (ProviderLibrary.Read(libraryPath).Providers.Length != 0)
                throw new InvalidOperationException("Provider deletion persistence failed.");
        }
        finally { File.Delete(libraryPath); }

        foreach (var resolver in Resolver.Catalog)
            if (ProviderBrand.Get(resolver.Id) is not DrawingImage { Width: > 0, Height: > 0 })
                throw new InvalidOperationException("Missing provider icon.");
        var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var preferences = new Preferences(IntervalSeconds: 30, GamingSeconds: 180);
        if (Session.NextProbeAfterGamingChange(now, preferences, true) != now.AddSeconds(180) ||
            Session.NextProbeAfterGamingChange(now, preferences, false) != now.AddSeconds(30))
            throw new InvalidOperationException("Gaming probe schedule did not return to its configured interval.");
        if (!TrafficCapture.IsClientDisconnect(new IOException("broken pipe", unchecked((int)0x8007006D)), true) ||
            TrafficCapture.IsClientDisconnect(new IOException("access denied", unchecked((int)0x80070005)), true))
            throw new InvalidOperationException("Traffic helper did not distinguish a disconnected client from another I/O failure.");
        var history = new TrafficHistory();
        history.Add(new TrafficSample(double.NaN, [], 0));
        if (history.HasSamples || history.Bytes != 0) throw new InvalidOperationException("Invalid traffic duration was accepted.");
        history.Add(new TrafficSample(8, [new ProcessRate(1, "QA app", 800, 0, [])], 0));
        history.Add(new TrafficSample(8, [new ProcessRate(1, "QA app", 1600, 0, [])], 0));
        var app = history.Read().Single();
        if (app.Down != 180 || app.SessionBytes != 2400)
            throw new InvalidOperationException("Traffic rolling-window or session totals are incorrect.");

        File.WriteAllLines(report, [
            "PASS Read-only command guards",
            "PASS Gaming interval entry and exit, broken pipe classification, and weighted traffic rates",
            "PASS All built-in providers have a vector icon",
            "PASS Custom DNS validation, duplicates, favorites and persisted create/edit/delete",
            "PASS Isolated Optimize, Restore, Apply, Benchmark and Diagnostics command dispatch",
            "PASS Nine-tab rapid navigation and interrupted transition cleanup",
            "PASS Provider search and selection",
            "PASS Animated switch settles in both directions",
            "PASS Layout at 1260×820, 1672×941 and 1920×1080 at current Windows scaling"
        ]);
    }

    internal void SelectCapturePage(string page)
    {
        var names = new[] { "dashboard", "explorer", "monitor", "traffic", "gaming", "diagnostics", "profiles", "settings", "speed" };
        int index = Math.Max(0, Array.IndexOf(names, page));
        for (int i = 0; i < names.Length; i++) PageFor(i).Visibility = i == index ? Visibility.Visible : Visibility.Collapsed;
        ((TranslateTransform)Indicator.RenderTransform).Y = (index==4?695:(index>4?index-1:index)*55);
    }

    internal void Capture(string path)
    {
        var view = (FrameworkElement)Content;
        view.UpdateLayout();
        var bmp = new RenderTargetBitmap((int)Math.Ceiling(view.ActualWidth), (int)Math.Ceiling(view.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bmp.Render(view);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        using var output = File.Create(path);
        encoder.Save(output);
    }
}
