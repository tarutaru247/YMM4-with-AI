# YMM4 with AI のCLI導入ガイド

YMM4の「with AI チャット」にCLIを接続する手順です。外部AIアプリのチャットから直接編集を依頼する場合は、この設定は不要です。

## 1. 接続するAIと環境を確認する

利用者が接続先を指定した場合は、その指定を優先してください。指定がなければ、依頼を受けたアプリに対応するCLIを選びます。Codexなら `codex`、Antigravityなら `agy`、Claude Codeなら `claude` です。接続先を特定できない場合だけ、下の表から選んでもらってください。

| 接続先 | コマンド | プラグインが使う機能 |
| --- | --- | --- |
| [Codex CLI](https://developers.openai.com/codex/noninteractive/) | `codex` | `exec --approve-for-me --json` |
| [Antigravity CLI](https://antigravity.google/docs/cli/headless/) | `agy` | `--input-format stream-json --output-format stream-json --mode auto --settings` |
| [Claude Code CLI](https://code.claude.com/docs/en/cli-reference) | `claude` | `-p --output-format json` |

Windows版のPowerShellで次を実行します。例はCodex用です。ほかの接続先では `codex` を表のコマンドに置き換えます。

```powershell
pwsh -NoProfile -Command '$PSVersionTable.PSVersion'
$cli = 'codex'
Get-Command "$cli.exe","$cli.cmd" -All -ErrorAction SilentlyContinue |
    Select-Object Name, Source
```

PowerShell 7.4以降が必要です。対象の実行ファイルが見つかったら、配布元と場所を確かめ、`--help` で表の機能が使えるか確認します。Codexでは `codex exec --help` も確認します。利用できるCLIがある場合は再インストール不要です。

### 接続時の権限確認と設定（必須）

初回CLI接続を設定するAIは、**YMM4で「起動」を案内する前に**、対象CLIの現在の権限設定を確認し、制作作業の幅を広げるための高い権限（外部AIアプリと同等以上に素材の読み書き・外部ツール実行・Web調査ができる権限）を具体的に提案して、**利用者の明示的な許可を求めてください**。

提案時には必ず次の 4 点を伝えます（外部通信を伴う場合は接続先と送信内容も明示します）：
- **目的**（例：素材フォルダの読み込み、変換済み素材の書き出し、FFmpeg・Python・`Invoke-Ymm4.ps1` 等の実行、Web調査までチャット1つで完結させる）
- **対象**（対象のプロジェクト／素材フォルダ、許可するコマンドやツール、Web検索など）
- **リスク**（対象フォルダ内のファイル上書き・変更、意図しないコマンド実行や外部送信の可能性）
- **有効期間**（例：今回の制作フォルダ限定／CLIの共通設定として継続）

> 提案例：
> 「YMM4の内部チャットから、アプリのチャットと同じように素材の読み書き・FFmpegなどの外部ツール実行・Web調査・`Invoke-Ymm4.ps1` の実行までまとめて行えるようにするため、対象CLI（例：`agy` / `codex` / `claude`）に高い実行権限を設定しますか？
> - 対象：作業フォルダ（例：`D:\Videos\ProjectA`）の読み書き、PowerShell・FFmpeg等のコマンド実行、Web調査
> - リスク：対象フォルダ内のファイル上書きやコマンド実行が自動で行われる可能性があります
> - 有効期間：CLIの設定を変更するまで継続（いつでも元に戻せます）
> 許可しない場合は、現在の権限のまま接続します。」

**承認後の反映ルール：**
- **承認された範囲だけ** を対象CLIの公式設定へ反映します（すでに許可済みの範囲は再確認不要。返答がない場合や断られた場合は権限を広げず現状を維持し、現在の権限でできる範囲を案内します）。
- 各CLIの主な設定先（最新キー名は対象CLIの公式ドキュメントまたは `--help` で確認してください）：
  - **Codex CLI**：`%USERPROFILE%\.codex\config.toml`（`sandbox_mode`、`approval_policy`、作業フォルダ設定など。プラグインは非対話での自動承認に `--approve-for-me` を使用します。Windowsで `apply deny-read ACLs` エラーが出る場合は `[windows]` の `sandbox = "mxc"` を確認してください）
  - **Antigravity CLI（`agy`）**：`%USERPROFILE%\.gemini\antigravity-cli\settings.json`（`permissions.allow` への対象フォルダ・コマンド許可など。プラグイン側でもセッション限定で `Invoke-Ymm4.ps1` を許可します）
  - **Claude Code CLI**：`%USERPROFILE%\.claude\settings.json` または対象フォルダの `.claude\settings.local.json`（`permissions.allow` への `Bash` / `Read` / `Edit` / `Write` / `WebSearch` / `WebFetch` 等）
- CLIの権限を広げても、YMM4内の操作範囲（閲覧・再生・編集・別名保存・キャラ複製編集）は「with AI 設定」で独立して制御されます。YMM4側の権限も合わせて利用者に確認してください。

## 2. 足りないものを導入してログインする

1. PowerShellが不足している場合は [WindowsへのPowerShellのインストール](https://learn.microsoft.com/ja-jp/powershell/scripting/install/install-powershell-on-windows) を参照します。CLIが不足している場合は表の公式資料から対象製品の最新のWindows向け導入手順を確認し、その手順でインストールします。
2. YMM4は環境変数 `PATH` の各フォルダ、`%LOCALAPPDATA%\agy\bin`、`%USERPROFILE%\.local\bin`、`%APPDATA%\npm` の順に、各フォルダ内の `.exe`、`.cmd` を探します。PowerShellの別名やWSL内のコマンドだけでは検出されません。必要なら実行ファイルがあるフォルダをユーザーのPATHに追加し、新しいターミナルで確認します。
3. 対象CLIを起動し、公式の案内に従って利用者本人がログインします。パスワードや認証コードをチャットに貼り付ける必要はありません。
4. 非対話実行時に `Invoke-Ymm4.ps1` や承認済みの外部ツールが実行できる権限設定になっていることを確認してください（Antigravity CLI ではプラグイン側でもセッション限定で `Invoke-Ymm4.ps1` を許可します）。下記の起動オプションに対応するCLIを使用してください。

## 3. 利用者がYMM4で接続先を選ぶ

AIは次の操作を利用者に案内してください。作業中のプロジェクトがある場合は保存してから、インストールやPATH変更後にYMM4を再起動します。

1. 「ツール → with AI 設定 → 内部チャットの接続先」で対象のCLIを選びます。
2. 「CLIの場所を確認」で手順1の実行ファイルと一致するか確認し、「設定を保存」を押します。場所の確認だけでは、ログインや通信の成功までは分かりません。
3. 「タイムラインの閲覧」が許可されていることを確認し、編集画面を表示します。

## 4. 内部チャットで接続を試す

「起動」を押すとCLIが起動し、`AI-操作ガイド.md` と `AI-編集ルール.md` の事前読み込みと接続先（フォルダとプロセスID）の共有を行います。送信時には指示と、閲覧を許可して添付を選択した場合のタイムライン情報が渡ります。利用中のAIの利用枠を消費する場合があります。

「ツール → with AI チャット」で次の文を送ります。外部AIアプリでの継続受信は不要です。

> 編集や保存はせず、今開いているYMM4のタイムラインを読み取って、アイテム数を教えて。

実際のタイムラインと返信が一致すれば確認完了です。失敗した場合は、実行ファイルの場所、ログイン状態、CLIの実行権限、YMM4の閲覧権限を順に確認します。AIが結果を確認できていない場合は、導入済みの項目と未確認の項目を分けて利用者に伝えてください。
