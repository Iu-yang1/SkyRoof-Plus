# Public off-air IQ verification; CC BY 4.0 CAMRAS / Dwingeloo Radio Telescope.
# The observation IDs are source provenance, not an assertion of successful SkyRoof decoding.
param([Parameter(Mandatory)][string]$Dsp,
      [string]$Destination = "artifacts/public-replay-corpus",
      [string]$ReferenceReport,
      [switch]$RequireAllSatellitesVerified)
$ErrorActionPreference = "Stop"
$Dsp = (Resolve-Path $Dsp).Path
New-Item -ItemType Directory -Force -Path $Destination | Out-Null
$cases = @(
  @{ Id = "10736394"; Name = "ASRTU-1"; Norad = 61781; Utc = "2024-12-09T07:57:05Z"; Frequency = 435400000; Modulation = "BPSK"; Framing = "CCSDS"; Baud = 9600; FrameSize = 223; DifferentialMode = "differential"; Convolutional = "CCSDS"; RsBasis = "conventional"; RsMode = "on" },
  @{ Id = "12389865"; Name = "Geoscan-1"; Norad = 64880; Utc = "2025-09-16T15:00:06Z"; Frequency = 435970000; Modulation = "FSK"; Framing = "GEOSCAN"; Baud = 9600; FrameSize = 74; DifferentialMode = "auto"; Convolutional = ""; RsBasis = ""; RsMode = "" }
)
# Companion recordings from the same listed observation time are separate inputs.
$companions = @(
  ($cases[0].Clone()), ($cases[1].Clone())
)
$companions[0].Id = "10736393"
$companions[1].Id = "12389866"
$cases += $companions
$reference = @{}
if ($ReferenceReport) {
  foreach ($item in @(Get-Content $ReferenceReport -Raw | ConvertFrom-Json)) {
    if ($reference.ContainsKey($item.observation)) { throw "Duplicate reference observation." }
    if ($item.exitCode -ne 0 -or $item.error) { throw "Reference decoder failed for $($item.observation)." }
    if ($null -eq $item.referencePackets -or $null -eq $item.referenceHex) { throw "Incomplete reference result." }
    if ($item.referencePackets -lt 0 -or ($item.referencePackets -gt 0 -and $item.referenceHex.Count -eq 0)) {
      throw "Invalid reference packet evidence."
    }
    $reference[$item.observation] = $item
  }
}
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
    $ref = $null
    $expectedHex = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    if ($ReferenceReport) {
      if (!$reference.ContainsKey($case.Id)) { throw "Reference observation missing." }
      $ref = $reference[$case.Id]
      if ($ref.satellite -ne $case.Name -or $ref.sampleRate -ne 48000 -or
          $ref.bytes -ne $result.bytes -or $ref.sha256 -ne $result.sha256) {
        throw "Reference and production recording identity mismatch."
      }
      foreach ($hex in $ref.referenceHex) { [void]$expectedHex.Add($hex) }
      $result.referencePackets = $ref.referencePackets
    }
    $result.matchedReferenceFrames = 0
    $request = @{
      input = @{ format = "cs16"; sampleRate = 48000 }
      profile = @{ enabled = $true; noradId = $case.Norad; satellite = $case.Name; downlinkHz = [string]$case.Frequency;
        modulation = $case.Modulation; framing = $case.Framing; baud = $case.Baud; input = "iq-cf32";
        frameSize = $case.FrameSize; differentialMode = $case.DifferentialMode; convolutional = $case.Convolutional;
        rsBasis = $case.RsBasis; rsMode = $case.RsMode; decodeMedia = $false }
      autoTune = $true; speed = 0
    }
    # Observation time is provenance only; exact first-sample UTC has not been independently established.
    # Do not assume a strongest occupied-band estimate represents the target.
    # SatNOGS baseband may already be Doppler-corrected; also test conjugate IQ
    # and the GFSK pulse-shape hypothesis for GEOSCAN (same CRC/framing).
    $trials = @(
      @{ Name = "auto"; Auto = $true; Conjugate = $false; Modulation = $case.Modulation },
      @{ Name = "center"; Auto = $false; Conjugate = $false; Modulation = $case.Modulation },
      @{ Name = "center-conjugate"; Auto = $false; Conjugate = $true; Modulation = $case.Modulation },
      @{ Name = "auto-conjugate"; Auto = $true; Conjugate = $true; Modulation = $case.Modulation }
    )
    if ($case.Framing -eq "GEOSCAN") {
      $trials += @(
        @{ Name = "gfsk-center"; Auto = $false; Conjugate = $false; Modulation = "GFSK" },
        @{ Name = "gfsk-auto"; Auto = $true; Conjugate = $false; Modulation = "GFSK" }
      )
    }
    $result.trials = @()
    $result.crcValid = 0
    $result.status = "no-verified-frames"
    foreach ($trial in $trials) {
      $trialRoot = Join-Path $folder $trial.Name
      New-Item -ItemType Directory -Force -Path $trialRoot | Out-Null
      $request.autoTune = $trial.Auto
      $request.conjugate = $trial.Conjugate
      $request.profile.modulation = $trial.Modulation
      $config = Join-Path $trialRoot "request.json"
      $request | ConvertTo-Json -Depth 10 | Set-Content -Encoding utf8NoBOM $config
      & dotnet $Dsp --telemetry-replay-concurrent-benchmark $config $iq $trialRoot 1
      if ($LASTEXITCODE -ne 0) { throw "Production replay $($trial.Name) exited with code $LASTEXITCODE." }
      $report = Get-Content (Join-Path $trialRoot "concurrent-benchmark.json") -Raw | ConvertFrom-Json
      $channel = $report.channels[0]
      $matched = 0
      if ($expectedHex.Count -gt 0) {
        $raw = Join-Path $channel.archive "raw-frames.jsonl"
        foreach ($line in [IO.File]::ReadLines([IO.Path]::GetFullPath($raw))) {
          $frame = $line | ConvertFrom-Json
          if ($frame.crcValid -eq $true -and $frame.innerTransport -ne $true -and $expectedHex.Contains([string]$frame.hex)) {
            $matched++
          }
        }
      }
      $result.matchedReferenceFrames = [Math]::Max($result.matchedReferenceFrames, $matched)
      $result.trials += [pscustomobject]@{ name = $trial.Name; frames = $channel.frames; crcValid = $channel.verified; packetTypes = $channel.packetTypes; matchedReferenceFrames = $matched }
      if ($channel.verified -gt 0) {
        $result.frames = $channel.frames
        $result.crcValid = $channel.verified
        $result.packetTypes = $channel.packetTypes
        $result.selectedTrial = $trial.Name
        if (!$ReferenceReport -or $expectedHex.Count -eq 0 -or $matched -gt 0) {
          $result.status = if (!$ReferenceReport) { "verified-link-frames" } elseif ($matched -gt 0) { "reference-matched" } else { "production-only-unconfirmed" }
          break
        }
      }
    }
    if ($ReferenceReport -and $result.status -eq "no-verified-frames") {
      $result.status = if ($expectedHex.Count -gt 0) { "reference-positive-missed" } else { "reference-and-production-zero" }
    }
  } catch {
    $result.status = "error"
    $result.error = $_.Exception.Message
    Write-Warning "$($case.Name): $($result.error)"
  }
  $summary += [pscustomobject]$result
}
$summary | ConvertTo-Json -Depth 20 | Set-Content -Encoding utf8NoBOM (Join-Path $Destination "coverage.json")
$summary | Format-Table satellite, observation, status, crcValid
# An unknown recording is not a positive regression fixture. Zero/zero is
# explicitly inconclusive; failures to download, reference errors, mismatches
# and missed reference-positive frames remain fatal.
if (!$ReferenceReport) {
  if ($summary.Where({$_.status -ne "verified-link-frames"}).Count -gt 0) { exit 1 }
} else {
  $unverified = @($summary.Where({$_.status -in @("reference-and-production-zero", "production-only-unconfirmed")}))
  foreach ($item in $unverified) {
    Write-Warning "RF coverage unverified: $($item.satellite) observation $($item.observation), $($item.status)"
  }
  if ($env:GITHUB_STEP_SUMMARY) {
    "### Public IQ reference comparison (not a universal coverage claim)" | Add-Content $env:GITHUB_STEP_SUMMARY
    "| Satellite | Observation | Reference packets | SkyRoof matched | Status |" | Add-Content $env:GITHUB_STEP_SUMMARY
    "|---|---|---:|---:|---|" | Add-Content $env:GITHUB_STEP_SUMMARY
    foreach ($item in $summary) {
      "| $($item.satellite) | $($item.observation) | $($item.referencePackets) | $($item.matchedReferenceFrames) | $($item.status) |" | Add-Content $env:GITHUB_STEP_SUMMARY
    }
  }
  if ($summary.Where({$_.status -in @("error", "reference-positive-missed")}).Count -gt 0) { exit 1 }
  if ($RequireAllSatellitesVerified) {
    foreach ($group in ($summary | Group-Object satellite)) {
      if (!$group.Group.Where({$_.status -eq "reference-matched"}).Count) {
        Write-Error "No reference-confirmed real IQ for $($group.Name)."
      }
    }
  }
}
