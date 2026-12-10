# Stress dataset: repeat a pinned real IQ excerpt byte-for-byte.
# This is not an uninterrupted real satellite pass, and repetition must not be counted
# as independent RF/packet coverage. No artificial UTC is assigned.
param([Parameter(Mandatory)][string]$Dsp, [string]$Corpus = "artifacts/unne1b-real-iq",
      [string]$Destination = "artifacts/replay-gigabyte", [long]$MinimumBytes = 1073741824)
$ErrorActionPreference = "Stop"
$Dsp = (Resolve-Path $Dsp).Path
New-Item -ItemType Directory -Force -Path $Destination | Out-Null
$source = Join-Path $Corpus "pass_t211s_type01.iq"
$clip = (Get-Item $source).Length
if ($clip -le 0 -or $clip % 8 -ne 0) { throw "Invalid CF32 source." }
$repeats = [long][Math]::Ceiling($MinimumBytes / [double]$clip)
$target = Join-Path $Destination "repeated-type01.cf32"
$sourceStream = [IO.File]::OpenRead((Resolve-Path $source))
$output = [IO.File]::Create([IO.Path]::GetFullPath($target))
try {
  for ($i = 0; $i -lt $repeats; $i++) { $sourceStream.Position = 0; $sourceStream.CopyTo($output) }
} finally { $sourceStream.Dispose(); $output.Dispose() }
if ((Get-Item $target).Length -ne $repeats * $clip) { throw "Incomplete stress recording." }
@{
  evidence = "repeated real IQ excerpt, synthetic repetition boundary"
  source = "N6RFM/HADESx-Decoder, pinned by fetch-unne1b-real-iq.ps1"
  sourceSha256 = (Get-FileHash $source -Algorithm SHA256).Hash
  bytes = (Get-Item $target).Length; repeatedClipBytes = $clip; repetitions = $repeats
} | ConvertTo-Json | Set-Content -Encoding utf8NoBOM (Join-Path $Destination "source.json")
$config = Join-Path $Destination "request.json"
@{
  input = @{ format = "cf32"; sampleRate = 50000 }
  profile = @{ enabled = $true; noradId = 101101; satellite = "UNNE-1B"; decoderProtocol = "unne1b";
    modulation = "FSK"; framing = "HADES"; baud = 200; deviationHz = 820; input = "iq-cf32"; decodeMedia = $false }
  offsetHz = -5289; speed = 0; autoTune = $false
} | ConvertTo-Json -Depth 10 | Set-Content -Encoding utf8NoBOM $config
foreach ($channels in @(1,2)) {
  $root = Join-Path $Destination ("channels-" + $channels)
  & dotnet $Dsp --telemetry-replay-concurrent-benchmark $config $target $root $channels
  if ($LASTEXITCODE -ne 0) { throw "$channels-channel production replay failed." }
  $report = Get-Content (Join-Path $root "concurrent-benchmark.json") -Raw | ConvertFrom-Json
  if ($report.channels.Count -ne $channels -or $report.channels.Where({$_.samples -ne $report.sourceBytes / 8 -or $_.verified -le 0}).Count -gt 0) {
    throw "Missing EOF consumption or verified off-air frames."
  }
  if ($channels -eq 1) { $baseline = $report.channels[0].verified; $digest = $report.channels[0].verifiedSha256 }
  elseif ($report.channels.Where({$_.verified -ne $baseline -or $_.verifiedSha256 -ne $digest}).Count -gt 0) {
    throw "Concurrent decoding changed verified frame count or ordered payload digest."
  }
  Write-Host "GB_REPLAY channels=$channels bytes=$($report.sourceBytes) wall=$($report.wallSeconds) aggregateRealtime=$($report.aggregateRealtimeMultiplier) peakWS=$($report.peakWorkingSetBytes)"
}
# Retain only results in uploaded artifacts; the repeated input is reproducible.
Remove-Item $target
