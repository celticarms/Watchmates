# Build Watchmates 0.4.1

Use Windows, the .NET 10 SDK (tested with 10.0.405), Torpedia 0.1.6091.0 and TorpediaML 0.6.0. Keep the game's BRUTAL startup logo enabled. Work outside the live Mods directory.

Open PowerShell in the folder containing Watchmates.csproj. This is the repository root or the extracted release's Source folder. Set $game to the folder containing TorpediaML.exe and Torpedia.exe.

```powershell
$game = 'C:\Games\Torpedia'
Start-Process "$game\TorpediaML.exe" -ArgumentList '--extract-refs','refs' -WorkingDirectory $PWD.Path -Wait
Copy-Item "$game\TorpediaML\*.dll" refs -ErrorAction Stop
dotnet build Watchmates.csproj -c Release
```

The build writes `mod/Code/Watchmates.dll`. To test, replace the DLL in a separate copy of the release with your build. Preserve the manifest, source, licenses and notices. Never distribute the extracted references. See the [loader's reference extraction guide](https://github.com/TorpediaML/TorpediaML/blob/main/docs/modding.md).
