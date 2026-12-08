# AI向け YMM4 with AI 操作ガイド

## 人とAIの共同編集

ユーザーとAIが**ユーザーの画面に表示されている同じYMM4を一緒に操作する**前提で使う。

- 基本はユーザーが起動して表示しているYMM4に接続する。隔離デスクトップ等でユーザーの画面に表示できない環境ではAIから起動を試さず、ユーザーに起動（および更新確認の対応）を依頼する。起動を試して表示されない・すぐ閉じる場合も方法を変えて繰り返さない。
- `status.result.editorWindowVisible` が `true` かつユーザーの画面に表示されている状態で編集を始める。
- 後から人間がYMM4上で文字・色・配置を直接修正できるよう、テロップ・字幕・図形・枠・エフェクト・グループ制御などは外部画像に焼き込まず、可能な限りYMM4内の機能で構築する。ただし役割分担は利用者次第であり、[AI-編集ルール.md](AI-編集ルール.md) やユーザーからの直接指示がある場合はそちらを優先する（ユーザーから依頼された場合は [AI-編集ルール.md](AI-編集ルール.md) を更新してよい）。
- AIの処理が終わってもYMM4を終了しない。ユーザーが途中で操作・プロジェクト切替を行った後は、`timeline` を取り直す。

## 操作先と接続

`Invoke-Ymm4.ps1` をYMM4と同じWindowsホスト・ユーザーの PowerShell 7.4 以降で実行する。`Ymm4Directory` は `YukkuriMovieMaker.exe` のあるフォルダ（`.ymme` で `user\plugin\Ymm4WithAI` に導入された `Invoke-Ymm4.ps1` を使う場合は自動検出されるため省略可）。接続はローカルの名前付きパイプを使い、認証トークンはスクリプトが扱う。

```powershell
$ymmArgs = @{ Ymm4Directory = 'D:\Apps\YukkuriMovieMaker4' }
$caps = ./Invoke-Ymm4.ps1 capabilities @ymmArgs | ConvertFrom-Json
$ymmArgs.ProcessId = $caps.result.processId
$status = (./Invoke-Ymm4.ps1 status @ymmArgs | ConvertFrom-Json).result
$timeline = (./Invoke-Ymm4.ps1 timeline @ymmArgs | ConvertFrom-Json).result
```

- `ProcessId` を省略すると、指定した実行ファイルで起動中のプロセスが1件の場合に自動選択する。複数なら対象ウィンドウの「ツール → with AI 設定」に表示されたPIDを指定する。明示したPIDも指定ディレクトリと照合される。
- PIDが固定するのはYMM4プロセス。操作対象は**呼び出し時点でアクティブな編集ウィンドウのタイムライン**。同じPIDで別のプロジェクトやタイムラインに切り替えられる。`result.name` はタイムライン名で、プロジェクトのファイルパスは現在の応答に含まれない。
- `status` と `capabilities` はタイムラインが開いていなくても呼べる。ほかのコマンドは、表示されている編集ウィンドウとアクティブなタイムラインを必要とする。

## コマンドの仕様と権限

`capabilities.result.commands` が接続中の版で利用できるコマンド一覧。`allowed` は呼び出した時点の許可状態で、「with AI 設定」の許可はプラグインが各リクエストで判定する。引数名は各コマンドの `required`、`optional`、`exactlyOneOf`、型・範囲は `capabilities.result.parameters` にある。成功応答は `{ ok, result }` のJSONで返る。

- `add-text` と `set-text` の対象はテロップ用の `TextItem`。セリフの合成・編集は `add-voice` と `set-voice`（話者名は `characters`）、音声・画像・動画ファイルは `add-media`、その他のネイティブアイテム（`shape` / `effect` / `group` / `transition` / `scene` / `framebuffer` / `tachie` / `face`）は `add-item` を使う。
- 図形（`ShapeType`）・場面切り替え（`TransitionType`）・映像／音声エフェクト（`EffectName`）の名前と編集可能なパラメータ一覧は `plugins` で動的取得する。エフェクトの付与・変更・削除は `add-effect` / `set-effect` / `remove-effect`、シーン一覧は `scenes` を使う。
- 操作範囲は、開いているプロジェクトでプラグインが公開したコマンド。YMM4の環境設定や音声エンジンの共通設定は対象外。既存キャラクターは話者としてそのまま利用できるが、設定の変更・削除は不可。キャラクター設定の編集（`clone-character` / `update-character`）は「with AI 設定」で明示的に許可した場合（初期無効）に限り、同一セッション内で複製したキャラクターのみ対象となる。
- 閲覧権限が無効でも許可された編集コマンドは実行できる。アイテムの応答では `text` と `filePath` が伏せられ、`undo` と `redo` は `canUndo` と `canRedo` だけを返す。

## タイムラインとアイテム

- `timeline` の主な項目は `name`、`fps`、`currentFrame`、`length`、`isPlaying`、`canUndo`、`canRedo`、`hiddenLayers`、`itemCount`、`offset`、`items`。`hiddenLayers` に含まれるレイヤーは非表示のため、可視アイテムは避けて配置する。アイテムはYMM4の内部一覧順で最大50件ずつ返る。`Offset` はスキップする件数。ページ間でタイムラインを固定する仕組みはない。
- `items` の各要素は `itemId`、`kind`、`frame`、`length`、`layer`、`isLocked`、`text`、`characterName`、`filePath`。`text` は `TextItem` / `VoiceItem`、`characterName` は `VoiceItem` / `TachieItem` / `TachieFaceItem`、`filePath` は画像・動画・音声ファイルのアイテムにだけ値が入る。ロック中のアイテムは個別編集コマンドの対象外。
- アイテムの詳細プロパティと付与済みエフェクトは `get-item` で取得し、`set-item`（または `add-text` / `add-media` / `add-voice` / `add-item` の `-Properties @{ ... }`）で更新する。色は `#RRGGBB` または `#AARRGGBB` 形式（図形の `Brush` も色文字列で単色指定できる）。`VoiceItem` の字幕スタイルをアイテム個別に反映させるには `jimakuVisibility = 'Custom'` を指定する。
- `itemId` は実行中のYMM4内のアイテムオブジェクトに付与される一時ID。再起動や再読み込みをまたいで使えない。`split` の応答は分割後のアイテム配列。分割後の編集にはその応答のIDを使う。
- `Frame` と `Layer` は0始まりの整数。`Length` は正のフレーム数。終了境界は `frame + length` で、`split` は開始と終了の間のフレームだけを受け付ける。秒指定は対象タイムラインの `fps` でフレームに換算する。

## 編集で影響する範囲

| 操作 | YMM4での挙動 |
| --- | --- |
| `move` | `Frame` と `Layer` は絶対位置。対象を選択し、グループ内の他のアイテムも一緒に動くことがある。 |
| `trim` | `Frame` は先頭位置、`Length` は先頭を維持した新しい尺。片方だけ指定する。対象を選択し、グループ内の他のアイテムにも適用されうる。隣接アイテムを詰める操作は行わない。 |
| `add-media` | `FilePath` はYMM4側のローカル絶対パス。UNCパスは対象外。`Length` を省略するとYMM4が決めた尺を使い、指定時は配置後に末尾を調整する。 |
| `add-voice` / `set-voice` | 話者の音声エンジンで音声を合成し、`VoiceItem` を配置・更新する。`Hatsuon` 省略時はYMM4が発音を自動生成する。尺は合成音声の長さに基づく（音声エンジン未導入時はYMM4の既定尺）。 |
| `set-item` | 指定キーのみ更新する。対象アイテム型で非対応のキーを指定するとエラーになる。`VoiceItem` では `x`/`y`/`opacity`/`zoom`/`rotation` 等が字幕プロパティに適用される。 |
| `undo` / `redo` | AI専用の履歴ではなく、アクティブなプロジェクトのYMM4履歴を使う。人が行った編集も含まれる。 |
| `save-as` | 既存の親フォルダに、新しい `.ymmp` を作成する。既存ファイルは上書きしない。応答は保存先とバイト数。 |

1回の呼び出しは1コマンド。複数コマンドを一括で確定したり取り消したりする機能はない。アイテムのグループ構成は現行の `timeline` 応答に含まれない。

30 fpsのタイムラインで、2秒地点のレイヤー3に3秒のテロップを置く例と、セリフを置く例。

```powershell
./Invoke-Ymm4.ps1 add-text @ymmArgs -Frame 60 -Length 90 -Layer 3 -Text 'こんにちは' -Properties @{ y = -300; fontSize = 64; fontColor = '#FFFFFF' }
./Invoke-Ymm4.ps1 add-voice @ymmArgs -CharacterName 'ゆっくり霊夢' -Frame 60 -Layer 1 -Text 'ゆっくりしていってね！'
```
