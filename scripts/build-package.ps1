<#
.SYNOPSIS
Publishes self-contained ISLA.exe (win-x64), builds the per-user MSI installer, portable zip, and SHA256SUMS.txt.
#>
[CmdletBinding()]
param(
    [string]$Version,
    [string]$NuGetSource,
    [switch]$SkipTests,
    [switch]$SkipBuildAndPublish
)

$ErrorActionPreference = "Stop"
$RootDir = Split-Path -Parent $PSScriptRoot
$VersionJsonPath = Join-Path $RootDir "version.json"

$userSdkDotnet = Join-Path $env:LOCALAPPDATA "Microsoft\dotnet\dotnet.exe"
$userSdkDir = Join-Path $env:LOCALAPPDATA "Microsoft\dotnet\sdk"
$dotnetCmd = Get-Command dotnet -ErrorAction SilentlyContinue
$DotnetExe = if ((Test-Path $userSdkDotnet) -and (Test-Path $userSdkDir)) {
    $userSdkDotnet
} elseif ($dotnetCmd) {
    $dotnetCmd.Source
} elseif (Test-Path "C:\Program Files\dotnet\dotnet.exe") {
    "C:\Program Files\dotnet\dotnet.exe"
} else {
    throw "dotnet CLI not found on PATH or standard install locations."
}
$env:DOTNET_ROOT = Split-Path -Parent $DotnetExe
$env:PATH = "$($env:DOTNET_ROOT);$($env:PATH)"

if (-not $Version) {
    if (-not (Test-Path $VersionJsonPath)) {
        throw "version.json not found."
    }
    $Version = [string](Get-Content $VersionJsonPath -Raw | ConvertFrom-Json).version
}

$ArtifactsDir = Join-Path $RootDir "artifacts"
$PublishDir = Join-Path $ArtifactsDir "publish\win-x64"
$DistDir = Join-Path $ArtifactsDir "dist"
$WixWorkDir = Join-Path $ArtifactsDir "wix"
$HarvestedWxs = Join-Path $WixWorkDir "HarvestedFiles.wxs"

function New-DeterministicGuid {
    param([string]$Seed)
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        $hash = $sha.ComputeHash([System.Text.Encoding]::UTF8.GetBytes("ISLA-MSI:$Seed"))
        $bytes = New-Object byte[] 16
        [Array]::Copy($hash, 0, $bytes, 0, 16)
        $bytes[6] = ($bytes[6] -band 0x0F) -bor 0x40
        $bytes[8] = ($bytes[8] -band 0x3F) -bor 0x80
        return ([guid]::new($bytes)).ToString("D")
    } finally {
        $sha.Dispose()
    }
}

function New-SafeId {
    param([string]$Prefix, [string]$Seed)
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        $hash = $sha.ComputeHash([System.Text.Encoding]::UTF8.GetBytes($Seed))
        $hex = ([System.BitConverter]::ToString($hash)).Replace("-", "").ToLowerInvariant().Substring(0, 20)
        return "${Prefix}_${hex}"
    } finally {
        $sha.Dispose()
    }
}

function Write-HarvestedWxs {
    param(
        [string]$SourceRoot,
        [string]$OutputPath
    )

    $rootFull = (Resolve-Path $SourceRoot).Path.TrimEnd('\')
    $allFiles = Get-ChildItem -Path $rootFull -Recurse -File | Sort-Object FullName
    $allDirs = Get-ChildItem -Path $rootFull -Recurse -Directory | Sort-Object FullName

    $dirIdMap = @{ "" = "INSTALLFOLDER" }
    foreach ($dir in $allDirs) {
        $rel = $dir.FullName.Substring($rootFull.Length + 1)
        $dirIdMap[$rel] = New-SafeId "Dir" $rel
    }

    $sb = New-Object System.Text.StringBuilder
    [void]$sb.AppendLine('<Wix xmlns="http://wixtoolset.org/schemas/v4/wxs">')
    [void]$sb.AppendLine('  <Fragment>')
    [void]$sb.AppendLine('    <DirectoryRef Id="INSTALLFOLDER">')

    # Emit nested Directory hierarchy deterministically
    $childrenByParent = @{}
    foreach ($dir in $allDirs) {
        $rel = $dir.FullName.Substring($rootFull.Length + 1)
        $parent = Split-Path -Parent $rel
        if (-not $parent) { $parent = "" }
        if (-not $childrenByParent.ContainsKey($parent)) {
            $childrenByParent[$parent] = New-Object System.Collections.Generic.List[string]
        }
        $childrenByParent[$parent].Add($rel)
    }

    $componentIds = New-Object System.Collections.Generic.List[string]

    function Emit-DirTree {
        param([string]$ParentRel, [int]$IndentLevel)
        if (-not $childrenByParent.ContainsKey($ParentRel)) { return }
        $pad = " " * ($IndentLevel * 2)
        foreach ($rel in ($childrenByParent[$ParentRel] | Sort-Object)) {
            $dirId = $dirIdMap[$rel]
            $name = Split-Path -Leaf $rel
            $escapedName = [System.Security.SecurityElement]::Escape($name)
            [void]$sb.AppendLine("$pad<Directory Id=`"$dirId`" Name=`"$escapedName`">")

            $cleanCompId = New-SafeId "DirClean" $rel
            $cleanGuid = New-DeterministicGuid "dir:$rel"
            $remId = New-SafeId "RemDir" $rel
            $componentIds.Add($cleanCompId)
            [void]$sb.AppendLine("$pad  <Component Id=`"$cleanCompId`" Guid=`"$cleanGuid`">")
            [void]$sb.AppendLine("$pad    <CreateFolder />")
            [void]$sb.AppendLine("$pad    <RemoveFolder Id=`"$remId`" On=`"uninstall`" />")
            [void]$sb.AppendLine("$pad    <RegistryValue Root=`"HKCU`" Key=`"Software\ISLA\Dirs`" Name=`"$cleanCompId`" Type=`"integer`" Value=`"1`" KeyPath=`"yes`" />")
            [void]$sb.AppendLine("$pad  </Component>")

            Emit-DirTree -ParentRel $rel -IndentLevel ($IndentLevel + 1)
            [void]$sb.AppendLine("$pad</Directory>")
        }
    }

    Emit-DirTree -ParentRel "" -IndentLevel 3
    [void]$sb.AppendLine('    </DirectoryRef>')
    [void]$sb.AppendLine('  </Fragment>')
    [void]$sb.AppendLine('  <Fragment>')
    [void]$sb.AppendLine('    <ComponentGroup Id="PublishedAppFiles">')

    foreach ($file in $allFiles) {
        $rel = $file.FullName.Substring($rootFull.Length + 1)
        $parentRel = Split-Path -Parent $rel
        if (-not $parentRel) { $parentRel = "" }
        $dirId = $dirIdMap[$parentRel]
        $compId = New-SafeId "Comp" $rel
        $fileId = New-SafeId "File" $rel
        $guid = New-DeterministicGuid "file:$rel"
        $escapedSource = [System.Security.SecurityElement]::Escape($file.FullName)
        $componentIds.Add($compId)

        [void]$sb.AppendLine("      <Component Id=`"$compId`" Directory=`"$dirId`" Guid=`"$guid`">")
        [void]$sb.AppendLine("        <RegistryValue Root=`"HKCU`" Key=`"Software\ISLA\Files`" Name=`"$compId`" Type=`"integer`" Value=`"1`" KeyPath=`"yes`" />")
        [void]$sb.AppendLine("        <File Id=`"$fileId`" Source=`"$escapedSource`" />")
        [void]$sb.AppendLine("      </Component>")
    }

    foreach ($dirCompId in ($componentIds | Where-Object { $_.StartsWith("DirClean_") })) {
        [void]$sb.AppendLine("      <ComponentRef Id=`"$dirCompId`" />")
    }

    [void]$sb.AppendLine('    </ComponentGroup>')
    [void]$sb.AppendLine('  </Fragment>')
    [void]$sb.AppendLine('</Wix>')

    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $OutputPath) | Out-Null
    $sb.ToString() | Set-Content -Path $OutputPath -Encoding UTF8
}

$restoreArgs = @()
if ($NuGetSource) {
    $restoreArgs += @("--source", $NuGetSource, "-p:NuGetAudit=false")
}

Push-Location $RootDir
try {
    if (-not $SkipBuildAndPublish) {
        if (Test-Path $PublishDir) { Remove-Item -Recurse -Force $PublishDir }
        New-Item -ItemType Directory -Force -Path $PublishDir | Out-Null

        Write-Host "Restoring ISLA.sln..."
        & $DotnetExe restore ISLA.sln @restoreArgs
        if ($LASTEXITCODE -ne 0) { throw "dotnet restore failed." }

        Write-Host "Building ISLA.sln (Release|x64, v$Version)..."
        & $DotnetExe build ISLA.sln -c Release -p:Platform=x64 -p:IslaVersion=$Version --no-restore
        if ($LASTEXITCODE -ne 0) { throw "dotnet build failed." }

        if (-not $SkipTests) {
            Write-Host "Running unit tests..."
            & $DotnetExe test ISLA.sln -c Release -p:Platform=x64 -p:IslaVersion=$Version --no-build
            if ($LASTEXITCODE -ne 0) { throw "dotnet test failed." }
        }

        Write-Host "Publishing self-contained ISLA.exe..."
        & $DotnetExe publish src\ISLA.App\ISLA.App.csproj `
            -c Release `
            -r win-x64 `
            -p:Platform=x64 `
            -p:IslaVersion=$Version `
            --self-contained true `
            --no-restore `
            -o $PublishDir
        if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed." }
    }

    $exePath = Join-Path $PublishDir "ISLA.exe"
    if (-not (Test-Path $exePath)) {
        throw "Expected ISLA.exe not found at $exePath"
    }

    if (Test-Path $DistDir) { Remove-Item -Recurse -Force $DistDir }
    New-Item -ItemType Directory -Force -Path $DistDir, $WixWorkDir | Out-Null

    $portableZip = Join-Path $DistDir "ISLA-$Version-win-x64-portable.zip"
    Write-Host "Creating portable zip: $portableZip"
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [System.IO.Compression.ZipFile]::CreateFromDirectory($PublishDir, $portableZip, [System.IO.Compression.CompressionLevel]::Optimal, $false)

    Write-Host "Harvesting published files for WiX MSI..."
    Write-HarvestedWxs -SourceRoot $PublishDir -OutputPath $HarvestedWxs

    Write-Host "Building WiX per-user MSI installer..."
    $wixDir = Join-Path $RootDir "installer\ISLA.Installer"
    $wixProj = Join-Path $wixDir "ISLA.Installer.wixproj"
    $tempNuGetConfig = Join-Path $wixDir "NuGet.Config"
    $wroteTempConfig = $false

    try {
        if ($NuGetSource -and -not (Test-Path $tempNuGetConfig)) {
            @"
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="local-feed" value="$NuGetSource" />
  </packageSources>
</configuration>
"@ | Set-Content -Path $tempNuGetConfig -Encoding UTF8
            $wroteTempConfig = $true
        }

        & $DotnetExe restore $wixProj @restoreArgs
        if ($LASTEXITCODE -ne 0) { throw "WiX restore failed." }

        & $DotnetExe build $wixProj `
            -c Release `
            -p:Platform=x64 `
            -p:IslaVersion=$Version `
            -p:HarvestedWxsPath="$HarvestedWxs" `
            --no-restore
        if ($LASTEXITCODE -ne 0) { throw "WiX MSI build failed." }
    }
    finally {
        if ($wroteTempConfig -and (Test-Path $tempNuGetConfig)) {
            Remove-Item -Force $tempNuGetConfig
        }
    }

    $msiFile = Get-ChildItem (Join-Path $wixDir "bin") -Recurse -Filter "*.msi" | Select-Object -First 1
    if (-not $msiFile) {
        throw "Built .msi file not found under installer\ISLA.Installer\bin"
    }
    $targetMsi = Join-Path $DistDir "ISLA-$Version.msi"
    Copy-Item $msiFile.FullName -Destination $targetMsi -Force

    $artifacts = Get-ChildItem -Path $DistDir -File | Where-Object { $_.Extension -in @(".msi", ".zip") } | Sort-Object Name
    $checksumLines = foreach ($file in $artifacts) {
        $hash = (Get-FileHash -Path $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        "$hash  $($file.Name)"
    }
    $checksumPath = Join-Path $DistDir "SHA256SUMS.txt"
    $checksumLines | Set-Content -Path $checksumPath -Encoding ascii

    Write-Host "Release artifacts ready under ${DistDir}:"
    Get-ChildItem $DistDir -File | Select-Object Name, Length
}
finally {
    Pop-Location
}
