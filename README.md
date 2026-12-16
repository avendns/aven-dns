# Aven

[![Windows build](https://github.com/avendns/aven-dns/actions/workflows/windows.yml/badge.svg)](https://github.com/avendns/aven-dns/actions/workflows/windows.yml)

Aven for Windows includes DNS management, network monitoring and a gaming space for discovery, launching and 3D practice.

[Website](https://avenofficial.github.io/) · [Downloads](https://avenofficial.github.io/download/) · [Privacy](https://avenofficial.github.io/privacy/) · [Network usage](Network-Usage.md)

## Public source edition

Version 3.0.0-beta.1. This edition uses an original globe icon for built-in providers. Custom provider images remain supported. The previously published installer uses different provider artwork. CI artifacts are unsigned test builds and do not replace the website download.

## Using Aven

Choose Aven DNS or Aven Gaming on startup. Menu switches spaces. Scroll near the end of Steam or Roblox results to request more listings. A batch that is already loading can finish after scrolling stops. Epic discovery uses local picks. Game pricing on Steam is in USD and store availability can change. Game Finder sends searches to the selected service. Installed game detection reads local Steam and Epic manifests. Local history, favorites and preferences stay on the PC.

- Compare response times and reliability in DNS Explorer. Review filtering policies before choosing a resolver.
- Optimize tests IPv4 pairs and can change the selected adapter after Windows administrator approval. Restore Original DNS returns to the saved settings. Restore before uninstalling via Windows Settings → Apps → Installed apps.
- Live Monitor and Diagnostics send connection probes. Network Usage uses an optional elevated Windows traffic capture. Ending an app can discard unsaved work.
- Speed Test contacts external servers and consumes bandwidth until stopped. Avoid it on metered networks. Profile history and preferences are stored locally.

## Build and test

Use Windows x64, PowerShell 7, the .NET SDK specified in global.json with Windows Desktop runtime 10.0.16, and Inno Setup 6. Run from a fresh checkout with an empty output directory.

```powershell
dotnet restore Nexus.Tests.csproj --locked-mode
dotnet run --project Nexus.Tests.csproj -c Release --no-restore
$runtime = Split-Path (Get-Command dotnet.exe).Source
./Build-Portable.ps1 -RuntimeRoot $runtime -Destination out/app
$out = (Resolve-Path out).Path
Start-Process out/app/Aven.Dns.exe -ArgumentList @('--verify-presentation', ('"' + $out + '\test.txt"')) -Wait
Get-Content out/test.txt
& "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe" "/DPayload=$out\app" "/O$out" NexusSetup.iss
```

The regression suite uses local fixtures and mock network operations. Presentation verification runs separately from the connected app. No signing credentials are required.

## License

Aven source and original project artwork are provided under [MIT](LICENSE). See [dependency notices](THIRD-PARTY-MIT.txt) and the bundled runtime notices for third-party terms. Provider names identify their respective services.
