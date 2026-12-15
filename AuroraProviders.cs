using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace Nexus.Aurora;

public partial class Shell
{
    private ProviderLibrary library = ProviderLibrary.Empty;
    private bool libraryWritable = true;

    private void LoadProviders()
    {
        try { library = ProviderLibrary.Read(ProviderLibrary.FilePath); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            libraryWritable = false;
            LibraryStatus.Text = $"Could not load the custom provider library. The file was preserved. {error.Message}";
        }
    }

    private bool SaveLibrary(ProviderLibrary updated)
    {
        if (!libraryWritable) return false;
        try
        {
            LocalStore.Write(ProviderLibrary.FilePath, updated);
            library = updated;
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { LibraryStatus.Text = $"Could not save your provider changes: {error.Message}"; return false; }
    }

    private void UpdateProviderActions(ProviderRow? row)
    {
        if (AddProviderButton is null) return;
        AddProviderButton.IsEnabled = connected && libraryWritable && library.Providers.Length < 250;
        FavoriteProviderButton.IsEnabled = connected && libraryWritable && row is not null;
        FavoriteProviderButton.Content = row is not null && library.Favorites.Contains(row.Resolver.Id)
            ? "Remove from favorites" : "Add to favorites";
        CustomProviderActions.Visibility = row?.Custom is null ? Visibility.Collapsed : Visibility.Visible;
        EditProviderButton.IsEnabled = connected && libraryWritable && row?.Custom is not null;
        DeleteProviderButton.IsEnabled = connected && libraryWritable && row?.Custom is not null;
    }

    private void ToggleFavorite(object sender, RoutedEventArgs e)
    {
        if (!connected || ProviderResults.SelectedItem is not ProviderRow row) return;
        var favorites = library.Favorites.Contains(row.Resolver.Id)
            ? library.Favorites.Where(id => id != row.Resolver.Id).ToArray() : [.. library.Favorites, row.Resolver.Id];
        if (!SaveLibrary(library with { Favorites = favorites })) return;
        LibraryStatus.Text = "Favorites saved.";
        FilterProviders(this, new RoutedEventArgs());
    }

    private void AddProvider(object sender, RoutedEventArgs e) => EditProviderDialog(null);
    private void EditProvider(object sender, RoutedEventArgs e)
    {
        if (ProviderResults.SelectedItem is ProviderRow { Custom: { } saved }) EditProviderDialog(saved);
    }

    private void DeleteProvider(object sender, RoutedEventArgs e)
    {
        if (!connected || ProviderResults.SelectedItem is not ProviderRow { Custom: { } saved }) return;
        if (session.Selected?.Dns.Any(ip => saved.IPv4.Concat(saved.IPv6).Contains(ip.ToString())) == true)
        { LibraryStatus.Text = "This provider is active on the selected connection. Choose a different DNS before removing it."; return; }
        if (!ConfirmAurora("Remove custom provider", $"Remove {saved.Name} from this library? Historical tests will be retained.")) return;
        if (!SaveLibrary(library with { Providers = library.Providers.Where(p => p.Id != saved.Id).ToArray(),
            Favorites = library.Favorites.Where(id => id != saved.Id).ToArray() })) return;
        LibraryStatus.Text = "Custom provider removed.";
        FilterProviders(this, new RoutedEventArgs());
    }

    internal void EditProviderDialogForCapture(string path) => EditProviderDialog(null, path);

    private void EditProviderDialog(SavedProvider? existing, string? capture = null)
    {
        if ((!connected && capture is null) || !libraryWritable || session.Busy ||
            (existing is null && library.Providers.Length >= 250)) return;
        string id = existing?.Id ?? "custom-" + Guid.NewGuid().ToString("N");
        var dialog = new Window
        {
            Owner = this, Title = existing is null ? "Add Custom DNS" : "Edit Custom DNS",
            Width = 530, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
            Background = new SolidColorBrush(Color.FromRgb(20, 29, 53)), Foreground = Brushes.White
        };
        dialog.Resources.MergedDictionaries.Add(Resources);
        var body = new StackPanel { Margin = new Thickness(22) };
        dialog.Content = body;
        body.Children.Add(new TextBlock { Text = dialog.Title, FontSize = 25, FontWeight = FontWeights.SemiBold });
        body.Children.Add(new TextBlock { Text = "Add DNS servers to your library. Windows DNS stays as it is when you save.",
            TextWrapping = TextWrapping.Wrap, Foreground = Brushes.LightSteelBlue, Margin = new Thickness(0,6,0,9) });
        TextBox Field(string title, string? value, int max = 80)
        {
            body.Children.Add(new TextBlock { Text = title, Margin = new Thickness(0,6,0,2) });
            var box = new TextBox { Text = value ?? "", MaxLength = max, Height = 30 };
            System.Windows.Automation.AutomationProperties.SetName(box, title);
            body.Children.Add(box);
            return box;
        }
        var name = Field("Provider name", existing?.Name);
        var primary = Field("Primary IPv4 address", existing?.IPv4.ElementAtOrDefault(0));
        var secondary = Field("Secondary IPv4 address (optional)", existing?.IPv4.ElementAtOrDefault(1));
        var ipv6 = Field("IPv6 addresses, separated by commas (optional)", existing is null ? "" : string.Join(", ", existing.IPv6), 120);
        var description = Field("Description (optional)", existing?.Description, 480);
        var icon = new ComboBox { ItemsSource = new[] { "Network", "Globe", "Bolt" }, Margin = new Thickness(0,8,0,0) };
        icon.SelectedItem = existing?.Icon ?? "Network";
        System.Windows.Automation.AutomationProperties.SetName(icon, "Provider icon");
        body.Children.Add(icon);
        BitmapSource? imported = null;
        var import = new Button { Content = "Import PNG or JPEG icon", Height = 34, Margin = new Thickness(0,8,0,0) };
        body.Children.Add(import);
        import.Click += (_, _) =>
        {
            var picker = new Microsoft.Win32.OpenFileDialog { Filter = "Images (*.png;*.jpg;*.jpeg)|*.png;*.jpg;*.jpeg" };
            if (picker.ShowDialog(dialog) != true) return;
            try
            {
                imported = DecodeProviderImage(picker.FileName);
                import.Content = "Image selected";
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or FormatException or InvalidDataException)
            { import.Content = "Invalid image · use PNG/JPEG up to 2 MB"; }
        };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,9,0,9), Foreground = Brushes.LightSteelBlue };
        body.Children.Add(status);
        var buttons = new UniformGrid { Columns = 3 };
        var test = new Button { Content = "Test DNS", Height = 42, Margin = new Thickness(3), IsEnabled = connected };
        var save = new Button { Content = "Save Provider", Height = 42, Margin = new Thickness(3), IsEnabled = connected };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Height = 42, Margin = new Thickness(3) };
        buttons.Children.Add(test); buttons.Children.Add(save); buttons.Children.Add(cancel); body.Children.Add(buttons);
        SavedProvider Draft()
        {
            if (string.IsNullOrWhiteSpace(primary.Text)) throw new InvalidDataException("Enter a primary IPv4 address.");
            return ProviderLibrary.Validate(id, name.Text, [primary.Text, secondary.Text],
                ipv6.Text.Split(',', StringSplitOptions.TrimEntries), description.Text, icon.SelectedItem as string, library.Providers);
        }
        save.Click += (_, _) =>
        {
            try
            {
                var item = Draft();
                if (imported is not null) StoreProviderImage(id, imported);
                if (!SaveLibrary(library with { Providers = [.. library.Providers.Where(p => p.Id != id), item] }))
                { status.Text = LibraryStatus.Text; return; }
                dialog.DialogResult = true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { status.Text = error.Message; }
        };
        test.Click += async (_, _) =>
        {
            try
            {
                var draft = Draft();
                if (session.Selected is not { Connected: true, V4: { } source }) { status.Text = "Select a connected adapter first."; return; }
                test.IsEnabled = save.IsEnabled = false;
                var probe = new UdpDnsProbe(TimeSpan.FromSeconds(2));
                var checks = await System.Threading.Tasks.Task.WhenAll(draft.Resolver().V4.Select(ip =>
                    probe.Query(ip, source, "example.com", false, System.Threading.CancellationToken.None)));
                status.Text = $"{checks.Count(result => result.Status == QueryStatus.Success)} of {checks.Length} addresses answered. Save and run a full benchmark to keep results.";
            }
            catch (Exception error) when (error is InvalidDataException or IOException or InvalidOperationException or System.Net.Sockets.SocketException)
            { status.Text = error.Message; }
            finally { test.IsEnabled = save.IsEnabled = true; }
        };
        dialog.Loaded += (_, _) =>
        {
            name.Focus();
            WireButton(test); WireButton(save); WireButton(cancel);
            if (SystemParameters.ClientAreaAnimation) { body.Opacity = .55; Move(body, OpacityProperty, 1, 180); }
            if (capture is not null) dialog.Dispatcher.BeginInvoke(new Action(() =>
            {
                SaveVisual(body, capture);
                dialog.Close();
            }), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        };
        if (dialog.ShowDialog() == true)
        {
            LibraryStatus.Text = "Custom provider saved. DNS settings were not changed.";
            ProviderFilter.SelectedIndex = 2;
            FilterProviders(this, new RoutedEventArgs());
            ProviderResults.SelectedItem = ProviderResults.Items.OfType<ProviderRow>().FirstOrDefault(row => row.Resolver.Id == id);
        }
    }

    private static string ProviderImagePath(string id) =>
        Path.Combine(Program.Data, "provider-icons", id + ".png");

    private static ImageSource? ReadProviderImage(string id)
    {
        try { return File.Exists(ProviderImagePath(id)) ? DecodeProviderImage(ProviderImagePath(id)) : null; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or FormatException or InvalidDataException)
        { return null; }
    }

    private static BitmapSource DecodeProviderImage(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length is < 4 or > 2_097_152) throw new InvalidDataException("Provider images must be at most 2 MB.");
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
        if (decoder is not (PngBitmapDecoder or JpegBitmapDecoder) || decoder.Frames.Count != 1)
            throw new InvalidDataException("Choose a PNG or JPEG image.");
        var frame = decoder.Frames[0];
        if (frame.PixelWidth is < 1 or > 1024 || frame.PixelHeight is < 1 or > 1024)
            throw new InvalidDataException("Choose an image up to 1024 by 1024 pixels.");
        double scale = Math.Min(1, 96d / Math.Max(frame.PixelWidth, frame.PixelHeight));
        var resized = new TransformedBitmap(frame, new ScaleTransform(scale, scale));
        var copy = new WriteableBitmap(resized);
        copy.Freeze();
        return copy;
    }

    private static void StoreProviderImage(string id, BitmapSource picture)
    {
        string path = ProviderImagePath(id);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(picture));
            using (var stream = File.Create(temporary)) encoder.Save(stream);
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    private static void SaveVisual(FrameworkElement element, string path)
    {
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(element.ActualWidth), (int)Math.Ceiling(element.ActualHeight),
            96, 96, PixelFormats.Pbgra32);
        bitmap.Render(element);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }
}
