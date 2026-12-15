using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace Nexus;
internal sealed record AppOptions(bool Tray = true, bool Startup = false, bool Light = false, bool AutoDetect = true);
internal sealed record ProviderRow(Resolver Resolver, string Name, string Summary);

internal sealed partial class Dashboard : Window
{
    private readonly Session session = new();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(10) };
    private readonly StackPanel pageContent = new();
    private readonly ScrollViewer scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly ComboBox adapters = new() { DisplayMemberPath = "Label", MinWidth = 170 };
    private readonly Dictionary<string, Button> nav = new();
    private readonly TextBlock status;
    private readonly ProgressBar progress = new() { IsIndeterminate = true, Height = 3 };
    private readonly Button cancel;
    private readonly Forms.NotifyIcon tray = new() { Icon = System.Drawing.SystemIcons.Information, Text = "Aven DNS" };
    private readonly Forms.ToolStripMenuItem trayConnection = new() { Enabled = false };
    private readonly Forms.ToolStripMenuItem trayGaming = new("Gaming mode");
    private readonly Forms.ToolStripMenuItem trayPause = new("Pause monitoring");
    private readonly Forms.ToolStripMenuItem trayAuto = new("Automatic optimization");
    private readonly Forms.ToolStripMenuItem trayRestore = new("Restore Original Settings");
    private readonly string optionsPath = Path.Combine(Program.Data, "application.json");
    private AppOptions options;
    private string page = "Dashboard";
    private string? settingsLink, pendingOffer;
    private bool syncing, exiting;
    private Action? paint;

    internal Dashboard()
    {
        try { options = LocalStore.Read<AppOptions>(optionsPath) ?? new(); }
        catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException)
        {
            options = new();
            session.Log("App preferences could not be read. Default preferences loaded.");
        }
        session.AutoDetect = options.AutoDetect;
        Title = "Aven DNS";
        Icon = Brand("BrandMark.png");
        using var brandIcon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
        if (brandIcon is not null) tray.Icon = (System.Drawing.Icon)brandIcon.Clone();
        Width = 1260; Height = 820; MinWidth = 870; MinHeight = 575;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/Theme.xaml")
        });
        FontSize = 14;
        ApplyPalette();
        SetResourceReference(BackgroundProperty, "Base");
        SetResourceReference(ForegroundProperty, "Text");
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(200) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var sidebar = new DockPanel { LastChildFill = true };
        sidebar.SetResourceReference(BackgroundProperty, "Sidebar");
        var navigation = new StackPanel { Margin = new Thickness(18, 30, 12, 20) };
        var brand = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 5) };
        brand.Children.Add(new Image { Source = Brand("BrandMark.png"), Width = 35, Height = 35, Margin = new Thickness(0, 0, 8, 0) });
        var wordmark = new StackPanel();
        wordmark.Children.Add(Label("Aven DNS", 22, "Text", 0));
        wordmark.Children.Add(Label("Network & DNS", 11, "Muted", 0));
        brand.Children.Add(wordmark);
        navigation.Children.Add(brand);
        navigation.Children.Add(new Border { Height = 22 });
        foreach (string name in new[] { "Dashboard", "DNS Explorer", "Live Monitor", "Network Usage", "Gaming Mode", "Diagnostics", "Settings" })
        {
            Button button = ActionButton(name, () => Navigate(name));
            button.HorizontalContentAlignment = HorizontalAlignment.Left;
            button.MinHeight = 45;
            var navigationItem = new StackPanel { Orientation = Orientation.Horizontal };
            navigationItem.Children.Add(Symbol(name switch
            {
                "Dashboard" => "", "DNS Explorer" => "", "Live Monitor" => "",
                "Network Usage" => "",
                "Gaming Mode" => "", "Diagnostics" => "", _ => ""
            }, 16));
            navigationItem.Children.Add(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center });
            button.Content = navigationItem;
            AutomationProperties.SetName(button, name);
            nav.Add(name, button);
            navigation.Children.Add(button);
        }
        sidebar.Children.Add(navigation);
        grid.Children.Add(sidebar);
        var work = new DockPanel { Margin = new Thickness(28, 22, 23, 16) };
        Grid.SetColumn(work, 1);
        grid.Children.Add(work);
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        cancel = ActionButton("Cancel", session.Cancel);
        DockPanel.SetDock(cancel, Dock.Right);
        DockPanel.SetDock(adapters, Dock.Right);
        header.Children.Add(cancel);
        header.Children.Add(adapters);
        var headerTitle = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        headerTitle.Children.Add(Symbol("", 16));
        headerTitle.Children.Add(Label("Active adapter", 13, "Muted", 0));
        header.Children.Add(headerTitle);
        AutomationProperties.SetName(adapters, "Network adapter");
        adapters.ToolTip = "Select the adapter to inspect or configure";
        var toolbar = new Border { Child = header, CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 4, 6, 4),
            Margin = new Thickness(0, 0, 0, 12), BorderThickness = new Thickness(1) };
        header.Margin = new Thickness(0);
        toolbar.SetResourceReference(Border.BackgroundProperty, "Sidebar");
        toolbar.SetResourceReference(Border.BorderBrushProperty, "Border");
        DockPanel.SetDock(toolbar, Dock.Top);
        work.Children.Add(toolbar);
        DockPanel.SetDock(progress, Dock.Top);
        work.Children.Add(progress);
        status = Label("", 12, "Muted", 0);
        status.Margin = new Thickness(0, 10, 0, 0);
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        DockPanel.SetDock(status, Dock.Bottom);
        work.Children.Add(status);
        scroll.Content = pageContent;
        work.Children.Add(scroll);
        Content = grid;
        adapters.SelectionChanged += (_, _) =>
        {
            if (syncing || session.Busy || adapters.SelectedItem is not Link link) return;
            session.Refresh(session.Links, link.Id);
            Navigate(page);
            Update();
        };
        session.Changed += Update;
        session.Offer += resolver => pendingOffer = resolver.Id;
        timer.Tick += async (_, _) => await session.Tick();
        Loaded += async (_, _) => { await session.Tick(); if (!exiting) timer.Start(); };
        StateChanged += (_, _) => { if (WindowState == WindowState.Minimized && options.Tray) Hide(); };
        Closing += OnClosing;
        PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) session.Cancel(); };
        CreateTray();
        Navigate(page);
        Update();
    }

    private void ApplyPalette()
    {
        string[] names = ["Base", "Sidebar", "Surface", "Raised", "Accent", "Success", "Warning", "Error", "Text", "Muted", "Border", "OnAccent", "Hero", "SelectedNav", "AuroraCyan", "AuroraViolet"];
        string[] colors = options.Light
            ? ["#F2F6FB", "#E6EDF6", "#FFFFFF", "#DAE5F4", "#2058BB", "#09714B", "#8A5100", "#B42132", "#101827", "#435570", "#B3C4DC", "#FFFFFF", "#E0EDFF", "#D5E4FD", "#087EA2", "#7346AB"]
            : ["#090B19", "#0C1124", "#121931", "#1B2442", "#839AFF", "#36E3AA", "#F4B860", "#EF6464", "#F7F7FF", "#ADB9D9", "#323C66", "#FFFFFF", "#10254A", "#253674", "#20DAFF", "#AE61FF"];
        for (int i = 0; i < names.Length; i++)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(colors[i]));
            brush.Freeze();
            Resources[names[i]] = brush;
        }
        var hero = new LinearGradientBrush(((SolidColorBrush)Resources["Hero"]).Color,
            ((SolidColorBrush)Resources["Surface"]).Color, 18);
        hero.Freeze();
        Resources["Hero"] = hero;
        if (!options.Light)
        {
            var primary = new LinearGradientBrush(Color.FromRgb(14, 108, 167), Color.FromRgb(110, 42, 189), 12);
            primary.Freeze();
            Resources["PrimaryAction"] = primary;
            var selected = new LinearGradientBrush(Color.FromRgb(25, 72, 131), Color.FromRgb(69, 37, 116), 12);
            selected.Freeze();
            Resources["SelectedNav"] = selected;
        }
        else Resources["PrimaryAction"] = Resources["Accent"];
        var button = new Style(typeof(Button));
        button.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension("Raised")));
        button.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension("Text")));
        button.Setters.Add(new Setter(Control.BorderBrushProperty, new DynamicResourceExtension("Border")));
        button.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(13, 9, 13, 9)));
        button.Setters.Add(new Setter(Control.TemplateProperty, FindResource(SystemParameters.ClientAreaAnimation ? "AvenButton" : "AvenButtonStill")));
        Resources[typeof(Button)] = button;
        foreach (var type in new[] { typeof(TextBox), typeof(ListBox), typeof(CheckBox) })
        {
            var input = new Style(type);
            input.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension("Text")));
            input.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension("Surface")));
            input.Setters.Add(new Setter(Control.BorderBrushProperty, new DynamicResourceExtension("Border")));
            input.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(7, 4, 7, 4)));
            Resources[type] = input;
        }
    }

    private void Navigate(string target)
    {
        page = target;
        pageContent.Children.Clear();
        paint = null;
        renderTraffic = null;
        var title = Label(page switch
        {
            "Dashboard" => "Dashboard",
            "Live Monitor" => "Live monitor",
            "Network Usage" => "Network usage",
            "Gaming Mode" => "Gaming mode",
            _ => page
        }, 36, "Text", 6);
        title.FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI");
        var intro = page == "Dashboard" ? pageContent : Card("");
        if (page != "Dashboard")
        {
            var frame = (Border)intro.Parent;
            frame.SetResourceReference(Border.BackgroundProperty, "Hero");
            frame.SetResourceReference(Border.BorderBrushProperty, "Accent");
            frame.Padding = new Thickness(20, 14, 20, 14);
            title.FontSize = 30;
            AddAuroraArtwork(intro);
        }
        intro.Children.Add(title);
        intro.Children.Add(Label(page switch
        {
            "Dashboard" => "See your connection health and manage the DNS your PC uses.",
            "DNS Explorer" => "Compare providers and see what each one filters.",
            "Live Monitor" => "See how your DNS and local connection are performing.",
            "Network Usage" => "See what’s using your connection right now.",
            "Gaming Mode" => "Reduce background checks while you play.",
            "Diagnostics" => "Check where your connection is having trouble.",
            _ => "Manage monitoring, startup and appearance."
        }, 14, "Muted", page == "Dashboard" ? 21 : 0));
        foreach (var item in nav)
        {
            item.Value.SetResourceReference(Control.BackgroundProperty, item.Key == page ? "SelectedNav" : "Sidebar");
            item.Value.SetResourceReference(Control.BorderBrushProperty, item.Key == page ? "Accent" : "Sidebar");
        }
        settingsLink = session.Selected?.Key;
        switch (target)
        {
            case "Dashboard": Overview(); break;
            case "DNS Explorer": Explorer(); break;
            case "Live Monitor": MonitorPage(); break;
            case "Network Usage": NetworkUsage(); break;
            case "Gaming Mode": GamingPage(); break;
            case "Diagnostics": DiagnosticsPage(); break;
            case "Settings": SettingsPage(); break;
        }
        scroll.ScrollToTop();
        if (SystemParameters.ClientAreaAnimation)
        {
            var motion = new TranslateTransform();
            pageContent.RenderTransform = motion;
            motion.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(9, 0, TimeSpan.FromMilliseconds(230))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            });
            pageContent.BeginAnimation(OpacityProperty, new DoubleAnimation(.7, 1, TimeSpan.FromMilliseconds(220)));
        }
        paint?.Invoke();
    }

    private static TextBlock Symbol(string glyph, double size) => new()
    {
        Text = glyph, FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = size,
        Margin = new Thickness(0, 0, 11, 0), VerticalAlignment = VerticalAlignment.Center
    };

    private static ImageSource Brand(string name) =>
        new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/" + name));

    private static TextBlock Label(string value, double size = 14, string color = "Text", double bottom = 7)
    {
        var text = new TextBlock { Text = value, FontSize = size, TextWrapping = TextWrapping.Wrap,
            FontWeight = size >= 18 ? FontWeights.SemiBold : FontWeights.Normal, Margin = new Thickness(0, 0, 0, bottom) };
        text.SetResourceReference(TextBlock.ForegroundProperty, color);
        return text;
    }
    private static Button ActionButton(string title, Action action, bool primary = false)
    {
        var button = new Button { Content = title, MinHeight = 34, Margin = new Thickness(0, 0, 8, 8),
            HorizontalContentAlignment = HorizontalAlignment.Center };
        if (primary)
        {
            button.SetResourceReference(Control.BackgroundProperty, "PrimaryAction");
            button.SetResourceReference(Control.ForegroundProperty, "OnAccent");
        }
        button.Click += (_, _) => action();
        return button;
    }
    private Button AsyncButton(string title, Func<Task> action, bool primary = false) =>
        ActionButton(title, async () => await Guard(action), primary);
    private async Task Guard(Func<Task> action)
    {
        try { await action(); }
        catch (Exception e) { session.Log(e.Message); Update(); }
    }
    private StackPanel Card(string title, Panel? parent = null)
    {
        var stack = new StackPanel();
        var frame = new Border { Child = stack, Padding = new Thickness(17), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12), Margin = new Thickness(0, 0, 10, 13) };
        frame.SetResourceReference(Border.BackgroundProperty, "Surface");
        frame.SetResourceReference(Border.BorderBrushProperty, "Border");
        if (title.Length > 0)
        {
            var heading = Label(title, 18, "Text", 12);
            heading.FontWeight = FontWeights.SemiBold;
            stack.Children.Add(heading);
        }
        (parent ?? pageContent).Children.Add(frame);
        return stack;
    }
    private static void AddAuroraArtwork(StackPanel content)
    {
        var frame = (Border)content.Parent;
        frame.Child = null;
        var layer = new Grid { ClipToBounds = true };
        var waves = new Canvas { Width = 370, Height = 96, IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Opacity = .38 };
        for (int line = 0; line < 7; line++)
        {
            var trace = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M 0,74 C 90,100 110,4 202,20 S 301,115 370,18"),
                StrokeThickness = line == 0 ? 2 : 1
            };
            trace.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, line < 3 ? "AuroraCyan" : "AuroraViolet");
            Canvas.SetTop(trace, line * 3);
            waves.Children.Add(trace);
        }
        layer.Children.Add(waves);
        layer.Children.Add(content);
        frame.Child = layer;
    }

    private (StackPanel Main, StackPanel Side) SplitCards(double mainWeight = 1.6)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(mainWeight, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var main = new StackPanel();
        var side = new StackPanel();
        Grid.SetColumn(side, 1);
        grid.Children.Add(main);
        grid.Children.Add(side);
        pageContent.Children.Add(grid);
        return (main, side);
    }

    private TextBlock[] MetricTiles(params string[] names)
    {
        var grid = new System.Windows.Controls.Primitives.UniformGrid { Columns = names.Length };
        pageContent.Children.Add(grid);
        return names.Select(name =>
        {
            var tile = Card("", grid);
            tile.Children.Add(Label(name, 12, "Muted", 4));
            var value = Label("—", 22, "Text", 0);
            tile.Children.Add(value);
            return value;
        }).ToArray();
    }

    private static WrapPanel Row(Panel parent)
    {
        var row = new WrapPanel();
        parent.Children.Add(row);
        return row;
    }
    private static ComboBox Choice(string label, string[] choices, int selected = 0)
    {
        var combo = new ComboBox { ItemsSource = choices, SelectedIndex = selected, MinWidth = 140, Padding = new Thickness(7, 4, 7, 4),
            Margin = new Thickness(0, 0, 8, 8), HorizontalAlignment = HorizontalAlignment.Left, ToolTip = label };
        AutomationProperties.SetName(combo, label);
        return combo;
    }
    private bool HasJournal => session.Selected is { } link && File.Exists(Program.JournalPath(link.Id));
    private string Recovery()
    {
        if (!HasJournal) return "No saved DNS change for this adapter.";
        try
        {
            var journal = LocalStore.Read<Journal>(Program.JournalPath(session.Selected!.Id))!;
            journal.Validate(session.Selected.Id);
            return journal.Pending ? "Aven will try to repair the interrupted change the next time you approve a DNS operation." :
                (journal.Profile != session.Selected.Key ? "Saved on another connection for this same adapter. " : "") + $"Original DNS saved · IPv4 {Format(journal.Original.V4)} · IPv6 {Format(journal.Original.V6)}";
        }
        catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException or NullReferenceException)
        { return "The recovery journal could not be read."; }
        static string Format(string[]? items) => items is null ? "automatic" : string.Join(", ", items);
    }
    private async Task Restore()
    {
        if (HasJournal && !session.Busy && Confirm("Restore Original Settings", Recovery() + "\n\nRestore settings on " + session.Selected!.Name + "?"))
            await session.Apply(null);
    }
    private async Task Apply(Resolver resolver)
    {
        if (session.Selected is not { } link || session.Busy) return;
        if (Confirm("Apply DNS", $"Use {resolver.Name} on {link.Name}?\nFiltering: {resolver.Filter}\n\nWindows will request administrator approval. Aven saves previous DNS settings."))
            await session.Apply(resolver);
    }
    private bool Confirm(string title, string question) => MessageBox.Show(this, question, title,
        MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
    private void CreateTray()
    {
        tray.Visible = options.Tray;
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add(trayConnection);
        menu.Items.Add("Open Dashboard", null, (_, _) => { OpenWindow(); Navigate("Dashboard"); });
        menu.Items.Add(trayGaming);
        menu.Items.Add(trayAuto);
        menu.Items.Add(trayPause);
        menu.Items.Add(trayRestore);
        menu.Items.Add("Exit", null, (_, _) => Exit());
        tray.ContextMenuStrip = menu;
        tray.DoubleClick += (_, _) => OpenWindow();
        trayGaming.Click += (_, _) => ToggleGaming();
        trayPause.Click += (_, _) => TogglePause();
        trayRestore.Click += (_, _) => { OpenWindow(); _ = Guard(Restore); };
        trayAuto.Click += (_, _) => _ = Guard(() =>
        {
            var preferences = session.Profile.Preferences;
            session.Configure(preferences with { Mode = preferences.Mode == OperatingMode.Automatic ?
                OperatingMode.MonitorOnly : OperatingMode.Automatic });
            if (page == "Settings") Navigate(page);
            Update();
            return Task.CompletedTask;
        });
    }
    private void OpenWindow() { Show(); WindowState = WindowState.Normal; Activate(); }
    private void TogglePause() { session.Paused = !session.Paused; if (session.Paused) session.Cancel(); session.Log(session.Paused ? "Monitoring paused." : "Monitoring resumed."); Update(); }
    private void ToggleGaming() { session.ForceGaming = !session.ForceGaming; if (session.Gaming) { session.Cancel(); session.DelayForGaming(); } Update(); }

    private void Update()
    {
        if (exiting) return;
        var link = session.Selected;
        if (!session.Links.Select(item => (item.Id, item.Label)).SequenceEqual(adapters.Items.Cast<Link>().Select(item => (item.Id, item.Label))) ||
            (adapters.SelectedItem as Link)?.Id != link?.Id)
        {
            syncing = true;
            adapters.ItemsSource = session.Links;
            adapters.SelectedItem = session.Links.FirstOrDefault(item => item.Id == link?.Id);
            syncing = false;
        }
        adapters.IsEnabled = !session.Busy;
        status.Text = session.Status;
        cancel.IsEnabled = session.Busy && !session.Changing;
        cancel.Visibility = session.Busy && !session.Changing ? Visibility.Visible : Visibility.Collapsed;
        progress.Visibility = session.Busy ? Visibility.Visible : Visibility.Collapsed;
        trayConnection.Text = link?.Connected == true ? link.Provider?.Name ?? "Connected · System DNS" : "Disconnected";
        trayPause.Checked = session.Paused;
        trayGaming.Checked = session.Gaming;
        trayAuto.Checked = session.Profile.Preferences.Mode == OperatingMode.Automatic;
        trayAuto.Enabled = link is not null && !session.Busy;
        trayRestore.Enabled = HasJournal && !session.Busy;
        if (page == "Settings" && settingsLink != link?.Key) Navigate(page);
        else paint?.Invoke();
        if (!session.Busy && pendingOffer is { } id)
        {
            pendingOffer = null;
            if (!session.Paused && !session.Gaming && session.Recommended?.Id == id)
            {
                OpenWindow();
                _ = Guard(() => Apply(session.Recommended));
            }
        }
    }
    internal void PrepareSmoke()
    {
        session.Paused = true;
        tray.Visible = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = -32000;
        Top = -32000;
    }
    internal string SmokePages(string screenshot)
    {
        var report = new List<string>();
        foreach (string name in nav.Keys)
        {
            nav[name].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            UpdateLayout();
            if (page != name || pageContent.Children.Count < 2) throw new InvalidOperationException("Page did not render: " + name);
            if (name != "Dashboard")
                Capture(Path.Combine(Path.GetDirectoryName(screenshot)!, "aurora-" + name.Replace(" ", "-") + ".png"));
            report.Add($"Rendered {name} ({pageContent.Children.Count} top-level elements)");
        }
        Navigate("DNS Explorer");
        UpdateLayout();
        var filter = Descendants(pageContent).OfType<ComboBox>()
            .Single(item => AutomationProperties.GetName(item) == "Filtering policy");
        filter.ApplyTemplate();
        if (filter.Template.FindName("PART_Popup", filter) is null)
            throw new InvalidOperationException("Styled provider dropdown did not load.");
        filter.SelectedIndex = 4;
        var list = Descendants(pageContent).OfType<ListBox>().Single();
        var search = Descendants(pageContent).OfType<TextBox>().Single();
        if (list.Items.Count != 2) throw new InvalidOperationException("Iran filter did not show both providers.");
        search.Text = "Shecan";
        if (list.Items.Count != 1 || (list.Items[0] as ProviderRow)?.Resolver.Id != "shecan")
            throw new InvalidOperationException("Provider search failed.");
        search.Clear();
        list.SelectedIndex = 0;
        UpdateLayout();
        Capture(Path.Combine(Path.GetDirectoryName(screenshot)!, "v22-explorer.png"));
        report.Add("Provider dropdown, Iran filter, search and selection passed.");
        Navigate("Gaming Mode");
        var gaming = Descendants(pageContent).OfType<Button>().Single(item => (string?)item.Content == "Activate gaming mode");
        gaming.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (!session.ForceGaming) throw new InvalidOperationException("Gaming mode toggle failed.");
        gaming.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        report.Add("Gaming mode toggle passed.");
        Navigate("Network Usage");
        var ranked = Descendants(pageContent).OfType<DataGrid>().Single();
        var bucket = new TrafficBucket();
        var local = System.Net.IPAddress.Parse("192.0.2.10");
        var remote = System.Net.IPAddress.Parse("198.51.100.27");
        bucket.Track(0, 340, false, local, remote, 51000, 443);
        bucket.Track(0, 760, true, remote, local, 443, 51000);
        var counted = bucket.Take().Single();
        if (counted.Received != 760 || counted.Sent != 340 || counted.Peers.Single().Endpoint != "198.51.100.27:443")
            throw new InvalidOperationException("Traffic counters did not record and attribute sample bytes.");
        trafficHistory = new TrafficHistory();
        trafficHistory.Add(new TrafficSample(1, [counted, new ProcessRate(-1, "Mock app", 40, 20, [])], 0));
        renderTraffic?.Invoke();
        if (ranked.Items.Count != 2 || ranked.Items[0] is not AppUsage { Down: 760, Up: 340 })
            throw new InvalidOperationException("Network Usage did not rank apps by total rate.");
        ranked.SelectedIndex = 0;
        trafficHistory.Add(new TrafficSample(10, [new ProcessRate(-1, "Mock app", 12000, 0, [])], 0));
        renderTraffic?.Invoke();
        if (ranked.Items.Count != 2 || ranked.Items[0] is not AppUsage { App: "Mock app", Down: 1200 } ||
            ranked.SelectedItem is not AppUsage { App: "Windows / unattributed", Down: 0, Up: 0, SessionBytes: 1100 })
            throw new InvalidOperationException("Network Usage did not retain an idle app across new samples.");
        var trafficSearch = Descendants(pageContent).OfType<TextBox>()
            .Single(item => AutomationProperties.GetName(item) == "Search network apps");
        trafficSearch.Text = "Mock";
        if (ranked.Items.Count != 1) throw new InvalidOperationException("Network Usage search failed.");
        trafficSearch.Clear();
        trafficHistory = new TrafficHistory();
        renderTraffic?.Invoke();
        Capture(Path.Combine(Path.GetDirectoryName(screenshot)!, "v253-traffic.png"));
        report.Add("Network Usage counters, ranking, idle-app retention, selection and search passed.");
        Navigate("Dashboard");
        UpdateLayout();
        Capture(screenshot);
        return string.Join("\n", report);
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }

    private void Capture(string screenshot)
    {
        pageContent.BeginAnimation(OpacityProperty, null);
        pageContent.RenderTransform = Transform.Identity;
        if (Content is UIElement visual)
        {
            int width = Math.Max(1, (int)visual.RenderSize.Width);
            int height = Math.Max(1, (int)visual.RenderSize.Height);
            var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            var backdrop = new Border { Background = (Brush)FindResource("Base"), Child = new RectangleForPreview(visual),
                Width = width, Height = height };
            backdrop.Measure(new Size(width, height));
            backdrop.Arrange(new Rect(0, 0, width, height));
            bitmap.Render(backdrop);
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
            using var stream = File.Create(screenshot);
            encoder.Save(stream);
        }
    }
    private sealed class RectangleForPreview(UIElement visual) : FrameworkElement
    {
        protected override void OnRender(DrawingContext context) =>
            context.DrawRectangle(new VisualBrush(visual), null, new Rect(RenderSize));
    }

    internal void Exit() => Close();
    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (exiting) return;
        if (session.Changing)
        {
            e.Cancel = true;
            session.Log("Wait for Windows to finish the DNS transaction.");
            Update();
            return;
        }
        exiting = true;
        timer.Stop();
        StopTraffic();
        session.Stop();
        tray.Visible = false;
        tray.ContextMenuStrip?.Dispose();
        tray.Dispose();
        Application.Current.Shutdown();
    }

    private Point[] Recent(TimeSpan span) => session.Profile.Points.Where(p => p.At >= DateTimeOffset.UtcNow - span).ToArray();
    private static string Ms(double? value) => value is null ? "—" : $"{value:F1} ms";
    private static string DnsRate(IEnumerable<Point> points)
    {
        var attempts = points.Where(p => p.DnsStatus.HasValue).ToArray();
        return attempts.Length == 0 ? "—" : $"{(double)attempts.Count(p => p.DnsStatus == QueryStatus.Success) / attempts.Length:P0} ({attempts.Length})";
    }
}
