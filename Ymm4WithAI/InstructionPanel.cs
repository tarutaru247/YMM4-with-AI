using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using YukkuriMovieMaker.Plugin;

namespace Ymm4WithAI;

[PluginDetails(AuthorName = "YMM4 with AI")]
public sealed class InstructionPlugin : IToolPlugin
{
    public InstructionPlugin() => BridgePlugin.EnsureListenerStarted();

    internal const string PanelName = "with AI チャット";
    public string Name => PanelName;
    public Type ViewModelType => typeof(InstructionViewModel);
    public Type ViewType => typeof(InstructionView);
    public bool AllowMultipleInstances => false;
}

public sealed class InstructionViewModel;

public sealed class InstructionView : UserControl
{
    private static readonly Brush ConnectedBrush = new SolidColorBrush(Color.FromRgb(0x2F, 0x81, 0xF7));
    private static readonly Brush IdleBrush = new SolidColorBrush(Color.FromRgb(0x88, 0x88, 0x88));
    private static readonly Brush PendingBrush = new SolidColorBrush(Color.FromRgb(0xD2, 0x99, 0x22));
    private static readonly Brush InProgressBrush = new SolidColorBrush(Color.FromRgb(0xF0, 0x88, 0x3E));
    private static readonly Brush CompletedBrush = new SolidColorBrush(Color.FromRgb(0x2E, 0xA0, 0x43));
    private static readonly Brush FailedBrush = new SolidColorBrush(Color.FromRgb(0xF8, 0x51, 0x49));
    private static readonly Brush CardBorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0x80, 0x80, 0x80));
    private static readonly Brush ReplyBorderBrush = new SolidColorBrush(Color.FromArgb(0x60, 0x2F, 0x81, 0xF7));

    private static readonly string[] ModeLabels =
    [
        "外部AI（アプリ接続）",
        "Codex CLI",
        "Antigravity CLI（agy）",
        "Claude Code CLI"
    ];

    private readonly ComboBox modeCombo;
    private readonly Grid cliOptionsBar;
    private readonly ComboBox modelCombo;
    private readonly Button refreshModelsButton;
    private readonly ComboBox effortCombo;
    private string[] activeEfforts = CliChat.GetSupportedEfforts(ChatMode.Antigravity);
    private ChatMode lastOptionsMode = ChatMode.External;
    private readonly Border statusBadge;
    private readonly TextBlock statusDot;
    private readonly TextBlock statusText;
    private readonly WrapPanel cliActionPanel;
    private readonly Button newSessionButton;
    private readonly Button stopButton;
    private readonly Button disconnectButton;
    private readonly Button rollbackLatestButton;
    private readonly ScrollViewer historyScroll;
    private readonly StackPanel historyPanel;
    private readonly StackPanel inputAreaPanel;
    private readonly Button launchSessionButton;
    private readonly CheckBox attachContextCheck;
    private readonly TextBox inputBox;
    private readonly TextBlock feedbackText;
    private Window? settingsWindow;
    private bool isSyncingMode;
    private bool isSyncingOptions;
    private bool wasSessionReady;
    private int lastEntryCount;

    public InstructionView()
    {
        var root = new Grid { Margin = new Thickness(10) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Header container
        var headerStack = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };

        // Row 1: Mode selector + Settings + Clear
        var topBar = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var clearButton = new Button
        {
            Content = "クリア",
            ToolTip = "完了・失敗・取消済みの履歴をクリア",
            Padding = new Thickness(8, 2, 8, 2),
            Margin = new Thickness(4, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        clearButton.Click += (_, _) => InstructionHub.ClearFinished();
        DockPanel.SetDock(clearButton, Dock.Right);
        topBar.Children.Add(clearButton);

        rollbackLatestButton = new Button
        {
            Content = "直前を戻す",
            ToolTip = "直前のAIターン開始前の状態へプロジェクト全体を一括復元（復元前の状態も自動保存）",
            Padding = new Thickness(8, 2, 8, 2),
            Margin = new Thickness(4, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            IsEnabled = false
        };
        rollbackLatestButton.Click += async (_, _) => await RollbackSnapshotAsync(null);
        DockPanel.SetDock(rollbackLatestButton, Dock.Right);
        topBar.Children.Add(rollbackLatestButton);

        var settingsButton = new Button
        {
            Content = "設定",
            ToolTip = "with AI 設定を開く",
            Padding = new Thickness(8, 2, 8, 2),
            Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        settingsButton.Click += (_, _) => OpenSettingsWindow();
        DockPanel.SetDock(settingsButton, Dock.Right);
        topBar.Children.Add(settingsButton);

        modeCombo = new ComboBox
        {
            ItemsSource = ModeLabels,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "チャットの接続先（外部AI / CLI）を切り替え"
        };
        modeCombo.SelectionChanged += OnModeSelectionChanged;
        topBar.Children.Add(modeCombo);
        headerStack.Children.Add(topBar);

        // Row 1.5: CLI model & effort quick selector (Antigravity / Codex / Claude)
        cliOptionsBar = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        cliOptionsBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        cliOptionsBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        cliOptionsBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        modelCombo = new ComboBox
        {
            IsEditable = true,
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "CLIモデル（空欄＝既定）。変更後にEnterまたはフォーカス移動で保存"
        };
        modelCombo.DropDownClosed += (_, _) => SaveModelFromQuickBar();
        modelCombo.LostKeyboardFocus += (_, _) => SaveModelFromQuickBar();
        modelCombo.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { SaveModelFromQuickBar(); e.Handled = true; }
        };
        Grid.SetColumn(modelCombo, 0);
        cliOptionsBar.Children.Add(modelCombo);

        refreshModelsButton = new Button
        {
            Content = "取得",
            ToolTip = "選択中のCLIからモデル一覧を取得",
            Padding = new Thickness(6, 1, 6, 1),
            Margin = new Thickness(4, 0, 0, 0),
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center
        };
        refreshModelsButton.Click += async (_, _) => await LoadModelsAsync();
        Grid.SetColumn(refreshModelsButton, 1);
        cliOptionsBar.Children.Add(refreshModelsButton);

        effortCombo = new ComboBox
        {
            FontSize = 11,
            Margin = new Thickness(4, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "CLIの思考量（Effort）"
        };
        effortCombo.SelectionChanged += OnEffortSelectionChanged;
        Grid.SetColumn(effortCombo, 2);
        cliOptionsBar.Children.Add(effortCombo);
        headerStack.Children.Add(cliOptionsBar);

        // Row 2: Status badge + CLI session/disconnect controls
        var statusBar = new DockPanel();
        cliActionPanel = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };

        newSessionButton = new Button
        {
            Content = "新規セッション",
            ToolTip = "次の送信から新しいCLI会話セッションを開始",
            Padding = new Thickness(6, 2, 6, 2),
            Margin = new Thickness(4, 0, 0, 0),
            FontSize = 11
        };
        newSessionButton.Click += (_, _) => ResetCliSession();

        stopButton = new Button
        {
            Content = "処理中止",
            ToolTip = "実行中のCLIプロセスを中止",
            Padding = new Thickness(6, 2, 6, 2),
            Margin = new Thickness(4, 0, 0, 0),
            FontSize = 11
        };
        stopButton.Click += (_, _) => StopCliRun();

        disconnectButton = new Button
        {
            Content = "接続解除",
            ToolTip = "CLI接続を解除して外部AI（未接続）に戻す",
            Padding = new Thickness(6, 2, 6, 2),
            Margin = new Thickness(4, 0, 0, 0),
            FontSize = 11
        };
        disconnectButton.Click += (_, _) => DisconnectCli();

        cliActionPanel.Children.Add(newSessionButton);
        cliActionPanel.Children.Add(stopButton);
        cliActionPanel.Children.Add(disconnectButton);
        DockPanel.SetDock(cliActionPanel, Dock.Right);
        statusBar.Children.Add(cliActionPanel);

        var statusRow = new DockPanel { VerticalAlignment = VerticalAlignment.Center };
        statusDot = new TextBlock { Text = "●", Margin = new Thickness(0, 0, 6, 0), FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
        statusText = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold };
        statusRow.Children.Add(statusDot);
        statusRow.Children.Add(statusText);

        statusBadge = new Border
        {
            BorderBrush = IdleBrush,
            BorderThickness = new Thickness(3, 0, 0, 0),
            Padding = new Thickness(6, 2, 4, 2),
            Child = statusRow
        };
        statusBar.Children.Add(statusBadge);
        headerStack.Children.Add(statusBar);

        Grid.SetRow(headerStack, 0);
        root.Children.Add(headerStack);

        // History list
        historyPanel = new StackPanel();
        historyScroll = new ScrollViewer
        {
            Content = historyPanel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Margin = new Thickness(0, 0, 0, 8)
        };
        var historyBorder = new Border
        {
            BorderBrush = CardBorderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6),
            Child = historyScroll
        };
        Grid.SetRow(historyBorder, 1);
        root.Children.Add(historyBorder);

        // Footer area: either big Launch button (CLI pre-session) or normal input area
        var footer = new StackPanel();

        launchSessionButton = new Button
        {
            Content = "起動（ガイド・編集ルールを読み込んでセッション開始）",
            Height = 64,
            FontSize = 14,
            FontWeight = FontWeights.Bold,
            Foreground = Brushes.White,
            Background = ConnectedBrush,
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand,
            Margin = new Thickness(0, 2, 0, 2),
            ToolTip = "CLIを起動して AI-操作ガイド.md と AI-編集ルール.md を事前読込します"
        };
        launchSessionButton.Click += OnLaunchSessionClick;
        footer.Children.Add(launchSessionButton);

        inputAreaPanel = new StackPanel();
        attachContextCheck = new CheckBox
        {
            Content = "現在の再生位置・タイムライン概要・選択中アイテムを添付する",
            IsChecked = true,
            Margin = new Thickness(0, 0, 0, 6)
        };
        inputAreaPanel.Children.Add(attachContextCheck);

        var inputGrid = new Grid();
        inputGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        inputGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        inputBox = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 56,
            MaxHeight = 140,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(6, 4, 6, 4),
            ToolTip = "AIへの指示を入力（Ctrl+Enter で送信）"
        };
        inputBox.PreviewKeyDown += OnInputKeyDown;
        Grid.SetColumn(inputBox, 0);
        inputGrid.Children.Add(inputBox);

        var sendButton = new Button
        {
            Content = "送信\n(Ctrl+Enter)",
            Margin = new Thickness(6, 0, 0, 0),
            Padding = new Thickness(10, 4, 10, 4),
            VerticalAlignment = VerticalAlignment.Stretch
        };
        sendButton.Click += (_, _) => SendInstruction();
        Grid.SetColumn(sendButton, 1);
        inputGrid.Children.Add(sendButton);

        inputAreaPanel.Children.Add(inputGrid);
        footer.Children.Add(inputAreaPanel);

        feedbackText = new TextBlock
        {
            Margin = new Thickness(0, 4, 0, 0),
            FontSize = 11,
            Opacity = 0.8,
            TextWrapping = TextWrapping.Wrap,
            Text = $"PID: {Environment.ProcessId}  |  Ctrl+Enter でAIへ送信"
        };
        footer.Children.Add(feedbackText);

        Grid.SetRow(footer, 2);
        root.Children.Add(footer);

        Content = root;

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        InstructionHub.StateChanged += OnHubStateChanged;
        ProjectSnapshots.StateChanged += OnHubStateChanged;
        RefreshView();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        InstructionHub.StateChanged -= OnHubStateChanged;
        ProjectSnapshots.StateChanged -= OnHubStateChanged;
    }

    private void OnHubStateChanged()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(RefreshView);
            return;
        }
        RefreshView();
    }

    private void OnInputKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            e.Handled = true;
            SendInstruction();
        }
    }

    private void SendInstruction()
    {
        string text = inputBox.Text.Trim();
        if (string.IsNullOrEmpty(text))
        {
            feedbackText.Text = "指示を入力してください。";
            return;
        }

        try
        {
            InstructionContext? context = null;
            if (attachContextCheck.IsChecked == true && Application.Current is { } app)
            {
                context = BridgeServer.CaptureActiveContext(app);
            }

            InstructionHub.Enqueue(text, context, BridgePermissions.Current.Mode);
            inputBox.Clear();
            inputBox.Focus();
            feedbackText.Text = attachContextCheck.IsChecked == true && context is null
                ? "指示を登録しました。再生位置と選択情報は取得できませんでした。"
                : $"指示を登録しました（PID: {Environment.ProcessId}）。状況は履歴で確認できます。";
        }
        catch (Exception error)
        {
            feedbackText.Text = $"送信できませんでした: {error.Message}";
        }
    }

    private void OpenSettingsWindow()
    {
        if (settingsWindow is { IsVisible: true })
        {
            settingsWindow.Activate();
            return;
        }
        var window = new Window
        {
            Title = BridgePlugin.SettingsName,
            Content = new BridgeView(),
            Width = 440,
            Height = 520,
            MinWidth = 360,
            MinHeight = 360,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = Window.GetWindow(this)
        };
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(settingsWindow, window)) settingsWindow = null;
        };
        settingsWindow = window;
        window.Show();
    }

    private void OnModeSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (isSyncingMode || modeCombo.SelectedIndex < 0) return;
        var selected = (ChatMode)modeCombo.SelectedIndex;
        var current = BridgePermissions.Current;
        if (selected == current.Mode) return;

        try
        {
            if (CliChat.IsRunning)
            {
                feedbackText.Text = "CLIの処理中は接続先を切り替えられません。先に「処理中止」または「接続解除」を押してください。";
                SyncModeCombo(current.Mode);
                return;
            }
            if (selected != ChatMode.External) CliChat.Resolve(selected);
            CliChat.Reset();
            (current with { Mode = selected, CliModel = "" }).Save();
            InstructionHub.SettingsChanged();
            feedbackText.Text = selected == ChatMode.External
                ? "接続先を外部AI（アプリ接続）に切り替えました。"
                : $"接続先を {ModeLabels[(int)selected]} に切り替えました。";
        }
        catch (Exception error)
        {
            feedbackText.Text = $"接続先を切り替えられませんでした: {error.Message}";
            SyncModeCombo(current.Mode);
        }
    }

    private void SyncModeCombo(ChatMode mode)
    {
        int index = Enum.IsDefined(mode) ? (int)mode : 0;
        if (modeCombo.SelectedIndex == index) return;
        isSyncingMode = true;
        try { modeCombo.SelectedIndex = index; }
        finally { isSyncingMode = false; }
    }

    private void SyncCliOptions(BridgePermissions perms)
    {
        isSyncingOptions = true;
        try
        {
            if (lastOptionsMode != perms.Mode)
            {
                lastOptionsMode = perms.Mode;
                activeEfforts = CliChat.GetSupportedEfforts(perms.Mode);
                effortCombo.ItemsSource = activeEfforts
                    .Select(e => e == "default" ? "Effort: 既定" : $"Effort: {e}")
                    .ToArray();
                modelCombo.Items.Clear();
                foreach (var preset in CliChat.GetPresetModels(perms.Mode)) modelCombo.Items.Add(preset);
            }
            refreshModelsButton.Visibility = perms.Mode is ChatMode.Codex or ChatMode.Antigravity ? Visibility.Visible : Visibility.Collapsed;
            var desiredModel = perms.CliModel ?? "";
            if ((modelCombo.Text ?? "") != desiredModel)
                modelCombo.Text = desiredModel;
            int effortIndex = Array.IndexOf(activeEfforts, perms.CliEffort);
            int targetIdx = effortIndex >= 0 ? effortIndex : 0;
            if (effortCombo.SelectedIndex != targetIdx)
                effortCombo.SelectedIndex = targetIdx;
        }
        finally { isSyncingOptions = false; }
    }

    private void OnEffortSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (isSyncingOptions || effortCombo.SelectedIndex < 0 || effortCombo.SelectedIndex >= activeEfforts.Length) return;
        var effort = activeEfforts[effortCombo.SelectedIndex];
        var current = BridgePermissions.Current;
        if (current.CliEffort == effort) return;
        try
        {
            (current with { CliEffort = effort }).Save();
            InstructionHub.SettingsChanged();
            feedbackText.Text = $"思考量（Effort）を {effort} に変更しました。";
        }
        catch (Exception error)
        {
            feedbackText.Text = $"設定を保存できませんでした: {error.Message}";
            SyncCliOptions(current);
        }
    }

    private void SaveModelFromQuickBar()
    {
        if (isSyncingOptions) return;
        var model = (modelCombo.Text ?? "").Trim();
        var current = BridgePermissions.Current;
        if ((current.CliModel ?? "") == model) return;
        try
        {
            (current with { CliModel = model }).Save();
            InstructionHub.SettingsChanged();
            feedbackText.Text = string.IsNullOrEmpty(model)
                ? "モデルを CLI 既定に戻しました。"
                : $"モデルを {model} に変更しました。";
        }
        catch (Exception error)
        {
            feedbackText.Text = $"モデル設定を保存できませんでした: {error.Message}";
            SyncCliOptions(current);
        }
    }

    private async Task LoadModelsAsync()
    {
        refreshModelsButton.IsEnabled = false;
        feedbackText.Text = "モデル一覧を取得しています…";
        try
        {
            var requestedMode = BridgePermissions.Current.Mode;
            var models = await CliChat.ListModelsAsync(requestedMode);
            if (BridgePermissions.Current.Mode != requestedMode) { feedbackText.Text = ""; return; }
            isSyncingOptions = true;
            try
            {
                var currentText = modelCombo.Text;
                modelCombo.Items.Clear();
                modelCombo.Items.Add("");
                foreach (var (id, _) in models) modelCombo.Items.Add(id);
                modelCombo.Text = currentText;
            }
            finally { isSyncingOptions = false; }
            feedbackText.Text = models.Length > 0 ? $"{models.Length} 件のモデルを取得しました。" : "モデル一覧が空でした。";
        }
        catch (Exception error)
        {
            feedbackText.Text = $"モデル一覧を取得できませんでした: {error.Message}";
        }
        finally { refreshModelsButton.IsEnabled = true; }
    }

    private void ResetCliSession()
    {
        try
        {
            CliChat.Reset();
            feedbackText.Text = "セッションをリセットしました。次の送信から新しい会話になります。";
        }
        catch (InvalidOperationException error)
        {
            feedbackText.Text = error.Message;
        }
    }

    private void StopCliRun()
    {
        if (CliChat.CancelCurrent())
            feedbackText.Text = "実行中のCLI処理を中止しています…";
        else
            feedbackText.Text = "実行中のCLI処理はありません。";
    }

    private void DisconnectCli()
    {
        try
        {
            CliChat.Disconnect();
            var current = BridgePermissions.Current;
            if (current.Mode != ChatMode.External)
            {
                (current with { Mode = ChatMode.External }).Save();
                InstructionHub.SettingsChanged();
            }
            feedbackText.Text = "CLI接続を解除しました。";
        }
        catch (Exception error)
        {
            feedbackText.Text = $"接続解除に失敗しました: {error.Message}";
        }
    }

    private static bool IsCliAvailable(ChatMode mode)
    {
        if (mode == ChatMode.External) return false;
        try { _ = CliChat.Resolve(mode); return true; }
        catch { return false; }
    }

    private void OnLaunchSessionClick(object sender, RoutedEventArgs e)
    {
        var mode = BridgePermissions.Current.Mode;
        if (mode == ChatMode.External) return;
        try
        {
            CliChat.Resolve(mode);
            feedbackText.Text = $"{mode} CLI を起動し、ガイド・編集ルールを読み込んでいます…";
            _ = CliChat.StartSessionAsync(mode);
            RefreshView();
        }
        catch (Exception error)
        {
            feedbackText.Text = $"起動できませんでした: {error.Message}";
        }
    }

    private void RefreshView()
    {
        int waiting = InstructionHub.WaitingClientCount;
        var entries = InstructionHub.Snapshot();
        var perms = BridgePermissions.Current;
        var mode = perms.Mode;
        SyncModeCombo(mode);
        SyncCliOptions(perms);
        cliOptionsBar.Visibility = mode != ChatMode.External ? Visibility.Visible : Visibility.Collapsed;

        var active = entries.Where(e => e.Mode == mode).ToArray();
        if (mode != ChatMode.External) waiting = 0;
        int pending = active.Count(e => e.Status == InstructionStatus.Pending);
        int received = active.Count(e => e.Status == InstructionStatus.Received);
        int working = active.Count(e => e.Status == InstructionStatus.InProgress);
        bool cliStarting = mode != ChatMode.External && CliChat.IsStarting;
        bool cliRunning = mode != ChatMode.External && CliChat.IsRunning;
        bool hasSession = mode != ChatMode.External && CliChat.HasSession;
        bool busy = received + working > 0 || cliRunning || cliStarting;

        Brush stateBrush;
        if (mode != ChatMode.External)
        {
            bool cliReady = IsCliAvailable(mode);
            if (cliStarting)
            {
                stateBrush = InProgressBrush;
                statusText.Text = $"{mode} CLI・起動中（ガイド・ルール読込中…）";
            }
            else if (busy)
            {
                stateBrush = InProgressBrush;
                statusText.Text = $"{mode} CLI・処理中" + (pending > 0 ? $"（待機 {pending}件）" : "");
            }
            else if (hasSession && cliReady)
            {
                stateBrush = ConnectedBrush;
                statusText.Text = $"{mode} CLI・接続中（準備完了）";
            }
            else if (cliReady)
            {
                stateBrush = IdleBrush;
                statusText.Text = $"{mode} CLI・未起動（「起動」で開始）";
            }
            else
            {
                stateBrush = IdleBrush;
                statusText.Text = $"{mode} CLI・未接続（CLI未検出）";
            }

            statusText.ToolTip = cliReady
                ? "「起動」でガイド・編集ルールを事前読込してセッションを開始します。「新規セッション」でリセットできます。"
                : "CLIの実行ファイルが見つかりません。「設定」から確認してください。";
            cliActionPanel.Visibility = Visibility.Visible;
            newSessionButton.IsEnabled = !busy && hasSession;
            stopButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;

            bool showInput = hasSession;
            launchSessionButton.Visibility = showInput ? Visibility.Collapsed : Visibility.Visible;
            inputAreaPanel.Visibility = showInput ? Visibility.Visible : Visibility.Collapsed;
            launchSessionButton.IsEnabled = !cliStarting && cliReady;
            launchSessionButton.Content = cliStarting
                ? "起動中…（ガイド・編集ルールを読み込んでいます）"
                : cliReady ? "起動" : "起動（CLI未検出・設定を確認）";
            launchSessionButton.Background = cliStarting ? InProgressBrush : cliReady ? ConnectedBrush : IdleBrush;

            if (!wasSessionReady && showInput)
            {
                feedbackText.Text = $"{mode} CLI の準備が完了しました。指示を入力して送信できます。";
                inputBox.Focus();
            }
            else if (!cliStarting && !string.IsNullOrWhiteSpace(CliChat.LastStartError) && !hasSession)
            {
                feedbackText.Text = $"起動エラー: {CliChat.LastStartError}";
            }
            wasSessionReady = showInput;
        }
        else
        {
            cliActionPanel.Visibility = Visibility.Collapsed;
            launchSessionButton.Visibility = Visibility.Collapsed;
            inputAreaPanel.Visibility = Visibility.Visible;
            wasSessionReady = false;
            if (busy)
            {
                stateBrush = InProgressBrush;
                statusText.Text = $"外部AI・処理中（進行 {working + received}件" + (pending > 0 ? $"・待機 {pending}件）" : "）");
            }
            else if (waiting > 0)
            {
                stateBrush = ConnectedBrush;
                statusText.Text = "外部AI・接続中（AI待機中）";
            }
            else
            {
                stateBrush = IdleBrush;
                statusText.Text = pending > 0 ? $"未接続（外部AI未待機・送信待ち {pending}件）" : "未接続（外部AI未待機）";
            }
            statusText.ToolTip = waiting > 0 || busy
                ? "指示ごとの状況は履歴に表示されます。"
                : "上のプルダウンからCLIを選ぶか、外部AIに「YMM4チャットの継続受信を開始」と伝えてください。";
        }

        statusDot.Foreground = stateBrush;
        statusBadge.BorderBrush = stateBrush;
        var latestSnapshot = ProjectSnapshots.GetLatest(excludeSafetyBackups: true) ?? ProjectSnapshots.GetLatest(excludeSafetyBackups: false);
        rollbackLatestButton.IsEnabled = !busy && latestSnapshot is not null;
        rollbackLatestButton.ToolTip = latestSnapshot is null
            ? "復元できるスナップショットがまだありません。"
            : $"「{latestSnapshot.Label}」（{latestSnapshot.CreatedAt.LocalDateTime:HH:mm:ss} / {latestSnapshot.ActiveTimelineItemCount}アイテム）へ一括復元します。";
        historyPanel.Children.Clear();

        if (entries.Length == 0)
        {
            historyPanel.Children.Add(new TextBlock
            {
                Text = mode == ChatMode.External && waiting == 0
                    ? "外部AIアプリのチャットから直接指示できます（推奨）。ここから送るには「with AI 設定」でCLIを選ぶか、外部AIアプリを受信待ちにしてください（非推奨）。"
                    : "まだ指示はありません。下の入力欄からAIへ指示を送信できます。",
                Opacity = 0.65,
                Margin = new Thickness(6),
                TextWrapping = TextWrapping.Wrap
            });
        }
        else
        {
            foreach (var entry in entries)
            {
                historyPanel.Children.Add(CreateEntryCard(entry, !busy));
            }
        }

        if (entries.Length > lastEntryCount)
        {
            historyScroll.ScrollToEnd();
        }
        lastEntryCount = entries.Length;
    }

    private async Task RollbackSnapshotAsync(Guid? snapshotId)
    {
        if (CliChat.IsRunning || CliChat.IsStarting)
        {
            feedbackText.Text = "CLIの処理中は一括復元できません。先に「処理中止」を押してください。";
            return;
        }
        var target = snapshotId.HasValue
            ? ProjectSnapshots.List().FirstOrDefault(s => s.Id == snapshotId.Value)
            : ProjectSnapshots.GetLatest(excludeSafetyBackups: true) ?? ProjectSnapshots.GetLatest(excludeSafetyBackups: false);
        if (target is null)
        {
            feedbackText.Text = "復元できるスナップショットがありません。";
            return;
        }

        var confirm = MessageBox.Show(
            $"プロジェクト全体を以下の時点に戻します。\n\n" +
            $"スナップショット: {target.Label}\n" +
            $"保存時刻: {target.CreatedAt.LocalDateTime:yyyy/MM/dd HH:mm:ss}\n" +
            $"シーン: {target.ActiveSceneName}（{target.ActiveTimelineItemCount}アイテム）\n\n" +
            $"※ 復元前の現在の状態も自動でバックアップされます。\n" +
            $"※ 元のプロジェクトファイル（.ymmp）は上書きされません。\n" +
            $"※ 通常のUndo/Redo履歴はリセットされます。\n\n実行しますか？",
            "一括戻る（スナップショット復元）",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        rollbackLatestButton.IsEnabled = false;
        feedbackText.Text = "スナップショットからプロジェクトを復元しています…";
        try
        {
            var app = Application.Current ?? throw new InvalidOperationException("YMM4が起動中ではありません。");
            if (!BridgeServer.TryGetActiveEditor(app, out var editor, out _, out var timeline))
                throw new InvalidOperationException("アクティブなYMM4タイムラインが見つかりません。");

            var (restored, _) = await ProjectSnapshots.RestoreAsync(editor, timeline, target.Id, createSafetyBackup: true);
            feedbackText.Text = $"一括復元しました: 「{restored.Label}」（復元前の状態もバックアップ済み）。";
        }
        catch (Exception error)
        {
            feedbackText.Text = $"一括復元に失敗しました: {error.Message}";
        }
        finally
        {
            RefreshView();
        }
    }

    private UIElement CreateEntryCard(InstructionEntry entry, bool allowRollback)
    {
        var card = new Border
        {
            BorderBrush = CardBorderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(8, 6, 8, 6),
            Margin = new Thickness(0, 0, 0, 6)
        };

        var stack = new StackPanel();

        // Card header: time + status + cancel / rollback button
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        if (entry.Status == InstructionStatus.Pending)
        {
            var cancel = new Button
            {
                Content = "取消",
                Padding = new Thickness(6, 0, 6, 0),
                FontSize = 11
            };
            var entryId = entry.Id;
            cancel.Click += (_, _) => InstructionHub.Cancel(entryId);
            DockPanel.SetDock(cancel, Dock.Right);
            header.Children.Add(cancel);
        }
        else if (ProjectSnapshots.FindByInstruction(entry.Id) is { } snap)
        {
            var revert = new Button
            {
                Content = "このターンを戻す",
                ToolTip = $"この指示の実行前（{snap.CreatedAt.LocalDateTime:HH:mm:ss} / {snap.ActiveTimelineItemCount}アイテム）へ一括復元",
                Padding = new Thickness(6, 0, 6, 0),
                Margin = new Thickness(4, 0, 0, 0),
                FontSize = 11,
                IsEnabled = allowRollback
            };
            var snapId = snap.Id;
            revert.Click += async (_, _) => await RollbackSnapshotAsync(snapId);
            DockPanel.SetDock(revert, Dock.Right);
            header.Children.Add(revert);
        }

        var meta = new StackPanel { Orientation = Orientation.Horizontal };
        var (statusLabel, statusBrush) = entry.Status switch
        {
            InstructionStatus.Pending => ("送信待ち", PendingBrush),
            InstructionStatus.Received => ("受信済み", InProgressBrush),
            InstructionStatus.InProgress => ("処理中", InProgressBrush),
            InstructionStatus.Completed => ("完了", CompletedBrush),
            InstructionStatus.Failed => ("失敗", FailedBrush),
            InstructionStatus.Cancelled => ("取消済", IdleBrush),
            _ => ("送信待ち", PendingBrush)
        };

        meta.Children.Add(new TextBlock
        {
            Text = $"[{statusLabel}]",
            Foreground = statusBrush,
            FontWeight = FontWeights.SemiBold,
            FontSize = 11,
            Margin = new Thickness(0, 0, 6, 0)
        });
        meta.Children.Add(new TextBlock
        {
            Text = entry.CreatedAt.LocalDateTime.ToString("HH:mm:ss") + (entry.Mode == ChatMode.External ? "  外部AI" : $"  {entry.Mode}"),
            Opacity = 0.65,
            FontSize = 11
        });
        header.Children.Add(meta);
        stack.Children.Add(header);

        // User instruction text
        stack.Children.Add(new TextBox
        {
            Text = entry.Text,
            IsReadOnly = true,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            TextWrapping = TextWrapping.Wrap,
            Padding = new Thickness(0)
        });

        // Attached context summary
        if (entry.Context is { } ctx)
        {
            string seconds = ctx.Fps > 0 ? $" ({ctx.CurrentFrame / ctx.Fps:F2}s)" : "";
            stack.Children.Add(new TextBlock
            {
                Text = $"添付: {ctx.TimelineName} | {ctx.CurrentFrame}f{seconds} | 選択中: {ctx.SelectedItems.Length}件",
                FontSize = 11,
                Opacity = 0.7,
                Margin = new Thickness(0, 4, 0, 0),
                TextWrapping = TextWrapping.Wrap
            });
        }

        // AI reply
        if (!string.IsNullOrWhiteSpace(entry.Reply))
        {
            var replyBorder = new Border
            {
                BorderBrush = ReplyBorderBrush,
                BorderThickness = new Thickness(2, 0, 0, 0),
                Padding = new Thickness(8, 2, 0, 2),
                Margin = new Thickness(0, 6, 0, 0)
            };
            var replyStack = new StackPanel();
            replyStack.Children.Add(new TextBlock
            {
                Text = "AI",
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                Opacity = 0.75
            });
            replyStack.Children.Add(MarkdownRenderer.CreateView(entry.Reply));
            replyBorder.Child = replyStack;
            stack.Children.Add(replyBorder);
        }

        card.Child = stack;
        return card;
    }
}
