#Requires -Version 7.0
<#
.SYNOPSIS
Build and verify the offline Windows x64 player archive from the current source.
.DESCRIPTION
DependencyDirectory is a local directory containing the four stock v0.1.12 FFmpeg
DLLs. Only the files named below are read. Use a new output directory for every
build. Nothing is installed, signed, uploaded, or removed by this script.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateNotNullOrEmpty()][string] $DependencyDirectory,
    [Parameter(Mandatory)][ValidateNotNullOrEmpty()][string] $OutputDirectory
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (-not $IsWindows -or [Runtime.InteropServices.RuntimeInformation]::OSArchitecture -ne 'X64') {
    throw 'Use PowerShell 7 on Windows x64 with a .NET 10 SDK.'
}
$root = Split-Path -Parent $PSScriptRoot
$inputDir = (Get-Item -LiteralPath $DependencyDirectory).FullName
$target = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
if (Test-Path -LiteralPath $target) { throw "Output already exists. Choose a new directory. $target" }
if ($target -match '[;%]') { throw 'Choose a path without MSBuild property delimiters (% or ;).' }

# The original DLLs of BtbN n9.0.1-11-ge47273f4d9-20260831, LGPL shared build.
$dependencies = [ordered]@{
    'avcodec-63.dll'   = '0FCBA54E4A04FE363E91962266BAF956A2219B872A0C3827C0743AFEB407B9D8'
    'avformat-63.dll'  = 'F37686ED82F1A47489632EA942991E0AED4AAAD8DF17C70300539B2FA82E195D'
    'avutil-61.dll'    = 'A3AB4A3DF7288B8760467D898C99AAE5BEF2AD9DA6B20FCAE9FEB274520AFF0D'
    'swresample-7.dll' = '5B7D2DF8A57F09B810C8311A13A08A59F84D66B34CB9B80F2E3782CC8AB7BE76'
}

function Test-DependencyFiles([string] $Directory) {
    foreach ($file in $dependencies.Keys) {
        $path = Join-Path $Directory $file
        if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $dependencies[$file]) {
            throw "Unexpected FFmpeg dependency. Use the original v0.1.12 player DLLs. $path"
        }
    }
}

function Invoke-TsukiDotnet([string[]] $Arguments) {
    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($Arguments[0]) failed ($LASTEXITCODE)." }
}

function Test-PlayerBinaries([string] $Directory) {
    $programs = @('Tsukihime.exe', 'TsukihimeLauncher.exe', 'Tsukihime.dll', 'TsukihimeLauncher.dll',
                  'SDL3.dll', 'hostfxr.dll', 'coreclr.dll') + @($dependencies.Keys)
    foreach ($file in $programs) {
        $stream = [IO.File]::OpenRead((Join-Path $Directory $file))
        try {
            $pe = [Reflection.PortableExecutable.PEReader]::new($stream)
            try {
                if ($pe.PEHeaders.CoffHeader.Machine -ne [Reflection.PortableExecutable.Machine]::Amd64) {
                    throw "Expected a Windows x64 binary. Check $file"
                }
                if ($file -eq 'TsukihimeLauncher.dll') {
                    $metadata = [Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
                    $types = $metadata.TypeDefinitions | ForEach-Object { $metadata.GetString($metadata.GetTypeDefinition($_).Name) }
                    $references = $metadata.AssemblyReferences | ForEach-Object { $metadata.GetString($metadata.GetAssemblyReference($_).Name) }
                    if ('LauncherLocale' -notin $types -or 'UiLanguage' -notin $types) {
                        throw 'The enhanced language switch is missing from the built launcher.'
                    }
                    if (($types -match '^Update') -or 'System.Net.Http' -in $references) {
                        throw 'Unexpected updater code or HTTP dependency in the Windows launcher.'
                    }
                }
            }
            finally { $pe.Dispose() }
        }
        finally { $stream.Dispose() }
    }
}

function Get-VerifiedFiles([string] $Directory) {
    $mustHave = @(
        'Tsukihime.exe', 'Tsukihime.dll', 'TsukihimeLauncher.exe', 'TsukihimeLauncher.dll',
        'Tsukihime.runtimeconfig.json', 'TsukihimeLauncher.runtimeconfig.json',
        'Tsukihime.deps.json', 'TsukihimeLauncher.deps.json',
        'coreclr.dll', 'hostfxr.dll', 'hostpolicy.dll', 'PresentationFramework.dll', 'SDL3.dll',
        'Tsuki.Data.dll', 'Tsuki.Engine.dll', 'Tsuki.Media.dll', 'Tsuki.Platform.dll',
        'Tsuki.Render.dll', 'Tsuki.Ui.dll', 'SETUP_GUIDE.txt', 'README.md', 'LICENSE',
        'docs/ENHANCED.md', 'docs/SETUP_GUIDE.md', 'docs/THIRD_PARTY.md',
        'licenses/FFmpeg-SOURCE.txt', 'licenses/FFmpeg-LGPL.txt', 'licenses/FFmpeg-GPL-3.0.txt',
        'licenses/SDL3-zlib.txt', 'licenses/knife-MPL-2.0.txt', 'licenses/windowsdesktop-LICENSE.txt',
        'licenses/dotnet-LICENSE.txt', 'licenses/dotnet-THIRD-PARTY-NOTICES.txt'
    )
    Test-DependencyFiles $Directory
    $manifest = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($item in Get-ChildItem -LiteralPath $Directory -Recurse -Force) {
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Unexpected link $item" }
        if ($item.PSIsContainer) { continue }
        $name = [IO.Path]::GetRelativePath($Directory, $item.FullName).Replace('\', '/')
        if ($name -notmatch '^(?:[^/]+\.dll|(?:Tsukihime(?:Launcher)?|createdump)\.exe|Tsukihime(?:Launcher)?\.(?:runtimeconfig|deps)\.json|LICENSE|README\.md|CONTRIBUTING\.md|SETUP_GUIDE\.txt|assets/branding/tsukihime-logo\.png|docs/(?:ENHANCED|SETUP_GUIDE|THIRD_PARTY|LINUX|MACOS)\.md|licenses/[^/]+\.(?:md|txt))$') {
            throw "Unexpected player file $name"
        }
        if ($item.Length -le 0) { throw "Empty player file $name" }
        $manifest.Add($name, (Get-FileHash -LiteralPath $item.FullName -Algorithm SHA256).Hash)
    }
    foreach ($name in $mustHave) {
        if (-not $manifest.ContainsKey($name)) { throw "Missing player file $name" }
    }
    return $manifest
}

Test-DependencyFiles $inputDir
$deps = Join-Path $target 'dependencies'
$publish = Join-Path $target 'player'
$verify = Join-Path $target 'verified'
$zip = Join-Path $target 'Tsuki-Enhanced-1.0.4-win-x64.zip'
$previousGameDir = $env:TSUKI_GAME_DIR
Push-Location -LiteralPath $root
try {
    $env:TSUKI_GAME_DIR = $null
    [void](New-Item -ItemType Directory -Path $target)
    [void][IO.Directory]::CreateDirectory($deps)
    foreach ($file in $dependencies.Keys) {
        [IO.File]::Copy((Join-Path $inputDir $file), (Join-Path $deps $file), $false)
    }
    Test-DependencyFiles $deps
    $options = @('-c', 'Release', '-p:TsukiPersonalIcon=', "-p:TsukiFFmpegBinDir=$deps/")
    Invoke-TsukiDotnet (@('publish', 'src/Tsuki.Launcher') + $options + @(
        '-r', 'win-x64', '--self-contained', 'true', '-p:PublishReadyToRun=true',
        '-p:PublishDocumentationFile=false', '-p:PublishReferencesDocumentationFiles=false',
        '-o', $publish
    ))
    Invoke-TsukiDotnet (@('build', 'src/Tsuki.Cli') + $options)
    $cli = 'src/Tsuki.Cli/bin/Release/net10.0/Tsuki.Cli.dll'
    Invoke-TsukiDotnet @($cli, 'release-check', $publish)
    $original = Get-VerifiedFiles $publish
    [IO.Compression.ZipFile]::CreateFromDirectory($publish, $zip, [IO.Compression.CompressionLevel]::Optimal, $false)
    [IO.Compression.ZipFile]::ExtractToDirectory($zip, $verify)
    $extracted = Get-VerifiedFiles $verify
    Test-PlayerBinaries $verify
    if ($original.Count -ne $extracted.Count) { throw 'ZIP file count mismatch.' }
    foreach ($name in $original.Keys) {
        if ($original[$name] -ne $extracted[$name]) { throw "ZIP content mismatch in $name" }
    }
    Invoke-TsukiDotnet @($cli, 'release-check', $verify)
    Write-Output "Verified $($original.Count) player files. Upload only the ZIP from this build directory."
    Get-FileHash -LiteralPath $zip -Algorithm SHA256
}
finally {
    $env:TSUKI_GAME_DIR = $previousGameDir
    Pop-Location
}
