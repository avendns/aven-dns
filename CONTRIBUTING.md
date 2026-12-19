# Contributing to Aven

Start with the version you use. The main branch contains the stable Windows line. The [3.0 Beta 1 tag](https://github.com/avendns/aven-dns/tree/v3.0.0-beta.1) contains Gaming. For beta changes, open a discussion first so a maintainer can confirm the target branch.

## Test a release

Pick one task and report what happened. Good first checks include navigating DNS Explorer with the keyboard, resizing the window at 150% display scaling, or searching for a game twice and checking for duplicate results. For DNS tests, use the isolated test suite or a disposable environment. A benchmark does not require applying a provider.

Search [existing issues](https://github.com/avendns/aven-dns/issues) before opening a [bug report](https://github.com/avendns/aven-dns/issues/new?template=bug.yml). Include the exact version, operating system, steps, and expected and actual behavior. Remove account names, IP addresses, network names and file paths from screenshots.

## Submit a small change

1. Fork the repository, create a branch and keep the change focused on one issue.
2. Follow the [build instructions](README.md#build-and-test). For code changes, run the regression suite in the project directory on Windows.

```powershell
dotnet restore Nexus.Tests.csproj --locked-mode
dotnet run --project Nexus.Tests.csproj -c Release --no-restore
```

3. Add a regression test for behavior changes. For interface changes, check keyboard access and scaling, then include a screenshot with sample data.
4. Open a pull request describing the problem, your change, what you tested and anything still untested.

Keep local settings, logs, credentials, installers and build outputs out of commits. Use [private reporting](SECURITY.md) for security issues.
