using System.Collections.Generic;
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace Nexus;
internal sealed partial class Dashboard
{
    private void Overview()
    {
        var hero = Card("");
        var heroFrame = (Border)hero.Parent;
        heroFrame.SetResourceReference(Border.BackgroundProperty, "Hero");
        heroFrame.SetResourceReference(Border.BorderBrushProperty, "Accent");
        heroFrame.Padding = new Thickness(22);
        var banner = new DockPanel();
        hero.Children.Add(banner);
        var heroActions = new StackPanel { Width = 180, Margin = new Thickness(14, 0, 0, 0) };
        DockPanel.SetDock(heroActions, Dock.Right);
        banner.Children.Add(heroActions);
        AddAuroraArtwork(hero);
        var badge = new Border { Width = 62, Height = 62, CornerRadius = new CornerRadius(31),
            BorderThickness = new Thickness(2), Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center };
        badge.SetResourceReference(Border.BackgroundProperty, "Base");
        badge.SetResourceReference(Border.BorderBrushProperty, "Success");
        var badgeIcon = Label("—", 26, "Success", 0);
        badgeIcon.HorizontalAlignment = HorizontalAlignment.Center;
        badgeIcon.VerticalAlignment = VerticalAlignment.Center;
        badge.Child = badgeIcon;
        banner.Children.Add(badge);
        var heroCopy = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        banner.Children.Add(heroCopy);
        var headline = Label("Connection status", 28, "Text", 4);
        heroCopy.Children.Add(headline);
        var heroStatus = Label("", 14, "Muted", 0);
        heroCopy.Children.Add(heroStatus);

        var stats = new System.Windows.Controls.Primitives.UniformGrid { Columns = 4, Margin = new Thickness(0, 0, 0, 12) };
        pageContent.Children.Add(stats);
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.55, GridUnitType.Star), MinWidth = 272 });
        pageContent.Children.Add(grid);
        var left = new StackPanel();
        var right = new StackPanel();
        Grid.SetColumn(right, 1);
        grid.Children.Add(left);
        grid.Children.Add(right);

        var health = Card("", right);
        var chartHeader = new DockPanel { Margin = new Thickness(0, 0, 0, 15) };
        var times = Choice("Graph time range", ["Last 15 min", "Last hour", "Last 24 hours"], 1);
        times.MinWidth = 118;
        DockPanel.SetDock(times, Dock.Right);
        chartHeader.Children.Add(times);
        var chartText = new StackPanel();
        chartText.Children.Add(Label("Connection health", 23, "Text", 3));
        chartText.Children.Add(Label("DNS lookup and router response times", 12, "Muted", 0));
        chartHeader.Children.Add(chartText);
        health.Children.Add(chartHeader);
        TextBlock Stat(string name, string glyph)
        {
            var stack = new StackPanel();
            stack.Children.Add(Label(name, 12, "Muted", 3));
            var value = Label("—", 24, "Text", 0);
            stack.Children.Add(value);
            var tile = new DockPanel();
            var icon = Symbol(glyph, 19);
            icon.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
            tile.Children.Add(icon);
            tile.Children.Add(stack);
            stats.Children.Add(new Border { Background = (Brush)FindResource("Surface"), BorderBrush = (Brush)FindResource("Border"), BorderThickness = new Thickness(1), Padding = new Thickness(16, 12, 12, 12),
                CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 7, 0), Child = tile });
            return value;
        }
        var latency = Stat("DNS response", "\uE968");
        var gateway = Stat("Router response", "\uE701");
        var reliability = Stat("DNS success", "\uE930");
        var jitter = Stat("Router jitter", "\uE9D9");
        jitter.ToolTip = "Mean change between consecutive successful router response measurements.";
        var graph = new TraceChart { Height = 146 };
        health.Children.Add(graph);

        var connection = Card("", left);
        var heading = new DockPanel { Margin = new Thickness(0, 0, 0, 9) };
        var online = Label("", 12, "Accent", 0);
        online.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(online, Dock.Right);
        heading.Children.Add(online);
        heading.Children.Add(Label("Active DNS", 20, "Text", 0));
        connection.Children.Add(heading);
        var provider = Label("—", 24, "Text", 12);
        connection.Children.Add(provider);
        var addressgrid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2 };
        connection.Children.Add(addressgrid);
        TextBlock Address(string name)
        {
            var stack = new StackPanel();
            stack.Children.Add(Label(name, 12, "Muted", 3));
            var value = Label("—", 15, "Text", 0);
            value.FontFamily = new FontFamily("Cascadia Mono, Consolas");
            stack.Children.Add(value);
            addressgrid.Children.Add(stack);
            return value;
        }
        var primary = Address("PRIMARY IPv4");
        var secondary = Address("SECONDARY IPv4");

        ((Border)connection.Parent).MinHeight = 228;
        ((Border)health.Parent).MinHeight = 228;
        var optimizer = Card("", left);
        optimizer.Children.Add(Label("Optimization settings", 20, "Text", 8));
        string[] policies = Resolver.Catalog.Select(r => r.Filter).Distinct().Order().ToArray();
        var policy = Choice("DNS filter", ["Use current filter", .. policies.Select(ShortPolicy)]);
        policy.HorizontalAlignment = HorizontalAlignment.Stretch;
        optimizer.Children.Add(Label("DNS filter", 12, "Muted", 5));
        optimizer.Children.Add(policy);
        var policyDetail = Label("", 12, "Muted", 14);
        optimizer.Children.Add(policyDetail);
        var optimize = AsyncButton("Optimize DNS", () => session.Optimize(policy.SelectedIndex <= 0 ? null : policies[policy.SelectedIndex - 1]), true);
        optimize.MinHeight = 46;
        optimize.Margin = new Thickness(0, 0, 0, 8);
        heroActions.Children.Add(optimize);
        var mode = Label("", 12, "Muted", 0);
        optimizer.Children.Add(mode);

        var feedback = Card("Last test result", right);
        var outcome = Label("", 13, "Text", 0);
        feedback.Children.Add(outcome);
        var outcomeFrame = (FrameworkElement)feedback.Parent;
        outcomeFrame.Visibility = Visibility.Collapsed;
        string? shown = null;

        var utilities = Card("Recent activity", right);
        var browse = ActionButton("Compare providers   →", () => Navigate("DNS Explorer"));
        browse.HorizontalContentAlignment = HorizontalAlignment.Left;
        utilities.Children.Add(browse);
        var restore = AsyncButton("Restore original DNS", Restore);
        restore.HorizontalContentAlignment = HorizontalAlignment.Center;
        restore.Margin = new Thickness(0);
        restore.MinHeight = 46;
        heroActions.Children.Add(restore);
        var traffic = Label("", 12, "Muted", 0);
        utilities.Children.Add(traffic);

        var activity = Label("", 13, "Muted", 0);
        utilities.Children.Insert(1, activity);
        activity.Margin = new Thickness(0, 0, 0, 10);

        paint = () =>
        {
            var link = session.Selected;
            var range = times.SelectedIndex switch
            {
                0 => TimeSpan.FromMinutes(15), 2 => TimeSpan.FromDays(1), _ => TimeSpan.FromHours(1)
            };
            var points = Recent(range);
            var active = link?.Dns.Where(address => address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork).Take(2).ToArray() ?? [];
            online.Text = link?.Connected == true ? "●  Connected" : "○  Disconnected";
            provider.Text = link?.V4Provider?.Name ?? link?.Provider?.Name ?? (link?.Dns.Length > 0 ? "System DNS" : "No resolver detected");
            primary.Text = active.ElementAtOrDefault(0)?.ToString() ?? "—";
            secondary.Text = active.ElementAtOrDefault(1)?.ToString() ?? "—";
            latency.Text = Ms(points.LastOrDefault()?.Dns);
            reliability.Text = DnsRate(points);
            gateway.Text = Ms(points.LastOrDefault()?.Gateway);
            var changes = points.Zip(points.Skip(1), (previous, current) =>
                previous.Gateway is double first && current.Gateway is double second ? Math.Abs(first - second) : (double?)null);
            jitter.Text = Ms(changes.Average());
            badgeIcon.Text = link?.Connected == true ? "✓" : "—";
            badge.SetResourceReference(Border.BorderBrushProperty, link?.Connected == true ? "Success" : "Muted");
            badgeIcon.SetResourceReference(TextBlock.ForegroundProperty, link?.Connected == true ? "Success" : "Muted");
            traffic.Text = $"Monitoring · {session.MeasuredBytes(TimeSpan.FromHours(1)):N0} B in the past hour";
            headline.Text = link?.Connected == true ? "Connection active" : "No active connection";
            heroStatus.Text = session.Busy ? session.Status :
                $"{provider.Text}   •   {(session.Gaming ? "Gaming mode" : session.Paused ? "Monitoring paused" : "Monitoring")}";
            optimize.Content = session.Busy ? "Working…" : "Optimize DNS";
            optimize.IsEnabled = link?.Connected == true && link.V4 is not null && !session.Busy && !session.Gaming;
            restore.IsEnabled = HasJournal && !session.Busy;
            policy.IsEnabled = !session.Busy;
            var chosen = policy.SelectedIndex <= 0 ? link?.V4Provider?.Filter ?? "Threat blocking" : policies[policy.SelectedIndex - 1];
            policyDetail.Text = chosen == Resolver.IranPolicy ? "Compare Shecan Free and Begzar." :
                ShortPolicy(chosen) + (policy.SelectedIndex <= 0 && link?.V4Provider is null ? " · default for unknown filters" : "");
            mode.Text = session.Gaming ? "DNS changes are paused while gaming." : session.Busy ? session.Status :
                "Windows asks for approval before applying DNS.";
            if (session.OptimizedResolver is { } winner)
            {
                outcomeFrame.Visibility = Visibility.Visible;
                outcome.Text = $"{winner.Name}\n{winner.V4[0]}  ·  {winner.V4[1]}\n{session.OptimizationSummary}";
                if (shown != outcome.Text && SystemParameters.ClientAreaAnimation)
                    outcomeFrame.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(.25, 1, TimeSpan.FromMilliseconds(240)));
                shown = outcome.Text;
            }
            else
            {
                outcomeFrame.Visibility = Visibility.Collapsed;
                shown = null;
            }
            graph.Draw(points, range);
            activity.Text = session.Activity.Count == 0 ? "No changes or test results yet." : string.Join("\n", session.Activity.Take(4));
        };
        policy.SelectionChanged += (_, _) => paint?.Invoke();
        times.SelectionChanged += (_, _) => paint?.Invoke();
    }


    private static string ShortPolicy(string value) => value switch
    {
        Resolver.IranPolicy => "Iran · Shecan and Begzar",
        "Unfiltered" => "No category filtering",
        "Threat blocking" => "Block malware and phishing",
        "Threat and adult content blocking" => "Block threats and adult sites",
        "Threat and adult content blocking, safe search" => "Block threats and adult sites · SafeSearch",
        "Ads, trackers and threat blocking" => "Block ads, trackers and threats",
        "Threat blocking and account-dependent filtering" => "Threat protection · OpenDNS account options",
        _ => value
    };


    private void Explorer()
    {
        var metrics = MetricTiles("DNS providers", "Providers tested", "Active provider");
        metrics[0].Text = Resolver.Catalog.Count.ToString();
        metrics[1].Text = session.Profile.History.Where(r => r.Resolver != "current").Select(r => r.Resolver).Distinct().Count().ToString();
        metrics[2].Text = session.Selected?.V4Provider?.Name ?? "System DNS";
        var toolbar = Row(pageContent);
        var search = new TextBox { Width = 215, Margin = new Thickness(0, 0, 8, 8), ToolTip = "Search by provider, address or protocol" };
        AutomationProperties.SetName(search, "Search by provider, address or protocol");
        var searchFrame = new Grid();
        searchFrame.Children.Add(search);
        var hint = Label("Search name or IP address", 13, "Muted", 0);
        hint.Margin = new Thickness(9, 0, 0, 8);
        hint.VerticalAlignment = VerticalAlignment.Center;
        hint.IsHitTestVisible = false;
        searchFrame.Children.Add(hint);
        search.TextChanged += (_, _) => hint.Visibility = search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        toolbar.Children.Add(searchFrame);
        var filter = Choice("Filtering policy", ["All policies", "Unfiltered", "Threat blocking", "Other filtering", "Iran"]);
        var sort = Choice("Sort providers", ["Name", "Success rate", "DNS response time"]);
        toolbar.Children.Add(filter);
        toolbar.Children.Add(sort);
        var list = new ListBox { MinHeight = 120, MaxHeight = 430, ItemTemplate = ProviderTemplate(), Margin = new Thickness(0, 0, 8, 10) };
        AutomationProperties.SetName(list, "DNS providers");
        var columns = new Grid();
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.7, GridUnitType.Star) });
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.05, GridUnitType.Star) });
        pageContent.Children.Add(columns);
        var providerColumn = new StackPanel();
        var detailsColumn = new StackPanel();
        Grid.SetColumn(detailsColumn, 1);
        columns.Children.Add(providerColumn);
        columns.Children.Add(detailsColumn);
        var providersCard = Card("Providers", providerColumn);
        list.MaxHeight = 401;
        list.Margin = new Thickness(0, 0, 0, 8);
        providersCard.Children.Add(list);
        Resolver? Selected() => (list.SelectedItem as ProviderRow)?.Resolver;
        var controls = Row(providersCard);
        var benchmark = AsyncButton("Test provider", () => Selected() is { } candidate ?
            session.Benchmark([candidate]) : Task.CompletedTask, true);
        var batch = AsyncButton("Test up to 4 providers", () =>
            session.Benchmark(MonitoringPolicy.Candidates(list.Items.Cast<ProviderRow>().Select(item => item.Resolver), 4)));
        var apply = AsyncButton("Apply DNS", () => Selected() is { } candidate ? Apply(candidate) : Task.CompletedTask);
        controls.Children.Add(benchmark);
        controls.Children.Add(batch);
        controls.Children.Add(apply);
        var card = Card("Provider details", detailsColumn);
        var providerName = Label("", 23, "Text", 5);
        var providerPolicy = Label("", 13, "Accent", 13);
        var addresses = new StackPanel();
        var primary = Label("", 14, "Text", 5);
        var secondary = Label("", 14, "Text", 12);
        addresses.Children.Add(primary);
        addresses.Children.Add(secondary);
        var details = Label("", 13, "Muted", 10);
        card.Children.Add(providerName);
        card.Children.Add(providerPolicy);
        card.Children.Add(addresses);
        card.Children.Add(details);
        var links = Row(card);
        var docs = ActionButton("Provider website", () => OpenLink(Selected()?.Docs));
        var privacy = ActionButton("Privacy policy", () => OpenLink(Selected()?.Privacy));
        links.Children.Add(docs);
        links.Children.Add(privacy);
        void OpenLink(string? url)
        {
            if (url is not null) _ = Guard(() =>
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                return Task.CompletedTask;
            });
        }
        void Selection()
        {
            var selected = Selected();
            bool active = session.Selected?.Connected == true && !session.Busy;
            benchmark.IsEnabled = selected is not null && active;
            batch.IsEnabled = list.Items.Count > 0 && active;
            apply.IsEnabled = benchmark.IsEnabled && session.Selected?.Writable == true && !session.Gaming &&
                session.Profile.Preferences.Mode != OperatingMode.MonitorOnly;
            docs.IsEnabled = selected is not null;
            privacy.IsEnabled = selected is not null && selected.Privacy.Length > 0;
            if (selected is null)
            {
                providerName.Text = "Choose a provider";
                providerPolicy.Visibility = Visibility.Collapsed;
                addresses.Visibility = Visibility.Collapsed;
                details.Text = list.Items.Count == 0 ? "No matching providers." : "Select a row to see its addresses and what it filters.";
                return;
            }
            var history = session.Profile.History.Where(item => item.Resolver == selected.Id).Take(5).ToArray();
            providerName.Text = selected.Name;
            providerPolicy.Visibility = Visibility.Visible;
            providerPolicy.Text = ShortPolicy(selected.Filter);
            addresses.Visibility = Visibility.Visible;
            primary.Text = $"IPv4 primary       {selected.V4[0]}";
            secondary.Text = $"IPv4 secondary   {selected.V4[1]}";
            details.Text = selected.FilteringDescription + "\n\n" +
                (selected.V6.Length == 0 ? "IPv6 · no documented addresses\n" :
                    $"IPv6 · {selected.V6[0]} / {selected.V6[1]}\n") +
                $"Protocols · {selected.Protocols}\nAddresses checked {Resolver.Verified}\n\n" +
                (history.Length == 0 ? "No test results for this connection yet." : string.Join("\n", history.Select(item =>
                    $"{item.At.LocalDateTime:g} · {item.Performance.Explanation}\n" +
                    $"First-pass median {Ms(item.Performance.FirstMedian)} · immediate-repeat median {Ms(item.Performance.RepeatMedian)}")));
        }
        void Render()
        {
            var previous = Selected();
            var results = session.Profile.History.DistinctBy(item => item.Resolver)
                .ToDictionary(item => item.Resolver, item => item.Performance);
            var rows = Resolver.Catalog.Where(r => (filter.SelectedIndex switch
            {
                1 => r.Filter == "Unfiltered",
                2 => r.Filter == "Threat blocking",
                3 => r.Filter != "Threat blocking" && r.Filter != "Unfiltered" && !r.IsIranian,
                4 => r.IsIranian,
                _ => true
            }) && $"{r.Name} {r.Protocols} {string.Join(" ", r.V4.Concat(r.V6).Select(ip => ip.ToString()))}"
                .Contains(search.Text.Trim(), StringComparison.OrdinalIgnoreCase));
            rows = sort.SelectedIndex switch
            {
                1 => rows.OrderByDescending(r => results.GetValueOrDefault(r.Id)?.Reliability ?? -1)
                    .ThenByDescending(r => results.GetValueOrDefault(r.Id)?.Score ?? -1),
                2 => rows.OrderBy(r => results.GetValueOrDefault(r.Id)?.Median ?? double.PositiveInfinity),
                _ => rows.OrderBy(r => r.Name)
            };
            var data = rows.Select(r =>
            {
                var result = results.GetValueOrDefault(r.Id);
                string state = result is null ? "untested here" : result.Reliability == 1 ? "passed" : result.Successes > 0 ? "partial" : "failed";
                return new ProviderRow(r, r.Name, result is null ? "Ready to test" : $"{state} · {Ms(result.Median)}");
            }).ToArray();
            if (list.ItemsSource is not ProviderRow[] old || !old.SequenceEqual(data))
            {
                list.ItemsSource = data;
                list.SelectedItem = data.FirstOrDefault(item => item.Resolver == previous);
            }
            Selection();
        }
        search.TextChanged += (_, _) => Render();
        filter.SelectionChanged += (_, _) => Render();
        sort.SelectionChanged += (_, _) => Render();
        list.SelectionChanged += (_, _) => Selection();
        paint = Render;
    }

    private static DataTemplate ProviderTemplate()
    {
        var stack = new FrameworkElementFactory(typeof(StackPanel));
        var title = new FrameworkElementFactory(typeof(TextBlock));
        title.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(ProviderRow.Name)));
        title.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        title.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        var summary = new FrameworkElementFactory(typeof(TextBlock));
        summary.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(ProviderRow.Summary)));
        summary.SetValue(TextBlock.FontSizeProperty, 12d);
        summary.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 3, 0, 0));
        summary.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        stack.AppendChild(title);
        stack.AppendChild(summary);
        return new DataTemplate(typeof(ProviderRow)) { VisualTree = stack };
    }

    private void MonitorPage()
    {
        var metrics = MetricTiles("DNS response", "Router response", "DNS success", "DNS probe failures");
        var columns = SplitCards(2);
        var monitor = Card("DNS and router response", columns.Main);
        var row = Row(monitor);
        var range = Choice("Time range", ["Last 15 minutes", "Last hour", "Last 24 hours"], 1);
        var pause = ActionButton("Pause monitoring", TogglePause);
        row.Children.Add(range);
        row.Children.Add(pause);
        var graph = new TraceChart { Height = 220 };
        monitor.Children.Add(graph);
        var stats = Label("");
        Card("Connection health", columns.Side).Children.Add(stats);
        var failures = Label("", 13);
        Card("Recent DNS failures").Children.Add(failures);
        void Render()
        {
            TimeSpan time = range.SelectedIndex switch { 0 => TimeSpan.FromMinutes(15), 2 => TimeSpan.FromDays(1), _ => TimeSpan.FromHours(1) };
            var points = Recent(time);
            metrics[0].Text = Ms(points.LastOrDefault()?.Dns);
            metrics[1].Text = Ms(points.LastOrDefault()?.Gateway);
            metrics[2].Text = DnsRate(points);
            metrics[3].Text = !points.Any() ? "—" : points.Count(p => p.DnsStatus is not null and not QueryStatus.Success).ToString();
            graph.Draw(points, time);
            pause.Content = session.Paused ? "Resume monitoring" : "Pause monitoring";
            stats.Text = $"DNS success: {DnsRate(points)}\nEstimated background DNS and gateway traffic in range: {session.MeasuredBytes(time):N0} B\n" +
                $"Rolling budget reserved this session, including automatic benchmarks: {session.ReservedBytes:N0} B\n\n" +
                "Traffic estimates include IP and transport overhead. Link overhead, Windows traffic, and manual tests are excluded.";
            failures.Text = string.Join("\n", points.Where(p => p.DnsStatus is not null and not QueryStatus.Success).Reverse().Take(10)
                .Select(p => $"{p.At.LocalDateTime:g} · {p.DnsStatus}"));
            if (failures.Text.Length == 0) failures.Text = "No DNS probe failures recorded in this range.";
        }
        range.SelectionChanged += (_, _) => Render();
        paint = Render;
    }

    private void GamingPage()
    {
        var gaming = Card("Gaming mode controls");
        var row = Row(gaming);
        var toggle = ActionButton("Activate gaming mode", ToggleGaming, true);
        row.Children.Add(toggle);
        row.Children.Add(ActionButton("Monitoring settings", () => Navigate("Settings")));
        var metrics = MetricTiles("Router response", "Router jitter", "Unanswered probes", "Probe interval");
        var columns = SplitCards();
        var detection = Label("");
        Card("Detected games", columns.Main).Children.Add(detection);
        var gameChart = new TraceChart { Height = 180 };
        Card("Live monitoring", columns.Side).Children.Add(gameChart);
        pageContent.Children.Add(Label("Gateway probes measure the local link. An unanswered probe can reflect ICMP filtering. Use the game’s own latency display to measure game-server RTT. DNS changes do not reduce established game-server RTT.", 13, "Muted"));
        paint = () =>
        {
            var points = Recent(TimeSpan.FromHours(1));
            var good = points.Where(p => p.Gateway.HasValue).Select(p => p.Gateway!.Value).ToArray();
            double? jitter = good.Length < 2 ? null : good.Skip(1).Zip(good, (a, b) => Math.Abs(a - b)).Average();
            int failures = points.Count(p => p.GatewayTimeout);
            int attempts = failures + good.Length;
            string unanswered = attempts == 0 ? "—" : ((double)failures / attempts).ToString("P0");
            toggle.Content = session.ForceGaming ? "Disable manual activation" : "Activate gaming mode";
            detection.Text = (session.Gaming ? "Gaming mode active" : "Gaming mode idle") + "\n" +
                (session.Games.Length == 0 ? "No supported game process detected." : string.Join(", ", session.Games)) +
                "\nAutomatic detection: " + (session.AutoDetect ? "enabled" : "disabled");
            metrics[0].Text = Ms(points.LastOrDefault()?.Gateway);
            metrics[1].Text = Ms(jitter);
            metrics[2].Text = unanswered;
            metrics[3].Text = $"{session.Profile.Preferences.GamingSeconds} s";
            gameChart.Draw(points, TimeSpan.FromHours(1));
        };
    }

    private void DiagnosticsPage()
    {
        var diagnostic = Card("Connection check");
        var controls = Row(diagnostic);
        var start = AsyncButton("Check connection", session.Diagnose, true);
        var export = AsyncButton("Export report", () =>
        {
            if (session.Report is { } report)
            {
                var dialog = new SaveFileDialog { FileName = "Aven DNS Diagnostics.txt", Filter = "Text report (*.txt)|*.txt" };
                if (dialog.ShowDialog(this) == true) File.WriteAllText(dialog.FileName, ReportText(report));
            }
            return Task.CompletedTask;
        });
        controls.Children.Add(start);
        controls.Children.Add(export);
        var results = Label("");
        diagnostic.Children.Add(results);
        paint = () =>
        {
            start.IsEnabled = !session.Busy;
            export.IsEnabled = session.Report is not null;
            results.Text = session.Report is { } report ? ReportText(report) : "Check whether DNS, your router and the internet are reachable.";
        };
    }

    private static string ReportText(DiagnosticsResult report) =>
        $"Configured DNS probe: {report.Dns?.ToString() ?? "Unavailable"}\n" +
        $"Gateway ICMP: {report.Gateway?.ToString() ?? "Unavailable"}\n" +
        $"HTTPS connectivity: {(report.Https is null ? "Unavailable" : report.Https.Value ? "Passed" : "Failed")}\n\n" + report.Conclusion;

    private void SettingsPage()
    {
        var columns = SplitCards(1.25);
        var profile = Card("DNS and network profile", columns.Main);
        var connection = Label("", 13, "Muted");
        profile.Children.Add(connection);
        var prefs = session.Profile.Preferences;
        var mode = Choice("Operating mode", ["Monitoring only", "Manual selection", "Automatic optimization"], (int)prefs.Mode);
        profile.Children.Add(mode);
        var inputs = Row(Card("Monitoring and performance", columns.Main));
        var interval = Field("Monitoring seconds (15–900)", prefs.IntervalSeconds);
        var gaming = Field("Gaming seconds (60–1800)", prefs.GamingSeconds);
        var budget = Field("Hourly budget bytes (16384–950000)", prefs.HourlyBytes);
        var cooldown = Field("Cooldown minutes (15–1440)", prefs.CooldownMinutes);
        var improvement = Field("Median improvement % (15–90)", prefs.ImprovementPercent);
        var offer = Check(profile, "Ask before applying recommendations", prefs.OfferApply);
        profile.Children.Add(Label("Automatic comparisons keep the current documented filtering policy. Windows asks for administrator permission for each DNS change.", 13, "Muted"));
        var desktop = Card("Startup and tray", columns.Side);
        var systemTray = Check(desktop, "Keep running when minimized", options.Tray);
        var startup = Check(desktop, "Open when I sign in", options.Startup);
        var theme = Check(Card("Appearance", columns.Side), "Light appearance", options.Light);
        var autoDetect = Check(Card("Gaming", columns.Side), "Detect supported games", options.AutoDetect);
        var row = Row(Card("Apply preferences"));
        var save = AsyncButton("Save settings", () =>
        {
            if (session.Busy) return Task.CompletedTask;
            var updated = new Preferences((OperatingMode)mode.SelectedIndex, Read(interval), Read(gaming), Read(budget),
                Read(cooldown), Read(improvement), offer.IsChecked == true, session.Profile.Preferences.Preferred);
            updated.Validate();
            if (session.Selected is not null) session.Configure(updated);
            var app = new AppOptions(systemTray.IsChecked == true, startup.IsChecked == true,
                theme.IsChecked == true, autoDetect.IsChecked == true);
            if (options.Startup != app.Startup)
            {
                using var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
                if (app.Startup) { key.DeleteValue("Nexus DNS", throwOnMissingValue: false); key.SetValue("Aven DNS", $"\"{Environment.ProcessPath}\""); }
                else { key.DeleteValue("Aven DNS", throwOnMissingValue: false); key.DeleteValue("Nexus DNS", throwOnMissingValue: false); }
            }
            LocalStore.Write(optionsPath, app);
            options = app;
            session.AutoDetect = options.AutoDetect;
            tray.Visible = options.Tray;
            ApplyPalette();
            session.Log("Settings saved.");
            Update();
            return Task.CompletedTask;
        }, true);
        var restore = AsyncButton("Restore Original Settings", Restore);
        var clear = AsyncButton("Clear profile history", () =>
        {
            if (!session.Busy && Confirm("Clear profile history", "Delete measurements for the selected connection?")) session.ClearHistory();
            Update();
            return Task.CompletedTask;
        });
        row.Children.Add(save);
        row.Children.Add(restore);
        row.Children.Add(clear);
        paint = () =>
        {
            var link = session.Selected;
            string preferred = session.Profile.Preferences.Preferred;
            connection.Text = (link is null ? "No adapter selected" :
                $"{link.Name} · {(link.Network == Guid.Empty ? "Temporary profile" : "Saved connection " + link.Key[..8])}") +
                (preferred.Length > 0 ? " · preferred " + Resolver.Catalog.Single(r => r.Id == preferred).Name : "") + "\n" + Recovery();
            save.IsEnabled = !session.Busy;
            restore.IsEnabled = HasJournal && !session.Busy;
            clear.IsEnabled = !session.Busy && (session.Profile.History.Count > 0 || session.Profile.Points.Count > 0);
        };
        TextBox Field(string label, int value)
        {
            var column = new StackPanel { Margin = new Thickness(0, 0, 10, 8) };
            column.Children.Add(Label(label, 12, "Muted"));
            var item = new TextBox { Text = value.ToString(CultureInfo.InvariantCulture), MinWidth = 140, ToolTip = label };
            AutomationProperties.SetName(item, label);
            column.Children.Add(item);
            inputs.Children.Add(column);
            return item;
        }
        static int Read(TextBox item) => int.TryParse(item.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int value)
            ? value : throw new InvalidDataException("Enter whole numbers in monitoring and switching fields.");
    }

    private static CheckBox Check(Panel parent, string label, bool enabled)
    {
        var item = new CheckBox { Content = label, IsChecked = enabled, Margin = new Thickness(0, 0, 0, 6) };
        parent.Children.Add(item);
        return item;
    }
    private static string ModeLabel(OperatingMode mode) => mode switch
    {
        OperatingMode.Automatic => "Automatic optimization",
        OperatingMode.Manual => "Manual selection",
        _ => "Monitoring only"
    };
}

internal sealed class TraceChart : FrameworkElement
{
    private Point[] points = [];
    private TimeSpan range;
    private double? cursor;
    protected override void OnMouseMove(System.Windows.Input.MouseEventArgs e)
    {
        base.OnMouseMove(e);
        cursor = e.GetPosition(this).X;
        InvalidateVisual();
    }

    protected override void OnMouseLeave(System.Windows.Input.MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        cursor = null;
        InvalidateVisual();
    }
    internal void Draw(Point[] data, TimeSpan span)
    {
        points = data;
        range = span;
        AutomationProperties.SetName(this, $"Latency graph with {points.Length} sampled intervals. Hover to inspect an individual reading.");
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawing)
    {
        base.OnRender(drawing);
        drawing.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        var muted = (Brush)FindResource("Muted");
        var dns = (Brush)FindResource("Accent");
        var gateway = (Brush)FindResource("Success");
        double pixels = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        void Label(string text, double x, double y, Brush brush) => drawing.DrawText(new FormattedText(
            text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 12, brush, pixels),
            new System.Windows.Point(x, y));
        var values = points.SelectMany(point => new[] { point.Dns, point.Gateway }).OfType<double>().ToArray();
        double left = 49, right = Math.Max(left + 1, ActualWidth - 14), top = 32, bottom = Math.Max(top + 1, ActualHeight - 26);
        double max = values.Length == 0 ? 1 : Math.Max(5, Math.Ceiling(values.Max() / 5) * 5);
        var now = DateTimeOffset.UtcNow;
        for (int row = 0; row <= 4; row++)
        {
            double fraction = row / 4.0;
            double y = bottom - fraction * (bottom - top);
            drawing.DrawLine(new Pen((Brush)FindResource("Border"), 1), new(left, y), new(right, y));
            if (values.Length > 0) Label($"{max * fraction:0.#} ms", 0, y - 8, muted);
        }
        for (int column = 0; column <= 8; column++)
        {
            double x = left + column / 8d * (right - left);
            drawing.DrawLine(new Pen((Brush)FindResource("Border"), 0.6), new(x, top), new(x, bottom));
        }
        Label("●  DNS", left, 4, dns);
        Label("●  Router", left + 70, 4, gateway);
        Label((now - range).LocalDateTime.ToString("t"), left, bottom + 8, muted);
        Label("Now", Math.Max(left, right - 28), bottom + 8, muted);
        if (values.Length == 0)
        {
            var empty = new Rect(left + (right - left) * .10, top + (bottom - top) * .39, (right - left) * .8, 39);
            drawing.DrawRoundedRectangle((Brush)FindResource("Sidebar"), null, empty, 8, 8);
            Label("Waiting for connection readings", empty.Left + 12, empty.Top + 11, muted);
            return;
        }
        if (cursor is { } hover && hover >= left && hover <= right)
        {
            var when = now - range * ((right - hover) / (right - left));
            var sample = points.MinBy(item => Math.Abs((item.At - when).Ticks));
            if (sample is not null)
            {
                double position = right - Math.Clamp((now - sample.At).TotalSeconds / range.TotalSeconds, 0, 1) * (right - left);
                drawing.DrawLine(new Pen(muted, 1), new(position, top), new(position, bottom));
                string Reading(double? value) => value is { } ms ? $"{ms:F1} ms" : "—";
                var line = $"{sample.At.LocalDateTime:t}   DNS {Reading(sample.Dns)}   Router {Reading(sample.Gateway)}";
                drawing.DrawRoundedRectangle((Brush)FindResource("Sidebar"), null, new Rect(left, top + 5, Math.Min(right - left, 262), 25), 5, 5);
                Label(line, left + 6, top + 9, (Brush)FindResource("Text"));
            }
        }
        Plot(point => point.Dns, dns);
        Plot(point => point.Gateway, gateway);
        void Plot(Func<Point, double?> select, Brush brush)
        {
            var pen = new Pen(brush, 2);
            System.Windows.Point? last = null;
            foreach (var point in points)
            {
                if (select(point) is not { } ms) { last = null; continue; }
                var position = new System.Windows.Point(
                    right - Math.Clamp((now - point.At).TotalSeconds / range.TotalSeconds, 0, 1) * (right - left),
                    bottom - ms / max * (bottom - top));
                if (last.HasValue) drawing.DrawLine(pen, last.Value, position);
                drawing.DrawEllipse(brush, null, position, 2, 2);
                last = position;
            }
        }
    }
}
