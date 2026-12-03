$ErrorActionPreference = 'Stop'
$root = 'artifacts/release'
$version = ([xml](Get-Content Directory.Build.props -Raw)).Project.PropertyGroup.Version
$integrated = Join-Path $root "SkyRoof-$version-Integrated-win-x64.zip"
./deploy/remote/windows/Test-IntegratedDistribution.ps1 -Archive $integrated -Revision $env:GITHUB_SHA -ExternalInstallerDirectory $root
$raw = Join-Path $root "SkyRoof-$version-Station-win-x64.zip"
$expanded = Join-Path $env:RUNNER_TEMP 'remote-release-payload'
Expand-Archive -Path $raw -DestinationPath $expanded
$revision = ./deploy/remote/windows/Test-RemotePackage.ps1 -PackageRoot $expanded
if ($revision -cne $env:GITHUB_SHA) { throw 'Station package revision mismatch.' }
$files = Get-ChildItem $root -File | Sort-Object Name
$files | ForEach-Object { "{0}  {1}" -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(), $_.Name } |
  Set-Content (Join-Path $root 'SHA256SUMS.txt') -Encoding utf8NoBOM
$notes = "SkyRoof Plus integrated release $env:RELEASE_TAG. Source: $env:GITHUB_SHA. Passed Windows desktop tests, packaged Station/Host/Media/DSP integration, Chromium, Device CAT simulation and pinned aislop. Unsigned installers; real RF, mechanical rotator and Internet deployment require operator acceptance."
$assets = @(Get-ChildItem $root -File | Sort-Object Name)
# Keep a failed upload private. Never expose a partially populated release.
$stable = $env:RELEASE_TAG -ceq "v.$version" -and $version -match '^2\.[0-9]+\.[0-9]+
$kind = if ($stable) { '--prerelease=false' } else { '--prerelease' }
$notesPath = Join-Path $env:RUNNER_TEMP 'skyroof-release-notes.md'
if ($stable) {
  $versioned = Get-Content -LiteralPath 'RELEASE_NOTES.md' -Raw
  if (-not $versioned.StartsWith("# SkyRoof-Plus $env:RELEASE_TAG")) { throw 'Versioned notes mismatch.' }
  $currentNotes = ($versioned -split '(?m)^---\s*$', 2)[0].Trim()
  "$currentNotes`n`n$notes" | Set-Content -LiteralPath $notesPath -Encoding utf8NoBOM
} else {
  $notes | Set-Content -LiteralPath $notesPath -Encoding utf8NoBOM
}
$request = Get-Content deploy/remote/rc-request.json -Raw | ConvertFrom-Json
if ($env:RELEASE_TAG -ceq 'v.2.0.0' -and $request.tag -ceq $env:RELEASE_TAG -and $null -ne $request.replacement) {
  ./deploy/remote/windows/Replace-IntegratedRelease.ps1 -Authorization $request.replacement -Assets $assets -NotesPath $notesPath
  return
}
gh release create $env:RELEASE_TAG --target $env:GITHUB_SHA --draft $kind --latest=false --title "SkyRoof Plus $env:RELEASE_TAG" --notes-file $notesPath
if ($LASTEXITCODE -ne 0) { throw 'GitHub draft creation failed.' }
$paths = @($assets | ForEach-Object FullName)
gh release upload $env:RELEASE_TAG @paths
if ($LASTEXITCODE -ne 0) { throw 'Release upload failed; draft retained for inspection.' }
$id = gh release view $env:RELEASE_TAG --json databaseId --jq .databaseId
if ($LASTEXITCODE -ne 0 -or $id -notmatch '^[0-9]+$') { throw 'Cannot identify uploaded draft.' }
$remote = gh api "repos/$env:GITHUB_REPOSITORY/releases/$id" | ConvertFrom-Json
if ($LASTEXITCODE -ne 0 -or -not $remote.draft -or $remote.target_commitish -cne $env:GITHUB_SHA) { throw 'Draft identity mismatch.' }
if (@($remote.assets).Count -ne $assets.Count) { throw 'Uploaded asset count mismatch.' }
foreach ($asset in $assets) {
  $uploaded = @($remote.assets | Where-Object name -CEQ $asset.Name)
  $digest = 'sha256:' + (Get-FileHash $asset.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
  if ($uploaded.Count -ne 1 -or $uploaded[0].state -ne 'uploaded' -or $uploaded[0].size -ne $asset.Length -or $uploaded[0].digest -cne $digest) {
    throw "Uploaded asset verification failed: $($asset.Name)"
  }
}
# Only the explicitly superseded development branches are eligible.
# Fetch their current heads, verify ancestry, and use a lease on deletion.
git fetch --no-tags --unshallow origin master
if ($LASTEXITCODE -ne 0) {
  git fetch --no-tags origin master
  if ($LASTEXITCODE -ne 0) { throw 'Cannot verify master ancestry for branch cleanup.' }
}
foreach ($branch in @('feature/remote-v1-final-batch-20261202', 'feature/remote-v1-multiprocess-foundation')) {
  $ref = "refs/heads/$branch"
  $remoteRef = @(git ls-remote --heads origin $ref)
  if ($LASTEXITCODE -ne 0) { throw "Cannot inspect $branch." }
  if ($remoteRef.Count -eq 0) { continue }
  $tip = ($remoteRef[0] -split '\s+')[0]
  git fetch --no-tags origin $ref
  if ($LASTEXITCODE -ne 0) { throw "Cannot fetch $branch." }
  git merge-base --is-ancestor $tip $env:GITHUB_SHA
  if ($LASTEXITCODE -eq 1) { Write-Warning "Retaining unmerged branch $branch."; continue }
  if ($LASTEXITCODE -ne 0) { throw "Cannot verify ancestry of $branch." }
  git push "--force-with-lease=${ref}:$tip" origin ":${ref}"
  if ($LASTEXITCODE -ne 0) { Write-Warning "Could not delete $branch; it may have changed or be protected." }
}
if ($stable) {
  gh release edit $env:RELEASE_TAG --draft=false --prerelease=false --latest
} else {
  gh release edit $env:RELEASE_TAG --draft=false --prerelease --latest=false
}
if ($LASTEXITCODE -ne 0) { throw 'Publishing the verified draft failed.' }

$kind = if ($stable) { '--prerelease=false' } else { '--prerelease' }
$notesPath = Join-Path $env:RUNNER_TEMP 'skyroof-release-notes.md'
if ($stable) {
  $versioned = Get-Content -LiteralPath 'RELEASE_NOTES.md' -Raw
  if (-not $versioned.StartsWith("# SkyRoof-Plus $env:RELEASE_TAG")) { throw 'Versioned notes mismatch.' }
  $currentNotes = ($versioned -split '(?m)^---\s*$', 2)[0].Trim()
  "$currentNotes`n`n$notes" | Set-Content -LiteralPath $notesPath -Encoding utf8NoBOM
} else {
  $notes | Set-Content -LiteralPath $notesPath -Encoding utf8NoBOM
}
$request = Get-Content deploy/remote/rc-request.json -Raw | ConvertFrom-Json
if ($stable -and $null -ne $request.replacement) {
  ./deploy/remote/windows/Replace-IntegratedRelease.ps1 -Authorization $request.replacement -Assets $assets -NotesPath $notesPath
  return
}
gh release create $env:RELEASE_TAG --target $env:GITHUB_SHA --draft $kind --latest=false --title "SkyRoof Plus $env:RELEASE_TAG" --notes-file $notesPath
if ($LASTEXITCODE -ne 0) { throw 'GitHub draft creation failed.' }
$paths = @($assets | ForEach-Object FullName)
gh release upload $env:RELEASE_TAG @paths
if ($LASTEXITCODE -ne 0) { throw 'Release upload failed; draft retained for inspection.' }
$id = gh release view $env:RELEASE_TAG --json databaseId --jq .databaseId
if ($LASTEXITCODE -ne 0 -or $id -notmatch '^[0-9]+$') { throw 'Cannot identify uploaded draft.' }
$remote = gh api "repos/$env:GITHUB_REPOSITORY/releases/$id" | ConvertFrom-Json
if ($LASTEXITCODE -ne 0 -or -not $remote.draft -or $remote.target_commitish -cne $env:GITHUB_SHA) { throw 'Draft identity mismatch.' }
if (@($remote.assets).Count -ne $assets.Count) { throw 'Uploaded asset count mismatch.' }
foreach ($asset in $assets) {
  $uploaded = @($remote.assets | Where-Object name -CEQ $asset.Name)
  $digest = 'sha256:' + (Get-FileHash $asset.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
  if ($uploaded.Count -ne 1 -or $uploaded[0].state -ne 'uploaded' -or $uploaded[0].size -ne $asset.Length -or $uploaded[0].digest -cne $digest) {
    throw "Uploaded asset verification failed: $($asset.Name)"
  }
}
# Only the explicitly superseded development branches are eligible.
# Fetch their current heads, verify ancestry, and use a lease on deletion.
git fetch --no-tags --unshallow origin master
if ($LASTEXITCODE -ne 0) {
  git fetch --no-tags origin master
  if ($LASTEXITCODE -ne 0) { throw 'Cannot verify master ancestry for branch cleanup.' }
}
foreach ($branch in @('feature/remote-v1-final-batch-20261202', 'feature/remote-v1-multiprocess-foundation')) {
  $ref = "refs/heads/$branch"
  $remoteRef = @(git ls-remote --heads origin $ref)
  if ($LASTEXITCODE -ne 0) { throw "Cannot inspect $branch." }
  if ($remoteRef.Count -eq 0) { continue }
  $tip = ($remoteRef[0] -split '\s+')[0]
  git fetch --no-tags origin $ref
  if ($LASTEXITCODE -ne 0) { throw "Cannot fetch $branch." }
  git merge-base --is-ancestor $tip $env:GITHUB_SHA
  if ($LASTEXITCODE -eq 1) { Write-Warning "Retaining unmerged branch $branch."; continue }
  if ($LASTEXITCODE -ne 0) { throw "Cannot verify ancestry of $branch." }
  git push "--force-with-lease=${ref}:$tip" origin ":${ref}"
  if ($LASTEXITCODE -ne 0) { Write-Warning "Could not delete $branch; it may have changed or be protected." }
}
if ($stable) {
  gh release edit $env:RELEASE_TAG --draft=false --prerelease=false --latest
} else {
  gh release edit $env:RELEASE_TAG --draft=false --prerelease --latest=false
}
if ($LASTEXITCODE -ne 0) { throw 'Publishing the verified draft failed.' }
