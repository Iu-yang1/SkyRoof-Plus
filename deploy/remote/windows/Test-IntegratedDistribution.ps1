[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Archive,
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-f]{40}$')][string]$Revision,
    [string]$ExternalInstallerDirectory
)
$ErrorActionPreference = 'Stop'
$root = Join-Path ([IO.Path]::GetTempPath()) ('skyroof-integrated-' + [guid]::NewGuid().ToString('N'))
try {
    $expected = @('client/SkyRoofSetup.exe','server/SkyRoof-Remote-Station-Setup.exe','README.zh-CN.md')
    $expectedArchive = $expected + 'manifest.json'
    $zip = [System.IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $Archive).Path)
    try {
        $files = @($zip.Entries | Where-Object { $_.Name } | ForEach-Object { $_.FullName.Replace('\','/') })
        if ($files.Count -ne $expectedArchive.Count) { throw 'Unexpected integrated ZIP file count.' }
        foreach ($name in $expectedArchive) {
            if (@($files | Where-Object { $_ -ceq $name }).Count -ne 1) {
                throw "Unexpected or duplicated ZIP entry: $name"
            }
        }
    } finally { $zip.Dispose() }
    Expand-Archive -LiteralPath $Archive -DestinationPath $root
    $manifest = Get-Content (Join-Path $root 'manifest.json') -Raw | ConvertFrom-Json
    if ($manifest.revision -cne $Revision) { throw 'Integrated revision mismatch.' }
    if (@($manifest.files).Count -ne $expected.Count) { throw 'Unexpected manifest entry count.' }
    foreach ($name in $expected) {
        $entry = @($manifest.files | Where-Object path -ceq $name)
        if ($entry.Count -ne 1) { throw "Missing or duplicate manifest entry: $name" }
        $path = Join-Path $root $name
        $digest = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($digest -cne $entry[0].sha256) { throw "Integrated asset hash mismatch: $name" }
        if ($ExternalInstallerDirectory -and $name.EndsWith('.exe')) {
            $external = Join-Path $ExternalInstallerDirectory ([IO.Path]::GetFileName($name))
            if ((Get-FileHash -LiteralPath $external -Algorithm SHA256).Hash.ToLowerInvariant() -cne $digest) {
                throw "Standalone installer differs from integrated installer: $name"
            }
        }
    }
    Write-Host "PASS: integrated archive revision $Revision and installer hashes verified."
} finally {
    if (Test-Path $root) { Remove-Item -LiteralPath $root -Recurse -Force }
}
