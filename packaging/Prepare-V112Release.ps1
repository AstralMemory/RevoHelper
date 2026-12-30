#requires -Version 5.1
<#
Local-only V1.1.2 packaging from an already published EXE. Never builds, launches
RevoHelper, invokes historical packagers, accesses hardware/user sessions, changes
startup/security settings or publishes. Outputs are CreateNew; no hashes.
Runs on Windows PowerShell 5.1 or PowerShell 7; the file is UTF-8 with BOM so that
5.1 reads the Chinese file names correctly.
#>
param(
    [Parameter(Mandatory = $true)][string]$PublishExe,
    [Parameter(Mandatory = $true)][string]$OutputDirectory
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem

# .NET Framework (Windows PowerShell 5.1) lacks GetFullPath(path, base) and GetRelativePath.
function Resolve-FullPath([string]$Path, [string]$Base) {
    if ([IO.Path]::IsPathRooted($Path)) { return [IO.Path]::GetFullPath($Path) }
    return [IO.Path]::GetFullPath((Join-Path $Base $Path))
}
function Get-RelativePathFrom([string]$Base, [string]$Path) {
    $root = [IO.Path]::GetFullPath($Base).TrimEnd('\', '/') + '\'
    $full = [IO.Path]::GetFullPath($Path)
    if ($full.TrimEnd('\', '/') -ieq $root.TrimEnd('\')) { return '.' }
    if ($full.StartsWith($root, [StringComparison]::OrdinalIgnoreCase)) { return $full.Substring($root.Length) }
    return '..\' + $full # Outside the base; callers reject anything starting with '..'.
}

$projectRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$location = Get-Location
if ($location.Provider.Name -cne 'FileSystem') { throw '请从文件系统目录运行打包。' }
if ([string]::IsNullOrWhiteSpace($PublishExe) -or [string]::IsNullOrWhiteSpace($OutputDirectory)) {
    throw '请指定已发布的 EXE 和新的输出目录。'
}
$publishedPath = Resolve-FullPath $PublishExe $location.ProviderPath
$releaseRoot = Resolve-FullPath $OutputDirectory $location.ProviderPath
$userReadme = 'docs\release\V1.1.2_USER_README.txt'
$sourceReadme = 'docs\release\V1.1.2_SOURCE_README.md'
$changelog = 'docs\release\V1.1.2.md'
$runtimeName = 'RevoHelper v1.1.2.zip'
$sourceName = 'RevoHelper v1.1.2 Source Code.zip'
$sourcePrefix = 'RevoHelper v1.1.2 Source Code/'

function Assert-NoReparsePath([string]$Path) {
    $cursor = [IO.Path]::GetFullPath($Path)
    while (-not [string]::IsNullOrEmpty($cursor)) {
        if (Test-Path -LiteralPath $cursor) {
            if ((Get-Item -LiteralPath $cursor -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
                throw "不接受重解析链接或其子路径：$cursor"
            }
        }
        $parent = [IO.Path]::GetDirectoryName($cursor)
        if ($null -eq $parent -or $parent -ceq $cursor) { break }
        $cursor = $parent
    }
}
function Assert-EmptyOutput {
    Assert-NoReparsePath $releaseRoot
    foreach ($broad in @([IO.Path]::GetPathRoot($releaseRoot), $projectRoot,
            [IO.Path]::GetDirectoryName($projectRoot),
            [Environment]::GetFolderPath([Environment+SpecialFolder]::UserProfile),
            [Environment]::GetFolderPath([Environment+SpecialFolder]::DesktopDirectory))) {
        if ($releaseRoot.TrimEnd('\', '/') -ieq $broad.TrimEnd('\', '/')) {
            throw '输出必须是明确的新子目录，不能是磁盘、工作区、用户或桌面根目录。'
        }
    }
    if (Test-Path -LiteralPath $releaseRoot) {
        $existing = Get-Item -LiteralPath $releaseRoot -Force
        if (-not $existing.PSIsContainer -or @(Get-ChildItem -LiteralPath $releaseRoot -Force).Count -ne 0) {
            throw '输出必须是新目录或空目录；不覆盖、删除或合并已有内容。'
        }
    }
}
function Assert-ArchiveName([string]$Name) {
    if ([string]::IsNullOrWhiteSpace($Name) -or [IO.Path]::IsPathRooted($Name) -or
        $Name.Contains('\') -or $Name.Contains(':') -or $Name.Split('/') -contains '..' -or
        $Name.Split('/') -contains '.' -or $Name.Split('/') -contains '') {
        throw "不安全的压缩条目：$Name"
    }
}
function Assert-PublicSourceName([string]$Name) {
    Assert-ArchiveName $Name
    if ($Name.EndsWith('.bin', [StringComparison]::OrdinalIgnoreCase) -and $Name -cnotin @(
            'src/RevoHelper.Hardware.Windows/Resources/PawnIo/IntelMSR-0.2.10.bin',
            'src/RevoHelper.Hardware.Windows/Resources/PawnIo/IntelMCHBAR-0.2.10.bin')) {
        throw "非公开组件二进制不能进入源码包：$Name"
    }
    # The diagnostic report's own code lives in Diagnostics folders; local diagnostic dumps stay out.
    $reportCode = $Name -cmatch '^(src/RevoHelper\.App/Diagnostics/|tests/RevoHelper\.App\.Tests/Diagnostics/)[^/]+\.cs$'
    if ((-not $reportCode -and $Name -match '(?i)(^|/)(bin|obj|TestResults|artifacts|diagnostics|research|firmware|cache|private|\.git|\.codex|AppData)(/|$)') -or
        $Name -match '(?i)(^|/)(lease|status|settings|secrets|credentials|core-assignments|performance-monitor|monitor-programs)\.json$|(^|/)journal\.jsonl$|(^|/)\.env($|\.)') {
        throw "源码清单包含被禁止的开发或用户资料：$Name"
    }
    if ($Name -match '(?i)(^|/)ExperimentalCharge(/|$)' -and
        $Name -notmatch '^(src/RevoHelper\.Core/Control/ExperimentalCharge/|tests/RevoHelper\.Core\.Tests/Control/ExperimentalCharge/)[^/]+\.cs$') {
        throw "不能收录本机充电会话目录：$Name"
    }
}
function Source-Entry([string]$RelativePath, [string]$ArchivePath = $RelativePath) {
    $source = [IO.Path]::GetFullPath((Join-Path $projectRoot $RelativePath))
    $relative = Get-RelativePathFrom $projectRoot $source
    if ([IO.Path]::IsPathRooted($relative) -or $relative -eq '..' -or $relative.StartsWith('..\')) {
        throw "源码输入不在项目内：$RelativePath"
    }
    Assert-NoReparsePath $source
    $item = Get-Item -LiteralPath $source -Force
    if ($item.PSIsContainer) { throw "需要普通文件：$RelativePath" }
    $name = $ArchivePath.Replace('\', '/')
    Assert-PublicSourceName $name
    [pscustomobject]@{ Source = $item.FullName; Entry = $name }
}
function Public-CodeEntries([string]$RelativeDirectory) {
    $directory = Join-Path $projectRoot $RelativeDirectory
    Assert-NoReparsePath $directory
    foreach ($item in Get-ChildItem -LiteralPath $directory -Force | Sort-Object Name) {
        if ($item.Name -in @('bin', 'obj', 'TestResults', '.vs', '.git')) { continue }
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "源码目录含重解析项：$($item.FullName)" }
        $relative = Get-RelativePathFrom $projectRoot $item.FullName
        if ($item.PSIsContainer) { Public-CodeEntries $relative }
        elseif ($item.Extension -in @('.cs', '.csproj', '.xaml', '.manifest', '.resx', '.json', '.props', '.targets', '.png', '.ico', '.svg', '.bin')) {
            Source-Entry $relative
        }
    }
}
function Assert-Entries([object[]]$Entries, [switch]$PublicSource) {
    $seen = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    foreach ($entry in $Entries) {
        Assert-ArchiveName $entry.Entry
        if (-not $seen.Add($entry.Entry)) { throw "压缩条目重复：$($entry.Entry)" }
        if ($PublicSource) { Assert-PublicSourceName $entry.Entry }
    }
}
function New-StagingDirectory([string]$Path) {
    if (Test-Path -LiteralPath $Path) { throw "暂存目录已存在：$Path" }
    [void][IO.Directory]::CreateDirectory($Path)
    Assert-NoReparsePath $Path
}
function Copy-NewFile([string]$Source, [string]$Destination) {
    Assert-NoReparsePath $Source; Assert-NoReparsePath $Destination
    $inputFile = [IO.File]::Open($Source, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
    try {
        $outputFile = [IO.File]::Open($Destination, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
        try { $inputFile.CopyTo($outputFile); $outputFile.Flush($true) } finally { $outputFile.Dispose() }
    } finally { $inputFile.Dispose() }
}
function Write-NewZip([string]$Path, [object[]]$Entries, [string]$Prefix = '') {
    Assert-Entries $Entries; Assert-NoReparsePath $Path
    $stream = [IO.File]::Open($Path, [IO.FileMode]::CreateNew, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
    try {
        $archive = New-Object IO.Compression.ZipArchive($stream, [IO.Compression.ZipArchiveMode]::Create, $true)
        try {
            foreach ($entry in $Entries | Sort-Object Entry) {
                $name = $Prefix + $entry.Entry
                Assert-ArchiveName $name; Assert-NoReparsePath $entry.Source
                [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $entry.Source, $name,
                    [IO.Compression.CompressionLevel]::Optimal) | Out-Null
            }
        } finally { $archive.Dispose() }
        $stream.Flush($true)
    } finally { $stream.Dispose() }
}
function Assert-ZipManifest([string]$Path, [object[]]$Entries, [string]$Prefix = '', [switch]$PublicSource) {
    $archive = [IO.Compression.ZipFile]::OpenRead($Path)
    try {
        $actual = @($archive.Entries | ForEach-Object {
            Assert-ArchiveName $_.FullName
            if (-not $_.FullName.StartsWith($Prefix, [StringComparison]::Ordinal)) { throw '压缩包前缀不符。' }
            if ($PublicSource) { Assert-PublicSourceName $_.FullName.Substring($Prefix.Length) }
            $_.FullName
        } | Sort-Object)
        $expected = @($Entries | ForEach-Object { $Prefix + $_.Entry } | Sort-Object)
        if ($actual.Count -ne $expected.Count -or ($actual -join '|') -cne ($expected -join '|')) {
            throw '压缩包清单不等于明确输入清单。'
        }
    } finally { $archive.Dispose() }
}

# Validate all existing inputs before creating output. No executable is run.
Assert-EmptyOutput
Assert-NoReparsePath $projectRoot; Assert-NoReparsePath $publishedPath
$published = Get-Item -LiteralPath $publishedPath -Force
if ($published.PSIsContainer -or $published.Extension -ine '.exe' -or $published.Length -le 0) {
    throw 'PublishExe 必须是已有的普通主 EXE 文件。'
}
$version = [Diagnostics.FileVersionInfo]::GetVersionInfo($publishedPath)
if ($version.ProductVersion -cne '1.1.2+20261230' -or $version.FileVersion -cne '1.1.2.4') {
    throw "输入版本不符：$($version.ProductVersion) / $($version.FileVersion)"
}

# Only selected product/test/component roots recurse. Never copy general docs/,
# tools/, artifacts/, firmware caches, local notes or user profile directories.
$sourceEntries = @()
foreach ($directory in @('src\RevoHelper.Core', 'src\RevoHelper.Hardware.Windows', 'src\RevoHelper.App',
        'tests\RevoHelper.Core.Tests', 'tests\RevoHelper.Hardware.Windows.Tests', 'tests\RevoHelper.App.Tests',
        'tools\RevoHelper.Probe')) {
    $sourceEntries += @(Public-CodeEntries $directory)
}
foreach ($relative in @('.gitignore', 'global.json', 'BUILDING.md', 'Directory.Build.props', 'RevoHelper.sln',
        'tools\Generate-AppIcon.ps1', 'tools\ryzenadj\README.md',
        'packaging\Build-ThirdPartyNotice.ps1', '.github\workflows\build.yml', 'packaging\Prepare-V112Release.ps1', 'packaging\Prepare-V111Release.ps1', 'packaging\Prepare-V110Release.ps1', 'packaging\Prepare-V109Release.ps1', 'packaging\Prepare-V108Release.ps1', 'packaging\Prepare-V107Release.ps1', 'packaging\Prepare-V106Release.ps1', 'packaging\Prepare-V105Release.ps1', 'packaging\Prepare-V1041Release.ps1', 'packaging\Prepare-V104Release.ps1',
        'packaging\PresentMon\PresentMon-2.6.0-x64.exe', 'packaging\PresentMon\README.md', 'packaging\PresentMon\LICENSE.txt',
        'THIRD_PARTY_NOTICES.md', 'docs\THIRD-PARTY-NOTICES.md',
        'docs\release\MIT_LICENSE_DRAFT.txt', 'docs\release\THIRD_PARTY_DEPENDENCIES.md',
        # Existing PUBLIC packaging test fixtures only; never invoked here.
        'packaging\Prepare-MaintenanceRelease.ps1', 'packaging\Prepare-GitHubRelease.ps1',
        'packaging\Prepare-V102Release.ps1', 'packaging\Prepare-V103Release.ps1',
        'docs\release\SOURCE_README.md', 'docs\release\USER_README.txt',
        'docs\release\GITHUB_RELEASE.md', 'docs\release\GITHUB_REPOSITORY_README.md',
        'docs\release\RELEASE_RESOURCES_README.md',
        'docs\release\V1.0.1.md', 'docs\release\V1.0.1_USER_README.txt', 'docs\release\V1.0.1_SOURCE_README.md',
        'docs\release\V1.0.2.md', 'docs\release\V1.0.2_USER_README.txt', 'docs\release\V1.0.2_SOURCE_README.md',
        'docs\release\V1.0.3.md', 'docs\release\V1.0.3_USER_README.txt', 'docs\release\V1.0.3_SOURCE_README.md',
        'docs\release\V1.0.4.md', 'docs\release\V1.0.4_USER_README.txt', 'docs\release\V1.0.4_SOURCE_README.md',
        'docs\release\V1.0.4.1.md', 'docs\release\V1.0.4.1_USER_README.txt', 'docs\release\V1.0.4.1_SOURCE_README.md',
        'docs\release\V1.0.5.md', 'docs\release\V1.0.5_USER_README.txt', 'docs\release\V1.0.5_SOURCE_README.md',
        'docs\release\V1.0.6.md', 'docs\release\V1.0.6_USER_README.txt', 'docs\release\V1.0.6_SOURCE_README.md',
        'docs\release\V1.0.7.md', 'docs\release\V1.0.7_USER_README.txt', 'docs\release\V1.0.7_SOURCE_README.md',
        'docs\release\V1.0.8.md', 'docs\release\V1.0.8_USER_README.txt', 'docs\release\V1.0.8_SOURCE_README.md',
        'docs\release\V1.0.9.md', 'docs\release\V1.0.9_USER_README.txt', 'docs\release\V1.0.9_SOURCE_README.md',
        'docs\release\V1.1.0.md', 'docs\release\V1.1.0_USER_README.txt', 'docs\release\V1.1.0_SOURCE_README.md',
        'docs\release\V1.1.1.md', 'docs\release\V1.1.1_USER_README.txt', 'docs\release\V1.1.1_SOURCE_README.md',
        $userReadme, $sourceReadme, $changelog)) {
    $sourceEntries += Source-Entry $relative
}
foreach ($name in @('dotnet-LICENSE.txt', 'HidSharp-LICENSE.txt', 'LibreHardwareMonitor-0.9.6-THIRD-PARTY-NOTICES.txt',
        'Microsoft-MIT.txt', 'Mono-Project-LICENSE.txt', 'MPL-2.0.txt', 'MQTTnet-LICENSE.txt', 'PawnIO-LGPL-2.1.txt',
        'System.CodeDom-THIRD-PARTY-NOTICES.txt', 'System.IO.Ports-THIRD-PARTY-NOTICES.txt', 'System.Management-THIRD-PARTY-NOTICES.txt')) {
    $sourceEntries += Source-Entry ('packaging\ThirdParty\' + $name)
}
foreach ($name in @('PawnIO.Modules-0.2.2-source.zip', 'PawnIO.Modules-0.2.10-source.zip')) {
    $sourceEntries += Source-Entry ('packaging\ThirdPartySource\' + $name)
}
$sourceEntries += Source-Entry $sourceReadme 'README.md'
$sourceEntries += Source-Entry 'docs\release\MIT_LICENSE_DRAFT.txt' 'LICENSE'
Assert-Entries $sourceEntries -PublicSource
foreach ($required in @('src/RevoHelper.App/Charging/ChargeSessionEngine.cs',
        'src/RevoHelper.App/Charging/ChargeSessionFiles.cs', 'src/RevoHelper.App/Charging/ChargeRecoveryIntents.cs',
        'src/RevoHelper.App/Charging/ExperimentalChargeClient.cs', 'src/RevoHelper.App/Charging/SessionChargeController.cs',
        'src/RevoHelper.App/Charging/ExperimentalChargeHelperHost.cs',
        'src/RevoHelper.Core/Control/ExperimentalCharge/IExperimentalChargeController.cs',
        'src/RevoHelper.Hardware.Windows/BatteryCharge/ReviewedChargeContracts.cs',
        'src/RevoHelper.Hardware.Windows/BatteryCharge/ReviewedChargeProtocol.cs',
        'src/RevoHelper.Hardware.Windows/BatteryCharge/ReviewedChargeTransport.cs',
        'src/RevoHelper.Hardware.Windows/BatteryCharge/SystemManagementReviewedChargeBackend.cs',
        'src/RevoHelper.Core/Control/LiquidCoolingReconnectCoordinator.cs',
        'src/RevoHelper.App/Presentation/MainWindowViewModel.LiquidCoolingRecovery.cs',
        'src/RevoHelper.App/Presentation/MainWindowViewModel.LiquidCoolingStrategy.cs',
        'tests/RevoHelper.App.Tests/Charging/SessionChargeControllerTests.cs',
        'tests/RevoHelper.App.Tests/Charging/ChargeSessionEngineTests.cs',
        'tests/RevoHelper.App.Tests/Charging/ChargeSessionContractTests.cs',
        'tests/RevoHelper.Hardware.Windows.Tests/BatteryCharge/ReviewedChargeProtocolTests.cs',
        'tests/RevoHelper.Hardware.Windows.Tests/BatteryCharge/ReviewedChargeTransportTests.cs',
        'tests/RevoHelper.Core.Tests/Control/LiquidCoolingReconnectCoordinatorTests.cs',
        'src/RevoHelper.App/Settings/StartupRegistrationSynchronizer.cs',
        'src/RevoHelper.App/Presentation/LatestWrite.cs',
        'src/RevoHelper.App/Presentation/MainWindowViewModel.Lighting.cs',
        'src/RevoHelper.App/Presentation/MainWindowViewModel.PlatformSwitching.cs',
        'src/RevoHelper.App/Presentation/MainWindowViewModel.Updates.cs',
        'src/RevoHelper.App/Updates/LatestReleaseSource.cs',
        'src/RevoHelper.App/Updates/ReleaseVersion.cs',
        'tests/RevoHelper.App.Tests/Presentation/UpdateNotificationTests.cs',
        'tests/RevoHelper.App.Tests/Updates/GitHubLatestReleaseSourceTests.cs',
        'tests/RevoHelper.App.Tests/Updates/ReleaseVersionTests.cs',
        'src/RevoHelper.App/Charging/HoldChargeHost.cs',
        'src/RevoHelper.App/Diagnostics/DiagnosticPrivacy.cs',
        'src/RevoHelper.App/Diagnostics/DiagnosticReportFormatter.cs',
        'src/RevoHelper.App/Presentation/TextClarity.cs',
        'src/RevoHelper.Hardware.Windows/Telemetry/GpuTelemetryFallback.cs',
        'tests/RevoHelper.App.Tests/Charging/HoldChargeHostTests.cs',
        'tests/RevoHelper.App.Tests/Diagnostics/DiagnosticReportTests.cs',
        'src/RevoHelper.App/Lifecycle/OfficialFrontendExit.cs',
        'src/RevoHelper.App/Lifecycle/WindowsOfficialFrontendProcesses.cs',
        'src/RevoHelper.App/Presentation/MainWindowViewModel.OfficialConsole.cs',
        'src/RevoHelper.App/Presentation/HelpMark.cs',
        'src/RevoHelper.App/Presentation/InkCenter.cs',
        'src/RevoHelper.App/Presentation/KeyboardFocusCue.cs',
        'src/RevoHelper.Core/Control/DirectPowerLimitOwnership.cs',
        'src/RevoHelper.Core/Control/FrequencyWriteGate.cs',
        'src/RevoHelper.Core/Control/ProcessorCoreClasses.cs',
        'src/RevoHelper.Hardware.Windows/PowerPolicy/WindowsProcessorCoreClassReader.cs',
        'tests/RevoHelper.App.Tests/Lifecycle/OfficialFrontendExitTests.cs',
        'tests/RevoHelper.App.Tests/Lifecycle/WindowsOfficialFrontendProcessesTests.cs',
        'tests/RevoHelper.Core.Tests/Control/FrequencyWriteGateTests.cs',
        'tests/RevoHelper.Core.Tests/Control/ProcessorCoreClassesTests.cs',
        'tests/RevoHelper.Hardware.Windows.Tests/PowerPolicy/WindowsProcessorCoreClassReaderTests.cs',
        'src/RevoHelper.App/Charging/HoldChargeWorkerThread.cs',
        'src/RevoHelper.App/Lifecycle/ExecutableMoveFollower.cs',
        'src/RevoHelper.App/Lifecycle/OfficialServiceInstance.cs',
        'src/RevoHelper.App/Lifecycle/RunningExecutable.cs',
        'src/RevoHelper.App/Settings/ScheduledTaskFolder.cs',
        'tests/RevoHelper.App.Tests/Charging/ChargeLimitProgramFileTests.cs',
        'tests/RevoHelper.App.Tests/Charging/HoldChargeWorkerThreadTests.cs',
        'tests/RevoHelper.App.Tests/Lifecycle/OfficialServiceInstanceTests.cs',
        'tests/RevoHelper.App.Tests/Lifecycle/RunningExecutableTests.cs',
        'tests/RevoHelper.App.Tests/Settings/ScheduledTaskFolderTests.cs',
        'src/RevoHelper.Core/Control/AmdCurveCatalog.cs',
        'src/RevoHelper.Core/Control/AmdCurveOperation.cs',
        'src/RevoHelper.Hardware.Windows/CpuPower/AmdCurveController.cs',
        'src/RevoHelper.Hardware.Windows/CpuPower/AmdCurveProtocol.cs',
        'src/RevoHelper.Hardware.Windows/CpuPower/AmdCurveTopology.cs',
        'src/RevoHelper.Hardware.Windows/CpuPower/WindowsPciBusLock.cs',
        'src/RevoHelper.Hardware.Windows/CpuPower/WindowsPawnIoModule.cs',
        'src/RevoHelper.Hardware.Windows/Discovery/WindowsProcessorTopologyReader.cs',
        'src/RevoHelper.Hardware.Windows/Discovery/WindowsBluetoothLink.cs',
        'src/RevoHelper.Hardware.Windows/OemControl/GcuModeCommandHint.cs',
        'src/RevoHelper.Hardware.Windows/Telemetry/WindowsSystemStatusReader.cs',
        'src/RevoHelper.App/Diagnostics/AmdCurveTestRun.cs',
        'src/RevoHelper.App/Lifecycle/AmdCurveSessionStore.cs',
        'src/RevoHelper.App/Presentation/MainWindowViewModel.AmdCurve.cs',
        'src/RevoHelper.App/Presentation/MainWindowViewModel.AmdCurveTest.cs',
        'src/RevoHelper.App/Presentation/MainWindowViewModel.SystemStatus.cs',
        'tests/RevoHelper.Core.Tests/Control/AmdCurveCatalogTests.cs',
        'tests/RevoHelper.Core.Tests/Control/AmdCurveOperationTests.cs',
        'tests/RevoHelper.Hardware.Windows.Tests/CpuPower/AmdCurveControllerTests.cs',
        'tests/RevoHelper.Hardware.Windows.Tests/CpuPower/AmdCurveProtocolTests.cs',
        'tests/RevoHelper.App.Tests/Presentation/MainWindowViewModelTests.AmdCurve.cs',
        'tests/RevoHelper.App.Tests/Packaging/AmdCurveReleaseNotesTests.cs',
        '.github/workflows/build.yml',
        'src/RevoHelper.Core/Telemetry/IdleWatch.cs',
        'src/RevoHelper.Hardware.Windows/AssemblyInfo.cs',
        'src/RevoHelper.App/Controls/SettingRow.cs',
        'src/RevoHelper.App/Lifecycle/DesktopShell.cs',
        'src/RevoHelper.App/Lifecycle/DisplayWakeListener.cs',
        'src/RevoHelper.App/Lifecycle/UserInput.cs',
        'src/RevoHelper.App/Monitoring/FullScreenWatch.cs',
        'src/RevoHelper.App/Monitoring/MonitorGridRenderer.cs',
        'src/RevoHelper.App/Monitoring/MonitorPreview.cs',
        'src/RevoHelper.App/Presentation/MainWindowViewModel.HomeTiles.cs',
        'src/RevoHelper.App/Presentation/MainWindowViewModel.OfficeWhenIdle.cs',
        'src/RevoHelper.App/Presentation/MainWindowViewModel.PageHeader.cs',
        'tests/RevoHelper.Core.Tests/Telemetry/IdleWatchTests.cs',
        'tests/RevoHelper.App.Tests/Monitoring/FullScreenWatchTests.cs',
        'tests/RevoHelper.App.Tests/Presentation/MainWindowViewModelTests.OfficeWhenIdle.cs',
        'src/RevoHelper.Core/Control/ProcessCores/CoreLoadMeter.cs',
        'src/RevoHelper.Core/Control/ProcessCores/CoreSet.cs',
        'src/RevoHelper.Core/Control/ProcessCores/ProcessCoreContracts.cs',
        'src/RevoHelper.Core/Control/ProcessCores/ProcessCoreEngine.cs',
        'src/RevoHelper.Hardware.Windows/ProcessCores/WindowsCoreTimesSource.cs',
        'src/RevoHelper.Hardware.Windows/ProcessCores/WindowsOpenWindows.cs',
        'src/RevoHelper.Hardware.Windows/ProcessCores/WindowsProcessCoreApi.cs',
        'src/RevoHelper.Hardware.Windows/ProcessCores/WindowsProcessTable.cs',
        'src/RevoHelper.Hardware.Windows/SettingsFile.cs',
        'src/RevoHelper.App/Controls/CoreGridPanel.cs',
        'src/RevoHelper.App/Controls/LoadGraph.cs',
        'src/RevoHelper.App/MainWindow.ProcessCores.cs',
        'src/RevoHelper.App/ProcessCores/CoreCell.cs',
        'src/RevoHelper.App/ProcessCores/ProcessCoreController.cs',
        'src/RevoHelper.App/ProcessCores/ProcessCorePanelViewModel.cs',
        'src/RevoHelper.App/ProcessCores/ProgramIcon.cs',
        'src/RevoHelper.App/ProcessCores/ProgramReader.cs',
        'src/RevoHelper.App/ProcessCores/ProgramRow.cs',
        'src/RevoHelper.App/Settings/ProcessCoreSettings.cs',
        'tests/RevoHelper.Core.Tests/Control/ProcessCores/CoreSetTests.cs',
        'tests/RevoHelper.Core.Tests/Control/ProcessCores/FakeProcesses.cs',
        'tests/RevoHelper.Core.Tests/Control/ProcessCores/ProcessCoreEngineTests.cs',
        'tests/RevoHelper.Hardware.Windows.Tests/ProcessCores/WindowsProcessCoreApiTests.cs',
        'tests/RevoHelper.Hardware.Windows.Tests/SettingsFileTests.cs',
        'tests/RevoHelper.App.Tests/ProcessCores/ProcessCoreControllerTests.cs',
        'tests/RevoHelper.App.Tests/ProcessCores/ProcessCorePageTests.cs',
        'tests/RevoHelper.App.Tests/ProcessCores/ProcessCorePanelViewModelTests.cs',
        'tests/RevoHelper.App.Tests/ProcessCores/ProcessCoreSettingsTests.cs',
        'tests/RevoHelper.App.Tests/ProcessCores/ProgramReaderTests.cs',
        'src/RevoHelper.App/Controls/FanCurveChart.cs',
        'src/RevoHelper.App/Controls/FanCurveChartMath.cs',
        'src/RevoHelper.App/Presentation/AppTheme.cs',
        'tests/RevoHelper.App.Tests/Presentation/FanCurveChartMathTests.cs',
        'tests/RevoHelper.App.Tests/Presentation/AppThemeTests.cs',
        'src/RevoHelper.App/MainWindow.MonitorWindows.cs',
        'src/RevoHelper.App/Monitoring/ManualFrameTargetResolver.cs',
        'src/RevoHelper.App/Monitoring/PerformanceMonitorController.cs',
        'src/RevoHelper.App/Settings/MonitorProgramStore.cs',
        'src/RevoHelper.Core/Monitoring/FrameRateContracts.cs',
        'src/RevoHelper.Hardware.Windows/Monitoring/WindowsFrameRateSource.cs',
        'tests/RevoHelper.App.Tests/Monitoring/ManualFrameTargetResolverTests.cs',
        'tests/RevoHelper.App.Tests/Monitoring/MonitorProgramStoreTests.cs',
        'tests/RevoHelper.App.Tests/Monitoring/PerformanceMonitorControllerTests.cs',
        'tests/RevoHelper.Hardware.Windows.Tests/Monitoring/WindowsFrameRateSourceTests.cs')) {
    if ($required -cnotin $sourceEntries.Entry) { throw "源码包缺少本轮必要实现或测试：$required" }
}

Assert-EmptyOutput
# Directory.CreateDirectory treats brackets in a project or staging path literally.
if (-not (Test-Path -LiteralPath $releaseRoot)) { [void][IO.Directory]::CreateDirectory($releaseRoot) }
Assert-NoReparsePath $releaseRoot
$runtimeRoot = Join-Path $releaseRoot 'RevoHelper'
New-StagingDirectory $runtimeRoot
Copy-NewFile $publishedPath (Join-Path $runtimeRoot 'RevoHelper.exe')
Copy-NewFile (Join-Path $projectRoot $userReadme) (Join-Path $runtimeRoot '先阅读我-README.txt')
Copy-NewFile (Join-Path $projectRoot $changelog) (Join-Path $releaseRoot '更新日志-V1.1.2.md')

# Invoke only the reviewed notice builder on our own new staging child.
$noticeDirectory = Join-Path $releaseRoot ('.notice-' + [Guid]::NewGuid().ToString('N'))
New-StagingDirectory $noticeDirectory
$noticeTemporary = Join-Path $noticeDirectory 'Third-Party.txt'
try {
    & (Join-Path $PSScriptRoot 'Build-ThirdPartyNotice.ps1') -OutputPath $noticeTemporary -ProductLabel 'RevoHelper V1.1.2' -IncludePresentMon | Out-Null
    Copy-NewFile $noticeTemporary (Join-Path $runtimeRoot 'Third-Party.txt')
}
finally {
    if ((Get-RelativePathFrom $releaseRoot $noticeDirectory) -notmatch '^\.notice-[0-9a-f]{32}$') { throw '临时路径边界检查失败。' }
    Assert-NoReparsePath $noticeDirectory
    if ([IO.File]::Exists($noticeTemporary)) { [IO.File]::Delete($noticeTemporary) }
    if ([IO.Directory]::Exists($noticeDirectory)) { [IO.Directory]::Delete($noticeDirectory, $false) }
}
$runtimeEntries = @('RevoHelper.exe', '先阅读我-README.txt', 'Third-Party.txt') | ForEach-Object {
    [pscustomobject]@{ Source = (Join-Path $runtimeRoot $_); Entry = $_ }
}
$sourceEntries += [pscustomobject]@{ Source = (Join-Path $runtimeRoot 'Third-Party.txt'); Entry = 'Third-Party.txt' }
Assert-Entries $sourceEntries -PublicSource
$runtimeZip = Join-Path $releaseRoot $runtimeName
$sourceZip = Join-Path $releaseRoot $sourceName
Write-NewZip $runtimeZip $runtimeEntries
Write-NewZip $sourceZip $sourceEntries $sourcePrefix
Assert-ZipManifest $runtimeZip $runtimeEntries
Assert-ZipManifest $sourceZip $sourceEntries $sourcePrefix -PublicSource
[pscustomobject]@{ RuntimeDirectory = $runtimeRoot; RuntimeZip = $runtimeZip; SourceZip = $sourceZip;
    SourceFileCount = $sourceEntries.Count; Version = $version.ProductVersion; FileVersion = $version.FileVersion; PublishedToGitHub = $false }
