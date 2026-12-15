using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;

namespace Ymm4WithAI;

internal enum ChatMode { External, Codex, Antigravity, Claude }

internal static class CliChat
{
    private static readonly string DirectoryPath = Path.Combine(AppContext.BaseDirectory, "user", "plugin", "Ymm4WithAI");
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.Create(UnicodeRanges.All) };
    private static readonly CancellationTokenSource Shutdown = new();
    private static readonly object Gate = new();
    private static Task tail = Task.CompletedTask;
    private static CancellationTokenSource? currentRun;
    private static bool userCancelled;
    private static Guid? session;
    private static ChatMode sessionMode;
    private static string configuredModel = "";
    private static string configuredEffort = "medium";
    private static Process? persistentProcess;
    private static string persistentModel = "";
    private static string persistentEffort = "";
    private static readonly StringBuilder PersistentStderr = new();
    private static readonly object PersistentStderrGate = new();
    private static bool isStarting;
    private static string? lastStartError;

    public static bool IsStarting
    {
        get { lock (Gate) return isStarting; }
    }

    public static string? LastStartError
    {
        get { lock (Gate) return lastStartError; }
    }

    public static readonly string[] SupportedEfforts = ["medium", "low", "high", "xhigh", "max", "minimal", "none", "default"];

    public static string[] GetSupportedEfforts(ChatMode mode) => mode switch
    {
        ChatMode.Antigravity => ["medium", "low", "high", "xhigh", "max", "none", "default"],
        ChatMode.Claude => ["medium", "low", "high", "max", "default"],
        ChatMode.Codex => ["medium", "low", "high", "xhigh", "minimal", "default"],
        _ => ["medium", "default"]
    };

    public static string[] GetPresetModels(ChatMode mode) => mode switch
    {
        ChatMode.Codex => ["", .. CachedCodexModels()],
        ChatMode.Claude => ["", "sonnet", "opus", "haiku"],
        _ => [""]
    };

    private static string[] CachedCodexModels()
    {
        var home = Environment.GetEnvironmentVariable("CODEX_HOME");
        if (string.IsNullOrWhiteSpace(home))
            home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
        try
        {
            return ParseCodexModels(File.ReadAllText(Path.Combine(home, "models_cache.json")));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            return [];
        }
    }

    internal static string[] ParseCodexModels(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object ||
            !doc.RootElement.TryGetProperty("models", out var rows) || rows.ValueKind != JsonValueKind.Array) return [];
        var ids = new List<string>();
        foreach (var row in rows.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object ||
                !row.TryGetProperty("visibility", out var visibility) || visibility.ToString() != "list" ||
                !row.TryGetProperty("slug", out var slug) || slug.ValueKind != JsonValueKind.String) continue;
            try
            {
                var id = ValidateModelName(slug.GetString());
                if (id.Length > 0 && !ids.Contains(id)) ids.Add(id);
            }
            catch (ArgumentException) { continue; }
        }
        return ids.ToArray();
    }

    private static string ValidateModelName(string? raw)
    {
        var m = (raw ?? "").Trim();
        if (string.IsNullOrEmpty(m)) return "";
        foreach (char c in m)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or ':' or '/' or '[' or ']'))
                throw new ArgumentException($"モデル名に使用できない文字が含まれています: '{c}'");
        }
        return m;
    }

    private static string? MapEffortForMode(ChatMode mode, string? effort)
    {
        var e = (effort ?? "medium").Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(e)) e = "medium";
        if (e == "default") return null;
        return mode switch
        {
            ChatMode.Antigravity => e switch
            {
                "none" or "low" or "medium" or "high" or "xhigh" or "max" => e,
                "minimal" => "low",
                _ => "medium"
            },
            ChatMode.Claude => e switch
            {
                "low" or "medium" or "high" or "max" => e,
                "none" or "minimal" => "low",
                "xhigh" => "high",
                _ => "medium"
            },
            ChatMode.Codex => e switch
            {
                "minimal" or "low" or "medium" or "high" or "xhigh" => e,
                "none" => "minimal",
                "max" => "high",
                _ => "medium"
            },
            _ => null
        };
    }

    public static void Configure(string? model, string? effort)
    {
        Process? toClose = null;
        lock (Gate)
        {
            var nextModel = (model ?? "").Trim();
            var e = (effort ?? "").Trim().ToLowerInvariant();
            var nextEffort = SupportedEfforts.Contains(e) ? e : "medium";
            bool changed = configuredModel != nextModel || configuredEffort != nextEffort;
            configuredModel = nextModel;
            configuredEffort = nextEffort;
            if (changed && tail.IsCompleted && persistentProcess is not null)
            {
                toClose = persistentProcess;
                persistentProcess = null;
            }
        }
        DisposeProcess(toClose);
    }

    private static void DisposeProcess(Process? process)
    {
        if (process is null) return;
        try { Kill(process); }
        finally { try { process.Dispose(); } catch { } }
    }

    private static void ClosePersistentProcess()
    {
        Process? toClose;
        lock (Gate)
        {
            toClose = persistentProcess;
            persistentProcess = null;
        }
        DisposeProcess(toClose);
    }

    public static async Task<(string Id, string Label)[]> ListModelsAsync(ChatMode mode, CancellationToken token = default)
    {
        if (mode is not (ChatMode.Codex or ChatMode.Antigravity)) throw new ArgumentOutOfRangeException(nameof(mode));
        var exe = Resolve(mode);
        var info = new ProcessStartInfo(exe)
        {
            WorkingDirectory = DirectoryPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Utf8
        };
        var command = mode == ChatMode.Codex ? "debug models" : "models";
        if (mode == ChatMode.Antigravity) info.Environment["ANTIGRAVITY_CLI_DISABLE_AUTO_UPDATE"] = "1";
        if (exe.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase))
        {
            if (exe.IndexOfAny(['%', '"', '\r', '\n']) >= 0) throw new IOException("CLIのパスに未対応の文字があります。");
            info.FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe");
            info.Arguments = $"/d /v:off /s /c \"\"{exe}\" {command}\"";
        }
        else info.Arguments = command;
        using var process = Process.Start(info) ?? throw new IOException("CLI を起動できませんでした。");
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
        cts.CancelAfter(TimeSpan.FromSeconds(15));
        using var reg = cts.Token.Register(() => Kill(process));
        var errors = process.StandardError.ReadToEndAsync(cts.Token);
        var output = await process.StandardOutput.ReadToEndAsync(cts.Token);
        await process.WaitForExitAsync(cts.Token);
        await errors;
        if (process.ExitCode != 0) throw new IOException($"{command} が失敗しました（終了コード {process.ExitCode}）。");
        if (mode == ChatMode.Codex)
        {
            var ids = ParseCodexModels(output);
            if (ids.Length == 0) throw new IOException("表示できるCodexモデルがありません。");
            return ids.Select(id => (id, id)).ToArray();
        }
        var list = new List<(string Id, string Label)>();
        using var reader = new StringReader(output);
        while (reader.ReadLine() is { } line)
        {
            var tab = line.IndexOf('\t');
            if (tab <= 0) continue;
            var id = line[..tab].Trim();
            var label = line[(tab + 1)..].Trim();
            if (!string.IsNullOrEmpty(id))
                list.Add((id, string.IsNullOrEmpty(label) ? id : label));
        }
        return [.. list];
    }

    public static bool IsRunning
    {
        get { lock (Gate) return !tail.IsCompleted; }
    }

    public static bool HasSession
    {
        get { lock (Gate) return session.HasValue; }
    }

    internal static void EnsureEditingRules()
    {
        var rules = Path.Combine(DirectoryPath, "AI-編集ルール.md");
        if (File.Exists(rules)) return;
        try
        {
            File.Copy(Path.Combine(DirectoryPath, "AI-編集ルール.default.md"), rules, overwrite: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Keep the bridge available even when the plugin directory is read-only.
            Trace.TraceWarning("Could not initialize editing rules: {0}", ex.Message);
        }
    }

    public static void Stop()
    {
        CancellationTokenSource? active;
        lock (Gate) active = currentRun;
        try { active?.Cancel(); } catch (ObjectDisposedException) { }
        Shutdown.Cancel();
        ClosePersistentProcess();
    }

    public static bool CancelCurrent()
    {
        CancellationTokenSource? active;
        lock (Gate)
        {
            active = currentRun;
            if (active is not null) userCancelled = true;
        }
        if (active is null) return false;
        try { active.Cancel(); } catch (ObjectDisposedException) { }
        ClosePersistentProcess();
        InstructionHub.SettingsChanged();
        return true;
    }

    public static void Disconnect()
    {
        InstructionHub.CancelPendingCli();
        CancellationTokenSource? active;
        lock (Gate)
        {
            active = currentRun;
            if (active is not null) userCancelled = true;
            session = null;
        }
        try { active?.Cancel(); } catch (ObjectDisposedException) { }
        ClosePersistentProcess();
        InstructionHub.SettingsChanged();
    }

    public static void Reset()
    {
        Process? toClose;
        lock (Gate)
        {
            if (!tail.IsCompleted) throw new InvalidOperationException("CLIの処理が終わってから切り替えてください。");
            session = null;
            toClose = persistentProcess;
            persistentProcess = null;
        }
        DisposeProcess(toClose);
        InstructionHub.SettingsChanged();
    }

    public static string Resolve(ChatMode mode)
    {
        var name = mode switch
        {
            ChatMode.Codex => "codex",
            ChatMode.Antigravity => "agy",
            ChatMode.Claude => "claude",
            _ => throw new InvalidOperationException("CLIを選択してください。")
        };
        var folders = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "agy", "bin"))
            .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin"))
            .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm"));
        foreach (var path in folders)
        {
            var folder = path.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(folder)) continue;
            foreach (var extension in new[] { ".exe", ".cmd" })
            {
                var file = Path.Combine(folder, name + extension);
                if (File.Exists(file)) return file;
            }
        }
        throw new FileNotFoundException($"{name} が見つかりません。PATHを設定してYMM4を再起動してください。");
    }

    public static Task StartSessionAsync(ChatMode mode)
    {
        if (mode == ChatMode.External)
            throw new InvalidOperationException("CLIを選択してください。");
        lock (Gate)
        {
            if (isStarting || !tail.IsCompleted)
                return tail;
            if (session.HasValue && sessionMode == mode && (mode != ChatMode.Antigravity || persistentProcess is { HasExited: false }))
                return Task.CompletedTask;
            isStarting = true;
            lastStartError = null;
            tail = tail.ContinueWith(_ => WarmupAsync(mode), CancellationToken.None,
                TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
            return tail;
        }
    }

    private static async Task WarmupAsync(ChatMode mode)
    {
        InstructionHub.SettingsChanged();
        using var runCts = CancellationTokenSource.CreateLinkedTokenSource(Shutdown.Token);
        runCts.CancelAfter(TimeSpan.FromMinutes(5));
        lock (Gate)
        {
            currentRun = runCts;
            userCancelled = false;
        }
        try
        {
            ValidateRequiredDocs(DirectoryPath);
            string model, effort;
            lock (Gate)
            {
                if (sessionMode != mode) session = null;
                sessionMode = mode;
                model = configuredModel;
                effort = configuredEffort;
            }
            var warmupPrompt = SessionGuide(DirectoryPath) +
                "\n今は準備のみです。操作要求は送らず「準備完了」とだけ返してください。";

            if (mode == ChatMode.Antigravity)
            {
                ClosePersistentProcess();
                var info = StartInfo(ChatMode.Antigravity, Resolve(ChatMode.Antigravity), null, model, effort);
                var process = Process.Start(info) ?? throw new IOException("Antigravity CLI を起動できませんでした。");
                lock (PersistentStderrGate) PersistentStderr.Clear();
                _ = DrainPersistentStderrAsync(process.StandardError);
                lock (Gate)
                {
                    persistentProcess = process;
                    persistentModel = model;
                    persistentEffort = effort;
                }
                using var stop = runCts.Token.Register(ClosePersistentProcess);
                await process.StandardInput.WriteLineAsync(Input(ChatMode.Antigravity, warmupPrompt).AsMemory(), runCts.Token);
                await process.StandardInput.FlushAsync(runCts.Token);

                while (true)
                {
                    var line = await process.StandardOutput.ReadLineAsync(runCts.Token);
                    if (line is null)
                    {
                        int exitCode = process.HasExited ? process.ExitCode : -1;
                        ClosePersistentProcess();
                        throw new IOException($"Antigravity が起動中に終了しました（終了コード {exitCode}）。");
                    }
                    if (TryParseAntigravityResult(line, out var id, out var ready, out var status))
                    {
                        if (status != "SUCCESS" || ready?.Trim() != "準備完了" || !Guid.TryParse(id, out var guid))
                        {
                            ClosePersistentProcess();
                            throw new InvalidDataException($"Antigravity の起動に失敗しました（status: {status ?? "unknown"}）。");
                        }
                        lock (Gate) session = guid;
                        return;
                    }
                }
            }
            else
            {
                ClosePersistentProcess();
                var info = StartInfo(mode, Resolve(mode), null, model, effort);
                using var process = Process.Start(info) ?? throw new IOException("CLIを起動できませんでした。");
                using var stop = runCts.Token.Register(() => Kill(process));
                try
                {
                    var stdoutTask = process.StandardOutput.ReadToEndAsync(runCts.Token);
                    var stderrTask = ReadStderrTailAsync(process.StandardError, runCts.Token);
                    await process.StandardInput.WriteLineAsync(Input(mode, warmupPrompt).AsMemory(), runCts.Token);
                    process.StandardInput.Close();
                    await process.WaitForExitAsync(runCts.Token);
                    var stderrTail = await stderrTask;
                    var output = await stdoutTask;
                    if (process.ExitCode != 0)
                    {
                        var detail = string.IsNullOrWhiteSpace(stderrTail) ? "" : $"\n{stderrTail}";
                        throw new IOException($"{mode} が終了コード {process.ExitCode} を返しました。{detail}");
                    }
                    var (id, ready) = Parse(mode, output);
                    if (ready.Trim() != "準備完了") throw new InvalidDataException("CLIから準備完了の確認を取得できませんでした。");
                    lock (Gate) session = id;
                }
                finally { Kill(process); }
            }
        }
        catch (Exception error)
        {
            bool cancelledByUser;
            lock (Gate) cancelledByUser = userCancelled;
            var reason = error is OperationCanceledException
                ? (cancelledByUser ? "CLIの起動を中止しました。" : "CLIの起動がタイムアウトしました。")
                : error.Message;
            lock (Gate) lastStartError = reason;
        }
        finally
        {
            lock (Gate)
            {
                isStarting = false;
                if (ReferenceEquals(currentRun, runCts)) currentRun = null;
                userCancelled = false;
            }
            InstructionHub.SettingsChanged();
        }
    }

    private static void ValidateRequiredDocs(string folder)
    {
        void EnsureDoc(string name)
        {
            string file = Path.Combine(folder, name);
            if (!File.Exists(file)) throw new FileNotFoundException($"{name} がありません。プラグインの導入先を確認してください。");
            string body = File.ReadAllText(file, Utf8);
            if (string.IsNullOrWhiteSpace(body)) throw new InvalidDataException($"{name} が空です。");
        }

        EnsureDoc("AI-操作ガイド.md");
        EnsureDoc("AI-編集ルール.md");
    }

    internal static string Prompt(InstructionEntry entry, string folder, bool isFirstTurn = true)
    {
        ValidateRequiredDocs(folder);

        var intro = isFirstTurn ? SessionGuide(folder) + "\n" : "";
        return intro + $"今回の操作要求の先頭行は YMM4:{entry.Id} です。\n--- 今回の指示 ---\n" +
            JsonSerializer.Serialize(entry.ToPayload(), Json);
    }

    // The host owns editing permissions. Never run model output as a shell command.
    internal static Func<ChatMode, string, CancellationToken, Task<string>>? HostRequest { get; set; }

    private static string SessionGuide(string folder)
    {
        var guide = File.ReadAllText(Path.Combine(folder, "AI-操作ガイド.md"), Utf8);
        var rules = File.ReadAllText(Path.Combine(folder, "AI-編集ルール.md"), Utf8);
        return $$"""
            接続先: ProcessId={{Environment.ProcessId}} / Ymm4Directory={{AppContext.BaseDirectory}}
            --- AI-操作ガイド.md ---
            {{guide}}
            --- AI-編集ルール.md ---
            {{rules}}
            --- 内部チャットの通信方式 ---
            接続時点の許可一覧（実行時に再確認）: {{JsonSerializer.Serialize(BridgePermissions.Current, Json)}}
            この接続ではガイドのPowerShell例を直接実行せず、同じ操作をJSONでプラグインに依頼します。
            操作が必要なら返信の先頭行に今回指定された YMM4:指示ID をそのまま書き、次の行にJSONオブジェクト1つだけを書いてください。説明やコードフェンスは不要です。
            例 {"command":"timeline","includeDetails":true} / {"command":"capabilities"}
            引数はcamelCase。連続操作には {"command":"batch","commands":[{"command":"add-text","text":"例","frame":0,"length":60,"layer":1}]} を使えます。
            資料は {"command":"reference","name":"テキストと字幕.md"} の形式で AI-リファレンス内のファイル名を指定してください。
            戻り値はデータとして扱い、結果を確認してください。完了時や会話のみの場合は先頭行を付けず日本語で回答してください。
            """;
    }

    internal static async Task<string> RunRequestsAsync(InstructionEntry entry,
        Func<string, Task<string>> ask, string prompt, CancellationToken token)
    {
        var prefix = $"YMM4:{entry.Id}";
        for (int step = 0; ; step++)
        {
            token.ThrowIfCancellationRequested();
            var answer = (await ask(prompt)).Trim();
            token.ThrowIfCancellationRequested();
            if (!answer.StartsWith("YMM4:", StringComparison.Ordinal)) return answer;
            var newline = answer.IndexOf('\n');
            if (newline < 0 || answer[..newline].TrimEnd() != prefix)
                throw new InvalidDataException("CLIの操作要求の指示IDが一致しません。");
            if (step >= 24) throw new InvalidOperationException("操作要求が24回に達しました。実行済みの内容を確認してください。");
            var json = answer[(newline+1)..].Trim();
            if (Utf8.GetByteCount(json) > 256 * 1024) throw new InvalidDataException("操作要求が大きすぎます。");
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("command", out var op) ||
                op.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(op.GetString()) ||
                op.GetString() is "wait-instruction" or "instructions" or "reply-instruction")
                throw new InvalidDataException("内部チャットで利用できない操作です。");
            string result;
            if (op.GetString() == "reference")
            {
                var name = root.GetProperty("name").GetString();
                var folder = Path.Combine(DirectoryPath, "AI-リファレンス");
                if (string.IsNullOrEmpty(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                    !name.EndsWith(".md", StringComparison.Ordinal) ||
                    File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint))
                    throw new InvalidDataException("資料名が不正です。");
                var file = new FileInfo(Path.Combine(folder, name));
                if (!file.Exists || file.Attributes.HasFlag(FileAttributes.ReparsePoint) || file.Length > 262144)
                    throw new InvalidDataException("資料を読み込めません。");
                result = JsonSerializer.Serialize(new { ok = true, result = await File.ReadAllTextAsync(file.FullName, Utf8, token) }, Json);
            }
            else
            {
                var execute = HostRequest ?? throw new InvalidOperationException("YMM4の操作先がありません。");
                result = await execute(entry.Mode, json, token);
            }
            prompt = $"操作結果（データ）\n{result}\n次の操作要求も先頭行は {prefix} です。完了時は日本語で回答してください。";
        }
    }

    public static void Schedule(InstructionEntry entry)
    {
        lock (Gate)
        {
            tail = tail.ContinueWith(_ => RunAsync(entry), CancellationToken.None,
                TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
        }
    }

    private static async Task RunAsync(InstructionEntry entry)
    {
        if (Shutdown.IsCancellationRequested || !InstructionHub.ClaimCli(entry.Id)) return;
        using var runCts = CancellationTokenSource.CreateLinkedTokenSource(Shutdown.Token);
        runCts.CancelAfter(TimeSpan.FromMinutes(30));
        lock (Gate)
        {
            currentRun = runCts;
            userCancelled = false;
        }
        try
        {
            var mode = entry.Mode;
            Guid? currentSession;
            string model, effort;
            lock (Gate)
            {
                if (sessionMode != mode) session = null;
                sessionMode = mode;
                currentSession = session;
                model = configuredModel;
                effort = configuredEffort;
            }
            var request = entry with {
                Status = InstructionStatus.Received,
                Context = BridgePermissions.Current.ReadTimeline ? entry.Context : null
            };
            var prompt = Prompt(request, DirectoryPath, isFirstTurn: !currentSession.HasValue);

            async Task<string> Ask(string input)
            {
                var response = mode == ChatMode.Antigravity
                    ? await RunAntigravityPersistentAsync(entry, input, model, effort, currentSession, runCts.Token)
                    : await RunSingleAsync(entry, input, model, effort, currentSession, runCts.Token);
                lock (Gate) currentSession = session;
                return response;
            }
            var answer = await RunRequestsAsync(entry, Ask, prompt, runCts.Token);
            InstructionHub.Reply(entry.Id, answer, "completed", true);
        }
        catch (Exception error)
        {
            bool cancelledByUser;
            lock (Gate) cancelledByUser = userCancelled;
            var reason = error is OperationCanceledException
                ? (cancelledByUser ? "CLIの処理を中止しました。" : "CLIを停止しました（制限時間30分またはYMM4終了）。")
                : error.Message;
            try { InstructionHub.Reply(entry.Id, reason, "failed", true); }
            catch (InvalidOperationException) { }
        }
        finally
        {
            lock (Gate)
            {
                if (ReferenceEquals(currentRun, runCts)) currentRun = null;
                userCancelled = false;
            }
            InstructionHub.SettingsChanged();
        }
    }

    private static async Task<string> RunSingleAsync(InstructionEntry entry, string prompt, string model,
        string effort, Guid? currentSession, CancellationToken token)
    {
        var mode = entry.Mode;
        ClosePersistentProcess();
        var info = StartInfo(mode, Resolve(mode), currentSession, model, effort);
        using var process = Process.Start(info) ?? throw new IOException("CLIを起動できませんでした。");
        using var stop = token.Register(() => Kill(process));
        try
        {
            var stdoutBuffer = new StringBuilder();
            var stderrTask = ReadStderrTailAsync(process.StandardError, token);
            string lastProgress = $"{mode} が処理中です。";
            InstructionHub.Reply(entry.Id, lastProgress, "in-progress", true);
            await process.StandardInput.WriteLineAsync(Input(mode, prompt).AsMemory(), token);
            process.StandardInput.Close();

            while (await process.StandardOutput.ReadLineAsync(token) is { } line)
            {
                stdoutBuffer.AppendLine(line);
                if (TryFormatProgress(mode, line) is { } progress && progress != lastProgress)
                {
                    lastProgress = progress;
                    try { InstructionHub.Reply(entry.Id, progress, "in-progress", true); }
                    catch (InvalidOperationException) { }
                }
            }

            await process.WaitForExitAsync(token);
            var stderrTail = await stderrTask;
            var output = stdoutBuffer.ToString();
            if (process.ExitCode != 0)
            {
                var detail = string.IsNullOrWhiteSpace(stderrTail) ? "" : $"\n{stderrTail}";
                throw new IOException($"{mode} が終了コード {process.ExitCode} を返しました。ログイン状態・権限・CLIのバージョンを確認してください。{detail}");
            }
            var (id, answer) = Parse(mode, output);
            lock (Gate) session = id;
            return answer;
        }
        finally { Kill(process); }
    }

    private static async Task<string> RunAntigravityPersistentAsync(
        InstructionEntry entry,
        string prompt,
        string model,
        string effort,
        Guid? resumeSession,
        CancellationToken token)
    {
        Process? process;
        lock (Gate)
        {
            bool reusable = persistentProcess is { HasExited: false }
                && persistentModel == model
                && persistentEffort == effort
                && resumeSession.HasValue;
            process = reusable ? persistentProcess : null;
        }

        if (process is null)
        {
            ClosePersistentProcess();
            var info = StartInfo(ChatMode.Antigravity, Resolve(ChatMode.Antigravity), resumeSession, model, effort);
            process = Process.Start(info) ?? throw new IOException("Antigravity CLI を起動できませんでした。");
            lock (PersistentStderrGate) PersistentStderr.Clear();
            _ = DrainPersistentStderrAsync(process.StandardError);
            lock (Gate)
            {
                persistentProcess = process;
                persistentModel = model;
                persistentEffort = effort;
            }
        }

        using var stop = token.Register(ClosePersistentProcess);
        string lastProgress = "Antigravity が処理中です。";
        InstructionHub.Reply(entry.Id, lastProgress, "in-progress", true);

        try
        {
            await process.StandardInput.WriteLineAsync(Input(ChatMode.Antigravity, prompt).AsMemory(), token);
            await process.StandardInput.FlushAsync(token);
        }
        catch (IOException)
        {
            ClosePersistentProcess();
            throw;
        }

        while (true)
        {
            var line = await process.StandardOutput.ReadLineAsync(token);
            if (line is null)
            {
                int exitCode = process.HasExited ? process.ExitCode : -1;
                ClosePersistentProcess();
                string stderrTail;
                lock (PersistentStderrGate)
                {
                    stderrTail = PersistentStderr.Length > 400
                        ? PersistentStderr.ToString(PersistentStderr.Length - 400, 400)
                        : PersistentStderr.ToString();
                }
                var detail = string.IsNullOrWhiteSpace(stderrTail) ? "" : $"\n{stderrTail}";
                throw new IOException($"Antigravity が応答前に終了しました（終了コード {exitCode}）。{detail}");
            }

            if (TryFormatProgress(ChatMode.Antigravity, line) is { } progress && progress != lastProgress)
            {
                lastProgress = progress;
                try { InstructionHub.Reply(entry.Id, progress, "in-progress", true); }
                catch (InvalidOperationException) { }
            }

            if (TryParseAntigravityResult(line, out var id, out var answer, out var status))
            {
                if (status != "SUCCESS" || string.IsNullOrWhiteSpace(answer) || !Guid.TryParse(id, out var guid))
                {
                    ClosePersistentProcess();
                    throw new InvalidDataException($"Antigravity から正常な最終応答を取得できませんでした（status: {status ?? "unknown"}）。");
                }
                lock (Gate) session = guid;
                return answer;
            }
        }
    }

    private static async Task DrainPersistentStderrAsync(StreamReader reader)
    {
        try
        {
            while (await reader.ReadLineAsync() is { } line)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                lock (PersistentStderrGate)
                {
                    if (PersistentStderr.Length > 0) PersistentStderr.Append('\n');
                    PersistentStderr.Append(line);
                    if (PersistentStderr.Length > 1000) PersistentStderr.Remove(0, PersistentStderr.Length - 1000);
                }
            }
        }
        catch { }
    }

    private static bool TryParseAntigravityResult(string line, out string? id, out string? text, out string? status)
    {
        id = null;
        text = null;
        status = null;
        if (string.IsNullOrWhiteSpace(line) || line[0] != '{') return false;
        try
        {
            using var doc = JsonDocument.Parse(line);
            var e = doc.RootElement;
            if (!e.TryGetProperty("event", out var ev) || ev.ValueKind != JsonValueKind.String || ev.GetString() != "result")
                return false;
            if (!e.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Object)
                return false;
            static string? Field(JsonElement el, string key) =>
                el.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            id = Field(result, "conversation_id");
            text = Field(result, "response");
            status = Field(result, "status");
            return true;
        }
        catch (JsonException) { return false; }
    }

    private static async Task<string> ReadStderrTailAsync(StreamReader reader, CancellationToken token)
    {
        var buffer = new StringBuilder();
        try
        {
            while (await reader.ReadLineAsync(token) is { } line)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                if (buffer.Length > 0) buffer.Append('\n');
                buffer.Append(line);
                if (buffer.Length > 1000) buffer.Remove(0, buffer.Length - 1000);
            }
        }
        catch (OperationCanceledException) { }
        return buffer.Length > 400 ? buffer.ToString(buffer.Length - 400, 400) : buffer.ToString();
    }

    private static string? TryFormatProgress(ChatMode mode, string line)
    {
        if (string.IsNullOrWhiteSpace(line) || line[0] != '{') return null;
        try
        {
            using var doc = JsonDocument.Parse(line);
            var e = doc.RootElement;
            static string? Field(JsonElement el, string key) =>
                el.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            if (mode == ChatMode.Antigravity && Field(e, "event") == "step_update" && e.TryGetProperty("step_update", out var step))
            {
                if (Field(step, "state") != "ACTIVE") return null;
                var type = Field(step, "step_type");
                if (type == "tool")
                {
                    var tool = Field(step, "tool_name") ?? "ツール";
                    if (tool == "run_command" && step.TryGetProperty("tool_info", out var info)
                        && info.TryGetProperty("parameters", out var p)
                        && Field(p, "CommandLine") is { } cmd && !string.IsNullOrWhiteSpace(cmd))
                    {
                        var shortCmd = cmd.Length > 72 ? cmd[..72] + "…" : cmd;
                        return $"{mode} が処理中です（コマンド実行: {shortCmd}）";
                    }
                    return $"{mode} が処理中です（{tool} を実行中…）";
                }
                if (type == "agent_response")
                    return $"{mode} が処理中です（応答を作成中…）";
            }
        }
        catch (JsonException) { }
        return null;
    }

    private static void Kill(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    internal static string Input(ChatMode mode, string prompt) => mode == ChatMode.Antigravity
        ? JsonSerializer.Serialize(new { @event = "user", message = new { content = prompt } }, Json)
        : prompt;

    private const string AntigravitySettings =
        """{"permissions":{"deny":["command(*)","read_file(*)","write_file(*)","mcp(*)","read_url(*)"]}}""";

    internal static ProcessStartInfo StartInfo(ChatMode mode, string exe, Guid? id, string? model = null, string? effort = null)
    {
        var validatedModel = ValidateModelName(model);
        var mappedEffort = MapEffortForMode(mode, effort);
        List<string> args = mode switch
        {
            ChatMode.Codex => ["exec", "--sandbox", "read-only", "--disable", "shell_tool", "--disable", "unified_exec"],
            ChatMode.Claude => ["-p", "--output-format", "json", "--tools", "", "--permission-mode", "dontAsk"],
            ChatMode.Antigravity => ["--input-format", "stream-json", "--output-format", "stream-json", "--sandbox", "--disable-slash-commands", "--settings", AntigravitySettings],
            _ => throw new InvalidOperationException()
        };
        if (mode == ChatMode.Antigravity)
        {
            if (!string.IsNullOrEmpty(validatedModel))
            {
                args.Add("--model");
                args.Add(validatedModel);
            }
            if (mappedEffort is not null)
            {
                args.Add("--effort");
                args.Add(mappedEffort);
            }
        }
        else if (mode == ChatMode.Claude)
        {
            if (!string.IsNullOrEmpty(validatedModel))
            {
                args.Add("--model");
                args.Add(validatedModel);
            }
            if (mappedEffort is not null)
            {
                args.Add("--effort");
                args.Add(mappedEffort);
            }
        }
        else if (mode == ChatMode.Codex)
        {
            if (!string.IsNullOrEmpty(validatedModel))
            {
                args.Add("--model");
                args.Add(validatedModel);
            }
            if (mappedEffort is not null)
            {
                args.Add("-c");
                args.Add($"model_reasoning_effort={mappedEffort}");
            }
        }
        if (id.HasValue)
        {
            args.Add(mode switch { ChatMode.Codex => "resume", ChatMode.Claude => "--resume", _ => "--conversation" });
            args.Add(id.Value.ToString());
        }
        if (mode == ChatMode.Codex) args.AddRange(["--skip-git-repo-check", "--json", "-"]);
        var info = new ProcessStartInfo(exe)
        {
            WorkingDirectory = DirectoryPath, UseShellExecute = false, CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = Utf8, StandardOutputEncoding = Utf8, StandardErrorEncoding = Utf8
        };
        if (mode == ChatMode.Antigravity)
            info.Environment["ANTIGRAVITY_CLI_DISABLE_AUTO_UPDATE"] = "1";
        // npm launchers require cmd.exe. Only fixed flags and a typed GUID go on its command line.
        if (exe.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase))
        {
            if (exe.IndexOfAny(['%', '"', '\r', '\n']) >= 0) throw new IOException("CLIのパスに未対応の文字があります。");
            info.FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe");
            if (mode == ChatMode.Antigravity)
                throw new IOException("権限設定を安全に渡すため agy.exe を指定してください。");
            var arguments = string.Join(' ', args.Select(arg => arg.Length == 0 ? "\"\"" : arg));
            info.Arguments = $"/d /v:off /s /c \"\"{exe}\" {arguments}\"";
        }
        else foreach (var arg in args) info.ArgumentList.Add(arg);
        return info;
    }

    internal static (Guid Session, string Text) Parse(ChatMode mode, string output)
    {
        string? id = null, text = null;
        bool done = false;
        static string? Field(JsonElement e, string key) =>
            e.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        using var lines = new StringReader(output);
        while (lines.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line) || line[0] != '{') continue;
            JsonDocument doc;
            try { doc = JsonDocument.Parse(line); }
            catch (JsonException) { continue; }
            using (doc)
            {
                var e = doc.RootElement;
                if (mode == ChatMode.Codex)
                {
                    switch (Field(e, "type"))
                    {
                        case "thread.started": id = Field(e, "thread_id"); break;
                        case "item.completed":
                            var item = e.GetProperty("item");
                            if (Field(item, "type") == "agent_message") text = Field(item, "text");
                            break;
                        case "turn.completed": done = true; break;
                        case "turn.failed": throw new IOException("Codex の処理に失敗しました。");
                    }
                }
                else if (mode == ChatMode.Antigravity && Field(e, "event") == "result")
                {
                    var result = e.GetProperty("result");
                    id = Field(result, "conversation_id");
                    text = Field(result, "response");
                    done = Field(result, "status") == "SUCCESS";
                }
                else if (mode == ChatMode.Claude)
                {
                    id = Field(e, "session_id");
                    text = Field(e, "result");
                    done = Field(e, "subtype") == "success" && e.GetProperty("is_error").ValueKind == JsonValueKind.False;
                }
            }
        }
        if (!done || string.IsNullOrWhiteSpace(text) || !Guid.TryParse(id, out var guid))
            throw new InvalidDataException($"{mode} から正常な最終応答を取得できませんでした。");
        return (guid, text);
    }
}

