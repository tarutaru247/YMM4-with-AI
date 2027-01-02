# Run on a disposable, empty timeline with EditTimeline enabled.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][int]$ProcessId,
    [Parameter(Mandatory)][switch]$DisposableProject,
    [string]$Ymm4Directory = "$PSScriptRoot/../YukkuriMovieMaker_v4_Lite"
)
$ErrorActionPreference = 'Stop'
$bridge = "$PSScriptRoot/../Invoke-Ymm4.ps1"
$target = @{ ProcessId = $ProcessId; Ymm4Directory = $Ymm4Directory }
if (!$DisposableProject -or (& $bridge timeline @target | ConvertFrom-Json).result.itemCount -ne 0) {
    throw 'Use a disposable, empty timeline.'
}
$id = (& $bridge add-text @target -Frame 10 -Layer 0 -Length 120 -Text 'KEYFRAME' | ConvertFrom-Json).result.itemId
function Read-Track($name) {
    (& $bridge get-animation @target -ItemId $id -PropertyName $name | ConvertFrom-Json).result
}
function Set-Track($name, $patch) {
    $null = & $bridge set-animation @target -ItemId $id -PropertyName $name -Properties $patch
}
Set-Track X @{ Type='直線移動'; From=-400; To=400; Points=@(@{Frame=90;Value=200},@{Frame=30;Value=-100}) }
$x = Read-Track X
if ($x.from -ne -400 -or $x.to -ne 400 -or ($x.frames -join ',') -ne '30,90' -or
    ($x.points.value -join ',') -ne '-100,200') { throw 'Initial points' }
$null = & $bridge undo @target
if ((Read-Track X).frames.Count -ne 0) { throw 'Undo' }
$null = & $bridge redo @target
if ((Read-Track X).points[1].value -ne 200) { throw 'Redo' }
Set-Track Y @{ Type='加減速移動'; From=80; To=-80; Points=@(@{Frame=30;Value=-200}) }
Set-Track X @{ Points=@(@{Frame=30;Value=150}) }
Set-Track X @{ MoveFrame=@{Frame=30;NewFrame=60} }
if ((Read-Track Y).points[0].value -ne -200 -or (Read-Track Y).frames[0] -ne 60) { throw 'Shared frame' }
foreach ($bad in @(
    @{ Type='invalid'; From=50 },
    @{ From=50; Points=@(@{Frame=45;Value=3},@{Frame=120;Value=5}) },
    @{ Points=@(@{Frame=15;Value=3},@{Frame=15;Value=5}) },
    @{ MoveFrame=@{Frame=60;NewFrame=95} },
    @{ RemoveFrame=42 }
)) {
    $rejected = $false
    try { Set-Track X $bad } catch { $rejected = $true }
    if (!$rejected) { throw 'Invalid patch accepted' }
}
$x = Read-Track X
if ($x.from -ne -400 -or ($x.frames -join ',') -ne '60,90' -or $x.points[0].value -ne 150) { throw 'Invalid patch changed X' }
Set-Track X @{ RemoveFrame=90 }
if ((Read-Track Y).frames.Count -ne 1 -or (Read-Track X).to -ne 400) { throw 'Removal' }
Set-Track X @{ Type='なし'; From=25 }
if ((Read-Track X).usesPoints -or (Read-Track X).from -ne 25) { throw 'Static value' }
Set-Track X @{ Type='Cubic_InOut'; From=-400; To=400; Points=@(@{Frame=60;Value=150}) }
if ((Read-Track X).type -ne 'Cubic_InOut' -or (Read-Track X).to -ne 400) { throw 'Interpolation' }
$id = (& $bridge add-text @target -Frame 160 -Layer 0 -Length 120 -Text 'CURVE' | ConvertFrom-Json).result.itemId
$curve = @(
    @{Point=@(0,0);ControlPoint2=@(0.25,1)},
    @{Point=@(1,1);ControlPoint1=@(-0.75,0)}
)
Set-Track X @{Type='Linear_Bezier';BezierPoints=$curve;IsQuadratic=$false;From=-400;To=400}
Set-Track Y @{Type='反復移動';Span=1;From=-150;To=150}
Set-Track X @{BezierPoint=@{Index=0;ControlPoint2=@(0.25,0)}}
$x = Read-Track X
if ($x.bezierPoints[0].controlPoint2[1] -ne 0 -or $x.bezierPoints[1].controlPoint1[0] -ne -0.75) { throw 'Single handle' }
$null = & $bridge undo @target
if ((Read-Track X).bezierPoints[0].controlPoint2[1] -ne 1) { throw 'Bezier undo' }
$null = & $bridge redo @target
if ((Read-Track X).bezierPoints[0].controlPoint2[1] -ne 0) { throw 'Bezier redo' }
Set-Track X @{Type='Interpolation_Bezier';IsQuadratic=$true;BezierPoints=@(
    @{Point=@(0,0)}, @{Point=@(0.5,0.7)}, @{Point=@(1,1)}
)}
$x = Read-Track X
if (!$x.isQuadratic -or $x.bezierPoints.Count -ne 3) { throw 'Three anchors' }
Set-Track X @{Type='Linear_Bezier';IsQuadratic=$false;BezierPoints=$curve}
Set-Track Y @{Span=0.5}
$y = Read-Track Y
if ($y.span -ne 0.5 -or $y.from -ne -150 -or $y.to -ne 150) { throw 'Repeat period' }
foreach ($bad in @(
    @{Span=1;From=10},
    @{Type='反復移動';Span=0},
    @{Type='反復移動';Span=-1},
    @{BezierPoints=@(@{Point=@(0,0)})},
    @{BezierPoint=@{Index=2;Point=@(1,1)}},
    @{BezierPoint=@{Index=1;ControlPoint1=@(0.1,0)}},
    @{BezierPoint=@{Index=0;ControlPoint2=@(0.5)}},
    @{BezierPoint=@{Index=0;Point=@(0.1,0)};From=20},
    @{Type='直線移動';BezierPoints=$curve}
)) {
    $rejected = $false
    try { Set-Track X $bad } catch { $rejected = $true }
    if (!$rejected) { throw 'Invalid curve or period accepted' }
}
$x = Read-Track X
if ($x.type -ne 'Linear_Bezier' -or $x.from -ne -400 -or $x.isQuadratic -or
    $x.bezierPoints[0].controlPoint2[1] -ne 1) { throw 'Curve changed after invalid patch' }
Set-Track Y @{Span=1}

# Track filtering: non-animatable PlaybackRate2 on TextItem and JsonIgnore tracks on EffectItem/CircleShape
$textTracks = (& $bridge get-animation @target -ItemId $id | ConvertFrom-Json).result.properties
if ($textTracks -contains 'PlaybackRate2') { throw 'TextItem exposed non-animatable PlaybackRate2' }
$lowerX = (& $bridge get-animation @target -ItemId $id -PropertyName 'x' | ConvertFrom-Json).result
if ($lowerX.propertyName -cne 'X' -or $null -eq $lowerX.minValue -or $null -eq $lowerX.maxValue) {
    throw 'PropertyName normalization or minValue/maxValue missing'
}
$fxItem = (& $bridge add-item @target -Kind effect -Frame 300 -Layer 0 -Length 60 | ConvertFrom-Json).result
$fxTracks = (& $bridge get-animation @target -ItemId $fxItem.itemId | ConvertFrom-Json).result.properties
if ($fxTracks -contains 'Zoom' -or $fxTracks -contains 'PlaybackRate2') {
    throw "EffectItem exposed ignored/non-animatable tracks: $($fxTracks -join ',')"
}

# 移動量指定 with negative delta on non-negative property (Opacity: 0..100)
Set-Track Opacity @{ Type='移動量指定'; From=100; To=-2.5 }
$op = Read-Track Opacity
if ($op.type -ne '移動量指定' -or $op.from -ne 100 -or $op.to -ne -2.5) { throw 'MoveAmount negative To' }

# ランダム移動 with Span >= 0
Set-Track Y @{ Type='ランダム移動'; From=-50; To=50; Span=0.5 }
$ry = Read-Track Y
if ($ry.type -ne 'ランダム移動' -or $ry.span -ne 0.5) { throw 'Random Span=0.5' }
Set-Track Y @{ Span=0 }
if ((Read-Track Y).span -ne 0) { throw 'Random Span=0' }
$negRandRejected = $false
try { Set-Track Y @{ Span=-0.1 } } catch { $negRandRejected = $true }
if (!$negRandRejected) { throw 'Negative Span accepted for ランダム移動' }

'Keyframes, Bezier, MoveAmount, Random and track filtering: PASS'
