using System.Collections.Immutable;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using YukkuriMovieMaker.Commons;
using YukkuriMovieMaker.Plugin.Effects;
using YukkuriMovieMaker.Project;
using YukkuriMovieMaker.Project.Items;
using YukkuriMovieMaker.Settings;
using YukkuriMovieMaker.UndoRedo;
using YukkuriMovieMaker.ViewModels;
using static Ymm4WithAI.PluginObjectHelper;

namespace Ymm4WithAI;

internal sealed record EditRequest(
    string Command,
    int? Frame,
    int? Length,
    int? Layer,
    string? Text,
    int Offset,
    Guid? ItemId,
    string? FilePath,
    string? CharacterName = null,
    string? NewName = null,
    string? Hatsuon = null,
    Dictionary<string, JsonElement>? Properties = null,
    string? Kind = null,
    string? ShapeType = null,
    string? TransitionType = null,
    string? SceneName = null,
    string? EffectName = null,
    string? EffectTarget = null,
    int? EffectIndex = null,
    Guid? InstructionId = null,
    int? TimeoutSeconds = null,
    bool? PendingOnly = null,
    string? Status = null,
    bool? IncludeDetails = null,
    Guid[]? ItemIds = null,
    JsonElement[]? Commands = null,
    int? StartFrame = null,
    int? EndFrame = null,
    int? MaxWidth = null,
    int? MaxHeight = null,
    int? Quality = null,
    string? Format = null,
    int? SampleRate = null,
    int? Channels = null,
    Guid? SnapshotId = null,
    int? Fps = null,
    bool? IncludeAudio = null,
    string? PropertyName = null);

internal sealed partial class TimelineEditor(object editor, TimelineViewModel view, Timeline timeline)
{
    private static readonly Type MainViewModel = typeof(YukkuriMovieMaker.App).Assembly
        .GetType("YukkuriMovieMaker.ViewModels.MainViewModel", throwOnError: true)!;
    private static readonly FieldInfo ModelField = MainViewModel.GetField("model", BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static readonly PropertyInfo HistoryProperty = ModelField.FieldType.GetProperty("UndoRedoManager")!;
    private static readonly PropertyInfo ScenesProperty = ModelField.FieldType.GetProperty("Scenes")!;
    private static readonly MethodInfo ImportMethod = ModelField.FieldType.GetMethod("AddItemFromFileAsync",
        [typeof(int), typeof(int), typeof(string), typeof(FileType)])!;
    private static readonly MethodInfo AddVoiceMethod = ModelField.FieldType.GetMethod("AddVoiceItemAsync",
        [typeof(int), typeof(int), typeof(Character), typeof(string), typeof(IEnumerable<TextDecoration>)])!;
    private static readonly MethodInfo AddShapeMethod = ModelField.FieldType.GetMethod("AddShapeItem", [typeof(int), typeof(int)])!;
    private static readonly MethodInfo AddEffectMethod = ModelField.FieldType.GetMethod("AddEffectItem", [typeof(int), typeof(int)])!;
    private static readonly MethodInfo AddTransitionMethod = ModelField.FieldType.GetMethod("AddTransitionItem", [typeof(int), typeof(int)])!;
    private static readonly MethodInfo AddSceneMethod = ModelField.FieldType.GetMethod("AddSceneItem", [typeof(int), typeof(int)])!;
    private static readonly MethodInfo AddFrameBufferMethod = ModelField.FieldType.GetMethod("AddFrameBufferItem", [typeof(int), typeof(int)])!;
    private static readonly MethodInfo AddGroupMethod = ModelField.FieldType.GetMethod("AddGroupItem", [typeof(int), typeof(int)])!;
    private static readonly MethodInfo AddTachieMethod = ModelField.FieldType.GetMethod("AddTachieItem", [typeof(int), typeof(int), typeof(Character)])!;
    private static readonly MethodInfo AddFaceMethod = ModelField.FieldType.GetMethod("AddFaceItem", [typeof(int), typeof(int), typeof(Character)])!;
    private static readonly MethodInfo SaveProjectMethod = ModelField.FieldType.GetMethod("SaveProject", [typeof(string)])!;
    private static readonly MethodInfo TogglePlayback = MainViewModel.GetMethod("TogglePlayPreviewAsync",
        BindingFlags.Instance | BindingFlags.NonPublic)!;

    private static readonly Type CharacterSettingsType = typeof(YukkuriMovieMaker.App).Assembly
        .GetType("YukkuriMovieMaker.Settings.CharacterSettings", throwOnError: true)!;
    private static readonly PropertyInfo CharacterSettingsDefaultProperty = CharacterSettingsType
        .GetProperty("Default", BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy)!;
    private static readonly PropertyInfo CharactersProperty = CharacterSettingsType
        .GetProperty("Characters", BindingFlags.Public | BindingFlags.Instance)!;
    private static readonly MethodInfo UniqueCharacterNameMethod = CharacterSettingsType
        .GetMethod("GetUniqueCharacterName", [typeof(string), typeof(Character)])!;
    private static readonly MethodInfo SaveCharacterSettingsMethod = CharacterSettingsType
        .GetMethod("Save", BindingFlags.Public | BindingFlags.Instance | BindingFlags.FlattenHierarchy)!;
    private static readonly ConditionalWeakTable<IItem, ItemIdentity> ItemIds = new();
    private static readonly ConditionalWeakTable<Character, object> AiClonedCharacters = new();

    private object Model => ModelField.GetValue(editor)!;
    private UndoRedoManager History => (UndoRedoManager)HistoryProperty.GetValue(Model)!;
    private Scenes ProjectScenes => (Scenes)ScenesProperty.GetValue(Model)!;

    private static object CharacterSettingsInstance => CharacterSettingsDefaultProperty.GetValue(null)!;
    private static IList<Character> CharacterList => (IList<Character>)CharactersProperty.GetValue(CharacterSettingsInstance)!;
    private static void SaveCharacterSettings() => SaveCharacterSettingsMethod.Invoke(CharacterSettingsInstance, null);
    private static string GetUniqueCharacterName(string defaultName, Character target) =>
        (string)UniqueCharacterNameMethod.Invoke(CharacterSettingsInstance, [defaultName, target])!;

    public async Task<object> ExecuteAsync(EditRequest request)
    {
        switch (request.Command)
        {
            case "timeline": return ReadTimeline(request.Offset, request.IncludeDetails == true);
            case "characters": return ListCharacters();
            case "scenes": return ListScenes();
            case "plugins": return DescribePlugins(request.Kind);
            case "get-animation":
            case "set-animation": return await AnimationAsync(request);
            case "get-item": return GetItem(request.ItemId);
            case "get-items": return GetItems(request.ItemIds);
            case "capture-preview": return MediaExporter.CapturePreview(timeline, ProjectScenes, request);
            case "export-audio":
                var audioTarget = request.ItemId.HasValue ? FindItem(request.ItemId) : null;
                return MediaExporter.ExportAudio(timeline, ProjectScenes, audioTarget, request);
            case "export-video":
                return MediaExporter.ExportVideo(timeline, ProjectScenes, request);
            case "snapshot":
                return ProjectSnapshots.Describe(ProjectSnapshots.Capture(editor, timeline, request.Text));
            case "snapshots":
                return new { snapshots = ProjectSnapshots.List().Select(ProjectSnapshots.Describe).ToArray() };
            case "rollback":
                var (restored, safety) = await ProjectSnapshots.RestoreAsync(editor, timeline, request.SnapshotId);
                return new
                {
                    restored = ProjectSnapshots.Describe(restored),
                    safetyBackup = safety is null ? null : ProjectSnapshots.Describe(safety)
                };
            case "seek":
                timeline.CurrentFrame = NonnegativeFrame(request.Frame);
                view.ContainFrameInViewport(timeline.CurrentFrame);
                return new { timeline.CurrentFrame };
            case "play":
            case "pause":
                if (view.IsPlaying.Value != (request.Command == "play"))
                    await (Task)TogglePlayback.Invoke(editor, null)!;
                return new { isPlaying = view.IsPlaying.Value, timeline.CurrentFrame };
            case "add-text":
                return AddText(request);
            case "add-media":
                return await AddMediaAsync(request);
            case "add-voice":
                return await AddVoiceAsync(request);
            case "add-item":
                return AddNativeItem(request);
            case "add-effect":
                return AddEffect(request);
            case "set-effect":
                return SetEffect(request);
            case "remove-effect":
                return RemoveEffect(request);
            case "set-voice":
                return await SetVoiceAsync(request);
            case "set-item":
                return SetItem(request);
            case "clone-character":
                return CloneCharacter(request);
            case "update-character":
                return UpdateCharacter(request);
            case "undo":
                if (History.IsUndoable)
                    await History.UndoAsync();
                return BridgePermissions.Current.ReadTimeline ? ReadTimeline(0) : new { canUndo = History.IsUndoable, canRedo = History.IsRedoable };
            case "redo":
                if (History.IsRedoable)
                    await History.RedoAsync();
                return BridgePermissions.Current.ReadTimeline ? ReadTimeline(0) : new { canUndo = History.IsUndoable, canRedo = History.IsRedoable };
            case "save-as":
                return SaveAs(request.FilePath);
            case "set-text":
            case "move":
            case "trim":
            case "split":
            case "delete":
                return EditItem(request);
            default:
                throw new ArgumentException("Unknown command.");
        }
    }

    private object ReadTimeline(int offset, bool includeDetails = false)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        int[] hiddenLayers = timeline.LayerSettings.Items
            .Where(l => l.IsHidden)
            .Select(l => l.Layer)
            .OrderBy(l => l)
            .ToArray();

        return new
        {
            timeline.Name,
            timeline.VideoInfo.FPS,
            timeline.CurrentFrame,
            timeline.Length,
            isPlaying = view.IsPlaying.Value,
            canUndo = History.IsUndoable,
            canRedo = History.IsRedoable,
            hiddenLayers,
            itemCount = timeline.Items.Count,
            offset,
            items = timeline.Items.Skip(offset).Take(50)
                .Select(i => includeDetails ? DescribeDetailed(i) : Describe(i))
                .ToArray()
        };
    }

    private object GetItems(Guid[]? itemIds)
    {
        if (itemIds is null || itemIds.Length == 0)
            throw new ArgumentException("ItemIds must contain at least one item ID.");
        if (itemIds.Length > 50)
            throw new ArgumentException("ItemIds accepts at most 50 item IDs per call.");
        return new
        {
            items = itemIds.Select(id => DescribeDetailed(FindItem(id))).ToArray()
        };
    }

    internal static string[] GetCharacterNames() =>
        CharacterList.Select(c => c.Name).Where(n => !string.IsNullOrEmpty(n)).ToArray();

    private static object ListCharacters() => new
    {
        characters = CharacterList.Select(DescribeCharacter).ToArray()
    };

    private object ListScenes() => new
    {
        scenes = ProjectScenes.Timelines.Select(s => new
        {
            id = s.ID,
            name = s.Name,
            fps = s.VideoInfo.FPS,
            length = s.Length,
            isActive = ReferenceEquals(s, timeline)
        }).ToArray()
    };

    private object GetItem(Guid? itemId)
    {
        var item = FindItem(itemId);
        return DescribeDetailed(item);
    }

    private object AddText(EditRequest request)
    {
        int frame = NonnegativeFrame(request.Frame);
        int layer = ValidLayer(request.Layer);
        if (request.Length is not int length || length <= 0 || length > int.MaxValue - frame)
            throw new ArgumentException("Supply a positive length within the timeline range.");

        var item = new TextItem { Text = RequireText(request.Text), Length = length };
        if (request.Properties is { Count: > 0 })
            ApplyItemProperties(item, request.Properties);

        if (!timeline.TryAddItems([item], frame, layer, isItemSelectionEnabled: true))
            throw new InvalidOperationException("YMM4 rejected the text at the specified position.");

        History.Record();
        return request.Properties is { Count: > 0 } ? DescribeDetailed(item) : Describe(item);
    }

    private async Task<object> AddMediaAsync(EditRequest request)
    {
        int frame = NonnegativeFrame(request.Frame);
        int layer = ValidLayer(request.Layer);
        string file = LocalFilePath(request.FilePath);
        if (!File.Exists(file))
            throw new FileNotFoundException("Media file was not found.", file);
        if (request.Length is int length && (length <= 0 || length > int.MaxValue - frame))
            throw new ArgumentException("Supply a positive length within the timeline range.");

        var type = Path.GetExtension(file).ToLowerInvariant() switch
        {
            ".png" or ".jpg" or ".jpeg" or ".bmp" or ".webp" or ".tif" or ".tiff" => FileType.画像,
            ".wav" or ".mp3" or ".flac" or ".m4a" or ".aac" or ".ogg" => FileType.音声,
            ".mp4" or ".mov" or ".mkv" or ".avi" or ".webm" or ".wmv" => FileType.動画,
            _ => throw new ArgumentException("Unsupported media extension.")
        };
        var previous = new HashSet<IItem>(timeline.Items, ReferenceEqualityComparer.Instance);
        await (Task)ImportMethod.Invoke(Model, [frame, layer, file, type])!;
        var item = timeline.Items.FirstOrDefault(i => !previous.Contains(i) && string.Equals(GetFilePath(i), file,
            StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("YMM4 did not add the requested media.");

        bool modified = false;
        try
        {
            if (request.Length is int targetLength && targetLength != item.Length)
            {
                timeline.SelectItems([item]);
                timeline.ChangeSelectedAndGroupedItemsLength(targetLength - item.Length, head: false, NeighborAffectMode.None);
                modified = true;
            }
            if (request.Properties is { Count: > 0 })
            {
                ApplyItemProperties(item, request.Properties);
                modified = true;
            }
        }
        catch
        {
            timeline.DeleteItems([item]);
            History.Record();
            throw;
        }
        if (modified)
            History.Record();

        return request.Properties is { Count: > 0 } ? DescribeDetailed(item) : Describe(item);
    }

    private async Task<object> AddVoiceAsync(EditRequest request)
    {
        int frame = NonnegativeFrame(request.Frame);
        int layer = ValidLayer(request.Layer);
        string serif = RequireText(request.Text);
        string? customHatsuon = !string.IsNullOrWhiteSpace(request.Hatsuon) ? RequireText(request.Hatsuon) : null;
        var character = FindCharacter(request.CharacterName);

        var previous = new HashSet<IItem>(timeline.Items, ReferenceEqualityComparer.Instance);
        var task = (Task<int>)AddVoiceMethod.Invoke(Model, [frame, layer, character, serif, Array.Empty<TextDecoration>()])!;
        await task;

        var item = timeline.Items.OfType<VoiceItem>().FirstOrDefault(i => !previous.Contains(i))
            ?? throw new InvalidOperationException("YMM4 did not add the requested voice item.");

        bool modified = false;
        try
        {
            if (customHatsuon is not null)
            {
                item.Hatsuon = customHatsuon;
                item.ClearVoiceCache();
                item.Pronounce = null!;
                await item.CreateVoiceFileAsync();
                SyncVoiceLength(item);
                modified = true;
            }
            if (request.Properties is { Count: > 0 })
            {
                ApplyItemProperties(item, request.Properties);
                modified = true;
            }
        }
        catch
        {
            timeline.DeleteItems([item]);
            History.Record();
            throw;
        }
        if (modified)
            History.Record();

        return DescribeDetailed(item);
    }

    private object AddNativeItem(EditRequest request)
    {
        int frame = NonnegativeFrame(request.Frame);
        int layer = ValidLayer(request.Layer);
        if (request.Length is int length && (length <= 0 || length > int.MaxValue - frame))
            throw new ArgumentException("Supply a positive length within the timeline range.");

        string kind = (request.Kind ?? string.Empty).Trim().ToLowerInvariant();
        if (kind is not ("shape" or "effect" or "group" or "transition" or "scene" or "framebuffer" or "tachie" or "face"))
            throw new ArgumentException("Kind must be one of: shape, effect, group, transition, scene, framebuffer, tachie, face.");

        // Validate optional type/scene/character references BEFORE adding an item so failures leave no orphan item.
        if (!string.IsNullOrWhiteSpace(request.ShapeType))
        {
            if (kind is not ("shape" or "effect"))
                throw new ArgumentException($"ShapeType is only valid for Kind 'shape' or 'effect', not '{kind}'.");
            _ = FindShapePlugin(request.ShapeType);
        }
        if (!string.IsNullOrWhiteSpace(request.TransitionType))
        {
            if (kind != "transition")
                throw new ArgumentException($"TransitionType is only valid for Kind 'transition', not '{kind}'.");
            _ = FindTransitionPlugin(request.TransitionType);
        }
        Guid? resolvedSceneId = null;
        if (!string.IsNullOrWhiteSpace(request.SceneName))
        {
            if (kind != "scene")
                throw new ArgumentException("SceneName is only valid for Kind 'scene'.");
            resolvedSceneId = ResolveSceneId(request.SceneName);
        }
        Character? tachieChar = kind is "tachie" or "face" ? FindCharacter(request.CharacterName) : null;

        var previous = new HashSet<IItem>(timeline.Items, ReferenceEqualityComparer.Instance);

        switch (kind)
        {
            case "shape":
                AddShapeMethod.Invoke(Model, [frame, layer]);
                break;
            case "effect":
                AddEffectMethod.Invoke(Model, [frame, layer]);
                break;
            case "group":
                AddGroupMethod.Invoke(Model, [frame, layer]);
                break;
            case "transition":
                AddTransitionMethod.Invoke(Model, [frame, layer]);
                break;
            case "scene":
                AddSceneMethod.Invoke(Model, [frame, layer]);
                break;
            case "framebuffer":
                AddFrameBufferMethod.Invoke(Model, [frame, layer]);
                break;
            case "tachie":
                AddTachieMethod.Invoke(Model, [frame, layer, tachieChar!]);
                break;
            case "face":
                AddFaceMethod.Invoke(Model, [frame, layer, tachieChar!]);
                break;
        }

        var item = timeline.Items.FirstOrDefault(i => !previous.Contains(i))
            ?? throw new InvalidOperationException($"YMM4 did not add the requested {kind} item.");

        bool modified = false;
        try
        {
            if (request.Length is int targetLength && targetLength != item.Length)
            {
                item.Length = targetLength;
                modified = true;
            }

            if (!string.IsNullOrWhiteSpace(request.ShapeType))
            {
                SetShapeType(item, request.ShapeType);
                modified = true;
            }
            if (!string.IsNullOrWhiteSpace(request.TransitionType))
            {
                SetTransitionType(item, request.TransitionType);
                modified = true;
            }
            if (resolvedSceneId is Guid sceneId && item is SceneItem sceneItem)
            {
                sceneItem.SceneId = sceneId;
                modified = true;
            }

            if (request.Properties is { Count: > 0 })
            {
                ApplyItemProperties(item, request.Properties);
                modified = true;
            }
        }
        catch
        {
            timeline.DeleteItems([item]);
            History.Record();
            throw;
        }

        if (modified)
            History.Record();
        return DescribeDetailed(item);
    }

    private object AddEffect(EditRequest request)
    {
        var item = FindItem(request.ItemId);
        if (item.IsLocked)
            throw new InvalidOperationException("The item is locked.");
        if (string.IsNullOrWhiteSpace(request.EffectName))
            throw new ArgumentException("EffectName is required.");

        string target = (request.EffectTarget ?? string.Empty).Trim().ToLowerInvariant();
        if (target == "audio")
        {
            var audioEffect = TryCreateAudioEffect(request.EffectName)
                ?? throw new ArgumentException($"Audio effect '{request.EffectName}' was not found. Call plugins -Kind audio-effects.");
            if (request.Properties is { Count: > 0 })
                ApplyEffectProperties(audioEffect, request.Properties);
            AttachAudioEffect(item, audioEffect);
        }
        else if (target is "video" or "jimaku" or "before" or "after" or "face")
        {
            var videoEffect = TryCreateVideoEffect(request.EffectName)
                ?? throw new ArgumentException($"Video effect '{request.EffectName}' was not found. Call plugins -Kind video-effects.");
            if (request.Properties is { Count: > 0 })
                ApplyEffectProperties(videoEffect, request.Properties);
            AttachVideoEffect(item, target, videoEffect);
        }
        else if (target == "")
        {
            var videoEffect = TryCreateVideoEffect(request.EffectName);
            if (videoEffect is not null && CanAcceptVideoEffect(item))
            {
                if (request.Properties is { Count: > 0 })
                    ApplyEffectProperties(videoEffect, request.Properties);
                AttachVideoEffect(item, DefaultVideoEffectTarget(item), videoEffect);
            }
            else
            {
                var audioEffect = TryCreateAudioEffect(request.EffectName);
                if (audioEffect is not null && CanAcceptAudioEffect(item))
                {
                    if (request.Properties is { Count: > 0 })
                        ApplyEffectProperties(audioEffect, request.Properties);
                    AttachAudioEffect(item, audioEffect);
                }
                else
                {
                    throw new ArgumentException($"Effect '{request.EffectName}' was not found or is incompatible with {item.GetType().Name}.");
                }
            }
        }
        else
        {
            throw new ArgumentException("EffectTarget must be one of: video, audio, jimaku, before, after, face.");
        }

        History.Record();
        return DescribeDetailed(item);
    }

    private object SetEffect(EditRequest request)
    {
        var item = FindItem(request.ItemId);
        if (item.IsLocked)
            throw new InvalidOperationException("The item is locked.");
        if (request.EffectIndex is not int index || index < 0)
            throw new ArgumentException("EffectIndex must be a nonnegative integer.");
        if (request.Properties is null || request.Properties.Count == 0)
            throw new ArgumentException("Properties must contain at least one key-value pair.");

        string target = ResolveExistingEffectTarget(item, request.EffectTarget);
        if (target == "audio")
        {
            var list = GetAudioEffects(item);
            if (index >= list.Count)
                throw new ArgumentOutOfRangeException(nameof(request.EffectIndex), $"EffectIndex {index} is out of range (count={list.Count}).");
            ApplyEffectProperties(list[index], request.Properties);
        }
        else
        {
            var list = GetVideoEffects(item, target);
            if (index >= list.Count)
                throw new ArgumentOutOfRangeException(nameof(request.EffectIndex), $"EffectIndex {index} is out of range (count={list.Count}).");
            ApplyEffectProperties(list[index], request.Properties);
        }

        History.Record();
        return DescribeDetailed(item);
    }

    private object RemoveEffect(EditRequest request)
    {
        var item = FindItem(request.ItemId);
        if (item.IsLocked)
            throw new InvalidOperationException("The item is locked.");
        if (request.EffectIndex is not int index || index < 0)
            throw new ArgumentException("EffectIndex must be a nonnegative integer.");

        string target = ResolveExistingEffectTarget(item, request.EffectTarget);
        if (target == "audio")
        {
            var list = GetAudioEffects(item);
            if (index >= list.Count)
                throw new ArgumentOutOfRangeException(nameof(request.EffectIndex), $"EffectIndex {index} is out of range (count={list.Count}).");
            SetAudioEffects(item, list.RemoveAt(index));
        }
        else
        {
            var list = GetVideoEffects(item, target);
            if (index >= list.Count)
                throw new ArgumentOutOfRangeException(nameof(request.EffectIndex), $"EffectIndex {index} is out of range (count={list.Count}).");
            SetVideoEffects(item, target, list.RemoveAt(index));
        }

        History.Record();
        return DescribeDetailed(item);
    }

    private static void ApplyEffectProperties(object effect, Dictionary<string, JsonElement> properties)
    {
        foreach (var (rawKey, value) in properties)
        {
            if (!TryApplyObjectProperty(effect, rawKey, value))
                throw new ArgumentException($"Property '{rawKey}' is not supported on effect '{effect.GetType().Name}'.");
        }
    }

    private static bool CanAcceptVideoEffect(IItem item) =>
        item is VisualItem or VoiceItem or TransitionItem or TachieFaceItem;

    private static bool CanAcceptAudioEffect(IItem item) =>
        item is AudioItem or VoiceItem or GroupItem or SceneItem;

    private static string DefaultVideoEffectTarget(IItem item) => item switch
    {
        VoiceItem => "jimaku",
        TachieFaceItem => "face",
        _ => "video"
    };

    private static string ResolveExistingEffectTarget(IItem item, string? rawTarget)
    {
        string target = (rawTarget ?? string.Empty).Trim().ToLowerInvariant();
        if (target != "") return target;
        if (item is AudioItem) return "audio";
        return DefaultVideoEffectTarget(item);
    }

    private static ImmutableList<IVideoEffect> GetVideoEffects(IItem item, string target) => (item, target) switch
    {
        (EffectItem ei, "video") => ei.VideoEffects,
        (VisualItem vi, "video") => vi.VideoEffects,
        (VoiceItem voi, "jimaku" or "video") => voi.JimakuVideoEffects,
        (TransitionItem tr, "video") => tr.VideoEffects,
        (TransitionItem tr, "before") => tr.BeforeVideoEffects,
        (TransitionItem tr, "after") => tr.AfterVideoEffects,
        (TachieFaceItem tf, "face" or "video") => tf.TachieFaceEffects,
        _ => throw new ArgumentException($"Item {item.GetType().Name} does not support video effect target '{target}'.")
    };

    private static void SetVideoEffects(IItem item, string target, ImmutableList<IVideoEffect> list)
    {
        switch (item, target)
        {
            case (EffectItem ei, "video"): ei.VideoEffects = list; break;
            case (VisualItem vi, "video"): vi.VideoEffects = list; break;
            case (VoiceItem voi, "jimaku" or "video"): voi.JimakuVideoEffects = list; break;
            case (TransitionItem tr, "video"): tr.VideoEffects = list; break;
            case (TransitionItem tr, "before"): tr.BeforeVideoEffects = list; break;
            case (TransitionItem tr, "after"): tr.AfterVideoEffects = list; break;
            case (TachieFaceItem tf, "face" or "video"): tf.TachieFaceEffects = list; break;
            default: throw new ArgumentException($"Item {item.GetType().Name} does not support video effect target '{target}'.");
        }
    }

    private static void AttachVideoEffect(IItem item, string target, IVideoEffect effect) =>
        SetVideoEffects(item, target, GetVideoEffects(item, target).Add(effect));

    private static ImmutableList<IAudioEffect> GetAudioEffects(IItem item) => item switch
    {
        AudioItem ai => ai.AudioEffects,
        VoiceItem vi => vi.AudioEffects,
        GroupItem gi => gi.AudioEffects,
        SceneItem si => si.AudioEffects,
        _ => throw new ArgumentException($"Item {item.GetType().Name} does not support audio effects.")
    };

    private static void SetAudioEffects(IItem item, ImmutableList<IAudioEffect> list)
    {
        switch (item)
        {
            case AudioItem ai: ai.AudioEffects = list; break;
            case VoiceItem vi: vi.AudioEffects = list; break;
            case GroupItem gi: gi.AudioEffects = list; break;
            case SceneItem si: si.AudioEffects = list; break;
            default: throw new ArgumentException($"Item {item.GetType().Name} does not support audio effects.");
        }
    }

    private static void AttachAudioEffect(IItem item, IAudioEffect effect) =>
        SetAudioEffects(item, GetAudioEffects(item).Add(effect));

    private static void SetShapeType(IItem item, string shapeName)
    {
        var plugin = FindShapePlugin(shapeName);
        if (item is ShapeItem si)
        {
            si.ShapeType2 = plugin.GetType();
            si.ShapeParameter = plugin.CreateShapeParameter(null);
        }
        else if (item is EffectItem ei)
        {
            ei.ShapeType2 = plugin.GetType();
            ei.ShapeParameter = plugin.CreateShapeParameter(null);
        }
        else
        {
            throw new ArgumentException($"ShapeType is only valid on ShapeItem or EffectItem, not {item.GetType().Name}.");
        }
    }

    private static void SetTransitionType(IItem item, string transitionName)
    {
        if (item is not TransitionItem ti)
            throw new ArgumentException($"TransitionType is only valid on TransitionItem, not {item.GetType().Name}.");
        var plugin = FindTransitionPlugin(transitionName);
        ti.TransitionType = plugin.GetType();
        ti.TransitionParameter = plugin.CreateTransitionParameter();
    }

    private Guid ResolveSceneId(string sceneNameOrId)
    {
        Guid resolved;
        if (Guid.TryParse(sceneNameOrId, out var id) && ProjectScenes.Timelines.Any(s => s.ID == id))
            resolved = id;
        else if (ProjectScenes.Timelines.FirstOrDefault(s => string.Equals(s.Name, sceneNameOrId, StringComparison.OrdinalIgnoreCase)) is { } match)
            resolved = match.ID;
        else
            throw new ArgumentException($"Scene '{sceneNameOrId}' was not found. Call scenes to list available scenes.");

        if (resolved == timeline.ID || WouldCreateSceneCycle(resolved))
            throw new ArgumentException("Cannot reference the active scene or create a circular scene reference.");
        return resolved;
    }

    private bool WouldCreateSceneCycle(Guid targetSceneId)
    {
        var byId = ProjectScenes.Timelines.ToDictionary(s => s.ID);
        var visited = new HashSet<Guid>();
        var stack = new Stack<Guid>();
        stack.Push(targetSceneId);
        while (stack.Count > 0)
        {
            var current = stack.Pop();
            if (current == timeline.ID) return true;
            if (!visited.Add(current) || !byId.TryGetValue(current, out var scene)) continue;
            foreach (var child in scene.Items.OfType<SceneItem>())
            {
                if (child.SceneId == timeline.ID) return true;
                stack.Push(child.SceneId);
            }
        }
        return false;
    }

    private async Task<object> SetVoiceAsync(EditRequest request)
    {
        var item = FindItem(request.ItemId);
        if (item.IsLocked)
            throw new InvalidOperationException("The item is locked.");
        if (item is not VoiceItem voiceItem)
            throw new ArgumentException("The requested item is not a voice item.");

        bool hasText = !string.IsNullOrWhiteSpace(request.Text);
        bool hasHatsuon = !string.IsNullOrWhiteSpace(request.Hatsuon);
        if (!hasText && !hasHatsuon)
            throw new ArgumentException("Specify at least one of Text or Hatsuon.");

        if (hasText)
            voiceItem.Serif = RequireText(request.Text);

        if (hasHatsuon)
            voiceItem.Hatsuon = RequireText(request.Hatsuon);
        else if (hasText)
            await voiceItem.SerifToHatsuonAsync();

        voiceItem.ClearVoiceCache();
        voiceItem.Pronounce = null!;
        await voiceItem.CreateVoiceFileAsync();
        SyncVoiceLength(voiceItem);
        History.Record();
        return DescribeDetailed(voiceItem);
    }

    private void SyncVoiceLength(VoiceItem voiceItem)
    {
        if (voiceItem.VoiceLength <= TimeSpan.Zero || timeline.VideoInfo.FPS <= 0)
            return;
        double rate = voiceItem.PlaybackRate2.GetFirstValue();
        if (rate <= 0) rate = 100.0;
        double seconds = voiceItem.VoiceLength.TotalSeconds * (100.0 / rate) + Math.Max(0, voiceItem.AdditionalTime);
        int expectedFrames = Math.Max(1, (int)Math.Ceiling(seconds * timeline.VideoInfo.FPS));
        if (voiceItem.Length != expectedFrames)
            voiceItem.Length = expectedFrames;
    }

    private object SetItem(EditRequest request)
    {
        var item = FindItem(request.ItemId);
        if (item.IsLocked)
            throw new InvalidOperationException("The item is locked.");
        if (request.Properties is null || request.Properties.Count == 0)
            throw new ArgumentException("Properties must contain at least one key-value pair.");

        ApplyItemProperties(item, request.Properties);
        History.Record();
        return DescribeDetailed(item);
    }

    private static object CloneCharacter(EditRequest request)
    {
        var source = FindCharacter(request.CharacterName);
        var clone = source.GetClone();

        string desiredName = string.IsNullOrWhiteSpace(request.NewName)
            ? $"{source.Name} (AI)"
            : request.NewName.Trim();
        if (desiredName.Length > 256)
            throw new ArgumentException("NewName must be 256 characters or fewer.");

        if (CharacterList.Any(c => string.Equals(c.Name, desiredName, StringComparison.Ordinal)))
            desiredName = GetUniqueCharacterName(desiredName, clone);

        clone.Name = desiredName;
        CharacterList.Add(clone);
        SaveCharacterSettings();
        AiClonedCharacters.AddOrUpdate(clone, new object());
        return DescribeCharacter(clone);
    }

    private static object UpdateCharacter(EditRequest request)
    {
        var character = FindCharacter(request.CharacterName);
        if (!AiClonedCharacters.TryGetValue(character, out _))
            throw new UnauthorizedAccessException("Existing characters cannot be modified. Clone a character with clone-character first and edit the clone.");
        if (request.Properties is null || request.Properties.Count == 0)
            throw new ArgumentException("Properties must contain at least one key-value pair.");

        ApplyCharacterProperties(character, request.Properties);
        SaveCharacterSettings();
        return DescribeCharacter(character);
    }

    private object EditItem(EditRequest request)
    {
        var item = FindItem(request.ItemId);
        if (item.IsLocked)
            throw new InvalidOperationException("The item is locked.");

        object result;
        switch (request.Command)
        {
            case "set-text":
                if (item is not TextItem textItem)
                    throw new ArgumentException("The requested item is not a text item.");
                textItem.Text = RequireText(request.Text);
                result = Describe(item);
                break;
            case "move":
                int destination = NonnegativeFrame(request.Frame);
                int layer = ValidLayer(request.Layer);
                if (destination > int.MaxValue - item.Length)
                    throw new ArgumentException("The item would extend outside the timeline range.");

                timeline.SelectItems([item]);
                timeline.MoveSelectedAndGroupedItems(destination - item.Frame, layer - item.Layer, 0);
                result = Describe(item);
                view.ContainFrameInViewport(item.Frame);
                break;
            case "trim":
                int end = checked(item.Frame + item.Length);
                int delta;
                bool trimHead = request.Frame.HasValue;
                if (trimHead)
                {
                    int start = NonnegativeFrame(request.Frame);
                    if (start >= end || request.Length.HasValue)
                        throw new ArgumentException("Use a start frame before the item end, or specify a length.");
                    delta = start - item.Frame;
                }
                else
                {
                    if (request.Length is not int length || length <= 0 || length > int.MaxValue - item.Frame)
                        throw new ArgumentException("Supply a positive length within the timeline range.");
                    delta = length - item.Length;
                }

                timeline.SelectItems([item]);
                timeline.ChangeSelectedAndGroupedItemsLength(delta, trimHead, NeighborAffectMode.None);
                result = Describe(item);
                break;
            case "split":
                int split = NonnegativeFrame(request.Frame);
                if (split <= item.Frame || split >= (long)item.Frame + item.Length)
                    throw new ArgumentException("Split frame must be strictly inside the item.");
                var parts = timeline.SplitItems([item], split, ItemSplitSelectionMode.Both).Select(Describe).ToArray();
                if (parts.Length == 0)
                    throw new InvalidOperationException("YMM4 did not split the item.");
                result = parts;
                break;
            case "delete":
                timeline.DeleteItems([item]);
                result = new { deletedItemId = request.ItemId };
                break;
            default:
                throw new ArgumentException("Unknown item edit.");
        }

        History.Record();
        return result;
    }

    private object SaveAs(string? path)
    {
        string file = LocalFilePath(path);
        if (!string.Equals(Path.GetExtension(file), ".ymmp", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The project path must end in .ymmp.");

        using (File.Open(file, FileMode.CreateNew, FileAccess.Write)) { }

        try
        {
            SaveProjectMethod.Invoke(Model, [file]);
            var saved = new FileInfo(file);
            if (saved.Length == 0)
                throw new IOException("YMM4 did not write the project.");
            return new { filePath = saved.FullName, bytes = saved.Length };
        }
        catch
        {
            var reserved = new FileInfo(file);
            if (reserved.Exists && reserved.Length == 0)
                reserved.Delete();
            throw;
        }
    }

    private void ApplyItemProperties(IItem item, Dictionary<string, JsonElement> properties)
    {
        // Apply type-switching properties first so parameter properties apply to the new parameter instance.
        foreach (var (rawKey, value) in properties)
        {
            string key = rawKey.Trim().ToLowerInvariant();
            if (key == "shapetype") SetShapeType(item, ReadString(rawKey, value));
            else if (key == "transitiontype") SetTransitionType(item, ReadString(rawKey, value));
        }

        bool syncVoiceLength = false;
        foreach (var (rawKey, value) in properties)
        {
            string key = rawKey.Trim().ToLowerInvariant();
            if (key is "shapetype" or "transitiontype") continue;
            if (item is VoiceItem && key is "playbackrate" or "additionaltime")
                syncVoiceLength = true;
            if (TryApplyCommonProperty(item, key, value)) continue;
            if (item is VisualItem visual && TryApplyVisualProperty(visual, key, value)) continue;
            if (item is TextItem text && TryApplyTextProperty(text, key, value)) continue;
            if (item is VoiceItem voice && TryApplyVoiceProperty(voice, key, value)) continue;
            if (item is AudioItem audio && TryApplyAudioProperty(audio, key, value)) continue;
            if (item is VideoItem video && TryApplyVideoAudioProperty(video, key, value)) continue;
            if (item is ShapeItem shape && shape.ShapeParameter is not null && TryApplyObjectProperty(shape.ShapeParameter, rawKey, value)) continue;
            if (item is EffectItem effectItem && TryApplyEffectItemProperty(effectItem, rawKey, key, value)) continue;
            if (item is GroupItem group && TryApplyGroupProperty(group, key, value)) continue;
            if (item is TransitionItem transition && TryApplyTransitionProperty(transition, rawKey, key, value)) continue;
            if (item is SceneItem sceneItem && TryApplySceneProperty(sceneItem, key, value)) continue;
            if (item is FrameBufferItem fb && TryApplyFrameBufferProperty(fb, key, value)) continue;
            if (item is TachieItem tachie && tachie.TachieItemParameter is not null && TryApplyObjectProperty(tachie.TachieItemParameter, rawKey, value)) continue;
            if (item is TachieFaceItem face && face.TachieFaceParameter is not null && TryApplyObjectProperty(face.TachieFaceParameter, rawKey, value)) continue;
            throw new ArgumentException($"Property '{rawKey}' is not supported on {item.GetType().Name}.");
        }
        if (syncVoiceLength && item is VoiceItem voiceToSync)
            SyncVoiceLength(voiceToSync);
    }

    private static bool TryApplyEffectItemProperty(EffectItem item, string rawKey, string key, JsonElement value)
    {
        switch (key)
        {
            case "blur": SetAnimation(item.Blur, key, value); return true;
            case "invertmask": item.InvertMask = ReadBool(key, value); return true;
            default:
                return item.ShapeParameter is not null && TryApplyObjectProperty(item.ShapeParameter, rawKey, value);
        }
    }

    private static bool TryApplyGroupProperty(GroupItem item, string key, JsonElement value)
    {
        switch (key)
        {
            case "grouprange":
                int range = ReadInt(key, value);
                if (range < 0) throw new ArgumentException("groupRange must be nonnegative.");
                item.GroupRange = range;
                return true;
            case "isgrouponly": item.IsGroupOnly = ReadBool(key, value); return true;
            case "iscomposite": item.IsComposite = ReadBool(key, value); return true;
            case "isaudiocomposite": item.IsAudioComposite = ReadBool(key, value); return true;
            default: return false;
        }
    }

    private static bool TryApplyTransitionProperty(TransitionItem item, string rawKey, string key, JsonElement value)
    {
        switch (key)
        {
            case "x": SetAnimation(item.X, key, value); return true;
            case "y": SetAnimation(item.Y, key, value); return true;
            case "z": SetAnimation(item.Z, key, value); return true;
            case "opacity": SetAnimation(item.Opacity, key, value); return true;
            case "zoom": SetAnimation(item.Zoom, key, value); return true;
            case "rotation": SetAnimation(item.Rotation, key, value); return true;
            case "isclippingwithobjectabove": item.IsClippingWithObjectAbove = ReadBool(key, value); return true;
            default:
                return item.TransitionParameter is not null && TryApplyObjectProperty(item.TransitionParameter, rawKey, value);
        }
    }

    private bool TryApplySceneProperty(SceneItem item, string key, JsonElement value)
    {
        switch (key)
        {
            case "scenename":
            case "sceneid":
                item.SceneId = ResolveSceneId(ReadString(key, value));
                return true;
            case "volume": SetAnimation(item.Volume, key, value); return true;
            case "pan": SetAnimation(item.Pan, key, value); return true;
            case "islooped": item.IsLooped = ReadBool(key, value); return true;
            case "echoisenabled": item.EchoIsEnabled = ReadBool(key, value); return true;
            case "echointerval": item.EchoInterval = ReadNonnegativeDouble(key, value); return true;
            case "echoattenuation": item.EchoAttenuation = ReadNonnegativeDouble(key, value); return true;
            default: return false;
        }
    }

    private static bool TryApplyFrameBufferProperty(FrameBufferItem item, string key, JsonElement value)
    {
        switch (key)
        {
            case "clearbackground": item.ClearBackground = ReadBool(key, value); return true;
            case "isalphaenabled": item.IsAlphaEnabled = ReadBool(key, value); return true;
            case "isframeoutimagerenderingenabled": item.IsFrameOutImageRenderingEnabled = ReadBool(key, value); return true;
            default: return false;
        }
    }

    private static bool TryApplyCommonProperty(IItem item, string key, JsonElement value)
    {
        switch (key)
        {
            case "ishidden":
                item.IsHidden = ReadBool(key, value);
                return true;
            case "remark":
                item.Remark = ReadString(key, value, allowEmpty: true);
                return true;
            case "playbackrate":
                double rate = ReadDouble(key, value);
                if (rate <= 0) throw new ArgumentException("playbackRate must be positive.");
                if (item is VisualItem vi) vi.PlaybackRate2.SetFirstValue(rate);
                else if (item is AudioItem ai) ai.PlaybackRate2.SetFirstValue(rate);
                else if (item is VoiceItem voi) voi.PlaybackRate2.SetFirstValue(rate);
                else return false;
                return true;
            default:
                return false;
        }
    }

    private static bool TryApplyVisualProperty(VisualItem item, string key, JsonElement value)
    {
        switch (key)
        {
            case "x": SetAnimation(item.X, key, value); return true;
            case "y": SetAnimation(item.Y, key, value); return true;
            case "z": SetAnimation(item.Z, key, value); return true;
            case "opacity": SetAnimation(item.Opacity, key, value); return true;
            case "zoom": SetAnimation(item.Zoom, key, value); return true;
            case "rotation": SetAnimation(item.Rotation, key, value); return true;
            case "fadein": item.FadeIn = ReadNonnegativeDouble(key, value); return true;
            case "fadeout": item.FadeOut = ReadNonnegativeDouble(key, value); return true;
            case "blend": item.Blend = ReadEnum<Blend>(key, value); return true;
            case "isinverted": item.IsInverted = ReadBool(key, value); return true;
            case "isalwaysontop": item.IsAlwaysOnTop = ReadBool(key, value); return true;
            case "isclippingwithobjectabove": item.IsClippingWithObjectAbove = ReadBool(key, value); return true;
            default: return false;
        }
    }

    private static bool TryApplyTextProperty(TextItem item, string key, JsonElement value)
    {
        switch (key)
        {
            case "font": item.Font = ReadString(key, value); return true;
            case "fontsize": SetAnimation(item.FontSize, key, value); return true;
            case "lineheight": SetAnimation(item.LineHeight2, key, value); return true;
            case "letterspacing": SetAnimation(item.LetterSpacing2, key, value); return true;
            case "maxwidth": SetAnimation(item.MaxWidth, key, value); return true;
            case "wordwrap": item.WordWrap = ReadEnum<WordWrap>(key, value); return true;
            case "basepoint": item.BasePoint = ReadEnum<BasePoint>(key, value); return true;
            case "fontcolor": item.FontColor = ReadColor(key, value); return true;
            case "style": item.Style = ReadEnum<Style>(key, value); return true;
            case "stylecolor": item.StyleColor = ReadColor(key, value); return true;
            case "bold": item.Bold = ReadBool(key, value); return true;
            case "italic": item.Italic = ReadBool(key, value); return true;
            case "underline": item.Underline = ReadBool(key, value); return true;
            case "strikethrough": item.Strikethrough = ReadBool(key, value); return true;
            case "istrimendspace": item.IsTrimEndSpace = ReadBool(key, value); return true;
            case "isdevidedpercharacter": item.IsDevidedPerCharacter = ReadBool(key, value); return true;
            default: return false;
        }
    }

    private static bool TryApplyVoiceProperty(VoiceItem item, string key, JsonElement value)
    {
        switch (key)
        {
            case "volume": SetAnimation(item.Volume, key, value); return true;
            case "pan": SetAnimation(item.Pan, key, value); return true;
            case "additionaltime": item.AdditionalTime = ReadNonnegativeDouble(key, value); return true;
            case "voicefadein": item.VoiceFadeIn = ReadNonnegativeDouble(key, value); return true;
            case "voicefadeout": item.VoiceFadeOut = ReadNonnegativeDouble(key, value); return true;
            case "echoisenabled": item.EchoIsEnabled = ReadBool(key, value); return true;
            case "echointerval": item.EchoInterval = ReadNonnegativeDouble(key, value); return true;
            case "echoattenuation": item.EchoAttenuation = ReadNonnegativeDouble(key, value); return true;
            case "jimakuvisibility": item.JimakuVisibility = ReadEnum<JimakuVisibility>(key, value); return true;
            case "x":
            case "jimakux": SetAnimation(item.JimakuX, key, value); return true;
            case "y":
            case "jimakuy": SetAnimation(item.JimakuY, key, value); return true;
            case "z":
            case "jimakuz": SetAnimation(item.JimakuZ, key, value); return true;
            case "opacity":
            case "jimakuopacity": SetAnimation(item.JimakuOpacity, key, value); return true;
            case "zoom":
            case "jimakuzoom": SetAnimation(item.JimakuZoom, key, value); return true;
            case "rotation":
            case "jimakurotation": SetAnimation(item.JimakuRotation, key, value); return true;
            case "fadein":
            case "jimakufadein": item.JimakuFadeIn = ReadNonnegativeDouble(key, value); return true;
            case "fadeout":
            case "jimakufadeout": item.JimakuFadeOut = ReadNonnegativeDouble(key, value); return true;
            case "blend":
            case "jimakublend": item.JimakuBlend = ReadEnum<Blend>(key, value); return true;
            case "isinverted":
            case "jimakuisinverted": item.JimakuIsInverted = ReadBool(key, value); return true;
            case "isalwaysontop":
            case "jimakuisalwaysontop": item.JimakuIsAlwaysOnTop = ReadBool(key, value); return true;
            case "font": item.Font = ReadString(key, value); return true;
            case "fontsize": SetAnimation(item.FontSize, key, value); return true;
            case "lineheight": SetAnimation(item.LineHeight2, key, value); return true;
            case "letterspacing": SetAnimation(item.LetterSpacing2, key, value); return true;
            case "maxwidth": SetAnimation(item.MaxWidth, key, value); return true;
            case "wordwrap": item.WordWrap = ReadEnum<WordWrap>(key, value); return true;
            case "basepoint": item.BasePoint = ReadEnum<BasePoint>(key, value); return true;
            case "fontcolor": item.FontColor = ReadColor(key, value); return true;
            case "style": item.Style = ReadEnum<Style>(key, value); return true;
            case "stylecolor": item.StyleColor = ReadColor(key, value); return true;
            case "bold": item.Bold = ReadBool(key, value); return true;
            case "italic": item.Italic = ReadBool(key, value); return true;
            case "underline": item.Underline = ReadBool(key, value); return true;
            case "strikethrough": item.Strikethrough = ReadBool(key, value); return true;
            case "istrimendspace": item.IsTrimEndSpace = ReadBool(key, value); return true;
            case "isdevidedpercharacter": item.IsDevidedPerCharacter = ReadBool(key, value); return true;
            default: return false;
        }
    }

    private static bool TryApplyAudioProperty(AudioItem item, string key, JsonElement value)
    {
        switch (key)
        {
            case "volume": SetAnimation(item.Volume, key, value); return true;
            case "pan": SetAnimation(item.Pan, key, value); return true;
            case "fadein": item.FadeIn = ReadNonnegativeDouble(key, value); return true;
            case "fadeout": item.FadeOut = ReadNonnegativeDouble(key, value); return true;
            case "islooped": item.IsLooped = ReadBool(key, value); return true;
            case "echoisenabled": item.EchoIsEnabled = ReadBool(key, value); return true;
            case "echointerval": item.EchoInterval = ReadNonnegativeDouble(key, value); return true;
            case "echoattenuation": item.EchoAttenuation = ReadNonnegativeDouble(key, value); return true;
            default: return false;
        }
    }

    private static bool TryApplyVideoAudioProperty(VideoItem item, string key, JsonElement value)
    {
        switch (key)
        {
            case "volume": SetAnimation(item.Volume, key, value); return true;
            case "pan": SetAnimation(item.Pan, key, value); return true;
            case "islooped": item.IsLooped = ReadBool(key, value); return true;
            default: return false;
        }
    }

    private static void ApplyCharacterProperties(Character character, Dictionary<string, JsonElement> properties)
    {
        foreach (var (rawKey, value) in properties)
        {
            string key = rawKey.Trim().ToLowerInvariant();
            switch (key)
            {
                case "groupname": character.GroupName = ReadString(key, value, allowEmpty: true); break;
                case "color": character.Color = ReadColor(key, value); break;
                case "layer": character.Layer = ValidLayer(ReadInt(key, value)); break;
                case "remark": character.Remark = ReadString(key, value, allowEmpty: true); break;
                case "volume": SetAnimation(character.Volume, key, value); break;
                case "pan": SetAnimation(character.Pan, key, value); break;
                case "playbackrate":
                    double rate = ReadDouble(key, value);
                    if (rate <= 0) throw new ArgumentException("playbackRate must be positive.");
                    character.PlaybackRate = rate;
                    break;
                case "additionaltime": character.AdditionalTime = ReadNonnegativeDouble(key, value); break;
                case "voicefadein": character.VoiceFadeIn = ReadNonnegativeDouble(key, value); break;
                case "voicefadeout": character.VoiceFadeOut = ReadNonnegativeDouble(key, value); break;
                case "echoisenabled": character.EchoIsEnabled = ReadBool(key, value); break;
                case "echointerval": character.EchoInterval = ReadNonnegativeDouble(key, value); break;
                case "echoattenuation": character.EchoAttenuation = ReadNonnegativeDouble(key, value); break;
                case "isjimakuvisible": character.IsJimakuVisible = ReadBool(key, value); break;
                case "x": SetAnimation(character.X, key, value); break;
                case "y": SetAnimation(character.Y, key, value); break;
                case "z": SetAnimation(character.Z, key, value); break;
                case "opacity": SetAnimation(character.Opacity, key, value); break;
                case "zoom": SetAnimation(character.Zoom, key, value); break;
                case "rotation": SetAnimation(character.Rotation, key, value); break;
                case "jimakufadein": character.JimakuFadeIn = ReadNonnegativeDouble(key, value); break;
                case "jimakufadeout": character.JimakuFadeOut = ReadNonnegativeDouble(key, value); break;
                case "blend": character.Blend = ReadEnum<Blend>(key, value); break;
                case "isinverted": character.IsInverted = ReadBool(key, value); break;
                case "font": character.Font = ReadString(key, value); break;
                case "fontsize": SetAnimation(character.FontSize, key, value); break;
                case "lineheight": SetAnimation(character.LineHeight2, key, value); break;
                case "letterspacing": SetAnimation(character.LetterSpacing2, key, value); break;
                case "maxwidth": SetAnimation(character.MaxWidth, key, value); break;
                case "wordwrap": character.WordWrap = ReadEnum<WordWrap>(key, value); break;
                case "basepoint": character.BasePoint = ReadEnum<BasePoint>(key, value); break;
                case "fontcolor": character.FontColor = ReadColor(key, value); break;
                case "style": character.Style = ReadEnum<Style>(key, value); break;
                case "stylecolor": character.StyleColor = ReadColor(key, value); break;
                case "bold": character.Bold = ReadBool(key, value); break;
                case "italic": character.Italic = ReadBool(key, value); break;
                case "underline": character.Underline = ReadBool(key, value); break;
                case "strikethrough": character.Strikethrough = ReadBool(key, value); break;
                default:
                    throw new ArgumentException($"Property '{rawKey}' is not supported on Character.");
            }
        }
    }

    private IItem FindItem(Guid? itemId) =>
        timeline.Items.FirstOrDefault(item => Identify(item) == itemId)
        ?? throw new ArgumentException("The item ID is absent from the active timeline. Read timeline again.");

    private static Character FindCharacter(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("CharacterName is required.");
        return CharacterList.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.Ordinal))
            ?? throw new ArgumentException($"Character '{name}' was not found. Call characters to list available names.");
    }

    private static void SetAnimation(Animation animation, string key, JsonElement value) =>
        animation.SetFirstValue(ReadDouble(key, value));

    private static string LocalFilePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || path.StartsWith(@"\\"))
            throw new ArgumentException("Supply a full path on a local drive.");
        return Path.GetFullPath(path);
    }

    private static int ValidLayer(int? layer) =>
        layer is >= 0 and <= 1000 ? layer.Value
        : throw new ArgumentException("Layer must be between 0 and 1000.");

    private static int NonnegativeFrame(int? frame) =>
        frame is >= 0 ? frame.Value : throw new ArgumentException("Frame must be nonnegative.");

    private static string RequireText(string? text) =>
        !string.IsNullOrWhiteSpace(text) && text.Length <= 4096 ? text
        : throw new ArgumentException("Text must contain 1 to 4096 characters.");

    private static Guid Identify(IItem item) => ItemIds.GetValue(item, static _ => new ItemIdentity(Guid.NewGuid())).Id;

    private static object DescribeCharacter(Character c) => new
    {
        name = c.Name,
        groupName = c.GroupName,
        color = FormatColor(c.Color),
        layer = c.Layer,
        voiceApi = c.Voice?.API,
        voiceArg = c.Voice?.Arg,
        isAiClone = AiClonedCharacters.TryGetValue(c, out _),
        volume = c.Volume.GetFirstValue(),
        pan = c.Pan.GetFirstValue(),
        playbackRate = c.PlaybackRate,
        additionalTime = c.AdditionalTime,
        isJimakuVisible = c.IsJimakuVisible,
        x = c.X.GetFirstValue(),
        y = c.Y.GetFirstValue(),
        z = c.Z.GetFirstValue(),
        opacity = c.Opacity.GetFirstValue(),
        zoom = c.Zoom.GetFirstValue(),
        rotation = c.Rotation.GetFirstValue(),
        font = c.Font,
        fontSize = c.FontSize.GetFirstValue(),
        fontColor = FormatColor(c.FontColor),
        style = c.Style.ToString(),
        styleColor = FormatColor(c.StyleColor),
        basePoint = c.BasePoint.ToString(),
        bold = c.Bold,
        italic = c.Italic
    };

    internal static object Describe(IItem item) => new
    {
        itemId = Identify(item),
        kind = item.GetType().Name,
        item.Frame,
        item.Length,
        item.Layer,
        item.IsLocked,
        text = BridgePermissions.Current.ReadTimeline ? GetDisplayText(item) : null,
        characterName = item switch
        {
            VoiceItem voice => voice.CharacterName,
            TachieItem tachie => tachie.CharacterName,
            TachieFaceItem face => face.CharacterName,
            _ => null
        },
        filePath = BridgePermissions.Current.ReadTimeline ? GetFilePath(item) : null
    };

    private static object[] DescribeVideoEffects(ImmutableList<IVideoEffect> effects) =>
        effects.Select((e, i) => (object)new
        {
            index = i,
            name = e.Label,
            typeName = e.GetType().Name,
            isEnabled = e.IsEnabled,
            properties = ReadObjectProperties(e)
        }).ToArray();

    private static object[] DescribeAudioEffects(ImmutableList<IAudioEffect> effects) =>
        effects.Select((e, i) => (object)new
        {
            index = i,
            name = e.Label,
            typeName = e.GetType().Name,
            isEnabled = e.IsEnabled,
            properties = ReadObjectProperties(e)
        }).ToArray();

    private static object DescribeDetailed(IItem item)
    {
        bool canRead = BridgePermissions.Current.ReadTimeline;
        var props = new Dictionary<string, object?>
        {
            ["isHidden"] = item.IsHidden,
            ["playbackRate"] = item switch
            {
                VisualItem visualItem => visualItem.PlaybackRate2.GetFirstValue(),
                AudioItem audioItem => audioItem.PlaybackRate2.GetFirstValue(),
                VoiceItem voiceItem => voiceItem.PlaybackRate2.GetFirstValue(),
                _ => (double?)null
            }
        };
        if (canRead)
            props["remark"] = item.Remark;

        if (item is VisualItem v)
        {
            props["x"] = v.X.GetFirstValue();
            props["y"] = v.Y.GetFirstValue();
            props["z"] = v.Z.GetFirstValue();
            props["opacity"] = v.Opacity.GetFirstValue();
            props["zoom"] = v.Zoom.GetFirstValue();
            props["rotation"] = v.Rotation.GetFirstValue();
            props["fadeIn"] = v.FadeIn;
            props["fadeOut"] = v.FadeOut;
            props["blend"] = v.Blend.ToString();
            props["isInverted"] = v.IsInverted;
            props["isAlwaysOnTop"] = v.IsAlwaysOnTop;
            props["isClippingWithObjectAbove"] = v.IsClippingWithObjectAbove;
        }
        if (item is TextItem t)
        {
            props["font"] = t.Font;
            props["fontSize"] = t.FontSize.GetFirstValue();
            props["lineHeight"] = t.LineHeight2.GetFirstValue();
            props["letterSpacing"] = t.LetterSpacing2.GetFirstValue();
            props["maxWidth"] = t.MaxWidth.GetFirstValue();
            props["wordWrap"] = t.WordWrap.ToString();
            props["basePoint"] = t.BasePoint.ToString();
            props["fontColor"] = FormatColor(t.FontColor);
            props["style"] = t.Style.ToString();
            props["styleColor"] = FormatColor(t.StyleColor);
            props["bold"] = t.Bold;
            props["italic"] = t.Italic;
            props["underline"] = t.Underline;
            props["strikethrough"] = t.Strikethrough;
        }
        if (item is VoiceItem voice)
        {
            if (canRead)
            {
                props["serif"] = voice.Serif;
                props["hatsuon"] = voice.Hatsuon;
            }
            props["voiceLengthSeconds"] = voice.VoiceLength.TotalSeconds;
            props["volume"] = voice.Volume.GetFirstValue();
            props["pan"] = voice.Pan.GetFirstValue();
            props["additionalTime"] = voice.AdditionalTime;
            props["voiceFadeIn"] = voice.VoiceFadeIn;
            props["voiceFadeOut"] = voice.VoiceFadeOut;
            props["echoIsEnabled"] = voice.EchoIsEnabled;
            props["jimakuVisibility"] = voice.JimakuVisibility.ToString();
            props["x"] = voice.JimakuX.GetFirstValue();
            props["y"] = voice.JimakuY.GetFirstValue();
            props["z"] = voice.JimakuZ.GetFirstValue();
            props["opacity"] = voice.JimakuOpacity.GetFirstValue();
            props["zoom"] = voice.JimakuZoom.GetFirstValue();
            props["rotation"] = voice.JimakuRotation.GetFirstValue();
            props["fadeIn"] = voice.JimakuFadeIn;
            props["fadeOut"] = voice.JimakuFadeOut;
            props["blend"] = voice.JimakuBlend.ToString();
            props["font"] = voice.Font;
            props["fontSize"] = voice.FontSize.GetFirstValue();
            props["fontColor"] = FormatColor(voice.FontColor);
            props["style"] = voice.Style.ToString();
            props["styleColor"] = FormatColor(voice.StyleColor);
            props["basePoint"] = voice.BasePoint.ToString();
            props["bold"] = voice.Bold;
            props["italic"] = voice.Italic;
        }
        if (item is ShapeItem si)
        {
            props["shapeType"] = si.ShapeType2?.Name;
            if (si.ShapeParameter is not null)
                props["shapeParameters"] = ReadObjectProperties(si.ShapeParameter);
        }
        if (item is EffectItem ei)
        {
            props["shapeType"] = ei.ShapeType2?.Name;
            props["blur"] = ei.Blur.GetFirstValue();
            props["invertMask"] = ei.InvertMask;
            if (ei.ShapeParameter is not null)
                props["shapeParameters"] = ReadObjectProperties(ei.ShapeParameter);
        }
        if (item is GroupItem gi)
        {
            props["groupRange"] = gi.GroupRange;
            props["isGroupOnly"] = gi.IsGroupOnly;
            props["isComposite"] = gi.IsComposite;
            props["isAudioComposite"] = gi.IsAudioComposite;
        }
        if (item is TransitionItem tr)
        {
            props["transitionType"] = tr.TransitionType?.Name;
            props["x"] = tr.X.GetFirstValue();
            props["y"] = tr.Y.GetFirstValue();
            props["z"] = tr.Z.GetFirstValue();
            props["opacity"] = tr.Opacity.GetFirstValue();
            props["zoom"] = tr.Zoom.GetFirstValue();
            props["rotation"] = tr.Rotation.GetFirstValue();
            if (tr.TransitionParameter is not null)
                props["transitionParameters"] = ReadObjectProperties(tr.TransitionParameter);
        }
        if (item is SceneItem sc)
        {
            props["sceneId"] = sc.SceneId;
            props["volume"] = sc.Volume.GetFirstValue();
            props["pan"] = sc.Pan.GetFirstValue();
            props["isLooped"] = sc.IsLooped;
        }
        if (item is FrameBufferItem fb)
        {
            props["clearBackground"] = fb.ClearBackground;
            props["isAlphaEnabled"] = fb.IsAlphaEnabled;
            props["isFrameOutImageRenderingEnabled"] = fb.IsFrameOutImageRenderingEnabled;
        }
        if (item is AudioItem a)
        {
            props["volume"] = a.Volume.GetFirstValue();
            props["pan"] = a.Pan.GetFirstValue();
            props["fadeIn"] = a.FadeIn;
            props["fadeOut"] = a.FadeOut;
            props["isLooped"] = a.IsLooped;
            props["echoIsEnabled"] = a.EchoIsEnabled;
        }
        if (item is VideoItem vid)
        {
            props["volume"] = vid.Volume.GetFirstValue();
            props["pan"] = vid.Pan.GetFirstValue();
            props["isLooped"] = vid.IsLooped;
        }

        object? videoEffects = item switch
        {
            EffectItem eItem => DescribeVideoEffects(eItem.VideoEffects),
            VisualItem vItem => DescribeVideoEffects(vItem.VideoEffects),
            VoiceItem voItem => DescribeVideoEffects(voItem.JimakuVideoEffects),
            TransitionItem tItem => DescribeVideoEffects(tItem.VideoEffects),
            TachieFaceItem tfItem => DescribeVideoEffects(tfItem.TachieFaceEffects),
            _ => null
        };
        object? audioEffects = item switch
        {
            AudioItem aItem => DescribeAudioEffects(aItem.AudioEffects),
            VoiceItem voItem => DescribeAudioEffects(voItem.AudioEffects),
            GroupItem gItem => DescribeAudioEffects(gItem.AudioEffects),
            SceneItem sItem => DescribeAudioEffects(sItem.AudioEffects),
            _ => null
        };

        return new
        {
            itemId = Identify(item),
            kind = item.GetType().Name,
            item.Frame,
            item.Length,
            item.Layer,
            item.IsLocked,
            text = canRead ? GetDisplayText(item) : null,
            characterName = item switch
            {
                VoiceItem vi => vi.CharacterName,
                TachieItem ti => ti.CharacterName,
                TachieFaceItem fi => fi.CharacterName,
                _ => null
            },
            filePath = canRead ? GetFilePath(item) : null,
            properties = props,
            videoEffects,
            audioEffects
        };
    }

    private static string? GetDisplayText(IItem item) => item switch
    {
        TextItem text => text.Text,
        VoiceItem voice => voice.Serif,
        _ => null
    };

    private static string? GetFilePath(IItem item) => item switch
    {
        AudioItem audio => audio.FilePath,
        ImageItem image => image.FilePath,
        VideoItem video => video.FilePath,
        _ => null
    };

    private sealed record ItemIdentity(Guid Id);
}
