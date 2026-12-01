[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^[A-Za-z0-9-]{1,32}$')][string]$StationId,
    [Parameter(Mandatory)][string]$PackageRoot,
    [Parameter(Mandatory)][string]$DataRoot,
    [Parameter(Mandatory)][string]$Template,
    [Parameter(Mandatory)][string]$Output,
    [ValidateRange(1024,65535)][int]$HttpPort = 8076,
    [ValidateRange(0,65535)][int]$NativeGrpcPort = 0,
    [switch]$ProtectState,
    [string]$ServiceAccount = 'S-1-5-18',
    [string[]]$DesktopOperatorSid = @(),
    [switch]$GlobalSignalBus,
    [ValidateSet('1','2')][string]$SignalBusProtocol = '1',
    [string[]]$SignalBusReaderSid = @(),
    [switch]$Force
)
$ErrorActionPreference = 'Stop'
if ($NativeGrpcPort -ne 0 -and ($NativeGrpcPort -lt 1024 -or $NativeGrpcPort -eq $HttpPort)) { throw 'Native gRPC port must be 1024-65535 and distinct from HTTP.' }
$StationId = $StationId.ToLowerInvariant()
$package = (Resolve-Path -LiteralPath $PackageRoot).Path
$state = Join-Path ([IO.Path]::GetFullPath($DataRoot)) $StationId
$config = Get-Content -LiteralPath $Template -Raw | ConvertFrom-Json -AsHashtable
$expected = @('Device','Station','Media','Dsp','Host')
$names = @($config.Processes | ForEach-Object Name)
if ($names.Count -ne $expected.Count -or @($expected | Where-Object { $_ -notin $names }).Count) { throw 'Expected one of each managed process.' }
if ((Test-Path -LiteralPath $Output) -and -not $Force) { throw 'Output exists; use -Force to replace deliberately.' }
$ns = 'skyroof-' + $StationId.ToLowerInvariant()
$config.DiagnosticsFile = Join-Path $state 'supervisor-status.json'
$mediaEnv = ($config.Processes | Where-Object Name -eq Media).Environment
$rxChannels = if ($mediaEnv -and $mediaEnv.SKYROOF_RX_AUDIO_CHANNELS) { [string]$mediaEnv.SKYROOF_RX_AUDIO_CHANNELS } else { '1' }
if ($rxChannels -notin @('1','2')) { throw 'RX audio channels must be 1 or 2.' }
$shared = @{
    SKYROOF_RX_AUDIO_CHANNELS = $rxChannels
    SKYROOF_SIGNALBUS_PROTOCOL = $SignalBusProtocol
    SKYROOF_STATION_ID = $StationId
    SKYROOF_DEVICE_PIPE = "$ns-device"
    SKYROOF_STATION_PIPE = "$ns-station"
    SKYROOF_MEDIA_PIPE = "$ns-media"
    SKYROOF_DSP_PIPE = "$ns-dsp"
    SKYROOF_RX_AUDIO_BUS = "$ns-rx"
    SKYROOF_IQ_RECORD_BUS = "$ns-iq-record"
    SKYROOF_RAW_IQ_BUS = "$ns-raw-iq"
    SKYROOF_AF_SPECTRUM_BUS = "$ns-af"
    SKYROOF_RF_SCOPE_BUS = "$ns-rf"
    SKYROOF_FT4_RESULTS_BUS = "$ns-ft4"
    SKYROOF_CW_RESULTS_BUS = "$ns-cw"
    SKYROOF_Q65_RESULTS_BUS = "$ns-q65"
    SKYROOF_NATIVE_DIGITAL_RESULTS_BUS = "$ns-native-digital"
    SKYROOF_TELEMETRY_RESULTS_BUS = "$ns-telemetry"
    SKYROOF_TELEMETRY_ARCHIVE_DIRECTORY = Join-Path $state 'telemetry'
}
if ($GlobalSignalBus) {
    $shared.SKYROOF_SIGNALBUS_SCOPE = 'global'
    $shared.SKYROOF_SIGNALBUS_READER_SIDS = @($SignalBusReaderSid | ForEach-Object { ([System.Security.Principal.SecurityIdentifier]::new($_)).Value } | Select-Object -Unique) -join ';'
}
foreach ($process in $config.Processes) {
    $part = $process.Name
    $directory = Join-Path $package $part
    $dll = Join-Path $directory "SkyRoof.Remote.$part.dll"
    if (-not (Test-Path -LiteralPath $dll -PathType Leaf)) { throw "Package component missing: $part" }
    $process.Executable = 'dotnet'
    $process.Arguments = @($dll)
    $process.WorkingDirectory = $directory
    if (-not $process.Environment) { $process.Environment = @{} }
    foreach ($key in $shared.Keys) { $process.Environment[$key] = $shared[$key] }
    switch ($part) {
        Device {
            $process.Environment.SKYROOF_DEVICE_PTT_JOURNAL = Join-Path $state 'ptt.json'
            $process.Environment.SKYROOF_TIMED_TX_DIRECTORY = Join-Path $state 'timed-tx'
        }
        Station {
            $process.Environment.SKYROOF_SDR_BRIDGE_PATH = Join-Path $package 'tools/SdrBridge/SkyRoof.Remote.SdrBridge.exe'
            if ($DesktopOperatorSid.Count -gt 0) {
                $sids = @($DesktopOperatorSid | ForEach-Object { ([System.Security.Principal.SecurityIdentifier]::new($_)).Value } | Select-Object -Unique)
                $process.Environment.SKYROOF_STATION_PIPE_CLIENT_SIDS = $sids -join ';'
            }
            $process.Environment.SKYROOF_TRACKING_JOB_FILE = Join-Path $state 'tracking.json'
            $process.Environment.SKYROOF_TARGET_GROUP_FILE = Join-Path $state 'target-groups.pb'
            $process.Environment.SKYROOF_SUPERVISOR_DIAGNOSTICS = $config.DiagnosticsFile
            $process.Environment.SKYROOF_LOGBOOK_DIRECTORY = Join-Path $state 'logbook'
            $process.Environment.SKYROOF_RECORDING_DIRECTORY = Join-Path $state 'recordings'
            $process.Environment.SKYROOF_AUTO_QSO_DIRECTORY = Join-Path $state 'auto-qso'
            $hostEnv = ($config.Processes | Where-Object Name -eq Host).Environment
            foreach ($delay in @('SKYROOF_FT4_TX_DELAY_MS','SKYROOF_Q65_TX_DELAY_MS','SKYROOF_FT8_TX_DELAY_MS','SKYROOF_MSK144_TX_DELAY_MS','SKYROOF_WSPR_TX_DELAY_MS')) {
                if ($hostEnv -and $hostEnv.ContainsKey($delay)) { $process.Environment[$delay] = [string]$hostEnv[$delay] }
            }
            $process.Environment.SKYROOF_SATELLITE_CATALOG = Join-Path $state 'Satellites.json'
            $process.Environment.SKYROOF_ISS_OEM_PATH = Join-Path $state 'ISS.OEM_J2K_EPH.txt'
            $process.Environment.SKYROOF_OREKIT_DATA = Join-Path $state 'orekit-data'
        }
        Dsp {
            $process.Environment.SKYROOF_CW_HISTORY_DIRECTORY = Join-Path $state 'cw-history'
            $process.Environment.SKYROOF_TELEMETRY_ARCHIVE_DIRECTORY = Join-Path $state 'telemetry'
            $process.Environment.SKYROOF_CW_MODEL_DIRECTORY = Join-Path $state 'cwmodel'
        }
        Host {
            $process.Environment.ASPNETCORE_URLS = "http://127.0.0.1:$HttpPort"
            if ($NativeGrpcPort -ne 0) {
                $process.Environment.Kestrel__Endpoints__Web__Url = "http://127.0.0.1:$HttpPort"
                $process.Environment.Kestrel__Endpoints__Web__Protocols = "Http1"
                $process.Environment.Kestrel__Endpoints__Native__Url = "http://127.0.0.1:$NativeGrpcPort"
                $process.Environment.Kestrel__Endpoints__Native__Protocols = "Http2"
            }
            $process.Environment.SKYROOF_AUTH_DB = Join-Path $state 'station-users.db'
            $process.Environment.SKYROOF_AUTH_KEYS_DIRECTORY = Join-Path $state 'auth-keys'
        }
    }
}
New-Item -ItemType Directory -Force -Path $state | Out-Null
$outputPath = [IO.Path]::GetFullPath($Output)
if ($ProtectState) {
    $prefix = $state.TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
    if (-not $outputPath.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Protected configuration must be stored inside its own station data directory.'
    }
    & "$PSScriptRoot/Protect-StationState.ps1" -Directory $state -ServiceAccount $ServiceAccount
}
New-Item -ItemType Directory -Force -Path ([IO.Path]::GetDirectoryName($outputPath)) | Out-Null
$temp = "$outputPath.$([guid]::NewGuid().ToString('N')).part"
try {
    $config | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath $temp -Encoding utf8NoBOM
    [IO.File]::Move($temp, $outputPath, [bool]$Force)
} finally { if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp -Force } }
Write-Host "Station $StationId configuration created: $outputPath"
