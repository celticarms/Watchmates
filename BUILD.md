# Build Watchmates 0.22.0

Use Windows, the .NET 10 SDK (tested with 10.0.405), Torpedia 0.1.6091.0 and TorpediaML 0.6.0. Keep the game's BRUTAL startup logo enabled. Work outside the live Mods directory.

Open PowerShell in the folder containing Watchmates.csproj. This is the repository root or the extracted release's Source folder. Set $game to the folder containing TorpediaML.exe and Torpedia.exe.

```powershell
$game = 'C:\Games\Torpedia'
Start-Process "$game\TorpediaML.exe" -ArgumentList '--extract-refs','refs' -WorkingDirectory $PWD.Path -Wait
Copy-Item "$game\TorpediaML\*.dll" refs -ErrorAction Stop
dotnet build Watchmates.csproj -c Release
```

The build writes `mod/Code/Watchmates.dll`. To test, replace the DLL in a separate copy of the release with your build. Preserve the manifest, source, licenses and notices. Never distribute the extracted references. See the [loader's reference extraction guide](https://github.com/TorpediaML/TorpediaML/blob/main/docs/modding.md).

## Inventory regression test

After building the headless project, run this from the project root with a local test save containing a stack of at least two seaweed on deck and two living workers with empty hands.

```powershell
dotnet server/headless/bin/Release/net10.0/Watchmates.Headless.dll refs .tools/Torpedia Watchmates-190-harvest.save --inventory-test
```

The test loads an isolated copy, simulates an authoritative split and handoff, repeats snapshots and restores the original stack. It checks every cargo item after each update, including the quantity, container, hand assignment and tank usage. It never saves the changes. Supply your own game files and save.
