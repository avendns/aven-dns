# Aven DNS Network Usage

Open Network Usage and choose Start monitoring. Windows administrator approval allows a temporary ETW helper to measure IPv4 and IPv6 TCP and UDP usage. The helper sends only live per-process counts and reported remote addresses to Aven through a private local pipe. Stop monitoring ends the capture. Closing Aven ends it as well. Capture does not save packet contents, browsing history, connection snapshots or logs to disk.

The table keeps apps observed since Start monitoring and ranks by the last 10 seconds of upload plus download by default. Search and sort by upload, download, or session data. Stopping capture keeps the last reading and session totals until you start again. Identically named processes are grouped. A single browser often shares connections between tabs, so the view shows browser totals and the reported remote IP addresses and ports. It cannot attribute bytes to every website or close individual browser tabs. Use End task in an app row to end its processes after confirmation. Unsaved work may be lost. You can also select an app and close one visible window normally. Protected Windows processes and the Aven process cannot be ended from this tab.

Totals count TCP and UDP transfer sizes reported by Windows. Loopback is excluded. VPNs or proxies can obscure the original destination or show both original and forwarded traffic. Windows can drop trace events, so the display is an estimate. The selected app shows its busiest recorded remote addresses by session data.

The implementation uses the MIT-licensed Microsoft.Diagnostics.Tracing.TraceEvent 3.1.30 and its Microsoft runtime dependencies, pinned in the per-project NuGet lockfiles. The application does not contact a package feed at runtime.

[TraceEvent source and license](https://github.com/microsoft/perfview/tree/v3.1.30)
