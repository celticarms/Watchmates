param(
    [Parameter(Mandatory)][ValidateSet('host','guest')][string]$Role,
    [Parameter(Mandatory)][string]$Address,
    [switch]$Replace
)
$ErrorActionPreference='Stop'
$ip=[ipaddress]::Parse($Address)
if ($ip.AddressFamily -ne 'InterNetwork' -or $ip.Equals([ipaddress]::Any) -or $ip.GetAddressBytes()[0] -ge 224) {
    throw 'Supply one specific IPv4 address.'
}
$file=Join-Path $PSScriptRoot 'session.txt'
if ((Test-Path -LiteralPath $file) -and !$Replace) { throw 'Use -Replace to replace the existing session.' }
if ($Role -eq 'host') {
    $bytes=New-Object byte[] 32
    $rng=[Security.Cryptography.RandomNumberGenerator]::Create()
    try { $rng.GetBytes($bytes) } finally { $rng.Dispose() }
    $key=[BitConverter]::ToString($bytes).Replace('-','')
    $rsa=[Security.Cryptography.RSA]::Create()
    try {
        $rsa.KeySize=2048
        $request=[Security.Cryptography.X509Certificates.CertificateRequest]::new('CN=Watchmates',$rsa,[Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pkcs1)
        $cert=$request.CreateSelfSigned([DateTimeOffset]::UtcNow.AddMinutes(-5),[DateTimeOffset]::UtcNow.AddDays(30))
        try {
            $identity=[Convert]::ToBase64String($cert.Export([Security.Cryptography.X509Certificates.X509ContentType]::Pfx,$key))
            $hash=[Security.Cryptography.SHA256]::Create()
            try { $pin=[BitConverter]::ToString($hash.ComputeHash($cert.RawData)).Replace('-','') } finally { $hash.Dispose() }
        } finally { $cert.Dispose() }
    } finally { $rsa.Dispose() }
} else {
    $invite=(Read-Host 'Paste private invite').Trim()
    if ($invite -notmatch '^WM2-([0-9a-fA-F]{64})-([0-9a-fA-F]{64})$') {throw 'Invalid invite.'}
    $identity=$Matches[1]
    $key=$Matches[2]
}
@($Role.ToLowerInvariant(),$ip.ToString(),$identity,$key) | Set-Content -LiteralPath $file -Encoding ASCII
Write-Host "Configured $Role at ${ip}:47381. Restart the game to apply."
if ($Role -eq 'host') { Write-Host "Private invite (keep session.txt on this PC): WM2-$pin-$key" }
