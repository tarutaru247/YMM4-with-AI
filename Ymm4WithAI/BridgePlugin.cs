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

    public BridgePlugin() => _ = Listener.Value;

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
        var apply = new Button { Content = "権限を保存", Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        var result = new TextBlock { Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap };
        apply.Click += (_, _) =>
        {
            try
            {
                new BridgePermissions(read.IsChecked == true, playback.IsChecked == true,
                    edit.IsChecked == true, save.IsChecked == true, editCharacters.IsChecked == true).Save();
                result.Text = "操作権限を保存しました。";
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                result.Text = $"操作権限を保存できませんでした。{error.Message}";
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
            using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            await pipe.WaitForConnectionAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));

            try
            {
                await HandleAsync(pipe, token, timeout.Token);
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

    private static async Task HandleAsync(Stream pipe, byte[] token, CancellationToken cancellationToken)
    {
        byte[] payload;
        try
        {
            var credentials = new byte[token.Length];
            await pipe.ReadExactlyAsync(credentials, cancellationToken);
            if (!CryptographicOperations.FixedTimeEquals(credentials, token))
                throw new UnauthorizedAccessException("Invalid bridge token.");

            var header = new byte[sizeof(int)];
            await pipe.ReadExactlyAsync(header, cancellationToken);
            int size = BinaryPrimitives.ReadInt32LittleEndian(header);
            if (size is < 1 or > MaxRequestBytes)
                throw new ArgumentException("Invalid request length.");

            var body = new byte[size];
            await pipe.ReadExactlyAsync(body, cancellationToken);
            var request = JsonSerializer.Deserialize<EditRequest>(body, Json)
                ?? throw new ArgumentException("A request object is required.");
            var app = Application.Current
                ?? throw new InvalidOperationException("YMM4 is starting.");
            var operation = await app.Dispatcher.InvokeAsync(
                () => ExecuteAsync(app, request), DispatcherPriority.Normal, cancellationToken);
            payload = JsonSerializer.SerializeToUtf8Bytes(new { ok = true, result = await operation }, Json);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            payload = JsonSerializer.SerializeToUtf8Bytes(new { ok = false, error = error.GetBaseException().Message }, Json);
        }

        var responseHeader = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(responseHeader, payload.Length);
        await pipe.WriteAsync(responseHeader, cancellationToken);
        await pipe.WriteAsync(payload, cancellationToken);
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
                protocolVersion = 2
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

    private static bool HasVisibleEditor(Application app, object? editor) =>
        Environment.UserInteractive && editor is not null &&
        app.Windows.OfType<Window>().Any(window =>
            ReferenceEquals(window.DataContext, editor) &&
            window.IsVisible && window.WindowState != WindowState.Minimized);
}
