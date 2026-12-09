# Public off-air IQ verification; CC BY 4.0 CAMRAS / Dwingeloo Radio Telescope.
# The observation IDs are source provenance, not an assertion of successful SkyRoof decoding.
param([Parameter(Mandatory)][string]$Dsp, [string]$Destination = "artifacts/public-replay-corpus")
$ErrorActionPreference = "Stop"
$Dsp = (Resolve-Path $Dsp).Path
New-Item -ItemType Directory -Force -Path $Destination | Out-Null
$cases = @(
  @{ Id = "10736394"; Name = "ASRTU-1"; Norad = 61781; Utc = "2024-12-09T07:57:05Z"; Frequency = 435400000; Modulation = "BPSK"; Framing = "CCSDS"; Baud = 9600; FrameSize = 223; DifferentialMode = "differential"; Convolutional = "CCSDS"; RsBasis = "conventional"; RsMode = "on" },
  @{ Id = "12389865"; Name = "Geoscan-1"; Norad = 64880; Utc = "2025-09-16T15:00:06Z"; Frequency = 435970000; Modulation = "FSK"; Framing = "GEOSCAN"; Baud = 9600; FrameSize = 74; DifferentialMode = "auto"; Convolutional = ""; RsBasis = ""; RsMode = "" }
)
$summary = @()
foreach ($case in $cases) {
  $folder = Join-Path $Destination $case.Id
  New-Item -ItemType Directory -Force -Path $folder | Out-Null
  $iq = Join-Path $folder ("iq_" + $case.Id + ".raw")
  $url = "https://data.camras.nl/satnogs/iq_$($case.Id).raw"
  $result = [ordered]@{ satellite = $case.Name; norad = $case.Norad; observation = $case.Id; url = $url;
    license = "CC BY 4.0"; source = "CAMRAS / Dwingeloo Radio Telescope"; evidence = "real off-air IQ";
    observationUtc = $case.Utc; status = "not-run" }
  try {
    if (!(Test-Path $iq)) {
      Invoke-WebRequest -Uri $url -OutFile "$iq.partial" -TimeoutSec 600
      Move-Item "$iq.partial" $iq -Force
    }
    $result.bytes = (Get-Item $iq).Length
    if ($result.bytes -lt 1000000 -or $result.bytes % 4 -ne 0) { throw "Unexpected CS16 recording length." }
    $result.sha256 = (Get-FileHash $iq -Algorithm SHA256).Hash
    $request = @{
      input = @{ format = "cs16"; sampleRate = 48000 }
      profile = @{ enabled = $true; noradId = $case.Norad; satellite = $case.Name; downlinkHz = [string]$case.Frequency;
        modulation = $case.Modulation; framing = $case.Framing; baud = $case.Baud; input = "iq-cf32";
        frameSize = $case.FrameSize; differentialMode = $case.DifferentialMode; convolutional = $case.Convolutional;
        rsBasis = $case.RsBasis; rsMode = $case.RsMode; decodeMedia = $false }
      autoTune = $true; speed = 0
    }
    # Observation time is provenance only; exact first-sample UTC has not been independently established.
    $config = Join-Path $folder "request.json"
    $request | ConvertTo-Json -Depth 10 | Set-Content -Encoding utf8NoBOM $config
    & dotnet $Dsp --telemetry-replay-concurrent-benchmark $config $iq $folder 1
    if ($LASTEXITCODE -ne 0) { throw "Production replay exited with code $LASTEXITCODE." }
    $report = Get-Content (Join-Path $folder "concurrent-benchmark.json") -Raw | ConvertFrom-Json
    $result.frames = $report.channels[0].frames
    $result.crcValid = $report.channels[0].verified
    $result.packetTypes = $report.channels[0].packetTypes
    $result.status = if ($result.crcValid -gt 0) { "verified-link-frames" } else { "no-verified-frames" }
  } catch {
    $result.status = "error"
    $result.error = $_.Exception.Message
    Write-Warning "$($case.Name): $($result.error)"
  }
  $summary += [pscustomobject]$result
}
$summary | ConvertTo-Json -Depth 20 | Set-Content -Encoding utf8NoBOM (Join-Path $Destination "coverage.json")
$summary | Format-Table satellite, observation, status, crcValid
# An unavailable/undecoded recording is evidence of incomplete coverage, not a pass.
if ($summary.Where({$_.status -ne "verified-link-frames"}).Count -gt 0) { exit 1 }
