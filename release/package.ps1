# Run with PowerShell 7. Only the Windows maintainer build needs private game references.
param([Parameter(Mandatory)][string]$Tag, [switch]$Build)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Set-Location "$PSScriptRoot/.."
if ($Tag -cnotmatch '^\d+\.\d+\.\d+$') { throw "Expected a numeric release tag" }
if ((Get-Content mod/mod.toml) -cnotcontains ('version = "' + $Tag + '"')) { throw 'Manifest version mismatch' }
$inputs = 'release/inputs'
$artifacts = @{
    'Watchmates' = 'mod/Code'
    'Watchmates.Headless' = 'server/headless/bin/Release/net10.0'
    'Watchmates.Server' = 'server/bin/Release/net10.0'
}
$projects = 'Watchmates.csproj','server/headless/Headless.csproj','server/Watchmates.Server.csproj'
foreach ($project in $projects) {
    if (([xml](Get-Content $project -Raw)).Project.PropertyGroup.Version -ne $Tag) { throw "Check $project version" }
    if ($Build) {
        if (!$IsWindows -or [Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture -ne 'X64') { throw 'Build on Windows x64' }
        dotnet build $project -c Release "-p:PathMap=$PWD=."
        if ($LASTEXITCODE) { throw "Build failed for $project" }
    }
}
$headless = 'Watchmates.Headless.dll','Watchmates.Headless.deps.json','Watchmates.Headless.runtimeconfig.json','0Harmony.dll'
$launcher = 'Watchmates.Server.dll','Watchmates.Server.exe','Watchmates.Server.deps.json','Watchmates.Server.runtimeconfig.json'
if ($Build) {
    Copy-Item mod/Code/Watchmates.dll $inputs
    foreach ($file in ($headless + 'Watchmates.Headless.exe')) { Copy-Item "$($artifacts['Watchmates.Headless'])/$file" $inputs }
    foreach ($file in $launcher) { Copy-Item "$($artifacts['Watchmates.Server'])/$file" $inputs }
}
foreach ($name in $artifacts.Keys) {
    $asm = [Reflection.AssemblyName]::GetAssemblyName("$PWD/$inputs/$name.dll")
    if ($asm.Name -cne $name -or $asm.Version.ToString(3) -ne $Tag) { throw "Wrong binary for $name" }
}
if ((Get-Content mod/relay.txt -Raw).Trim() -cne 'ws://127.0.0.1:5086/room') { throw 'Reset relay.txt before packaging' }
$out = "$PWD/.tools/releases/$Tag"
$temp = "$out/$([guid]::NewGuid())"
$client = "$temp/client/Watchmates"
$win = "$temp/windows"
$linux = "$temp/linux"
$net = 'server/headless/bin/Release/net10.0'
function Copy-PackageFiles($destination, $files, $base = '.') {
    New-Item -ItemType Directory -Force $destination | Out-Null
    foreach ($file in $files) { Copy-Item -LiteralPath "$base/$file" -Destination $destination }
}
foreach ($dir in $client,$win,$linux) {
    Copy-PackageFiles $dir @('LICENSE','NOTICE.txt','README.md','HEADLESS.md','LINUX.md','SERVER.md','BUILD.md')
    Copy-PackageFiles "$dir/Licenses" @('BRUTAL-LICENSE.txt','Harmony-LICENSE.txt','TorpediaML-LICENSE.txt','Box2D-LICENSE.txt') Licenses
}
Copy-PackageFiles $client @('mod.toml','Configure.ps1','relay.txt') mod
Copy-PackageFiles $client 'Start-WindowedClient.ps1'
Copy-PackageFiles "$client/Code" 'Watchmates.dll' $inputs
$source = ([xml](Get-Content Watchmates.csproj -Raw)).SelectSingleNode('//Compile').Include.Split(';')
Copy-PackageFiles "$client/Source" ($source + 'Watchmates.csproj' + 'BUILD.md')
Copy-PackageFiles "$win/Headless" ($headless + 'Watchmates.Headless.exe') $inputs
Copy-PackageFiles "$win/Server" $launcher $inputs
Copy-PackageFiles "$linux/$net" $headless $inputs
Copy-PackageFiles $linux @('libbox2d.so','libimgui.so') '.tools/native'
Copy-PackageFiles "$linux/server/linux" @('run.sh','colors.c') server/linux
foreach ($kind in 'Client','Windows') {
    $suffix = if ($kind -eq 'Client') { 'Client' } else { 'Server-Windows-x64' }
    $zip = "$temp/Watchmates-$suffix-$Tag.zip"
    [IO.Compression.ZipFile]::CreateFromDirectory("$temp/$($kind.ToLowerInvariant())",$zip)
}
tar -czf "$temp/Watchmates-Server-Linux-x64-$Tag.tar.gz" -C $linux .
if ($LASTEXITCODE) { throw 'Linux archive failed' }
foreach ($archive in Get-ChildItem $temp -File) {
    Move-Item $archive.FullName $out -Force
    Get-FileHash "$out/$($archive.Name)" | Format-List Hash,Path
}
