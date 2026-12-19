# Aven

[![Windows build](https://github.com/avendns/aven-dns/actions/workflows/windows.yml/badge.svg)](https://github.com/avendns/aven-dns/actions/workflows/windows.yml)

Compare DNS providers, check connection quality and see which Windows apps use bandwidth. The 3.0 beta adds game discovery, a launcher and an aim trainer.

[Download Aven](https://avenofficial.github.io/download/) · [Release history](https://avenofficial.github.io/changelog/) · [Get help](https://avenofficial.github.io/support/) · [Discuss Aven](https://github.com/avendns/aven-dns/discussions)

![Aven 3.0 beta showing the blue DNS and red Gaming spaces](https://avenofficial.github.io/assets/images/spaces.png)

## Choose a Windows release

| Version | What you get | Source | Download |
| --- | --- | --- | --- |
| 2.7.3 stable | DNS, network diagnostics and speed testing | [2.7.3 tag](https://github.com/avendns/aven-dns/tree/v2.7.3) | [Stable release](https://github.com/avendns/aven-dns/releases/tag/v2.7.3) |
| 3.0 Beta 1 | DNS and Gaming in one app | [Beta 1 tag](https://github.com/avendns/aven-dns/tree/v3.0.0-beta.1) | [Beta release](https://github.com/avendns/aven-dns/releases/tag/v3.0.0-beta.1) |

The default branch follows the 2.7.3 Windows code. To build the version shown on the website, start from the Beta 1 tag. The separate Mac preview is available on the [download page](https://avenofficial.github.io/download/).

**Windows installers are unsigned.** Windows may block installation. Both downloads use the filename `Aven-Setup-x64.exe`. The [local file checker](https://avenofficial.github.io/download/#verify) identifies either edition by its published SHA-256 checksum. A match confirms file integrity only.

## Try Aven without changing DNS

Testing the Windows beta? Use the [interactive checklist](https://avenofficial.github.io/#community) to check navigation, provider details and game discovery. [Report a reproducible issue](https://github.com/avendns/aven-dns/issues/new?template=bug.yml) with the version and steps, leaving out personal data.

1. Open Aven DNS and select your active network adapter.
2. Open DNS Explorer and run a benchmark. Compare response time, reliability and filtering.
3. Open Diagnostics to check your connection. Leave Optimize and Apply alone if you want to keep your current resolver.

## Using Aven

- Compare response times and reliability in DNS Explorer. Review filtering policies before choosing a resolver.
- Optimize tests IPv4 pairs and can change the selected adapter after Windows administrator approval. Restore Original DNS returns to the saved settings. Restore before uninstalling via Windows Settings → Apps → Installed apps.
- Live Monitor and Diagnostics send connection probes. Network Usage uses an optional elevated Windows traffic capture. Ending an app can discard unsaved work.
- Speed Test contacts external servers and consumes bandwidth until stopped. Avoid it on metered networks. Profile history and preferences are stored locally.

See [Network Usage](Network-Usage.md) and the [privacy notice](https://avenofficial.github.io/privacy/) before sharing diagnostics.

## Help improve Aven

- [Report a bug](https://github.com/avendns/aven-dns/issues/new?template=bug.yml) with the release, expected result and steps someone else can repeat.
- [Suggest a feature](https://github.com/avendns/aven-dns/issues/new?template=feature.yml) or [discuss a use case](https://github.com/avendns/aven-dns/discussions).
- [Contribute a fix or test](CONTRIBUTING.md). Documentation corrections are welcome too.
- [Report a security issue privately](SECURITY.md). Keep sensitive details out of public issues.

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
