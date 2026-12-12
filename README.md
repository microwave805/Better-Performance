# Better Performance

Performance optimization plugin for Barotrauma (Windows, Linux, and Server).

[Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3854215692)

## Requirements

Install these dependencies before you build the plugin:

- .NET 8 SDK
- Barotrauma `1.15.38.1` (Windows or Linux)

## Build

Run the commands below from the repository root.

### Windows client

The Windows client project references Barotrauma assemblies at `C:\Program Files (x86)\Steam\steamapps\common\Barotrauma`. Run this command to build the Windows client assembly:

```powershell
dotnet build BetterPerformance.Client.csproj -c Release
```

The build writes `bin/Client/BetterPerformance.Client.dll`.

### Linux client

On Linux, the project reads Barotrauma assemblies from `$HOME/.local/share/Steam/steamapps/common/Barotrauma` by default. Pass `-p:BarotraumaLinuxDir=...` if your install lives in a different folder. Run this command to build the Linux client assembly:

```bash
dotnet build BetterPerformance.Client.Linux.csproj -c Release
```

The build writes `bin/Linux/Client/BetterPerformance.Client.dll`.

### Dedicated server (Windows and Linux)

Run this command on Windows to build the server assembly:

```powershell
dotnet build BetterPerformance.Server.csproj -c Release
```

Pass your Barotrauma install directory when you build on Linux:

```bash
dotnet build BetterPerformance.Server.csproj -c Release -p:BarotraumaDir="$HOME/.local/share/Steam/steamapps/common/Barotrauma"
```

The build writes `bin/Server/BetterPerformance.Server.dll`.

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

4. Launch Barotrauma, open **Settings** and **Mods**, enable **Better Performance**, and approve the C# plugin prompt.
5. Open settings during play from the **ESC** menu (**Better Performance**) or run `betterperf help` in the `F3` console.
