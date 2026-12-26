#Requires -Version 7.2
[CmdletBinding()]
param(
    [string]$InputDirectory = '',
    [ValidatePattern('^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$')]
    [string]$Repository = 'pearl-eye/StockMate',
    [string]$ReleaseTag = ''
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$repoRoot = Split-Path -Parent $PSScriptRoot
$pluginName = 'StockMate'
$displayName = 'StockMate'

if ([string]::IsNullOrWhiteSpace($InputDirectory)) {
    $InputDirectory = Join-Path $repoRoot 'artifacts/plugin'
}

$InputDirectory = (Resolve-Path -LiteralPath $InputDirectory).Path
$manifestPath = Join-Path $InputDirectory "$pluginName.json"
$manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json -AsHashtable

if ($manifest['InternalName'] -cne $pluginName -or $manifest['Name'] -cne $displayName -or $manifest['DalamudApiLevel'] -ne 15) {
    throw 'Expected InternalName StockMate, Name StockMate, and DalamudApiLevel 15.'
}

foreach ($field in @('WorkingPluginId', 'InstalledFromUrl', 'Disabled', 'Testing', 'ScheduledForDeletion', 'IsThirdParty')) {
    if ($manifest.Contains($field)) {
        throw "Installed-plugin state must not be distributed: $field"
    }
}

if ($manifest['RepoUrl']) { throw 'The plugin manifest must not advertise a homepage.' }
$version = [string]$manifest['AssemblyVersion']
if ($version -notmatch '^\d+\.\d+\.\d+\.\d+$') {
    throw "Expected four-part AssemblyVersion, got: $version"
}

function Normalize-Version([string]$text) {
    $parsed = [Version]$text
    '{0}.{1}.{2}.{3}' -f $parsed.Major, $parsed.Minor, [Math]::Max(0, $parsed.Build), [Math]::Max(0, $parsed.Revision)
}

[xml]$project = Get-Content -LiteralPath (Join-Path $repoRoot 'src/StockMate.csproj') -Raw
$projectVersion = [string]($project.Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1)
if ((Normalize-Version $projectVersion) -cne $version) {
    throw 'Project Version must match the built manifest AssemblyVersion.'
}

$assemblyPath = Join-Path $InputDirectory "$pluginName.dll"
$assembly = [Reflection.AssemblyName]::GetAssemblyName($assemblyPath)
$fileVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo($assemblyPath)
if ($assembly.Name -cne $pluginName -or $assembly.Version.ToString() -cne $version -or
    $fileVersion.FileVersion -cne $version) {
    throw 'DLL assembly and file versions must match the manifest.'
}

$stream = [IO.File]::OpenRead($assemblyPath)
$pe = [Reflection.PortableExecutable.PEReader]::new($stream)
try {
    if ($pe.PEHeaders.CoffHeader.Machine -ne [Reflection.PortableExecutable.Machine]::Amd64) {
        throw 'The plugin must target x64.'
    }
} finally {
    $pe.Dispose()
    $stream.Dispose()
}

$deps = Get-Content -LiteralPath (Join-Path $InputDirectory "$pluginName.deps.json") -Raw | ConvertFrom-Json -AsHashtable
$libraryKeys = @($deps['libraries'].Keys)
$allowedLibraryPrefixes = @(
    "$pluginName/",
    'AddonToolkit/',
    'AddonToolkit.Reference/',
    'FFXIVClientStructs.Expansion/',
    'FFXIVClientStructs.Expansion.Reference/'
)
foreach ($libKey in $libraryKeys) {
    $matched = $false
    foreach ($prefix in $allowedLibraryPrefixes) {
        if ($libKey.StartsWith($prefix, [StringComparison]::Ordinal)) {
            $matched = $true
            break
        }
    }
    if (-not $matched) {
        throw "Unexpected library in dependency manifest: $libKey"
    }
}
if (-not ($libraryKeys | Where-Object { $_.StartsWith("$pluginName/", [StringComparison]::Ordinal) })) {
    throw 'The dependency manifest must contain the plugin assembly entry.'
}

$expectedTag = "v$version"
if ([string]::IsNullOrWhiteSpace($ReleaseTag)) {
    $ReleaseTag = $expectedTag
}
elseif ($ReleaseTag -cnotmatch ('^' + [regex]::Escape($expectedTag) + '(-r[1-9][0-9]*)?$')) {
    throw "ReleaseTag '$ReleaseTag' must match '$expectedTag' with an optional revision such as '-r1'."
}

$rootFiles = [Collections.Generic.List[string]]::new()
$rootFiles.Add("$pluginName.dll")
$rootFiles.Add("$pluginName.json")
$rootFiles.Add("$pluginName.deps.json")

foreach ($bundledLib in @('AddonToolkit', 'FFXIVClientStructs.Expansion')) {
    $needsLib = [bool]($libraryKeys | Where-Object { $_.StartsWith("$bundledLib/", [StringComparison]::Ordinal) })
    if ($needsLib) {
        $dllName = "$bundledLib.dll"
        $dllPath = Join-Path $InputDirectory $dllName
        if (-not [IO.File]::Exists($dllPath)) {
            throw "Missing required bundled assembly: $dllName"
        }
        $rootFiles.Add($dllName)
    }
}

$files = [Collections.Generic.List[string]]::new()
foreach ($f in $rootFiles) {
    $files.Add($f)
}

$assetsDir = Join-Path $InputDirectory 'Assets'
if ([IO.Directory]::Exists($assetsDir)) {
    foreach ($asset in (Get-ChildItem -LiteralPath $assetsDir -Recurse -File -Filter '*.webp')) {
        $rel = [IO.Path]::GetRelativePath($InputDirectory, $asset.FullName).Replace('\', '/')
        $files.Add($rel)
    }
}

$sortedFiles = @($files | Sort-Object -CaseSensitive)
$artifacts = Join-Path $repoRoot 'artifacts'
$packageDirectory = Join-Path $artifacts $pluginName
if ([IO.Directory]::Exists($packageDirectory)) {
    Remove-Item -LiteralPath $packageDirectory -Recurse -Force
}
[IO.Directory]::CreateDirectory($packageDirectory) | Out-Null

foreach ($relPath in $sortedFiles) {
    $srcPath = Join-Path $InputDirectory $relPath
    $dstPath = Join-Path $packageDirectory $relPath
    [IO.Directory]::CreateDirectory((Split-Path -Parent $dstPath)) | Out-Null
    Copy-Item -LiteralPath $srcPath -Destination $dstPath -Force
}

$zipPath = Join-Path $artifacts 'latest.zip'
$fileStream = [IO.File]::Open($zipPath, [IO.FileMode]::Create)
$zip = [IO.Compression.ZipArchive]::new($fileStream, [IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($relPath in $sortedFiles) {
        $entry = $zip.CreateEntry($relPath, [IO.Compression.CompressionLevel]::Optimal)
        $entry.LastWriteTime = [DateTimeOffset]::new(2000, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
        $source = [IO.File]::OpenRead((Join-Path $packageDirectory $relPath))
        $destination = $entry.Open()
        try { $source.CopyTo($destination) } finally { $destination.Dispose(); $source.Dispose() }
    }
} finally {
    $zip.Dispose()
    $fileStream.Dispose()
}

$zip = [IO.Compression.ZipFile]::OpenRead($zipPath)
try {
    if ($zip.Entries.Count -ne $sortedFiles.Count) {
        throw "ZIP entry count mismatch: expected $($sortedFiles.Count), got $($zip.Entries.Count)."
    }

    foreach ($entry in $zip.Entries) {
        if ($entry.FullName -cnotin $sortedFiles) {
            throw "Unexpected ZIP entry: $($entry.FullName)"
        }

        $source = $entry.Open()
        try { $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($source)) } finally { $source.Dispose() }
        if ($hash -cne (Get-FileHash -LiteralPath (Join-Path $InputDirectory $entry.FullName) -Algorithm SHA256).Hash) {
            throw "ZIP entry differs from its build input: $($entry.FullName)"
        }
    }
} finally {
    $zip.Dispose()
}

$repoEntry = [ordered]@{}
foreach ($key in $manifest.Keys) {
    $repoEntry[$key] = $manifest[$key]
}

$repoEntry['IconUrl'] = "https://raw.githubusercontent.com/$Repository/main/images/icon.png"
$download = "https://github.com/$Repository/releases/download/$ReleaseTag/latest.zip"
$repoEntry['DownloadLinkInstall'] = $download
$repoEntry['DownloadLinkUpdate'] = $download
$repoEntry['DownloadLinkTesting'] = $download
$repoEntry['DownloadCount'] = 0
$repoEntry['LastUpdate'] = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()

$utf8 = [Text.UTF8Encoding]::new($false)
$repoPath = Join-Path $artifacts 'repo.json'
[IO.File]::WriteAllText($repoPath, (ConvertTo-Json -InputObject @($repoEntry) -Depth 32) + "`n", $utf8)

$checksumPath = Join-Path $artifacts 'SHA256SUMS'
$lines = foreach ($name in @('latest.zip', 'repo.json')) {
    '{0}  {1}' -f (Get-FileHash -LiteralPath (Join-Path $artifacts $name) -Algorithm SHA256).Hash.ToLowerInvariant(), $name
}

[IO.File]::WriteAllText($checksumPath, ($lines -join "`n") + "`n", $utf8)
Write-Host "Validated $displayName $version; packaged $($sortedFiles.Count) files without host assemblies."
[pscustomobject]@{
    Version = $version
    ReleaseTag = $ReleaseTag
    ZipPath = $zipPath
    RepositoryPath = $repoPath
    ChecksumPath = $checksumPath
}
