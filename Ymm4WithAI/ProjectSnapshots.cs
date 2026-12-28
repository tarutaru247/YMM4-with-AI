using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using YukkuriMovieMaker.Commons;
using YukkuriMovieMaker.Json;
using YukkuriMovieMaker.Plugin;
using YukkuriMovieMaker.Project;
using YukkuriMovieMaker.Project.Items;
using YukkuriMovieMaker.Settings;

namespace Ymm4WithAI;

internal sealed record ProjectSnapshot(
    Guid Id,
    DateTimeOffset CreatedAt,
    string Label,
    string SnapshotFilePath,
    string OriginalProjectFilePath,
    bool WasProjectSaved,
    string ActiveSceneName,
    int ActiveSceneIndex,
    int ActiveTimelineItemCount,
    long Bytes,
    Guid? InstructionId = null,
    bool IsSafetyBackup = false);

internal static class ProjectSnapshots
{
    private const int MaxSnapshots = 20;
    private static readonly object Gate = new();
    private static readonly List<ProjectSnapshot> Snapshots = [];
    private static readonly string SnapshotDir = Path.Combine(
        Path.GetTempPath(), "Ymm4WithAI", $"snapshots-{Environment.ProcessId}");

    private static readonly Type MainViewModelType = typeof(YukkuriMovieMaker.App).Assembly
        .GetType("YukkuriMovieMaker.ViewModels.MainViewModel", throwOnError: true)!;
    private static readonly FieldInfo ModelField = MainViewModelType
        .GetField("model", BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static readonly PropertyInfo ScenesProperty = ModelField.FieldType
        .GetProperty("Scenes", BindingFlags.Public | BindingFlags.Instance)!;
    private static readonly PropertyInfo ProjectFilePathProperty = ModelField.FieldType
        .GetProperty("ProjectFilePath", BindingFlags.Public | BindingFlags.Instance)!;
    private static readonly PropertyInfo IsProjectFileSavedProperty = ModelField.FieldType
        .GetProperty("IsProjectFileSaved", BindingFlags.Public | BindingFlags.Instance)!;
    private static readonly MethodInfo SetIsProjectFileSavedMethod = IsProjectFileSavedProperty
        .GetSetMethod(nonPublic: true)!;
    private static readonly MethodInfo OpenProjectAsyncMethod = ModelField.FieldType
        .GetMethod("OpenProjectAsync", [typeof(string), typeof(Project), typeof(ProgressMessage)])!;

    public static event Action? StateChanged;

    static ProjectSnapshots()
    {
        AppDomain.CurrentDomain.ProcessExit += (_, _) => CleanupDirectory();
    }

    public static int Count
    {
        get { lock (Gate) return Snapshots.Count; }
    }

    public static ProjectSnapshot[] List()
    {
        lock (Gate) return [.. Snapshots.OrderByDescending(s => s.CreatedAt)];
    }

    public static ProjectSnapshot? FindByInstruction(Guid instructionId)
    {
        lock (Gate) return Snapshots.LastOrDefault(s => s.InstructionId == instructionId && File.Exists(s.SnapshotFilePath));
    }

    public static ProjectSnapshot? GetLatest(bool excludeSafetyBackups = false)
    {
        lock (Gate)
        {
            return Snapshots.LastOrDefault(s =>
                (!excludeSafetyBackups || !s.IsSafetyBackup) && File.Exists(s.SnapshotFilePath));
        }
    }

    public static void TryCaptureForInstruction(InstructionEntry entry)
    {
        try
        {
            var app = Application.Current;
            if (app is null) return;
            app.Dispatcher.Invoke(() =>
            {
                if (!BridgeServer.TryGetActiveEditor(app, out var editor, out _, out var timeline))
                    return;
                string shortText = entry.Text.Replace('\r', ' ').Replace('\n', ' ').Trim();
                if (shortText.Length > 32) shortText = shortText[..32] + "…";
                Capture(editor, timeline, $"AIターン前: {shortText}", entry.Id);
            });
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("Could not capture pre-turn snapshot: {0}", ex.Message);
        }
    }

    public static ProjectSnapshot Capture(
        object editor,
        Timeline timeline,
        string? label = null,
        Guid? instructionId = null,
        bool isSafetyBackup = false)
    {
        var model = ModelField.GetValue(editor)
            ?? throw new InvalidOperationException("YMM4 main model is unavailable.");
        var scenes = (Scenes)(ScenesProperty.GetValue(model)
            ?? throw new InvalidOperationException("YMM4 scenes are unavailable."));

        string originalPath = ProjectFilePathProperty.GetValue(model) as string ?? string.Empty;
        bool wasSaved = IsProjectFileSavedProperty.GetValue(model) is true;
        int sceneIndex = Math.Max(0, scenes.Timelines.IndexOf(timeline));

        Directory.CreateDirectory(SnapshotDir);
        var id = Guid.NewGuid();
        string filePath = Path.Combine(SnapshotDir, $"{DateTime.UtcNow:yyyyMMddHHmmssfff}-{id.ToString("N")[..8]}.ymmp");
        string tempPath = filePath + ".tmp";

        var project = new Project(
            sceneIndex,
            scenes,
            originalPath,
            string.Empty,
            new Dictionary<string, SerializableToolState>());

        try
        {
            Json.Save(project, tempPath);
            File.Move(tempPath, filePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); }
                catch (IOException) { }
            }
        }

        var fileInfo = new FileInfo(filePath);
        string resolvedLabel = string.IsNullOrWhiteSpace(label)
            ? $"手動スナップショット ({DateTime.Now:HH:mm:ss})"
            : label.Trim();
        if (resolvedLabel.Length > 120)
            resolvedLabel = resolvedLabel[..120];

        var snapshot = new ProjectSnapshot(
            id,
            DateTimeOffset.Now,
            resolvedLabel,
            filePath,
            originalPath,
            wasSaved,
            timeline.Name,
            sceneIndex,
            timeline.Items.Count,
            fileInfo.Length,
            instructionId,
            isSafetyBackup);

        lock (Gate)
        {
            Snapshots.Add(snapshot);
            PruneLocked();
        }

        NotifyChanged();
        return snapshot;
    }

    public static async Task<(ProjectSnapshot Restored, ProjectSnapshot? SafetyBackup)> RestoreAsync(
        object editor,
        Timeline currentTimeline,
        Guid? snapshotId = null,
        bool createSafetyBackup = true)
    {
        ProjectSnapshot? target;
        lock (Gate)
        {
            target = snapshotId.HasValue
                ? Snapshots.FirstOrDefault(s => s.Id == snapshotId.Value)
                : Snapshots.LastOrDefault(s => !s.IsSafetyBackup && File.Exists(s.SnapshotFilePath))
                    ?? Snapshots.LastOrDefault(s => File.Exists(s.SnapshotFilePath));
        }

        if (target is null)
            throw new ArgumentException(snapshotId.HasValue
                ? $"Snapshot '{snapshotId}' was not found."
                : "No rollback snapshot is available.");
        if (!File.Exists(target.SnapshotFilePath))
            throw new FileNotFoundException("Snapshot file is no longer available on disk.", target.SnapshotFilePath);

        var model = ModelField.GetValue(editor)
            ?? throw new InvalidOperationException("YMM4 main model is unavailable.");

        var project = await Task.Run(() => Json.Load<Project>(target.SnapshotFilePath))
            ?? throw new InvalidDataException("Failed to deserialize snapshot project file.");

        // Json.Load restores CharacterName only. YMM4 binds characters before
        // OpenProjectAsync creates voice files. Never import missing settings.
        var names = TimelineEditor.GetCharacterNames().ToHashSet(StringComparer.Ordinal);
        foreach (var character in project.Characters)
        {
            if (character is not null && !names.Contains(character.Name))
                throw new InvalidDataException($"キャラクター「{character.Name}」が見つからないため復元を中止しました。");
        }
        project.Migrate(CharacterLoadMode.OverWriteAsAppSettings);
        foreach (var voice in project.Timelines.SelectMany(t => t.Items).OfType<VoiceItem>())
        {
            if (voice.Character is null)
                throw new InvalidDataException($"話者「{voice.CharacterName}」を復元できないため復元を中止しました。");
        }

        ProjectSnapshot? safety = null;
        if (createSafetyBackup)
        {
            safety = Capture(editor, currentTimeline, $"復元前の状態 ({DateTime.Now:HH:mm:ss})", null, isSafetyBackup: true);
        }

        var progress = new ProgressMessage();
        await (Task)OpenProjectAsyncMethod.Invoke(model, [target.OriginalProjectFilePath, project, progress])!;

        try
        {
            SetIsProjectFileSavedMethod.Invoke(model, [target.WasProjectSaved]);
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("Could not restore IsProjectFileSaved flag: {0}", ex.Message);
        }

        NotifyChanged();
        return (target, safety);
    }

    public static object Describe(ProjectSnapshot s) => new
    {
        id = s.Id,
        createdAt = s.CreatedAt,
        label = s.Label,
        instructionId = s.InstructionId,
        isSafetyBackup = s.IsSafetyBackup,
        activeSceneName = s.ActiveSceneName,
        activeSceneIndex = s.ActiveSceneIndex,
        itemCount = s.ActiveTimelineItemCount,
        bytes = s.Bytes,
        exists = File.Exists(s.SnapshotFilePath)
    };

    private static void PruneLocked()
    {
        while (Snapshots.Count > MaxSnapshots)
        {
            var oldest = Snapshots[0];
            Snapshots.RemoveAt(0);
            try
            {
                if (File.Exists(oldest.SnapshotFilePath))
                    File.Delete(oldest.SnapshotFilePath);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static void CleanupDirectory()
    {
        try
        {
            if (Directory.Exists(SnapshotDir))
                Directory.Delete(SnapshotDir, recursive: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static void NotifyChanged()
    {
        try { StateChanged?.Invoke(); }
        catch { }
    }
}
