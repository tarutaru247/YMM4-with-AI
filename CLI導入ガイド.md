# YMM4 with AI のCLI導入ガイド

YMM4の「with AI チャット」にCLIを接続する手順です。外部AIアプリのチャットから直接編集を依頼する場合は、この設定は不要です。

## 1. 接続するAIと環境を確認する

利用者が接続先を指定した場合は、その指定を優先してください。指定がなければ、依頼を受けたアプリに対応するCLIを選びます。Codexなら `codex`、Antigravityなら `agy`、Claude Codeなら `claude` です。接続先を特定できない場合だけ、下の表から選んでもらってください。

| 接続先 | コマンド | プラグインが使う機能 |
| --- | --- | --- |
| [Codex CLI](https://developers.openai.com/codex/noninteractive/) | `codex` | `exec --sandbox read-only --disable shell_tool --disable unified_exec --json` |
| [Antigravity CLI](https://antigravity.google/docs/cli/headless/) | `agy` | `--input-format stream-json --output-format stream-json --sandbox --disable-slash-commands --settings` |
| [Claude Code CLI](https://code.claude.com/docs/en/cli-reference) | `claude` | `-p --output-format json --tools "" --permission-mode dontAsk` |

Windows版のPowerShellで次を実行します。例はCodex用です。ほかの接続先では `codex` を表のコマンドに置き換えます。

```powershell
pwsh -NoProfile -Command '$PSVersionTable.PSVersion'
$cli = 'codex'
Get-Command "$cli.exe","$cli.cmd" -All -ErrorAction SilentlyContinue |
    Select-Object Name, Source
```

PowerShell 7.4以降が必要です。対象の実行ファイルが見つかったら、配布元と場所を確かめ、`--help` で表の機能が使えるか確認します。Codexでは `codex exec --help` も確認します。利用できるCLIがある場合は再インストール不要です。

## 2. 足りないものを導入してログインする

1. PowerShellが不足している場合は [WindowsへのPowerShellのインストール](https://learn.microsoft.com/ja-jp/powershell/scripting/install/install-powershell-on-windows) を参照します。CLIが不足している場合は表の公式資料から対象製品の最新のWindows向け導入手順を確認し、その手順でインストールします。
2. YMM4は環境変数 `PATH` の各フォルダ、`%USERPROFILE%\.local\bin`、`%APPDATA%\npm` の順に、各フォルダ内の `.exe`、`.cmd` を探します。PowerShellの別名やWSL内のコマンドだけでは検出されません。必要なら実行ファイルがあるフォルダをユーザーのPATHに追加し、新しいターミナルで確認します。
3. 対象CLIを起動し、公式の案内に従って利用者本人がログインします。パスワードや認証コードをチャットに貼り付ける必要はありません。
4. 内部チャットではCLIの返したJSONをYMM4が検証して操作します。PowerShellの自動承認や全アクセスの許可は不要です。下記の起動オプションに対応するCLIを使用してください。

## 3. 利用者がYMM4で接続先を選ぶ

AIは次の操作を利用者に案内してください。作業中のプロジェクトがある場合は保存してから、インストールやPATH変更後にYMM4を再起動します。

1. 「ツール → with AI 設定 → 内部チャットの接続先」で対象のCLIを選びます。
2. 「CLIの場所を確認」で手順1の実行ファイルと一致するか確認し、「設定を保存」を押します。場所の確認だけでは、ログインや通信の成功までは分かりません。
3. 「タイムラインの閲覧」が許可されていることを確認し、編集画面を表示します。

## 4. 内部チャットで接続を試す

「起動」を押すと操作ガイド、編集ルール、対象のフォルダとプロセスID、許可設定がCLIに渡ります。送信時には指示と、閲覧を許可して添付を選択した場合のタイムライン情報が渡ります。必要な資料と操作結果も同じCLIに渡ります。利用中のAIの利用枠を消費する場合があります。

「ツール → with AI チャット」で次の文を送ります。外部AIアプリでの継続受信は不要です。

> 編集や保存はせず、今開いているYMM4のタイムラインを読み取って、アイテム数を教えて。

実際のタイムラインと返信が一致すれば確認完了です。失敗した場合は、実行ファイルの場所、ログイン状態、CLIの実行権限、YMM4の閲覧権限を順に確認します。AIが結果を確認できていない場合は、導入済みの項目と未確認の項目を分けて利用者に伝えてください。
