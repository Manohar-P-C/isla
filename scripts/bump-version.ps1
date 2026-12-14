<#
.SYNOPSIS
Automatically bumps or sets ISLA's semantic version in version.json and Directory.Build.props.
#>
[CmdletBinding()]
param(
    [ValidateSet("patch", "minor", "major", "set")]
    [string]$Mode = "patch",
    [string]$Version
)

$ErrorActionPreference = "Stop"
$RootDir = Split-Path -Parent $PSScriptRoot
$VersionJsonPath = Join-Path $RootDir "version.json"
$PropsPath = Join-Path $RootDir "Directory.Build.props"

if (-not (Test-Path $VersionJsonPath)) {
    throw "version.json not found at $VersionJsonPath"
}

$meta = Get-Content $VersionJsonPath -Raw | ConvertFrom-Json
$current = [string]$meta.version

if ($current -notmatch '^(\d+)\.(\d+)\.(\d+)$') {
    throw "Unsupported version format in version.json: '$current' (expected MAJOR.MINOR.PATCH)"
}

$major = [int]$Matches[1]
$minor = [int]$Matches[2]
$patch = [int]$Matches[3]

switch ($Mode) {
    "major" { $nextVersion = "$($major + 1).0.0" }
    "minor" { $nextVersion = "$major.$($minor + 1).0" }
    "patch" { $nextVersion = "$major.$minor.$($patch + 1)" }
    "set" {
        if (-not $Version -or $Version -notmatch '^\d+\.\d+\.\d+$') {
            throw "Provide a valid MAJOR.MINOR.PATCH value via -Version when using -Mode set."
        }
        $nextVersion = $Version
    }
}

$meta.version = $nextVersion
$meta | ConvertTo-Json -Depth 4 | Set-Content -Path $VersionJsonPath -Encoding utf8

if (Test-Path $PropsPath) {
    [xml]$xml = Get-Content $PropsPath -Raw
    $versionNode = $xml.SelectSingleNode("//PropertyGroup/IslaVersion")
    if ($null -ne $versionNode) {
        $versionNode.InnerText = $nextVersion
        $settings = New-Object System.Xml.XmlWriterSettings
        $settings.Indent = $true
        $settings.IndentChars = "  "
        $settings.OmitXmlDeclaration = $true
        $writer = [System.Xml.XmlWriter]::Create($PropsPath, $settings)
        try {
            $xml.Save($writer)
        } finally {
            $writer.Dispose()
        }
    }
}

Write-Output $nextVersion
