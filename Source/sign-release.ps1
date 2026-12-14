# Run on the release machine after building and testing the final executable.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $root 'GT7GarageStudio.exe'
$version = ([Version][Diagnostics.FileVersionInfo]::GetVersionInfo($exe).FileVersion).ToString(3)
$config = Get-Content -LiteralPath (Join-Path $root 'validated-features.json') -Raw -Encoding UTF8 | ConvertFrom-Json
if ($config.version -ne $version) { throw 'Check the assembly version and validated-features.json.' }

$key = [Security.Cryptography.CngKey]::Open('GT7GarageStudio.xpp94nb.Release.v1')
try {
    $rsa = [Security.Cryptography.RSACng]::new($key)
    try {
        $public = [Convert]::ToBase64String($rsa.ExportParameters($false).Modulus)
        $code = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'StudioUpdate.cs') -Raw -Encoding UTF8
        if (!$code.Contains('Modulus="' + $public + '"')) { throw 'The key does not match the pinned public key.' }
        $hash = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash.ToLowerInvariant()
        $text = @('GT7GarageStudio',$version,[string](Get-Item -LiteralPath $exe).Length,$hash) -join [char]10
        $signature = $rsa.SignData([Text.Encoding]::ASCII.GetBytes($text),[Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pkcs1)
        [IO.File]::WriteAllText((Join-Path $root 'GT7GarageStudio.update'), $text + [char]10 + [Convert]::ToBase64String($signature), [Text.Encoding]::ASCII)
        Write-Output "Signed v$version  SHA-256 $hash"
    } finally { $rsa.Dispose() }
} finally { $key.Dispose() }
