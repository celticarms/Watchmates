[CmdletBinding()]
param(
    [ValidateSet('Test','Serve','Simulate')][string]$Mode='Test',
    [string]$Save=(Join-Path $PSScriptRoot '.tools\world-test.save'),
    [string]$BindAddress='127.0.0.1',
    [ValidateRange(1024,65535)][int]$Port=47381,
    [ValidateRange(1,10000000)][int]$Frames=3600
)
$ErrorActionPreference='Stop'
$exe=Join-Path $PSScriptRoot 'server\headless\bin\Release\net10.0\Watchmates.Headless.exe'
$arguments=@((Join-Path $PSScriptRoot 'refs'),(Join-Path $PSScriptRoot '.tools\Torpedia'),(Resolve-Path -LiteralPath $Save).Path)
switch($Mode){
    Test { $arguments+='--self-test' }
    Serve { $arguments+=@('--serve',$BindAddress,$Port) }
    Simulate { $arguments+=@('--frames',$Frames) }
}
& $exe @arguments
if($LASTEXITCODE -ne 0){throw "Watchmates.Headless exited with code $LASTEXITCODE"}
