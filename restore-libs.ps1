<#
.SYNOPSIS
    Repopulates client\libs\ from a local SPT install so a fresh clone can build.

.DESCRIPTION
    libs\ is gitignored - the assemblies are large and are not ours to redistribute - so a
    fresh clone will not compile until they are copied back out of the game install. This
    reads the required assembly names straight out of the .csproj HintPaths rather than
    keeping a second list here, so adding a <Reference> to the project is the only edit
    needed and this script cannot drift out of date.

    Search order matters: 0Harmony.dll exists both in BepInEx\core and in SPT_Runtime, and
    a BepInEx plugin must build against the former. Managed is searched first because the
    game's own assemblies should always win a name collision with a mod's copy.

.PARAMETER SptPath
    Root of the SPT install. Defaults to C:\SPT.

.EXAMPLE
    .\restore-libs.ps1
    .\restore-libs.ps1 -SptPath D:\SPT
#>
[CmdletBinding()]
param(
    [string]$SptPath = 'C:\SPT'
)

$ErrorActionPreference = 'Stop'

if (-not (Test-Path -LiteralPath $SptPath)) {
    throw "SPT install not found at '$SptPath'. Pass -SptPath to point at it."
}

$roots = @(
    (Join-Path $SptPath 'EscapeFromTarkov_Data\Managed'),
    (Join-Path $SptPath 'BepInEx\core'),
    (Join-Path $SptPath 'BepInEx\plugins')
) | Where-Object { Test-Path -LiteralPath $_ }

if ($roots.Count -eq 0) {
    throw "'$SptPath' does not look like an SPT install - no Managed, BepInEx\core or BepInEx\plugins."
}

$projects = Get-ChildItem -LiteralPath $PSScriptRoot -Recurse -Filter *.csproj |
    Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' }

if (-not $projects) {
    throw "No .csproj found under '$PSScriptRoot'."
}

$missing = @()
$copied = 0

foreach ($project in $projects) {
    $needed = Select-String -LiteralPath $project.FullName -Pattern '<HintPath>libs\\([^<]+)</HintPath>' -AllMatches |
        ForEach-Object { $_.Matches } |
        ForEach-Object { $_.Groups[1].Value } |
        Sort-Object -Unique

    if (-not $needed) { continue }

    $libs = Join-Path $project.DirectoryName 'libs'
    if (-not (Test-Path -LiteralPath $libs)) {
        New-Item -ItemType Directory -Path $libs | Out-Null
    }

    Write-Host ""
    Write-Host "$($project.Name) -> $libs" -ForegroundColor Cyan

    foreach ($name in $needed) {
        $found = $null
        foreach ($root in $roots) {
            $hit = Get-ChildItem -LiteralPath $root -Recurse -Filter $name -File -ErrorAction SilentlyContinue |
                Select-Object -First 1
            if ($hit) { $found = $hit; break }
        }

        if ($found) {
            Copy-Item -LiteralPath $found.FullName -Destination (Join-Path $libs $name) -Force
            Write-Host ("  {0,-38} {1}" -f $name, $found.DirectoryName.Replace($SptPath, '')) -ForegroundColor DarkGray
            $copied++
        }
        else {
            Write-Host ("  {0,-38} NOT FOUND" -f $name) -ForegroundColor Red
            $missing += $name
        }
    }
}

Write-Host ""
if ($missing.Count -gt 0) {
    Write-Host "$copied copied, $($missing.Count) missing: $($missing -join ', ')" -ForegroundColor Red
    Write-Host "Those references come from mods that are not installed in this SPT copy." -ForegroundColor Yellow
    exit 1
}

Write-Host "$copied assemblies restored. The project should build now." -ForegroundColor Green
