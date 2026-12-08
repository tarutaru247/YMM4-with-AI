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
        throw 'This package has neither Ymm4WithAI.dll nor the plugin source. Re-extract the release package or clone the repository.'
    }
    if (!(Get-Command dotnet -ErrorAction SilentlyContinue)) {
        throw 'Install a .NET SDK compatible with the target YMM4, or use its compatible release ZIP containing Ymm4WithAI.dll.'
    }

    $framework = 'net10.0-windows'
    $runtimeConfig = Join-Path $root 'YukkuriMovieMaker.runtimeconfig.json'
    if (Test-Path -LiteralPath $runtimeConfig -PathType Leaf) {
        $tfm = (Get-Content -LiteralPath $runtimeConfig -Raw | ConvertFrom-Json).runtimeOptions.tfm
        if ($tfm -match '^net\d+\.\d+$') {
            $framework = "$tfm-windows"
        }
    }
    & dotnet build $project -c Release --nologo "-p:Ymm4Directory=$root" "-p:TargetFramework=$framework" | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "The plugin failed to build against '$root' with target $framework." }
    $dll = Join-Path $PSScriptRoot "Ymm4WithAI/bin/Release/$framework/Ymm4WithAI.dll"
}

$pluginDirectory = Join-Path $root 'user/plugin/Ymm4WithAI'
[void][IO.Directory]::CreateDirectory($pluginDirectory)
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
