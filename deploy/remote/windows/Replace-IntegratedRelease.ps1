[CmdletBinding()]
param(
  [Parameter(Mandatory)]$Authorization,
  [Parameter(Mandatory)][System.IO.FileInfo[]]$Assets,
  [Parameter(Mandatory)][string]$NotesPath
)
$ErrorActionPreference = 'Stop'
$tag = $env:RELEASE_TAG
$repo = $env:GITHUB_REPOSITORY
$sha = $env:GITHUB_SHA
$ref = "refs/tags/$tag"
$id = $Authorization.releaseId
$oldSha = $Authorization.oldTagSha
if ($tag -cne 'v.2.0.0' -or $env:GITHUB_REF -cne 'refs/heads/master' -or
    $sha -cnotmatch '^[a-f0-9]{40}$' -or $oldSha -cnotmatch '^[a-f0-9]{40}$') {
  throw 'Replacement must use the authorized stable master revision.'
}

function Get-Release {
  $json = gh api "repos/$repo/releases/$id"
  if ($LASTEXITCODE -ne 0) { throw 'Could not read existing release.' }
  return $json | ConvertFrom-Json
}
function Test-Tag([string]$Expected) {
  $result = @(git ls-remote --tags origin $ref)
  if ($LASTEXITCODE -ne 0 -or $result.Count -ne 1 -or
      ($result[0] -split '\s+')[0] -cne $Expected) { throw "Release tag is not $Expected." }
}
function Set-AssetName([long]$AssetId, [string]$Name) {
  $reply = gh api --method PATCH "repos/$repo/releases/assets/$AssetId" -f "name=$Name" | ConvertFrom-Json
  if ($LASTEXITCODE -ne 0 -or $reply.name -cne $Name) { throw "Rename failed: $Name" }
}
function Verify-Asset($Entry, $File, [string]$Name) {
  $digest = 'sha256:' + (Get-FileHash -LiteralPath $File.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
  if ($Entry.name -cne $Name -or $Entry.state -ne 'uploaded' -or
      $Entry.size -ne $File.Length -or $Entry.digest -cne $digest) {
    throw "Asset verification failed: $Name"
  }
}
Test-Tag $oldSha
$release = Get-Release
if ($release.tag_name -cne $tag -or $release.draft -or $release.prerelease -or
    @($release.assets).Count -ne @($Authorization.assets).Count -or
    $Assets.Count -ne @($Authorization.assets).Count) { throw 'Release identity or asset count changed.' }
foreach ($expected in $Authorization.assets) {
  $original = @($release.assets | Where-Object id -EQ $expected.id)
  if ($original.Count -ne 1 -or $original[0].name -cne $expected.name -or
      $original[0].digest -cne $expected.digest -or $original[0].size -ne $expected.size -or
      @($Assets | Where-Object Name -CEQ $expected.name).Count -ne 1) {
    throw "Existing asset differs from authorization: $($expected.name)"
  }
}
$staging = Join-Path $env:RUNNER_TEMP ('release-replacement-' + $sha.Substring(0, 12))
New-Item -ItemType Directory -Path $staging -Force | Out-Null
$prefix = 'pending-' + $sha.Substring(0, 12) + '-'
$backup = 'previous-' + $oldSha.Substring(0, 12) + '-'
$records = [System.Collections.Generic.List[object]]::new()
foreach ($file in $Assets) {
  $expected = $Authorization.assets | Where-Object name -CEQ $file.Name
  $temp = Join-Path $staging ($prefix + $file.Name)
  Copy-Item -LiteralPath $file.FullName -Destination $temp
  gh release upload $tag $temp
  if ($LASTEXITCODE -ne 0) { throw "Staged upload failed; original assets unchanged: $($file.Name)" }
  $entry = @((Get-Release).assets | Where-Object name -CEQ ($prefix + $file.Name))
  if ($entry.Count -ne 1) { throw 'Missing staged asset.' }
  Verify-Asset $entry[0] $file ($prefix + $file.Name)
  $records.Add([pscustomobject]@{ File = $file; Old = $expected.id; New = $entry[0].id; OldRenamed = $false; NewRenamed = $false })
}
Test-Tag $oldSha
$tagMoved = $false
try {
  foreach ($record in $records) {
    Set-AssetName $record.Old ($backup + $record.File.Name)
    $record.OldRenamed = $true
    Set-AssetName $record.New $record.File.Name
    $record.NewRenamed = $true
  }
  $verified = Get-Release
  foreach ($record in $records) {
    $entry = @($verified.assets | Where-Object id -EQ $record.New)
    if ($entry.Count -ne 1) { throw 'Replacement asset disappeared.' }
    Verify-Asset $entry[0] $record.File $record.File.Name
  }
  git push ("--force-with-lease={0}:{1}" -f $ref, $oldSha) origin ("{0}:{1}" -f $sha, $ref)
  if ($LASTEXITCODE -ne 0) { throw 'Could not retarget authorized release tag.' }
  $tagMoved = $true
  Test-Tag $sha
  gh release edit $tag --notes-file $NotesPath --latest
  if ($LASTEXITCODE -ne 0) { throw 'Could not update release notes; original backups retained.' }
} catch {
  if (-not $tagMoved) {
    foreach ($record in $records) {
      if ($record.NewRenamed) { Set-AssetName $record.New ($prefix + $record.File.Name) }
      if ($record.OldRenamed) { Set-AssetName $record.Old $record.File.Name }
    }
  }
  throw
}
$final = Get-Release
if ($final.id -ne $id -or $final.tag_name -cne $tag -or $final.draft -or $final.prerelease) {
  throw 'Published replacement identity changed.'
}
foreach ($record in $records) {
  $entry = @($final.assets | Where-Object id -EQ $record.New)
  if ($entry.Count -ne 1) { throw 'Final asset disappeared.' }
  Verify-Asset $entry[0] $record.File $record.File.Name
}
Write-Host "Verified bilingual replacement $tag at $sha, release ID $id; previous assets retained for rollback."
