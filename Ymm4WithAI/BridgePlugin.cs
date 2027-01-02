using System.Buffers.Binary;
using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using YukkuriMovieMaker.Plugin;
using YukkuriMovieMaker.Project;
using YukkuriMovieMaker.Project.Items;
using YukkuriMovieMaker.ViewModels;

namespace Ymm4WithAI;

[PluginDetails(AuthorName = "YMM4 with AI")]
public sealed class BridgePlugin : IToolPlugin
{
    private static readonly Lazy<Task> Listener = new(() => Task.Run(BridgeServer.ListenAsync));

    public BridgePlugin() => EnsureListenerStarted();

    static BridgePlugin()
    {
        CliChat.EnsureEditingRules();
        CliChat.BeforeTurn = ProjectSnapshots.TryCaptureForInstruction;
        AppDomain.CurrentDomain.ProcessExit += (_, _) => CliChat.Stop();
    }

    internal static void EnsureListenerStarted() => _ = Listener.Value;

    internal const string SettingsName = "with AI 設定";
    public string Name => SettingsName;
    public Type ViewModelType => typeof(BridgeViewModel);
    public Type ViewType => typeof(BridgeView);
    public bool AllowMultipleInstances => false;
}

public sealed class BridgeViewModel;

public sealed class BridgeView : UserControl
{
    public BridgeView()
    {
        var current = BridgePermissions.Current;
        var panel = new StackPanel { Margin = new Thickness(12) };
        panel.Children.Add(new TextBlock { Text = $"AI連携先のプロセスID: {Environment.ProcessId}" });
        var read = AddPermission(panel, "タイムラインの閲覧", current.ReadTimeline);
        var readPreview = AddPermission(panel, "プレビュー画像の取得（AIへの送信）", current.ReadPreview);
        var compressPreview = AddPermission(panel, "プレビュー画像を圧縮する（オフで原寸・PNG）", current.CompressPreview);
        var readAudio = AddPermission(panel, "音声データの取得（AIへの送信）", current.ReadAudio);
        var readVideo = AddPermission(panel, "動画区間の書き出し（AIへの送信・動画入力対応モデル向け）", current.ReadVideo);

        var videoBox = new Border
        {
            BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(0x40, 0x80, 0x80, 0x80)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(8),
            Margin = new Thickness(18, 4, 0, 4)
        };
        var videoStack = new StackPanel();
        var videoPreset = new ComboBox
        {
            ItemsSource = new[] { "480p（854×480）", "720p（1280×720）", "1080p（1920×1080）", "原寸（0×0）", "カスタム" },
            Margin = new Thickness(0, 2, 0, 4)
        };
        videoPreset.SelectedIndex = (current.VideoMaxWidth, current.VideoMaxHeight) switch
        {
            (854, 480) => 0,
            (1280, 720) => 1,
            (1920, 1080) => 2,
            (0, 0) => 3,
            _ => 4
        };
        var videoWidthBox = new TextBox { Text = current.VideoMaxWidth.ToString(), Width = 62, Margin = new Thickness(4, 0, 6, 0) };
        var videoHeightBox = new TextBox { Text = current.VideoMaxHeight.ToString(), Width = 62, Margin = new Thickness(4, 0, 0, 0) };
        bool syncingVideoPreset = false;
        videoPreset.SelectionChanged += (_, _) =>
        {
            if (syncingVideoPreset) return;
            syncingVideoPreset = true;
            try
            {
                switch (videoPreset.SelectedIndex)
                {
                    case 0: videoWidthBox.Text = "854"; videoHeightBox.Text = "480"; break;
                    case 1: videoWidthBox.Text = "1280"; videoHeightBox.Text = "720"; break;
                    case 2: videoWidthBox.Text = "1920"; videoHeightBox.Text = "1080"; break;
                    case 3: videoWidthBox.Text = "0"; videoHeightBox.Text = "0"; break;
                }
            }
            finally { syncingVideoPreset = false; }
        };
        var sizeRow = new WrapPanel { Margin = new Thickness(0, 2, 0, 4) };
        sizeRow.Children.Add(new TextBlock { Text = "最大幅:", VerticalAlignment = VerticalAlignment.Center });
        sizeRow.Children.Add(videoWidthBox);
        sizeRow.Children.Add(new TextBlock { Text = "最大高:", VerticalAlignment = VerticalAlignment.Center });
        sizeRow.Children.Add(videoHeightBox);

        var videoFpsBox = new TextBox { Text = current.VideoFps.ToString(), Width = 48, Margin = new Thickness(4, 0, 10, 0) };
        var videoMaxSecBox = new TextBox { Text = current.VideoMaxSeconds.ToString(), Width = 54, Margin = new Thickness(4, 0, 0, 0) };
        var fpsRow = new WrapPanel { Margin = new Thickness(0, 2, 0, 4) };
        fpsRow.Children.Add(new TextBlock { Text = "FPS（0=原FPS）:", VerticalAlignment = VerticalAlignment.Center });
        fpsRow.Children.Add(videoFpsBox);
        fpsRow.Children.Add(new TextBlock { Text = "最大秒数:", VerticalAlignment = VerticalAlignment.Center });
        fpsRow.Children.Add(videoMaxSecBox);

        var videoIncludeAudio = new CheckBox { Content = "動画に音声を含める", IsChecked = current.VideoIncludeAudio, Margin = new Thickness(0, 2, 0, 4) };
        var writerValues = new[] { "auto", "nvenc", "mf", "ffmpeg" };
        var videoWriterCombo = new ComboBox
        {
            ItemsSource = new[] { "自動（NVENC優先→標準MP4）", "NVENC優先", "MediaFoundation（Windows標準）", "FFmpeg" },
            SelectedIndex = Math.Max(0, Array.IndexOf(writerValues, current.VideoWriterPreference))
        };
        videoStack.Children.Add(new TextBlock { Text = "解像度上限（0=原寸、アスペクト比維持）", FontSize = 11 });
        videoStack.Children.Add(videoPreset);
        videoStack.Children.Add(sizeRow);
        videoStack.Children.Add(fpsRow);
        videoStack.Children.Add(videoIncludeAudio);
        videoStack.Children.Add(new TextBlock { Text = "動画出力プラグイン（失敗時は自動フォールバック）", FontSize = 11, Margin = new Thickness(0, 2, 0, 2) });
        videoStack.Children.Add(videoWriterCombo);
        videoBox.Child = videoStack;
        videoBox.IsEnabled = current.ReadVideo;
        readVideo.Checked += (_, _) =>
        {
            videoBox.IsEnabled = true;
            NvencInstaller.MaybePromptInstall(Window.GetWindow(this));
        };
        readVideo.Unchecked += (_, _) => videoBox.IsEnabled = false;
        panel.Children.Add(videoBox);

        var playback = AddPermission(panel, "プレビューの再生・移動", current.Playback);
        var edit = AddPermission(panel, "タイムラインの編集（Undo/Redo・一括復元を含む）", current.EditTimeline);
        var save = AddPermission(panel, "プロジェクトの別名保存", current.SaveAs);
        var editCharacters = AddPermission(panel, "キャラクター設定の複製・編集（複製先のみ）", current.EditCharacters);
        var mode = new ComboBox
        {
            ItemsSource = new[] { "外部AIアプリで受信待ち（非推奨）", "Codex CLI", "Antigravity CLI（agy）", "Claude Code CLI" },
            SelectedIndex = Enum.IsDefined(current.Mode) ? (int)current.Mode : 0
        };
        panel.Children.Add(new TextBlock
        {
            Text = "外部AIアプリのチャットから直接指示する場合（推奨）は、下の接続先を変更する必要はありません。",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 14, 0, 4)
        });
        panel.Children.Add(new TextBlock { Text = "内部チャットの接続先", Margin = new Thickness(0, 6, 0, 4) });
        panel.Children.Add(mode);
        panel.Children.Add(new TextBlock
        {
            Text = "CLIでは送信時に指示・添付・操作ガイド・編集ルールを選択したAIへ渡します。CLIの権限は別途ご確認ください。",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 4)
        });

        panel.Children.Add(new TextBlock { Text = "CLI モデル（空欄でCLI既定）", Margin = new Thickness(0, 8, 0, 4) });
        var modelRow = new DockPanel();
        var fetchModels = new Button
        {
            Content = "一覧取得",
            Padding = new Thickness(8, 2, 8, 2),
            Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(fetchModels, Dock.Right);
        modelRow.Children.Add(fetchModels);
        var modelBox = new ComboBox
        {
            IsEditable = true,
            Text = current.CliModel,
            ToolTip = "空欄ならCLI既定。Codex・Antigravity CLIでは「一覧取得」で候補を取得できます（Claude例: sonnet / opus / haiku）。"
        };
        modelRow.Children.Add(modelBox);
        panel.Children.Add(modelRow);

        panel.Children.Add(new TextBlock { Text = "CLI 思考量（Effort）", Margin = new Thickness(0, 8, 0, 4) });
        var effortBox = new ComboBox();
        string[] activeEfforts = CliChat.GetSupportedEfforts(current.Mode);
        void SyncCliOptionControls(ChatMode targetMode, string desiredEffort)
        {
            fetchModels.IsEnabled = targetMode is ChatMode.Codex or ChatMode.Antigravity;
            activeEfforts = CliChat.GetSupportedEfforts(targetMode);
            var labels = activeEfforts.Select(e => e switch
            {
                "medium" => "medium（推奨・既定）",
                "low" => "low（高速）",
                "default" => "CLI既定",
                _ => e
            }).ToArray();
            effortBox.ItemsSource = labels;
            int idx = Array.IndexOf(activeEfforts, desiredEffort);
            effortBox.SelectedIndex = idx >= 0 ? idx : 0;
            {
                var prevText = targetMode == current.Mode ? current.CliModel : "";
                modelBox.Items.Clear();
                foreach (var preset in CliChat.GetPresetModels(targetMode)) modelBox.Items.Add(preset);
                modelBox.Text = prevText;
            }
        }
        SyncCliOptionControls(current.Mode, current.CliEffort);
        mode.SelectionChanged += (_, _) =>
        {
            if (mode.SelectedIndex < 0) return;
            var currentEffort = effortBox.SelectedIndex >= 0 && effortBox.SelectedIndex < activeEfforts.Length
                ? activeEfforts[effortBox.SelectedIndex]
                : current.CliEffort;
            SyncCliOptionControls((ChatMode)mode.SelectedIndex, currentEffort);
        };
        panel.Children.Add(effortBox);

        var buttonRow = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        var check = new Button { Content = "CLIの場所を確認", Margin = new Thickness(0, 0, 6, 4), Padding = new Thickness(8, 2, 8, 2) };
        var reset = new Button { Content = "次回から新しいCLI会話", Margin = new Thickness(0, 0, 6, 4), Padding = new Thickness(8, 2, 8, 2) };
        buttonRow.Children.Add(check);
        buttonRow.Children.Add(reset);
        panel.Children.Add(buttonRow);
        var apply = new Button { Content = "設定を保存", Margin = new Thickness(0, 8, 0, 0), Padding = new Thickness(12, 4, 12, 4), HorizontalAlignment = HorizontalAlignment.Left };
        var result = new TextBlock { Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap };
        fetchModels.Click += async (_, _) =>
        {
            fetchModels.IsEnabled = false;
            result.Text = "モデル一覧を取得しています…";
            try
            {
                var requestedMode = (ChatMode)mode.SelectedIndex;
                var models = await CliChat.ListModelsAsync(requestedMode);
                if ((ChatMode)mode.SelectedIndex != requestedMode) { result.Text = ""; return; }
                var currentText = modelBox.Text;
                modelBox.Items.Clear();
                modelBox.Items.Add("");
                foreach (var (id, _) in models) modelBox.Items.Add(id);
                modelBox.Text = currentText;
                result.Text = models.Length > 0 ? $"{models.Length} 件のモデルを取得しました。" : "モデル一覧が空でした。";
            }
            catch (Exception ex)
            {
                result.Text = $"モデル一覧を取得できませんでした: {ex.Message}";
            }
            finally { fetchModels.IsEnabled = (ChatMode)mode.SelectedIndex is ChatMode.Codex or ChatMode.Antigravity; }
        };
        check.Click += (_, _) =>
        {
            try { result.Text = CliChat.Resolve((ChatMode)mode.SelectedIndex); }
            catch (Exception ex) { result.Text = ex.Message; }
        };
        reset.Click += (_, _) =>
        {
            try { CliChat.Reset(); result.Text = "次の送信から新しい会話を開始します。"; }
            catch (InvalidOperationException ex) { result.Text = ex.Message; }
        };
        apply.Click += (_, _) =>
        {
            try
            {
                var selected = (ChatMode)mode.SelectedIndex;
                var selectedModel = (modelBox.Text ?? "").Trim();
                var selectedEffort = effortBox.SelectedIndex >= 0 && effortBox.SelectedIndex < activeEfforts.Length
                    ? activeEfforts[effortBox.SelectedIndex]
                    : "medium";
                if (selected != BridgePermissions.Current.Mode)
                {
                    if (selected != ChatMode.External) CliChat.Resolve(selected);
                    CliChat.Reset();
                }
                if (!int.TryParse(videoWidthBox.Text.Trim(), out int vMaxW) || (vMaxW != 0 && vMaxW is < 128 or > 3840))
                    throw new ArgumentException("動画の最大幅は 0（原寸）または 128〜3840 で指定してください。");
                if (!int.TryParse(videoHeightBox.Text.Trim(), out int vMaxH) || (vMaxH != 0 && vMaxH is < 128 or > 2160))
                    throw new ArgumentException("動画の最大高は 0（原寸）または 128〜2160 で指定してください。");
                if (!int.TryParse(videoFpsBox.Text.Trim(), out int vFps) || (vFps != 0 && vFps is < 1 or > 120))
                    throw new ArgumentException("動画のFPSは 0（原FPS）または 1〜120 で指定してください。");
                if (!int.TryParse(videoMaxSecBox.Text.Trim(), out int vMaxSec) || vMaxSec is < 1 or > 600)
                    throw new ArgumentException("動画の最大秒数は 1〜600 で指定してください。");
                var vWriter = videoWriterCombo.SelectedIndex >= 0 && videoWriterCombo.SelectedIndex < writerValues.Length
                    ? writerValues[videoWriterCombo.SelectedIndex]
                    : "auto";
                new BridgePermissions(read.IsChecked == true, playback.IsChecked == true,
                    edit.IsChecked == true, save.IsChecked == true, editCharacters.IsChecked == true,
                    selected, selectedModel, selectedEffort,
                    readPreview.IsChecked == true, readAudio.IsChecked == true,
                    compressPreview.IsChecked == true,
                    readVideo.IsChecked == true, vMaxW, vMaxH, vFps,
                    videoIncludeAudio.IsChecked == true, vMaxSec, vWriter,
                    BridgePermissions.Current.SuppressNvencPrompt).Save();
                InstructionHub.SettingsChanged();
                result.Text = "設定を保存しました。";
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            {
                result.Text = $"設定を保存できませんでした。{error.Message}";
            }
        };
        panel.Children.Add(apply);
        panel.Children.Add(result);
        Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    private static CheckBox AddPermission(Panel panel, string label, bool enabled)
    {
        var option = new CheckBox { Content = label, IsChecked = enabled, Margin = new Thickness(0, 6, 0, 0) };
        panel.Children.Add(option);
        return option;
    }
}

internal static class BridgeServer
{
    private const int MaxRequestBytes = 256 * 1024;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All)
    };
    private static readonly MethodInfo? ActiveMainViewModel = typeof(YukkuriMovieMaker.App)
        .GetMethod("GetActiveMainViewModel", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly PropertyInfo? ActiveTimelineViewModel = ActiveMainViewModel?.ReturnType
        .GetProperty("ActiveTimelineViewModel", BindingFlags.Instance | BindingFlags.Public);
    private static readonly FieldInfo? TimelineField = typeof(TimelineViewModel)
        .GetField("timeline", BindingFlags.Instance | BindingFlags.NonPublic);

    public static async Task ListenAsync()
    {
        var name = $"Ymm4WithAI-{Environment.ProcessId}";
        var token = Encoding.ASCII.GetBytes(Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));
        string directory = Path.Combine(AppContext.BaseDirectory, "user", "plugin", "Ymm4WithAI");
        string tokenPath = Path.Combine(directory, $"{name}.token");
        WriteToken(tokenPath, token);
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try { File.Delete(tokenPath); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        };

        while (true)
        {
            var pipe = new NamedPipeServerStream(name, PipeDirection.InOut,
                NamedPipeServerStream.MaxAllowedServerInstances,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            await pipe.WaitForConnectionAsync();
            _ = HandleConnectionAsync(pipe, token);
        }
    }

    private static async Task HandleConnectionAsync(NamedPipeServerStream pipe, byte[] token)
    {
        await using (pipe)
        {
            try
            {
                await HandleAsync(pipe, token);
            }
            catch (IOException)
            {
                // The client may disconnect between sending the request and receiving the response.
            }
            catch (OperationCanceledException)
            {
                // Release the connection so another client can try again.
            }
        }
    }

    private static void WriteToken(string path, byte[] token)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var owner = identity.User ?? throw new InvalidOperationException("Cannot identify the YMM4 user.");
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var security = new FileSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.SetOwner(owner);
        security.AddAccessRule(new FileSystemAccessRule(owner, FileSystemRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(system, FileSystemRights.FullControl, AccessControlType.Allow));

        File.Delete(path);
        using var stream = new FileInfo(path).Create(FileMode.CreateNew, FileSystemRights.WriteData,
            FileShare.None, bufferSize: 4096, FileOptions.None, security);
        stream.Write(token);
    }

    private static async Task HandleAsync(Stream pipe, byte[] token)
    {
        byte[] payload;
        Guid? claimedInstructionId = null;
        try
        {
            EditRequest request;
            using (var readTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
            {
                var credentials = new byte[token.Length];
                await pipe.ReadExactlyAsync(credentials, readTimeout.Token);
                if (!CryptographicOperations.FixedTimeEquals(credentials, token))
                    throw new UnauthorizedAccessException("Invalid bridge token.");

                var header = new byte[sizeof(int)];
                await pipe.ReadExactlyAsync(header, readTimeout.Token);
                int size = BinaryPrimitives.ReadInt32LittleEndian(header);
                if (size is < 1 or > MaxRequestBytes)
                    throw new ArgumentException("Invalid request length.");

                var body = new byte[size];
                await pipe.ReadExactlyAsync(body, readTimeout.Token);
                request = JsonSerializer.Deserialize<EditRequest>(body, Json)
                    ?? throw new ArgumentException("A request object is required.");
            }

            object result;
            if (request.Command == "wait-instruction")
            {
                int seconds = request.TimeoutSeconds ?? 30;
                if (seconds is < 0 or > 300)
                    throw new ArgumentException("TimeoutSeconds must be between 0 and 300.");

                using var waitTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(seconds + 5));
                var entry = await InstructionHub.WaitForNextAsync(TimeSpan.FromSeconds(seconds), waitTimeout.Token);
                claimedInstructionId = entry?.Id;
                result = new
                {
                    received = entry is not null,
                    timedOut = entry is null,
                    instruction = entry?.ToPayload()
                };
            }
            else if (request.Command == "instructions")
            {
                var entries = InstructionHub.Snapshot(request.PendingOnly == true, externalOnly: true);
                result = new
                {
                    pendingCount = InstructionHub.PendingCount,
                    waitingClientCount = InstructionHub.WaitingClientCount,
                    instructions = entries.Select(e => e.ToPayload()).ToArray()
                };
            }
            else if (request.Command == "reply-instruction")
            {
                if (request.InstructionId is not Guid instructionId)
                    throw new ArgumentException("InstructionId is required.");
                var updated = InstructionHub.Reply(instructionId, request.Text ?? string.Empty, request.Status);
                result = updated.ToPayload();
            }
            else
            {
                int execSeconds = request.Command == "export-video" ? 300
                    : request.Command is "batch" or "export-audio" or "rollback" ? 120
                    : 30;
                using var execTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(execSeconds));
                var app = Application.Current
                    ?? throw new InvalidOperationException("YMM4 is starting.");
                var operation = await app.Dispatcher.InvokeAsync(
                    () => ExecuteAsync(app, request, execTimeout.Token), DispatcherPriority.Normal, execTimeout.Token);
                result = await operation;
            }

            payload = JsonSerializer.SerializeToUtf8Bytes(new { ok = true, result }, Json);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            payload = JsonSerializer.SerializeToUtf8Bytes(new { ok = false, error = error.GetBaseException().Message }, Json);
        }

        try
        {
            using var writeTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var responseHeader = new byte[sizeof(int)];
            BinaryPrimitives.WriteInt32LittleEndian(responseHeader, payload.Length);
            await pipe.WriteAsync(responseHeader, writeTimeout.Token);
            await pipe.WriteAsync(payload, writeTimeout.Token);
        }
        catch
        {
            if (claimedInstructionId is Guid id)
                InstructionHub.Requeue(id);
            throw;
        }
    }

    private static async Task<object> ExecuteAsync(Application app, EditRequest request, CancellationToken token = default)
    {
        if (request.Command == "status")
        {
            return new
            {
                processId = Environment.ProcessId,
                version = typeof(YukkuriMovieMaker.App).Assembly.GetName().Version?.ToString(),
                editorWindowVisible = HasVisibleEditor(app, ActiveMainViewModel?.Invoke(app, null)),
                protocolVersion = 3,
                pendingInstructions = InstructionHub.PendingCount,
                waitingClients = InstructionHub.WaitingClientCount
            };
        }

        var permissions = BridgePermissions.Current;
        if (request.Command == "capabilities")
            return BridgeCommands.Describe(permissions);

        if (string.IsNullOrEmpty(request.Command) || !BridgeCommands.TryGet(request.Command, out var command) || command is null)
            throw new ArgumentException("Unknown command.");
        if (!permissions.Allows(command.Permission))
            throw new UnauthorizedAccessException($"This command is disabled in {BridgePlugin.SettingsName}.");

        // The host exposes the timeline model publicly, but the active editor binding is internal.
        if (ActiveMainViewModel is null || ActiveTimelineViewModel is null || TimelineField is null)
            throw new InvalidOperationException("This YMM4 version is incompatible with the bridge.");

        var editor = ActiveMainViewModel.Invoke(app, null);
        if (editor is not null && !HasVisibleEditor(app, editor))
            throw new InvalidOperationException("Show the active YMM4 editor window on the user's desktop before editing.");
        var view = editor is null ? null : ActiveTimelineViewModel.GetValue(editor) as TimelineViewModel;
        if (view is null || TimelineField.GetValue(view) is not Timeline timeline)
            throw new InvalidOperationException("No active YMM4 timeline.");

        if (request.Command == "batch")
            return await ExecuteBatchAsync(app, request.Commands, permissions, token);

        return await new TimelineEditor(editor!, view, timeline).ExecuteAsync(request);
    }

    private static async Task<object> ExecuteBatchAsync(Application app, JsonElement[]? commands, BridgePermissions permissions, CancellationToken token)
    {
        if (commands is null || commands.Length == 0)
            throw new ArgumentException("Commands must contain at least one command object.");
        if (commands.Length > 50)
            throw new ArgumentException("batch accepts at most 50 commands per call.");

        if (ActiveMainViewModel is null || ActiveTimelineViewModel is null || TimelineField is null)
            throw new InvalidOperationException("This YMM4 version is incompatible with the bridge.");
        var editor = ActiveMainViewModel.Invoke(app, null);
        if (editor is not null && !HasVisibleEditor(app, editor))
            throw new InvalidOperationException("Show the active YMM4 editor window on the user's desktop before editing.");
        var view = editor is null ? null : ActiveTimelineViewModel.GetValue(editor) as TimelineViewModel;
        if (view is null || TimelineField.GetValue(view) is not Timeline timeline)
            throw new InvalidOperationException("No active YMM4 timeline.");

        var timelineEditor = new TimelineEditor(editor!, view, timeline);
        var results = new List<object>(commands.Length);
        var createdIds = new Guid?[commands.Length];

        for (int i = 0; i < commands.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(permissions, BridgePermissions.Current))
                throw new InvalidOperationException("設定が変更されたため、一括処理を停止しました。");
            var rawElement = commands[i];
            if (rawElement.ValueKind != JsonValueKind.Object)
                throw new ArgumentException($"Command at index {i} must be a JSON object.");

            var resolvedJson = ResolveBatchItemRef(rawElement, createdIds, i);
            var subRequest = JsonSerializer.Deserialize<EditRequest>(resolvedJson, Json)
                ?? throw new ArgumentException($"Invalid command object at index {i}.");

            if (subRequest.Command is "batch" or "rollback" or "wait-instruction" or "instructions" or "reply-instruction")
                throw new ArgumentException($"Command '{subRequest.Command}' is not allowed inside batch (index {i}).");
            if (string.IsNullOrEmpty(subRequest.Command) || !BridgeCommands.TryGet(subRequest.Command, out var subInfo) || subInfo is null)
                throw new ArgumentException($"Unknown command '{subRequest.Command}' at index {i}.");
            if (!permissions.Allows(subInfo.Permission))
                throw new UnauthorizedAccessException($"Command '{subRequest.Command}' (index {i}) is disabled in {BridgePlugin.SettingsName}.");

            try
            {
                object subResult = subRequest.Command switch
                {
                    "status" => new
                    {
                        processId = Environment.ProcessId,
                        version = typeof(YukkuriMovieMaker.App).Assembly.GetName().Version?.ToString(),
                        editorWindowVisible = HasVisibleEditor(app, editor),
                        protocolVersion = 3,
                        pendingInstructions = InstructionHub.PendingCount,
                        waitingClients = InstructionHub.WaitingClientCount
                    },
                    "capabilities" => BridgeCommands.Describe(permissions),
                    _ => await timelineEditor.ExecuteAsync(subRequest)
                };

                createdIds[i] = TryExtractItemId(subResult);
                results.Add(new { index = i, command = subRequest.Command, ok = true, result = subResult });
            }
            catch (Exception ex)
            {
                results.Add(new { index = i, command = subRequest.Command, ok = false, error = ex.GetBaseException().Message });
                return new
                {
                    totalCount = commands.Length,
                    completedCount = i,
                    stoppedOnError = true,
                    failedIndex = i,
                    error = ex.GetBaseException().Message,
                    results
                };
            }
        }

        return new
        {
            totalCount = commands.Length,
            completedCount = commands.Length,
            stoppedOnError = false,
            results
        };
    }

    private static string ResolveBatchItemRef(JsonElement element, Guid?[] previousIds, int currentIndex)
    {
        Guid ResolveToken(string text)
        {
            if (!int.TryParse(text[1..], out int refIndex) || refIndex < 0 || refIndex >= currentIndex)
                throw new ArgumentException($"Invalid itemId reference '{text}' at batch index {currentIndex}.");
            if (previousIds[refIndex] is not Guid resolvedGuid)
                throw new ArgumentException($"Batch step {refIndex} did not produce an itemId for reference '{text}' at index {currentIndex}.");
            return resolvedGuid;
        }

        string? itemIdKey = null;
        string? itemIdRef = null;
        string? itemIdsKey = null;
        JsonElement itemIdsVal = default;

        foreach (var prop in element.EnumerateObject())
        {
            if (string.Equals(prop.Name, "itemId", StringComparison.OrdinalIgnoreCase) &&
                prop.Value.ValueKind == JsonValueKind.String &&
                prop.Value.GetString() is { Length: > 0 } s && s[0] == '$')
            {
                itemIdKey = prop.Name;
                itemIdRef = s;
            }
            else if (string.Equals(prop.Name, "itemIds", StringComparison.OrdinalIgnoreCase) &&
                prop.Value.ValueKind == JsonValueKind.Array &&
                prop.Value.EnumerateArray().Any(e => e.ValueKind == JsonValueKind.String && e.GetString() is { Length: > 0 } t && t[0] == '$'))
            {
                itemIdsKey = prop.Name;
                itemIdsVal = prop.Value;
            }
        }

        if (itemIdKey is null && itemIdsKey is null)
            return element.GetRawText();

        var dict = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(element.GetRawText(), Json)
            ?? throw new ArgumentException($"Invalid command object at index {currentIndex}.");

        if (itemIdKey is not null && itemIdRef is not null)
            dict[itemIdKey] = JsonSerializer.SerializeToElement(ResolveToken(itemIdRef), Json);

        if (itemIdsKey is not null)
        {
            var resolvedList = new List<JsonElement>();
            foreach (var entry in itemIdsVal.EnumerateArray())
            {
                if (entry.ValueKind == JsonValueKind.String && entry.GetString() is { Length: > 0 } t && t[0] == '$')
                    resolvedList.Add(JsonSerializer.SerializeToElement(ResolveToken(t), Json));
                else
                    resolvedList.Add(entry);
            }
            dict[itemIdsKey] = JsonSerializer.SerializeToElement(resolvedList, Json);
        }

        return JsonSerializer.Serialize(dict, Json);
    }

    private static Guid? TryExtractItemId(object result)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(result, Json);
        using var doc = JsonDocument.Parse(bytes);
        if (doc.RootElement.ValueKind == JsonValueKind.Object &&
            doc.RootElement.TryGetProperty("itemId", out var idProp) &&
            idProp.ValueKind == JsonValueKind.String &&
            Guid.TryParse(idProp.GetString(), out var guid))
        {
            return guid;
        }
        return null;
    }

    internal static InstructionContext? CaptureActiveContext(Application app)
    {
        if (ActiveMainViewModel is null || ActiveTimelineViewModel is null || TimelineField is null)
            return null;

        var editor = ActiveMainViewModel.Invoke(app, null);
        var view = editor is null ? null : ActiveTimelineViewModel.GetValue(editor) as TimelineViewModel;
        if (view is null || TimelineField.GetValue(view) is not Timeline timeline)
            return null;

        var perms = BridgePermissions.Current;
        if (!perms.ReadTimeline) return null;
        var permSummary = new
        {
            readTimeline = perms.ReadTimeline,
            readPreview = perms.ReadPreview,
            compressPreview = perms.CompressPreview,
            readAudio = perms.ReadAudio,
            readVideo = perms.ReadVideo,
            videoMaxWidth = perms.VideoMaxWidth,
            videoMaxHeight = perms.VideoMaxHeight,
            videoFps = perms.VideoFps,
            videoIncludeAudio = perms.VideoIncludeAudio,
            videoMaxSeconds = perms.VideoMaxSeconds,
            playback = perms.Playback,
            editTimeline = perms.EditTimeline,
            saveAs = perms.SaveAs,
            editCharacters = perms.EditCharacters
        };

        var selected = timeline.SelectedItems
            .Select(TimelineEditor.Describe)
            .ToArray();

        var timelineItems = timeline.Items.Take(50).Select(TimelineEditor.Describe).ToArray();
        var characters = TimelineEditor.GetCharacterNames();

        return new InstructionContext(
            timeline.Name,
            timeline.VideoInfo.FPS,
            timeline.CurrentFrame,
            timeline.Length,
            selected,
            permSummary,
            timeline.Items.Count,
            timelineItems,
            characters);
    }

    internal static bool TryGetActiveEditor(
        Application app,
        out object editor,
        out TimelineViewModel view,
        out Timeline timeline)
    {
        editor = null!;
        view = null!;
        timeline = null!;
        if (ActiveMainViewModel is null || ActiveTimelineViewModel is null || TimelineField is null)
            return false;
        var activeEditor = ActiveMainViewModel.Invoke(app, null);
        var activeView = activeEditor is null ? null : ActiveTimelineViewModel.GetValue(activeEditor) as TimelineViewModel;
        if (activeEditor is null || activeView is null || TimelineField.GetValue(activeView) is not Timeline activeTimeline)
            return false;
        editor = activeEditor;
        view = activeView;
        timeline = activeTimeline;
        return true;
    }

    private static bool HasVisibleEditor(Application app, object? editor) =>
        Environment.UserInteractive && editor is not null &&
        app.Windows.OfType<Window>().Any(window =>
            ReferenceEquals(window.DataContext, editor) &&
            window.IsVisible && window.WindowState != WindowState.Minimized);
}
