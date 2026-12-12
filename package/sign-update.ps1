param(
    [Parameter(Mandatory=$true)] [string] $PfxPath,
    [Security.SecureString] $Password,
    [string] $ExePath = (Join-Path $PSScriptRoot '..\dist\LanHandoff.exe')
)

$ErrorActionPreference = 'Stop'
if ($null -eq $Password) { $Password = Read-Host 'Signing certificate password' -AsSecureString }
$exe = (Resolve-Path -LiteralPath $ExePath).Path
$cert = [Security.Cryptography.X509Certificates.X509Certificate2]::new(
    (Resolve-Path -LiteralPath $PfxPath).Path, $Password,
    [Security.Cryptography.X509Certificates.X509KeyStorageFlags]::EphemeralKeySet)
try {
    if ($cert.Thumbprint -ne '7AC7DACC972DEAA5E8A8E531ED754DA9DD4859F6' -or !$cert.HasPrivateKey) {
        throw 'Expected the LanHandoff 2.2 release signing certificate with its private key.'
    }
    $key = [Security.Cryptography.X509Certificates.RSACertificateExtensions]::GetRSAPrivateKey($cert)
    try {
        $signature = $key.SignData([IO.File]::ReadAllBytes($exe),
            [Security.Cryptography.HashAlgorithmName]::SHA256,
            [Security.Cryptography.RSASignaturePadding]::Pkcs1)
        [IO.File]::WriteAllBytes("$exe.sig", $signature)
        Get-FileHash -LiteralPath $exe -Algorithm SHA256
    }
    finally { $key.Dispose() }
}
finally { $cert.Dispose() }
