# Use -Side both for a staggered start. Join on the left before the right opens.
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)][ValidateSet('left','right','both')][string]$Side,
    [string]$Loader = "$PSScriptRoot/.tools/TorpediaML/TorpediaML.exe",
    [string]$WorkingDirectory = "$PSScriptRoot/.tools/Torpedia"
)
$ErrorActionPreference = 'Stop'
$loaderPath = (Resolve-Path -LiteralPath $Loader).Path
$directory = (Resolve-Path -LiteralPath $WorkingDirectory).Path
if ($PSCmdlet.ShouldProcess($loaderPath, "Launch $Side window")) {
    $previousMode = $env:WM_WINDOWED
    $previousSide = $env:WM_WINDOW_SIDE
    $previousEvent = $env:WM_READY_EVENT
    $signal = $null
    try {
        $env:WM_READY_EVENT = $null
        if ($Side -eq 'both') {
            $env:WM_READY_EVENT = 'Watchmates.Join.' + [guid]::NewGuid().ToString('N')
            $signal = [Threading.EventWaitHandle]::new($false, 'ManualReset', $env:WM_READY_EVENT)
            $Side = 'left'
        }
        $env:WM_WINDOWED = '1'
        $env:WM_WINDOW_SIDE = $Side.ToLowerInvariant()
        Start-Process -FilePath $loaderPath -WorkingDirectory $directory -WindowStyle Hidden
        if ($signal) {
            if (!$signal.WaitOne(180000)) { throw 'No first world update after three minutes. Start the right client separately after joining.' }
            $env:WM_READY_EVENT = $null
            $env:WM_WINDOW_SIDE = 'right'
            Start-Process -FilePath $loaderPath -WorkingDirectory $directory -WindowStyle Hidden
        }
    } finally {
        if ($signal) { $signal.Dispose() }
        $env:WM_READY_EVENT = $previousEvent
        $env:WM_WINDOWED = $previousMode
        $env:WM_WINDOW_SIDE = $previousSide
    }
}
