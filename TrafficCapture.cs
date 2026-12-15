using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Session;

namespace Nexus;

internal sealed record PeerRate(string Endpoint, long Received, long Sent);
internal sealed record ProcessRate(int Pid, string Program, long Received, long Sent, PeerRate[] Peers);
internal sealed record TrafficSample(double Seconds, ProcessRate[] Processes, int EventsLost, string? Error = null);

internal static class TrafficCapture
{
    internal static string PipeName(string token) => "NexusDNS.Traffic." + token;

    internal static NamedPipeServerStream OpenServer(string token)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User ?? throw new UnauthorizedAccessException("Windows did not provide the current account.");
        var security = new PipeSecurity();
        security.SetOwner(user);
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new PipeAccessRule(user, PipeAccessRights.FullControl, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(PipeName(token), PipeDirection.In, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance, 16 * 1024, 0, security);
    }

    private static NamedPipeClientStream OpenClient(string token) =>
        new(".", PipeName(token), PipeDirection.Out, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle handle, out uint id);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle handle, out uint id);

    private static void CheckServer(NamedPipeClientStream pipe, int expected)
    {
        if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint actual))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        if (actual != expected) throw new UnauthorizedAccessException("The monitoring helper could not verify the Aven window.");
    }

    internal static void CheckClient(NamedPipeServerStream pipe, int expected)
    {
        if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out uint actual))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        if (actual != expected) throw new UnauthorizedAccessException("Nexus received a connection from an unexpected process.");
    }

    internal static void TestTransport()
    {
        var token = Guid.NewGuid().ToString("N");
        using var cancel = new CancellationTokenSource(3000);
        using var server = OpenServer(token);
        using var client = OpenClient(token);
        var waiting = server.WaitForConnectionAsync(cancel.Token);
        client.ConnectAsync(cancel.Token).GetAwaiter().GetResult();
        waiting.GetAwaiter().GetResult();
        CheckServer(client, Environment.ProcessId);
        CheckClient(server, Environment.ProcessId);
        try
        {
            CheckClient(server, int.MaxValue);
            throw new InvalidOperationException("The pipe accepted the wrong process ID.");
        }
        catch (UnauthorizedAccessException) { }
        using var reader = new StreamReader(server);
        var pendingRead = reader.ReadLineAsync(cancel.Token).AsTask();
        using var writer = new StreamWriter(client) { AutoFlush = true };
        writer.WriteLine("ready");
        if (pendingRead.WaitAsync(cancel.Token).GetAwaiter().GetResult() != "ready")
            throw new InvalidOperationException("The traffic helper pipe did not deliver the sample.");
    }

    internal static int Run(string token, string callerSid, int callerPid)
    {
        using var current = WindowsIdentity.GetCurrent();
        if (!Guid.TryParseExact(token, "N", out _) || callerPid < 1 || current.User?.Value != callerSid) return 2;
        using var pipe = OpenClient(token);
        try
        {
            pipe.Connect(9000);
            CheckServer(pipe, callerPid);
        }
        catch (Exception error) when (error is IOException or TimeoutException or UnauthorizedAccessException or Win32Exception)
        { return error.HResult; }
        try
        {
            using var output = new StreamWriter(pipe) { AutoFlush = true };
            try
            {
                Capture(token, output);
                return 0;
            }
            catch (Exception error) when (error is not IOException io || !IsClientDisconnect(io, pipe.IsConnected))
            {
                try { output.WriteLine(JsonSerializer.Serialize(new TrafficSample(0, [], 0, $"Windows network trace: {error.GetBaseException().Message} (0x{error.GetBaseException().HResult:X8})"))); }
                catch (Exception pipeError) when (pipeError is IOException or ObjectDisposedException) { }
                return 1;
            }
        }
        catch (IOException error) when (IsClientDisconnect(error, pipe.IsConnected))
        {
            // StreamWriter can throw again during disposal after capture has already stopped.
            return 0;
        }
    }

    internal static bool IsClientDisconnect(IOException error, bool connected) =>
        !connected || (error.HResult & 0xFFFF) is 109 or 232 or 233;

    private static void Capture(string token, StreamWriter output)
    {
        var counters = new TrafficBucket();
        using var trace = new TraceEventSession("NexusDNS-Traffic-" + token) { StopOnDispose = true, BufferSizeMB = 16 };
        // Source starts a session if needed. Enable the kernel provider before opening it.
        trace.EnableKernelProvider(KernelTraceEventParser.Keywords.NetworkTCPIP);
        using var source = trace.Source;
        var kernel = source.Kernel;
        kernel.TcpIpSend += item => counters.Track(item.ProcessID, item.size, false, item.saddr, item.daddr, item.sport, item.dport);
        kernel.TcpIpRecv += item => counters.Track(item.ProcessID, item.size, true, item.saddr, item.daddr, item.sport, item.dport);
        kernel.TcpIpSendIPV6 += item => counters.Track(item.ProcessID, item.size, false, item.saddr, item.daddr, item.sport, item.dport);
        kernel.TcpIpRecvIPV6 += item => counters.Track(item.ProcessID, item.size, true, item.saddr, item.daddr, item.sport, item.dport);
        kernel.UdpIpSend += item => counters.Track(item.ProcessID, item.size, false, item.saddr, item.daddr, item.sport, item.dport);
        kernel.UdpIpRecv += item => counters.Track(item.ProcessID, item.size, true, item.saddr, item.daddr, item.sport, item.dport);
        kernel.UdpIpSendIPV6 += item => counters.Track(item.ProcessID, item.size, false, item.saddr, item.daddr, item.sport, item.dport);
        kernel.UdpIpRecvIPV6 += item => counters.Track(item.ProcessID, item.size, true, item.saddr, item.daddr, item.sport, item.dport);
        output.WriteLine(JsonSerializer.Serialize(new TrafficSample(0, [], 0)));
        Task reader = Task.Factory.StartNew(() => source.Process(), CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);
        var interval = Stopwatch.StartNew();
        try
        {
            // A broken pipe ends the opt-in capture, including when the UI closes unexpectedly.
            while (!reader.Wait(TimeSpan.FromSeconds(1)))
            {
                double elapsed = interval.Elapsed.TotalSeconds;
                interval.Restart();
                output.WriteLine(JsonSerializer.Serialize(new TrafficSample(elapsed, counters.Take(), source.EventsLost)));
            }
            throw new IOException("Windows ended the network trace.");
        }
        catch (IOException) when (!output.BaseStream.CanWrite || output.BaseStream is PipeStream { IsConnected: false }) { }
        finally
        {
            source.StopProcessing();
        }
    }
}

internal sealed class TrafficBucket
{
    private sealed class Counter
    {
        public long Received;
        public long Sent;
        public void Add(long bytes, bool incoming) { if (incoming) Received += bytes; else Sent += bytes; }
    }

    private sealed class ProcessCounter
    {
        public Counter Total { get; } = new();
        public Dictionary<(IPAddress Address, int Port), Counter> Peers { get; } = new();
    }

    private readonly object gate = new();
    private Dictionary<int, ProcessCounter> processes = new();
    private HashSet<IPAddress> local = LocalAddresses();
    private int intervals;

    public void Track(int pid, int size, bool incoming, IPAddress source, IPAddress destination, int sourcePort, int destinationPort)
    {
        if (size <= 0 || IPAddress.IsLoopback(source) || IPAddress.IsLoopback(destination)) return;
        lock (gate)
        {
            if (!processes.TryGetValue(pid, out var process))
            {
                if (processes.Count >= 2048) return;
                processes.Add(pid, process = new ProcessCounter());
            }
            process.Total.Add(size, incoming);
            bool sourceLocal = local.Contains(source), destinationLocal = local.Contains(destination);
            bool remoteIsSource = sourceLocal != destinationLocal ? destinationLocal : incoming;
            var endpoint = remoteIsSource ? (source, sourcePort) : (destination, destinationPort);
            if (!process.Peers.TryGetValue(endpoint, out var peer))
            {
                if (process.Peers.Count >= 64) return;
                process.Peers.Add(endpoint, peer = new Counter());
            }
            peer.Add(size, incoming);
        }
    }

    public ProcessRate[] Take()
    {
        Dictionary<int, ProcessCounter> completed;
        bool refresh = ++intervals % 15 == 0;
        var addresses = refresh ? LocalAddresses() : null;
        lock (gate)
        {
            completed = processes;
            processes = new();
            if (addresses is not null) local = addresses;
        }
        return completed.Select(item => new ProcessRate(item.Key, ProgramName(item.Key),
            item.Value.Total.Received, item.Value.Total.Sent, item.Value.Peers
                .OrderByDescending(entry => entry.Value.Received + entry.Value.Sent).Take(12)
                .Select(entry => new PeerRate(new IPEndPoint(entry.Key.Address, entry.Key.Port).ToString(),
                    entry.Value.Received, entry.Value.Sent)).ToArray())).ToArray();
    }

    private static HashSet<IPAddress> LocalAddresses() => NetworkInterface.GetAllNetworkInterfaces()
        .SelectMany(item => item.GetIPProperties().UnicastAddresses).Select(item => item.Address).ToHashSet();

    private static string ProgramName(int pid)
    {
        if (pid <= 4) return "Windows / unattributed";
        try { using var process = Process.GetProcessById(pid); return process.ProcessName; }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        { return "Process " + pid; }
    }
}
