param([string]$OutputDirectory = (Join-Path $PSScriptRoot 'dist'))

$ErrorActionPreference = 'Stop'

$outputDir = $OutputDirectory
$outputFile = Join-Path $outputDir 'LanHandoff.exe'

New-Item -ItemType Directory -Force -Path $outputDir | Out-Null
if (Test-Path -LiteralPath $outputFile) {
    Remove-Item -LiteralPath $outputFile -Force
}

$references = @(
    'System.dll',
    'System.Core.dll',
    'System.Drawing.dll',
    'System.Windows.Forms.dll',
    'System.Security.dll',
    'System.Runtime.Serialization.dll',
    'System.Xml.dll', 'System.Web.Extensions.dll'
)

$wpf = Join-Path ([Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()) 'WPF'
$references += @('UIAutomationClient.dll','UIAutomationTypes.dll','WindowsBase.dll') |
    ForEach-Object { Join-Path $wpf $_ }

$sources = @('LanHandoff.cs', 'MainForm.Design.cs', 'BrandArtwork.cs',
    'SessionSupport.cs', 'SessionChannel.cs', 'ControllerClient.cs', 'TargetServer.cs',
    'DeviceStore.cs', 'LocalDiscovery.cs', 'Devices.UI.cs', 'LinkQuality.cs', 'GameProfiles.cs', 'PointerMotion.cs', 'DisplayGeometry.cs', 'Topology.cs', 'Preferences.cs', 'Controls.cs', 'Navigation.cs', 'Workspace.cs', 'ClipboardOptions.cs', 'Diagnostics.cs', 'ScreenLayout.cs', 'Theme.cs', 'ScreenGroup.cs', 'DesktopDrop.cs', 'ExplorerDrop.cs', 'Transfers.cs', 'FileJob.cs', 'Resume.cs', 'FileManager.cs', 'Transfer.UI.cs', 'TransferHistory.cs', 'Updates.cs', 'ControlChannelSelfTest.cs','ResumeTests.cs') |
    ForEach-Object { Join-Path $PSScriptRoot $_ }

Add-Type `
    -Path $sources `
    -ReferencedAssemblies $references `
    -OutputAssembly $outputFile `
    -OutputType WindowsApplication

Write-Host "Built $outputFile"
