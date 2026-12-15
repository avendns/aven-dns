using System;
using System.Diagnostics;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace Nexus.Aurora;

public partial class Shell
{
    private CancellationTokenSource? speedCancellation;
    private static readonly Uri[] SpeedEndpoints =
        [new("https://speed.cloudflare.com/"), new("https://h3.speed.cloudflare.com/")];

    private static readonly Uri[] IranSpeedEndpoints =
        [new("https://speedme.ir/backend/"), new("https://fastme.ir/backend/"), new("https://st.bardia.tech/backend/")];
    private static readonly Uri[] GermanySpeedEndpoints =
        [new("https://fra.speedtest.clouvider.net/backend/"), new("https://de4.backend.librespeed.org/"),
         new("https://speedtest.lumischvps.cloud/backend/")];

    private static bool IsCloudflareSpeedEndpoint(Uri endpoint) => Array.IndexOf(SpeedEndpoints, endpoint) >= 0;

    private static async Task<Uri?> FindSpeedEndpoint(Uri[] candidates, CancellationToken token)
    {
        if (!File.Exists(Path.Combine(Environment.SystemDirectory, "curl.exe")))
            throw new HttpRequestException("Windows curl is unavailable on this PC.");
        var probes = Array.ConvertAll(candidates, endpoint => ProbeSpeedEndpoint(endpoint, token));
        (Uri? Endpoint, double Seconds) best = (null, double.PositiveInfinity);
        foreach (var result in await Task.WhenAll(probes))
        {
            if (result.Seconds < best.Seconds) best = result;
        }
        token.ThrowIfCancellationRequested();
        return best.Endpoint;
    }

    private static async Task<(Uri Endpoint, double Seconds)> ProbeSpeedEndpoint(Uri endpoint, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        bool cloudflare = IsCloudflareSpeedEndpoint(endpoint);
        timeout.CancelAfter(TimeSpan.FromSeconds(cloudflare ? 7 : 15));
        try
        {
            var sample = await MeasureTransfer(endpoint, cloudflare ? 64 : 1_048_576, null, timeout.Token);
            if (!cloudflare)
                await MeasureTransfer(endpoint, 0, new byte[64], timeout.Token);
            return (endpoint, sample.Seconds);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
        catch (Exception error) when (error is HttpRequestException or IOException or Win32Exception) { }
        return (endpoint, double.PositiveInfinity);
    }

    private static async Task<(string? Country, string? DataCenter)> ReadSpeedLocation(Uri endpoint, CancellationToken token)
    {
        try
        {
            string trace = await RunSpeedCurl(new Uri(endpoint, "cdn-cgi/trace"),
                ["--max-time", "5", "--max-filesize", "4096"], null, token);
            string? country = null;
            string? dataCenter = null;
            foreach (string field in trace.Split('\n'))
            {
                string line = field.Trim();
                if (line.Length == 6 && line.StartsWith("loc=", StringComparison.Ordinal) &&
                    char.IsAsciiLetterUpper(line[4]) && char.IsAsciiLetterUpper(line[5]))
                    country = line[4..];
                if (line.Length == 8 && line.StartsWith("colo=", StringComparison.Ordinal) &&
                    char.IsAsciiLetterUpper(line[5]) && char.IsAsciiLetterUpper(line[6]) && char.IsAsciiLetterUpper(line[7]))
                    dataCenter = line[5..];
            }
            return (country, dataCenter);
        }
        catch (Exception error) when (error is HttpRequestException or IOException or Win32Exception)
        {
            return (null, null);
        }
    }


    private async Task<Uri> SelectSpeedEndpoint(CancellationToken token)
    {
        string? countryCode = null;
        Uri? lookupEndpoint = null;
        string? lookupDataCenter = null;

        SpeedServer.Text = "Detecting country from your public IP…";
        foreach (var candidate in SpeedEndpoints)
        {
            var location = await ReadSpeedLocation(candidate, token);
            if (location.Country is null) continue;
            (countryCode, lookupDataCenter) = location;
            lookupEndpoint = candidate;
            break;
        }


        var regionalServers = countryCode switch
        {
            "IR" => IranSpeedEndpoints,
            "DE" => GermanySpeedEndpoints,
            _ => null
        };
        string detected = countryCode is null ? "IP country unavailable" : $"IP country: {SpeedCountryName(countryCode)}";
        if (regionalServers is not null)
        {
            SpeedServer.Text = $"{detected} · Checking regional servers…";
            var regional = await FindSpeedEndpoint(regionalServers, token);
            if (regional is not null)
            {
                SpeedServer.Text = $"{detected} · LibreSpeed · {regional.Host}";
                return regional;
            }
        }


        SpeedServer.Text = $"{detected} · Checking Cloudflare servers…";
        var endpoint = await FindSpeedEndpoint(SpeedEndpoints, token)
            ?? throw new HttpRequestException("No test server completed the HTTPS check.");
        if (endpoint != lookupEndpoint)
        {
            var location = await ReadSpeedLocation(endpoint, token);
            countryCode = location.Country ?? countryCode;
            lookupDataCenter = location.DataCenter;
        }

        detected = countryCode is null ? "IP country unavailable" : $"IP country: {SpeedCountryName(countryCode)}";
        string server = lookupDataCenter is null ? endpoint.Host : $"{endpoint.Host} ({lookupDataCenter})";
        string fallback = regionalServers is null ? "Cloudflare" : "Cloudflare fallback";
        SpeedServer.Text = $"{detected} · {fallback} · {server}";
        return endpoint;
    }

    private static string SpeedCountryName(string code)
    {
        try { return new RegionInfo(code).EnglishName; }
        catch (ArgumentException) { return code; }
    }


    private async void StartSpeed(object sender, RoutedEventArgs e)
    {
        if (!connected || speedCancellation is not null) return;
        using var cancel = new CancellationTokenSource();
        speedCancellation = cancel;
        StartSpeedButton.IsEnabled = false;
        StopSpeedButton.IsEnabled = true;
        SpeedDownload.Text = SpeedUpload.Text = SpeedLatency.Text = "—";
        SpeedProgress.Value = 0;
        SpeedProgress.Visibility = Visibility.Visible;
        try
        {
            SpeedStatus.Text = "Connecting…";
            var endpoint = await SelectSpeedEndpoint(cancel.Token);
            SpeedStatus.Text = "Measuring HTTPS response…";
            var timings = new double[3];
            for (int i = 0; i < timings.Length; i++) timings[i] = (await MeasureTransfer(endpoint, 0, null, cancel.Token)).Seconds * 1000;
            Array.Sort(timings);
            SpeedLatency.Text = timings[1].ToString("F0");
            while (!cancel.IsCancellationRequested)
            {
                await SampleSpeed(endpoint, false, cancel.Token);
                await SampleSpeed(endpoint, true, cancel.Token);
            }
            cancel.Token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            SpeedStatus.Text = "Test stopped. Latest measurements are shown.";
        }
        catch (Exception error) when (error is HttpRequestException or IOException or Win32Exception)
        { SpeedStatus.Text = "Could not finish the test. Check your connection and try again. " + error.Message; }
        finally
        {
            speedCancellation = null;
            SpeedProgress.Visibility = Visibility.Collapsed;
            StartSpeedButton.IsEnabled = connected;
            StopSpeedButton.IsEnabled = false;
        }
    }

    private void StopSpeed(object sender, RoutedEventArgs e)
    {
        StopSpeedButton.IsEnabled = false;
        speedCancellation?.Cancel();
    }

    private async Task SampleSpeed(Uri endpoint, bool uploading, CancellationToken token)
    {
        const double targetSeconds = 10;
        int sampleUnit = IsCloudflareSpeedEndpoint(endpoint) ? 1_000_000 : 1_048_576;
        int maxPayloadBytes = 32 * sampleUnit;
        var reading = uploading ? SpeedUpload : SpeedDownload;
        var direction = uploading ? "upload" : "download";
        int progressOffset = uploading ? 50 : 0;
        SpeedStatus.Text = $"Measuring {direction}…";
        SpeedProgress.Value = progressOffset;
        long bytes = 0;
        double seconds = 0;
        double transferSeconds = 0;
        int samples = 0;
        int sampleSize = sampleUnit;
        bool useLargerSamples = true;
        while ((seconds < targetSeconds || samples < 3) && bytes < maxPayloadBytes)
        {
            int count = (int)Math.Min(sampleSize, maxPayloadBytes - bytes);
            (long Bytes, double Seconds, double TransferSeconds) sample;
            try
            {
                sample = await MeasureTransfer(endpoint, count, uploading ? new byte[count] : null, token);
            }
            catch (HttpRequestException) when (count > sampleUnit)
            {
                // Some connections reject larger requests. Continue sampling with the known size.
                useLargerSamples = false;
                sampleSize = sampleUnit;
                continue;
            }

            bytes += sample.Bytes;
            seconds += sample.Seconds;
            transferSeconds += sample.TransferSeconds;
            samples++;
            reading.Text = Mbps(bytes, transferSeconds).ToString("F1");
            var fraction = Math.Min(1, Math.Max(Math.Min(seconds / targetSeconds, samples / 3d),
                bytes / (double)maxPayloadBytes));
            SpeedProgress.Value = progressOffset + 50 * fraction;
            SpeedStatus.Text = $"Measuring {direction}… {samples} {(samples == 1 ? "sample" : "samples")}";
            if (useLargerSamples && sample.TransferSeconds < 1)
                sampleSize = 4 * sampleUnit;
        }
        SpeedProgress.Value = progressOffset + 50;
    }


    private static double Mbps(long bytes, double seconds) => bytes * 8d / seconds / 1_000_000;

    private static async Task<(long Bytes, double Seconds, double TransferSeconds)> MeasureTransfer(
        Uri endpoint, int count, byte[]? upload, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        bool cloudflare = IsCloudflareSpeedEndpoint(endpoint);
        string nonce = Guid.NewGuid().ToString("N");
        string path = cloudflare
            ? upload is null ? $"__down?bytes={count}&nonce={nonce}" : "__up"
            : upload is not null || count == 0 ? $"empty.php?r={nonce}" : $"garbage.php?ckSize={count / 1_048_576}&r={nonce}";
        var target = new Uri(endpoint, path);
        string result = await RunSpeedCurl(target, ["--max-time", "25", "--output", "NUL", "--write-out",
            "%{http_code}|%{size_download}|%{size_upload}|%{time_total}|%{time_pretransfer}|%{time_starttransfer}|%{time_posttransfer}"], upload, token);
        var fields = result.Split('|');

        if (fields.Length != 7 ||
            !int.TryParse(fields[0], out int status) || status < 200 || status >= 300 ||
            !long.TryParse(fields[upload is null ? 1 : 2], out long bytes) || bytes != (upload?.Length ?? count) ||
            (!TryCurlTime(fields[3], out double seconds) || seconds <= 0))
            throw new HttpRequestException("The selected server did not return a complete test measurement.");

        // Keep end-to-end time for HTTPS response and phase progress. Use the payload
        // window for Mbps. Old curl versions can leave the upload end time blank.
        double payloadSeconds = seconds;
        if (bytes > 0 && TryCurlTime(fields[4], out double ready) && ready < seconds)
        {
            payloadSeconds = seconds - ready;
            double measured = 0;
            if (upload is null && TryCurlTime(fields[5], out double firstByte) && firstByte >= ready)
                measured = seconds - firstByte;
            if (upload is not null && TryCurlTime(fields[6], out double sent) && sent <= seconds)
                measured = sent - ready;

            // Very short transfers may be served or queued entirely in buffers.
            if (measured >= 0.05) payloadSeconds = measured;
            if (payloadSeconds < 0.05) payloadSeconds = seconds;
        }
        return (bytes, seconds, payloadSeconds);
    }

    private static bool TryCurlTime(string value, out double seconds) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out seconds) &&
        double.IsFinite(seconds) && seconds >= 0;

    private static async Task<string> RunSpeedCurl(Uri target, string[] transferOptions, byte[]? upload,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "curl.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = upload is not null
        };
        string[] options = ["-q", "--fail", "--silent", "--show-error", "--connect-timeout", "6"];
        foreach (string option in options) start.ArgumentList.Add(option);
        foreach (string option in transferOptions) start.ArgumentList.Add(option);
        if (upload is not null)
        {
            start.ArgumentList.Add("--data-binary");
            start.ArgumentList.Add("@-");
        }
        start.ArgumentList.Add(target.AbsoluteUri);

        using var process = Process.Start(start) ?? throw new IOException("Windows curl could not start.");
        using var stop = token.Register(() =>
        {
            try { process.Kill(); }
            catch (InvalidOperationException) { }
            catch (Win32Exception) { }
        });
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        if (upload is not null)
        {
            try { await process.StandardInput.BaseStream.WriteAsync(upload.AsMemory(), token); }
            catch (IOException) { /* Curl may close the pipe when the connection fails. */ }
            finally { process.StandardInput.Close(); }
        }
        await process.WaitForExitAsync(token);
        token.ThrowIfCancellationRequested();
        string result = await output;
        await errors;
        if (process.ExitCode != 0)
            throw new HttpRequestException($"Windows curl could not complete the HTTPS transfer (code {process.ExitCode}).");

        return result;
    }
}
