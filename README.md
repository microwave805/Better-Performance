# Better Performance

Performance optimization plugin for Barotrauma (Windows, Linux, and Server).

[Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3854215692)

## Requirements

- .NET 8 SDK

## Build

Run these commands from the repository root on Windows or Linux.

### All targets

Build the Windows client, Linux client, and dedicated server assemblies together:

```bash
dotnet build BetterPerformance.sln -c Release
```

### Individual targets

Build one target at a time if you do not need all three:

```bash
dotnet build BetterPerformance.Client.csproj -c Release
dotnet build BetterPerformance.Client.Linux.csproj -c Release
dotnet build BetterPerformance.Server.csproj -c Release
```

The builds write three assemblies:

- `bin/Client/BetterPerformance.Client.dll` for the Windows client.
- `bin/Linux/Client/BetterPerformance.Client.dll` for the Linux client.
- `bin/Server/BetterPerformance.Server.dll` for Windows and Linux dedicated servers.

## Install

1. Create a folder named `Better Performance` inside your Barotrauma `LocalMods` directory.
2. Copy `Mod/filelist.xml` and `Mod/PluginInfo.xml` into `LocalMods/Better Performance/`.
3. Copy the built assemblies so the folder matches this layout:

```text
LocalMods/Better Performance/
	filelist.xml
	PluginInfo.xml
	bin/Client/BetterPerformance.Client.dll
	bin/Linux/Client/BetterPerformance.Client.dll
	bin/Server/BetterPerformance.Server.dll
```

4. Launch Barotrauma, open **Mods**, enable **Better Performance**, and approve the C# plugin prompt.
5. Open settings during play from the **ESC** menu (**Better Performance**) or run `betterperf help` in the `F3` console.
