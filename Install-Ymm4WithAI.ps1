#Requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidateNotNullOrEmpty()]
    [string]$Ymm4Directory
)

$ErrorActionPreference = 'Stop'
$exe = Get-Item -LiteralPath (Join-Path $Ymm4Directory 'YukkuriMovieMaker.exe') -ErrorAction SilentlyContinue
if (!$exe -or $exe.PSIsContainer) {
    throw "YukkuriMovieMaker.exe was not found in '$Ymm4Directory'."
}
$root = $exe.DirectoryName
if (Get-Process -Name YukkuriMovieMaker -ErrorAction SilentlyContinue |
    Where-Object { !$_.Path -or [string]::Equals($_.Path, $exe.FullName, [StringComparison]::OrdinalIgnoreCase) }) {
    throw "Close YMM4 before replacing the plugin in '$root'."
}

$dll = Join-Path $PSScriptRoot 'Ymm4WithAI.dll'
if (!(Test-Path -LiteralPath $dll -PathType Leaf)) {
    $project = Join-Path $PSScriptRoot 'Ymm4WithAI/Ymm4WithAI.csproj'
    if (!(Test-Path -LiteralPath $project -PathType Leaf)) {
        throw 'Plugin source not found. Clone the repository or install the .ymme release.'
    }
    if (!(Get-Command dotnet -ErrorAction SilentlyContinue)) {
        throw 'Install a .NET SDK compatible with the target YMM4, or install the .ymme release.'
    }

    $framework = 'net10.0-windows'
    $runtimeConfig = Join-Path $root 'YukkuriMovieMaker.runtimeconfig.json'
    if (Test-Path -LiteralPath $runtimeConfig -PathType Leaf) {
        $tfm = (Get-Content -LiteralPath $runtimeConfig -Raw | ConvertFrom-Json).runtimeOptions.tfm
        if ($tfm -match '^net\d+\.\d+$') {
            $framework = "$tfm-windows"
        }
    }
    $sdk = 'dotnet'
    $localSdk = Join-Path $HOME '.dotnet/dotnet.exe'
    $major = [int]($framework -replace '^net(\d+).*','$1')
    if (([version]((& dotnet --version) -split '-')[0]).Major -lt $major -and (Test-Path -LiteralPath $localSdk)) {
        $sdk = $localSdk
    }
    & $sdk build $project -c Release --nologo "-p:Ymm4Directory=$root" "-p:TargetFramework=$framework" "-p:TargetFrameworks=$framework" | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "The plugin failed to build against '$root' with target $framework." }
    $dll = Join-Path $PSScriptRoot "Ymm4WithAI/bin/Release/$framework/Ymm4WithAI.dll"
}

$pluginDirectory = Join-Path $root 'user/plugin/Ymm4WithAI'
[void][IO.Directory]::CreateDirectory($pluginDirectory)
foreach ($name in 'LICENSE','ライセンス変更のお知らせ.md','Invoke-Ymm4.ps1','AI-操作ガイド.md','AI-編集ルール.md','CLI導入ガイド.md') {
    $source = Join-Path $PSScriptRoot $name
    $destination = Join-Path $pluginDirectory $name
    if ($source -eq $destination) { continue }
    if ($name -eq 'AI-編集ルール.md') {
        [IO.File]::Copy($source, (Join-Path $pluginDirectory 'AI-編集ルール.default.md'), $true)
        if (!(Test-Path -LiteralPath $destination)) { [IO.File]::Copy($source, $destination, $false) }
        continue
    }
    [IO.File]::Copy($source, $destination, $true)
}
$referenceSource = Join-Path $PSScriptRoot 'AI-リファレンス'
$referenceTarget = Join-Path $pluginDirectory 'AI-リファレンス'
if ($referenceSource -ne $referenceTarget) {
    [void][IO.Directory]::CreateDirectory($referenceTarget)
    foreach ($reference in Get-ChildItem -LiteralPath $referenceSource -File -Filter '*.md') {
        [IO.File]::Copy($reference.FullName, (Join-Path $referenceTarget $reference.Name), $true)
    }
}
$target = Join-Path $pluginDirectory 'Ymm4WithAI.dll'
$temporary = $target + '.' + [guid]::NewGuid().ToString('N') + '.tmp'
try {
    [IO.File]::Copy($dll, $temporary)
    [IO.File]::Move($temporary, $target, $true)
} finally {
    [IO.File]::Delete($temporary)
}

[pscustomobject]@{
    Ymm4Directory = $root
    PluginPath = $target
    Sha256 = (Get-FileHash -LiteralPath $target).Hash
}
