param([string] $SigningDirectory)

$ErrorActionPreference = 'Stop'

$packageDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$projectDir = Split-Path -Parent $packageDir
$workspaceDir = Split-Path -Parent $projectDir
$nugetPackages = Join-Path $workspaceDir '.nuget\packages'
$staging = Join-Path $packageDir 'staging'
$dist = Join-Path $projectDir 'dist'
$msix = Join-Path $dist 'LanHandoff.msix'
$certificate = Join-Path $dist 'LanHandoff.cer'
$explicitSigner = ![string]::IsNullOrWhiteSpace($SigningDirectory)
if (!$explicitSigner) { $signingDirectory = Join-Path $workspaceDir '.local-signing\lanhandoff' }
$signingKeyPath = Join-Path $signingDirectory 'LanHandoff-local.pfx'
$passwordPath = Join-Path $signingDirectory 'LanHandoff-local.password'
if ($explicitSigner -and (!(Test-Path -LiteralPath $signingKeyPath) -or !(Test-Path -LiteralPath $passwordPath))) {
    throw 'Missing signing key or protected password in the requested signing directory.'
}
$password = $null

$stagingFull = [IO.Path]::GetFullPath($staging)
$packageFull = [IO.Path]::GetFullPath($packageDir) + [IO.Path]::DirectorySeparatorChar
if (-not $stagingFull.StartsWith($packageFull, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Unexpected staging path.'
}
if (Test-Path -LiteralPath $stagingFull) { Remove-Item -LiteralPath $stagingFull -Recurse -Force }
New-Item -ItemType Directory -Force -Path $dist, $stagingFull, (Join-Path $stagingFull 'Assets') | Out-Null

# Build directly into the package staging area so an open preview in dist is not interrupted.
& powershell.exe -NoProfile -File (Join-Path $projectDir 'build.ps1') -OutputDirectory $stagingFull
if ($LASTEXITCODE -ne 0) { throw 'Application build failed.' }
Copy-Item -LiteralPath (Join-Path $packageDir 'AppxManifest.xml') -Destination $stagingFull -Force

Add-Type -Path (Join-Path $projectDir 'BrandArtwork.cs') -ReferencedAssemblies @('System.dll', 'System.Drawing.dll')
$assets = Join-Path $stagingFull 'Assets'
[LanHandoff.BrandArtwork]::SaveTile(50, 50, (Join-Path $assets 'StoreLogo.png'))
[LanHandoff.BrandArtwork]::SaveTile(44, 44, (Join-Path $assets 'Square44x44Logo.png'))
[LanHandoff.BrandArtwork]::SaveTile(150, 150, (Join-Path $assets 'Square150x150Logo.png'))
[LanHandoff.BrandArtwork]::SaveTile(310, 150, (Join-Path $assets 'Wide310x150Logo.png'))

$buildTools = Get-ChildItem (Join-Path $nugetPackages 'microsoft.windows.sdk.buildtools') -Directory |
    Sort-Object Name -Descending | Select-Object -First 1
if ($null -eq $buildTools) { throw 'Microsoft.Windows.SDK.BuildTools was not restored.' }
$makeAppx = Get-ChildItem $buildTools.FullName -Recurse -Filter makeappx.exe |
    Where-Object { $_.FullName -match '\\x64\\makeappx\.exe$' } | Select-Object -First 1 -ExpandProperty FullName
$signTool = Get-ChildItem $buildTools.FullName -Recurse -Filter signtool.exe |
    Where-Object { $_.FullName -match '\\x64\\signtool\.exe$' } | Select-Object -First 1 -ExpandProperty FullName
if (-not $makeAppx -or -not $signTool) { throw 'MSIX packaging tools were not found.' }

if (Test-Path -LiteralPath $msix) { Remove-Item -LiteralPath $msix -Force }
& $makeAppx pack /d $stagingFull /p $msix /o
if ($LASTEXITCODE -ne 0) { throw 'MakeAppx failed.' }

function ConvertTo-PlainText([Security.SecureString]$secureString) {
    $pointer = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secureString)
    try {
        return [Runtime.InteropServices.Marshal]::PtrToStringBSTR($pointer)
    }
    finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($pointer) }
}

New-Item -ItemType Directory -Force -Path $signingDirectory | Out-Null
if ((Test-Path -LiteralPath $signingKeyPath) -and (Test-Path -LiteralPath $passwordPath)) {
    $securePassword = Get-Content -LiteralPath $passwordPath -Raw | ConvertTo-SecureString
    $password = ConvertTo-PlainText $securePassword
    $storedCertificate = New-Object Security.Cryptography.X509Certificates.X509Certificate2(
        $signingKeyPath, $password)
    try {
        [IO.File]::WriteAllBytes($certificate, $storedCertificate.Export(
            [Security.Cryptography.X509Certificates.X509ContentType]::Cert))
    }
    finally { $storedCertificate.Dispose() }
}
else {
    $password = [Guid]::NewGuid().ToString('N')
    $securePassword = ConvertTo-SecureString $password -AsPlainText -Force
    $securePassword | ConvertFrom-SecureString | Set-Content -LiteralPath $passwordPath -NoNewline

    $rsa = [Security.Cryptography.RSA]::Create(2048)
    try {
        $request = New-Object Security.Cryptography.X509Certificates.CertificateRequest(
            'CN=LanHandoff Local', $rsa,
            [Security.Cryptography.HashAlgorithmName]::SHA256,
            [Security.Cryptography.RSASignaturePadding]::Pkcs1)
        $oids = New-Object Security.Cryptography.OidCollection
        [void]$oids.Add((New-Object Security.Cryptography.Oid('1.3.6.1.5.5.7.3.3')))
        $request.CertificateExtensions.Add(
            (New-Object Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension($oids, $false)))
        $request.CertificateExtensions.Add(
            (New-Object Security.Cryptography.X509Certificates.X509KeyUsageExtension(
                [Security.Cryptography.X509Certificates.X509KeyUsageFlags]::DigitalSignature, $false)))
        $now = [DateTimeOffset]::UtcNow.AddMinutes(-5)
        $cert = $request.CreateSelfSigned($now, $now.AddYears(2))
        try {
            [IO.File]::WriteAllBytes($signingKeyPath, $cert.Export(
                [Security.Cryptography.X509Certificates.X509ContentType]::Pfx, $password))
            [IO.File]::WriteAllBytes($certificate, $cert.Export(
                [Security.Cryptography.X509Certificates.X509ContentType]::Cert))
        }
        finally { $cert.Dispose() }
    }
    finally { $rsa.Dispose() }
}

& $signTool sign /fd SHA256 /f $signingKeyPath /p $password $msix
if ($LASTEXITCODE -ne 0) { throw 'SignTool failed.' }

Copy-Item -LiteralPath (Join-Path $packageDir 'Install-LanHandoff.ps1') -Destination $dist -Force

Write-Host "Built $msix"
Write-Host "Certificate $certificate"
