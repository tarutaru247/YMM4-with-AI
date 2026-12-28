# Run only on a disposable saved project with audible voices. Rollback clears undo history.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][int]$ProcessId,
    [string]$Ymm4Directory = "$PSScriptRoot/../YukkuriMovieMaker_v4_Lite",
    [Parameter(Mandatory)][switch]$DisposableProject
)
$ErrorActionPreference = 'Stop'
if (!$DisposableProject) { throw 'Use a disposable project.' }
$bridge = "$PSScriptRoot/../Invoke-Ymm4.ps1"
$target = @{ ProcessId = $ProcessId; Ymm4Directory = $Ymm4Directory }

function Get-TestVoices {
    $offset = 0
    do {
        $page = (& $bridge timeline @target -Offset $offset -IncludeDetails | ConvertFrom-Json).result
        if (!$page.items.Count -and $offset -lt $page.itemCount) { throw 'Incomplete timeline' }
        $page.items | Where-Object kind -eq VoiceItem
        $offset += $page.items.Count
    } while ($offset -lt $page.itemCount)
}

function Get-VoiceHash($voice) {
    $audio = (& $bridge export-audio @target -ItemId $voice.itemId | ConvertFrom-Json).result
    if ($audio.sourcePeak -le 0.0001) { throw 'Silent test clip' }
    (Get-FileHash -LiteralPath $audio.filePath).Hash
}

$before = @(Get-TestVoices | Sort-Object frame,layer)
if (!$before.Count -or ($before | Where-Object { $_.properties.voiceLengthSeconds -le 0 })) {
    throw 'Use a timeline with positive voice durations and an audible first voice.'
}
$hash = Get-VoiceHash $before[0]
$id = (& $bridge snapshot @target | ConvertFrom-Json).result.id
if (!$id) { throw 'Missing snapshot ID' }
$null = & $bridge rollback @target -SnapshotId $id
$after = @(Get-TestVoices | Sort-Object frame,layer)
if ($before.Count -ne $after.Count) { throw 'Voice count changed' }
for ($i = 0; $i -lt $before.Count; $i++) {
    $a = $before[$i]
    $b = $after[$i]
    if ($a.frame -ne $b.frame -or $a.layer -ne $b.layer -or $a.characterName -cne $b.characterName -or
        $a.properties.voiceLengthSeconds -ne $b.properties.voiceLengthSeconds) {
        throw "Voice changed at frame $($a.frame), layer $($a.layer)"
    }
}
if ($hash -ne (Get-VoiceHash $after[0])) { throw 'First voice WAV changed' }
"PASS: $($before.Count) voice durations and first voice WAV preserved"
