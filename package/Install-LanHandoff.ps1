param([switch]$TrustCertificateOnly)

$ErrorActionPreference = 'Stop'

$dist = $PSScriptRoot
$certificate = Join-Path $dist 'LanHandoff.cer'
$package = Join-Path $dist 'LanHandoff.msix'
$certificateStore = 'Cert:\LocalMachine\TrustedPeople'

if (-not (Test-Path -LiteralPath $certificate) -or -not (Test-Path -LiteralPath $package)) {
    throw 'LanHandoff.cer or LanHandoff.msix is missing from the dist folder.'
}

$certificateInfo = New-Object Security.Cryptography.X509Certificates.X509Certificate2($certificate)
$packageSignature = Get-AuthenticodeSignature -LiteralPath $package
if ($packageSignature.Status -eq 'HashMismatch' -or -not $packageSignature.SignerCertificate -or
    $packageSignature.SignerCertificate.Thumbprint -ne $certificateInfo.Thumbprint) {
    throw 'The MSIX signature does not match the certificate. Copy all three files from the same build.'
}

$thumbprint = $certificateInfo.Thumbprint
$trustedCertificatePath = Join-Path $certificateStore $thumbprint

function Add-LanHandoffCertificate {
    Write-Host 'This trusts the local LanHandoff signing certificate in LocalMachine\TrustedPeople.' -ForegroundColor Yellow
    Write-Host 'Only continue after verifying the certificate against the official GitHub release or your own build.' -ForegroundColor Yellow
    Write-Host "Certificate thumbprint: $thumbprint" -ForegroundColor Yellow
    $answer = Read-Host 'Type INSTALL to continue'
    if ($answer -cne 'INSTALL') { throw 'Cancelled. No certificate was imported.' }
    Import-Certificate -FilePath $certificate -CertStoreLocation $certificateStore | Out-Null
}

$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = New-Object Security.Principal.WindowsPrincipal($identity)
$isAdministrator = $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)

if ($TrustCertificateOnly) {
    if (-not $isAdministrator) { throw 'Administrator rights are required to trust the certificate.' }
    if (-not (Test-Path -LiteralPath $trustedCertificatePath)) { Add-LanHandoffCertificate }
    exit 0
}

if (-not (Test-Path -LiteralPath $trustedCertificatePath)) {
    if ($isAdministrator) {
        Add-LanHandoffCertificate
    }
    else {
        Write-Host 'Confirm the Windows UAC prompt, then type INSTALL in the administrator window.' -ForegroundColor Yellow
        $arguments = '-NoProfile -File "' + $PSCommandPath + '" -TrustCertificateOnly'
        $elevated = Start-Process -FilePath (Join-Path $PSHOME 'powershell.exe') -Verb RunAs -ArgumentList $arguments -Wait -PassThru
        if ($elevated.ExitCode -ne 0 -or -not (Test-Path -LiteralPath $trustedCertificatePath)) {
            throw 'The certificate was not trusted. LanHandoff was not installed.'
        }
    }
}

# Register the app for the original user; do not alter Windows sideloading policy.
Add-AppxPackage -Path $package
Write-Host 'LanHandoff installed.' -ForegroundColor Green
