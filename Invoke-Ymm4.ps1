<#
.SYNOPSIS
開いているYMM4プロジェクトをローカルから操作します。
.DESCRIPTION
Ymm4Directory に既存のYMM4のインストール先を指定します。対象が複数ある場合は、with AI 設定に表示された ProcessId も指定します。
capabilities でコマンドの概要、必須引数、入力制約、現在の許可をJSONで確認できます。
.EXAMPLE
./Invoke-Ymm4.ps1 capabilities -Ymm4Directory 'D:\Apps\YukkuriMovieMaker4'
.EXAMPLE
./Invoke-Ymm4.ps1 timeline -Ymm4Directory 'D:\Apps\YukkuriMovieMaker4' -ProcessId 1234
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory, Position = 0)]
    [ValidateSet(
        'status', 'capabilities',
        'wait-instruction', 'instructions', 'reply-instruction',
        'timeline', 'characters', 'scenes', 'plugins', 'get-item', 'get-items', 'get-animation', 'set-animation', 'batch',
        'capture-preview', 'export-audio', 'export-video', 'snapshot', 'snapshots', 'rollback',
        'seek', 'play', 'pause',
        'add-text', 'add-media', 'add-voice', 'add-item',
        'add-effect', 'set-effect', 'remove-effect',
        'set-text', 'set-voice', 'set-item',
        'move', 'trim', 'split', 'delete',
        'undo', 'redo',
        'clone-character', 'update-character',
        'save-as')]
    [string]$Command,

    [ValidateRange(1, [int]::MaxValue)]
    [int]$ProcessId,

    [ValidateNotNullOrEmpty()]
    [string]$Ymm4Directory = $(
        $parent3 = Split-Path -Parent (Split-Path -Parent (Split-Path -Parent $PSScriptRoot))
        if ($parent3 -and (Test-Path -LiteralPath (Join-Path $parent3 'YukkuriMovieMaker.exe') -PathType Leaf)) {
            $parent3
        } else {
            Join-Path $PSScriptRoot 'YukkuriMovieMaker_v4_Lite'
        }
    ),

    [ValidateRange(0, [int]::MaxValue)]
    [int]$Frame,

    [ValidateRange(1, [int]::MaxValue)]
    [int]$Length,

    [ValidateRange(0, 1000)]
    [int]$Layer,

    [string]$Text,

    [string]$Kind,

    [string]$ShapeType,

    [string]$TransitionType,

    [string]$SceneName,

    [string]$PropertyName,

    [string]$EffectName,

    [string]$EffectTarget,

    [ValidateRange(0, [int]::MaxValue)]
    [int]$EffectIndex,

    [string]$CharacterName,

    [string]$NewName,

    [string]$Hatsuon,

    [hashtable]$Properties,

    [guid]$ItemId,

    [guid[]]$ItemIds,

    [object[]]$Commands,

    [switch]$IncludeDetails,

    [string]$FilePath,

    [ValidateRange(0, [int]::MaxValue)]
    [int]$Offset = 0,

    [guid]$InstructionId,

    [ValidateRange(0, 300)]
    [int]$TimeoutSeconds,

    [ValidateRange(0, [int]::MaxValue)]
    [int]$StartFrame,

    [ValidateRange(1, [int]::MaxValue)]
    [int]$EndFrame,

    [ValidateRange(64, 3840)]
    [int]$MaxWidth,

    [ValidateRange(64, 2160)]
    [int]$MaxHeight,

    [ValidateRange(10, 100)]
    [int]$Quality,

    [ValidateSet('jpeg', 'png')]
    [string]$Format,

    [ValidateRange(8000, 48000)]
    [int]$SampleRate,

    [ValidateRange(1, 2)]
    [int]$Channels,

    [ValidateRange(1, 120)]
    [int]$Fps,

    [bool]$IncludeAudio,

    [guid]$SnapshotId,

    [switch]$PendingOnly,

    [switch]$ContinueChat,

    [ValidateSet('completed', 'in-progress', 'failed')]
    [string]$Status
)

$ErrorActionPreference = 'Stop'
$required = switch ($Command) {
    'reply-instruction' { 'InstructionId', 'Text' }
    'get-item' { 'ItemId' }
    'get-animation' { 'ItemId' }
    'set-animation' { 'ItemId', 'PropertyName', 'Properties' }
    'get-items' { 'ItemIds' }
    'batch' { 'Commands' }
    'seek' { 'Frame' }
    'add-text' { 'Frame', 'Length', 'Layer', 'Text' }
    'add-media' { 'Frame', 'Layer', 'FilePath' }
    'add-voice' { 'CharacterName', 'Frame', 'Layer', 'Text' }
    'add-item' { 'Kind', 'Frame', 'Layer' }
    'add-effect' { 'ItemId', 'EffectName' }
    'set-effect' { 'ItemId', 'EffectIndex', 'Properties' }
    'remove-effect' { 'ItemId', 'EffectIndex' }
    'set-text' { 'ItemId', 'Text' }
    'set-voice' { 'ItemId' }
    'set-item' { 'ItemId', 'Properties' }
    'move' { 'ItemId', 'Frame', 'Layer' }
    'trim' { 'ItemId' }
    'split' { 'ItemId', 'Frame' }
    'delete' { 'ItemId' }
    'clone-character' { 'CharacterName' }
    'update-character' { 'CharacterName', 'Properties' }
    'save-as' { 'FilePath' }
}
foreach ($name in $required) {
    if (-not $PSBoundParameters.ContainsKey($name)) {
        throw "$Command requires -$name."
    }
}

if ($Command -eq 'trim' -and ($PSBoundParameters.ContainsKey('Frame') -eq $PSBoundParameters.ContainsKey('Length'))) {
    throw 'trim requires exactly one of -Frame or -Length.'
}
if ($Command -eq 'set-voice' -and -not $PSBoundParameters.ContainsKey('Text') -and -not $PSBoundParameters.ContainsKey('Hatsuon')) {
    throw 'set-voice requires at least one of -Text or -Hatsuon.'
}

$request = @{ command = $Command; offset = $Offset }
foreach ($name in 'Frame', 'Length', 'Layer', 'Text', 'Kind', 'ShapeType', 'TransitionType', 'SceneName', 'EffectName', 'EffectTarget', 'EffectIndex', 'PropertyName', 'CharacterName', 'NewName', 'Hatsuon', 'Properties', 'ItemId', 'ItemIds', 'Commands', 'FilePath', 'InstructionId', 'TimeoutSeconds', 'Status', 'StartFrame', 'EndFrame', 'MaxWidth', 'MaxHeight', 'Quality', 'Format', 'SampleRate', 'Channels', 'Fps', 'IncludeAudio', 'SnapshotId') {
    if ($PSBoundParameters.ContainsKey($name)) {
        $key = $name.Substring(0, 1).ToLowerInvariant() + $name.Substring(1)
        $request[$key] = $PSBoundParameters[$name]
    }
}
if ($PSBoundParameters.ContainsKey('PendingOnly')) {
    $request['pendingOnly'] = [bool]$PendingOnly
}
if ($PSBoundParameters.ContainsKey('IncludeDetails')) {
    $request['includeDetails'] = [bool]$IncludeDetails
}

$exe = Get-Item -LiteralPath (Join-Path $Ymm4Directory 'YukkuriMovieMaker.exe') -ErrorAction SilentlyContinue
if (!$exe -or $exe.PSIsContainer) {
    throw "YukkuriMovieMaker.exe was not found in '$Ymm4Directory'. Specify the YMM4 installation directory with -Ymm4Directory."
}

$rawProcesses = @(Get-Process -Name YukkuriMovieMaker -ErrorAction SilentlyContinue)
$matchedIds = [System.Collections.Generic.List[int]]::new()
$needCimFallback = $false
foreach ($proc in $rawProcesses) {
    if ([string]::IsNullOrEmpty($proc.Path)) {
        $needCimFallback = $true
    } elseif ([string]::Equals($proc.Path, $exe.FullName, [StringComparison]::OrdinalIgnoreCase)) {
        $matchedIds.Add($proc.Id)
    }
}
if ($needCimFallback) {
    $cimProcesses = @(Get-CimInstance Win32_Process -Filter "Name = 'YukkuriMovieMaker.exe'" -ErrorAction SilentlyContinue)
    foreach ($cp in $cimProcesses) {
        if ([string]::Equals($cp.ExecutablePath, $exe.FullName, [StringComparison]::OrdinalIgnoreCase) -and -not $matchedIds.Contains([int]$cp.ProcessId)) {
            $matchedIds.Add([int]$cp.ProcessId)
        }
    }
}

if ($PSBoundParameters.ContainsKey('ProcessId')) {
    if ($ProcessId -notin $matchedIds) {
        throw "Process $ProcessId is not running from '$($exe.DirectoryName)'."
    }
} elseif ($matchedIds.Count -eq 1) {
    $ProcessId = $matchedIds[0]
} elseif ($matchedIds.Count -eq 0) {
    throw "Start YMM4 from '$($exe.DirectoryName)' before connecting."
} else {
    throw "Multiple YMM4 instances match this installation (PIDs: $($matchedIds -join ', ')). Specify -ProcessId shown in with AI 設定."
}

# Keep the same YMM4 process across replies and long-poll renewals.
if ($ContinueChat) {
    if ($Command -notin 'wait-instruction','reply-instruction' -or $Status -eq 'in-progress') {
        throw '-ContinueChat requires wait-instruction or a final reply-instruction.'
    }
    $seconds = if ($PSBoundParameters.ContainsKey('TimeoutSeconds')) { $TimeoutSeconds } else { 30 }
    if ($seconds -eq 0) { throw '-ContinueChat requires a positive timeout.' }
    $target = @{ ProcessId = $ProcessId; Ymm4Directory = $exe.DirectoryName }
    if ($Command -eq 'reply-instruction') {
        $finalStatus = if ($Status) { $Status } else { 'completed' }
        & $PSCommandPath reply-instruction @target -InstructionId $InstructionId -Text $Text -Status $finalStatus | Out-Null
    }
    do {
        $response = & $PSCommandPath wait-instruction @target -TimeoutSeconds $seconds
        $next = ($response | ConvertFrom-Json).result
    } while ($next.timedOut)
    return $response
}

$pipeName = "Ymm4WithAI-$ProcessId"
$pluginDirectory = Join-Path $exe.DirectoryName 'user/plugin/Ymm4WithAI'
$tokenPath = Join-Path $pluginDirectory "$pipeName.token"
if (!(Test-Path -LiteralPath $tokenPath -PathType Leaf)) {
    if (!(Test-Path -LiteralPath (Join-Path $pluginDirectory 'Ymm4WithAI.dll') -PathType Leaf)) {
        throw "YMM4 with AI is not installed in '$($exe.DirectoryName)'. See Install-Ymm4WithAI.ps1."
    }
    throw 'YMM4 with AI has not started. If you just installed it, restart YMM4 and try again.'
}
$credentials = [IO.File]::ReadAllBytes($tokenPath)
if ($credentials.Length -ne 64) { throw 'Invalid bridge token file.' }

$pipe = [IO.Pipes.NamedPipeClientStream]::new('.', $pipeName,
    [IO.Pipes.PipeDirection]::InOut, [IO.Pipes.PipeOptions]::Asynchronous)
$timeoutSecondsForPipe = if ($Command -eq 'wait-instruction') {
    ($PSBoundParameters.ContainsKey('TimeoutSeconds') ? $TimeoutSeconds : 30) + 10
} elseif ($Command -eq 'export-video') {
    305
} elseif ($Command -in 'batch', 'export-audio', 'rollback') {
    125
} else {
    35
}
$timeout = [Threading.CancellationTokenSource]::new([TimeSpan]::FromSeconds($timeoutSecondsForPipe))

try {
    $pipe.Connect(2000)
    $body = [Text.Encoding]::UTF8.GetBytes(($request | ConvertTo-Json -Compress -Depth 10))
    $header = [BitConverter]::GetBytes([int]$body.Length)
    $payload = [byte[]]($credentials + $header + $body)
    [void]$pipe.WriteAsync([ReadOnlyMemory[byte]]::new($payload), $timeout.Token).AsTask().GetAwaiter().GetResult()

    $responseHeader = [byte[]]::new(4)
    [void]$pipe.ReadExactlyAsync([Memory[byte]]::new($responseHeader), $timeout.Token).AsTask().GetAwaiter().GetResult()
    $size = [BitConverter]::ToInt32($responseHeader, 0)
    if ($size -lt 1 -or $size -gt 4MB) { throw 'Unexpected response length.' }

    $response = [byte[]]::new($size)
    [void]$pipe.ReadExactlyAsync([Memory[byte]]::new($response), $timeout.Token).AsTask().GetAwaiter().GetResult()
    $json = [Text.Encoding]::UTF8.GetString($response)
    $result = $json | ConvertFrom-Json
    if (-not $result.ok) { throw $result.error }
    $json
}
finally {
    $timeout.Dispose()
    $pipe.Dispose()
}
