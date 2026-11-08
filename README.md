# Shared Updater Client

Shared Updater Client is an on-demand Windows helper for Launcher and other Długosz Application Suites. It checks the Shared Updater Server, shows available packages, and saves downloads after verifying their published length and SHA-256 digest.

## Build and run

Use the [.NET 10 SDK for Windows](https://dotnet.microsoft.com/en-us/download/dotnet/10.0). The project uses Windows Forms and has no third-party package dependencies. A framework-dependent build runs with the .NET 10 Desktop Runtime.

```powershell
dotnet build src/Updater/Updater.csproj -c Release
dotnet run --project tests/Updater.Tests/Updater.Tests.csproj -c Release
```

Run the helper from the project directory.

```powershell
& .\src\Updater\bin\Release\net10.0-windows\Updater.exe Launcher
& .\src\Updater\bin\Release\net10.0-windows\Updater.exe Launcher --check
```

The first command checks when due and opens a window only if it finds an upgrade for the installed application's package and selected track. The second checks immediately and opens the full package list. Either accepts `--scope user` or `--scope machine` to select an installed copy. Manual browsing works before an installer registers the suite. Checks use the configured scope's UUID when available and the Nil UUID otherwise. Automatic checks save their success date in the current user's registry. Manual checks save the primary package's track labels and leave the automatic check schedule alone.

The tests run offline using an Atom feed emitted by the server for its example catalog and controlled HTTP responses. See [DESIGN.md](DESIGN.md) for the integration contract, security model, and remaining milestones.

## Windows installer

The x64 Setup executable contains the updater MSI and downloads the .NET 10 Desktop Runtime from Microsoft if needed. The [installer guide](installer/README.md) covers choosing Just me or All users, building, and testing on a clean VM.
