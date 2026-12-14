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
        var playback = AddPermission(panel, "プレビューの再生・移動", current.Playback);
        var edit = AddPermission(panel, "タイムラインの編集（Undo/Redoを含む）", current.EditTimeline);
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

        panel.Children.Add(new TextBlock { Text = "Antigravity CLI モデル（空欄でCLI既定）", Margin = new Thickness(0, 8, 0, 4) });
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
            ToolTip = "空欄ならCLI既定。「一覧取得」で agy models から候補を取得できます。"
        };
        modelRow.Children.Add(modelBox);
        panel.Children.Add(modelRow);

        panel.Children.Add(new TextBlock { Text = "Antigravity CLI 思考量（Effort）", Margin = new Thickness(0, 8, 0, 4) });
        var effortValues = CliChat.SupportedEfforts;
        var effortLabels = new[] { "medium（推奨・既定）", "low（高速）", "high", "xhigh", "max", "none", "CLI既定" };
        var effortIndex = Array.IndexOf(effortValues, current.CliEffort);
        var effortBox = new ComboBox
        {
            ItemsSource = effortLabels,
            SelectedIndex = effortIndex >= 0 ? effortIndex : 0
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
                var models = await CliChat.ListAntigravityModelsAsync();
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
            finally { fetchModels.IsEnabled = true; }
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
                var selectedEffort = effortBox.SelectedIndex >= 0 && effortBox.SelectedIndex < effortValues.Length
                    ? effortValues[effortBox.SelectedIndex]
                    : "medium";
                if (selected != BridgePermissions.Current.Mode)
                {
                    if (selected != ChatMode.External) CliChat.Resolve(selected);
                    CliChat.Reset();
                }
                new BridgePermissions(read.IsChecked == true, playback.IsChecked == true,
                    edit.IsChecked == true, save.IsChecked == true, editCharacters.IsChecked == true,
                    selected, selectedModel, selectedEffort).Save();
                InstructionHub.SettingsChanged();
                result.Text = "設定を保存しました。";
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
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
    private const int MaxRequestBytes = 64 * 1024;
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
                using var execTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                var app = Application.Current
                    ?? throw new InvalidOperationException("YMM4 is starting.");
                var operation = await app.Dispatcher.InvokeAsync(
                    () => ExecuteAsync(app, request), DispatcherPriority.Normal, execTimeout.Token);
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

    private static async Task<object> ExecuteAsync(Application app, EditRequest request)
    {
        if (request.Command == "status")
        {
            return new
            {
                processId = Environment.ProcessId,
                version = typeof(YukkuriMovieMaker.App).Assembly.GetName().Version?.ToString(),
                editorWindowVisible = HasVisibleEditor(app, ActiveMainViewModel?.Invoke(app, null)),
                protocolVersion = 2,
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

        return await new TimelineEditor(editor!, view, timeline).ExecuteAsync(request);
    }

    internal static InstructionContext? CaptureActiveContext(Application app)
    {
        if (ActiveMainViewModel is null || ActiveTimelineViewModel is null || TimelineField is null)
            return null;

        var editor = ActiveMainViewModel.Invoke(app, null);
        var view = editor is null ? null : ActiveTimelineViewModel.GetValue(editor) as TimelineViewModel;
        if (view is null || TimelineField.GetValue(view) is not Timeline timeline)
            return null;

        var selected = timeline.SelectedItems
            .Select(TimelineEditor.Describe)
            .ToArray();

        return new InstructionContext(
            timeline.Name,
            timeline.VideoInfo.FPS,
            timeline.CurrentFrame,
            timeline.Length,
            selected);
    }

    private static bool HasVisibleEditor(Application app, object? editor) =>
        Environment.UserInteractive && editor is not null &&
        app.Windows.OfType<Window>().Any(window =>
            ReferenceEquals(window.DataContext, editor) &&
            window.IsVisible && window.WindowState != WindowState.Minimized);
}
