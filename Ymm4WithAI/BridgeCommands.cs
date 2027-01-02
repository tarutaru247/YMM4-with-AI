using System.IO;
namespace Ymm4WithAI;

internal sealed record CommandInfo(
    BridgePermission? Permission,
    string Description,
    string[] Required,
    string[]? Optional = null,
    string[]? ExactlyOneOf = null,
    string? Notes = null);

internal static class BridgeCommands
{
    private static readonly IReadOnlyDictionary<string, CommandInfo> Commands =
        new Dictionary<string, CommandInfo>(StringComparer.Ordinal)
        {
            ["status"] = new(null, "Get the YMM4 process and protocol versions.", []),
            ["capabilities"] = new(null, "Get command descriptions, PowerShell arguments and current permissions.", []),
            ["wait-instruction"] = new(null, "Wait for the next user instruction sent from the YMM4 'with AI チャット' panel (long-polling).", [], ["TimeoutSeconds"],
                Notes: "Returns { received, timedOut, instruction }. Claims the next pending instruction as received. Reply with in-progress when work starts. Pass TimeoutSeconds=0 to poll without waiting."),
            ["instructions"] = new(null, "List user instructions sent from the YMM4 'with AI チャット' panel.", [], ["PendingOnly"],
                Notes: "Pass PendingOnly=$true to list only unclaimed pending instructions."),
            ["reply-instruction"] = new(null, "Send a progress update or completion reply back to the YMM4 'with AI チャット' panel.", ["InstructionId", "Text"], ["Status"],
                Notes: "Status can be completed (default), in-progress, or failed."),
            ["timeline"] = new(BridgePermission.ReadTimeline, "Read up to 50 items and hidden layer indices from the active timeline.", [], ["Offset", "IncludeDetails"],
                Notes: "Use the returned itemCount and your current Offset to request further pages. Pass IncludeDetails=$true to include full properties and effects for each item."),
            ["characters"] = new(BridgePermission.ReadTimeline, "List registered YMM4 characters available as speakers.", []),
            ["scenes"] = new(BridgePermission.ReadTimeline, "List scenes (timelines) in the active project.", []),
            ["plugins"] = new(BridgePermission.ReadTimeline, "List available shape, transition, video-effect, and audio-effect plugins with editable parameter schemas.", [], ["Kind"],
                Notes: "Kind can be all, shapes, transitions, video-effects, or audio-effects."),
            ["get-animation"] = new(BridgePermission.ReadTimeline, "List animated properties or read one animation including shared local frame positions.", ["ItemId"], ["PropertyName", "EffectIndex", "EffectTarget"]),
            ["set-animation"] = new(BridgePermission.EditTimeline, "Patch one native animation. Frame positions are shared across the item.", ["ItemId", "PropertyName", "Properties"], ["EffectIndex", "EffectTarget"],
                Notes: "Properties: Type (YMM4 enum name), From, To, Points [{Frame,Value}] to insert/update. Alternatively RemoveFrame (integer) or MoveFrame {Frame,NewFrame} affects all tracks. Frames are relative to the item, strictly between 0 and Length. 反復移動: Span in seconds (>0); ランダム移動: Span in seconds (>=0). 移動量指定: To is per-frame delta and may be negative. Linear_Bezier / Interpolation_Bezier: BezierPoints [{Point:[x,y],ControlPoint1:[dx,dy],ControlPoint2:[dx,dy]}] or BezierPoint {Index,...} for one anchor. Handles are relative. IsQuadratic is optional."),
            ["get-item"] = new(BridgePermission.ReadTimeline, "Read detailed properties and attached effects of an item on the active timeline.", ["ItemId"]),
            ["get-items"] = new(BridgePermission.ReadTimeline, "Read detailed properties and attached effects of up to 50 items in a single call.", ["ItemIds"]),
            ["capture-preview"] = new(BridgePermission.ReadPreview, "Render a preview frame image from the active timeline and save it to a local file.", [], ["Frame", "MaxWidth", "MaxHeight", "Quality", "Format", "FilePath"],
                Notes: "Omit Frame to capture the current playhead. When CompressPreview is enabled (default), saves JPEG (quality 75) scaled to fit within 960x960 preserving aspect ratio; when disabled, saves full-resolution PNG. Returns filePath and metadata so AI can inspect the image with its file reader."),
            ["export-audio"] = new(BridgePermission.ReadAudio, "Export a timeline range or a specific clip as a PCM WAV file for transcription or audio inspection.", [], ["ItemId", "StartFrame", "EndFrame", "Length", "SampleRate", "Channels", "FilePath"],
                Notes: "Specify ItemId to export that clip as placed on the timeline (respecting trim, playback rate, volume, and effects). Omit ItemId to export the timeline mix for StartFrame..EndFrame (or Length). Defaults to 16000Hz mono 16-bit PCM WAV (max 600s per call). Returns filePath and metadata."),
            ["export-video"] = new(BridgePermission.ReadVideo, "Export a timeline range as an MP4 video (optionally with audio) for native video inspection.", [], ["StartFrame", "EndFrame", "Length", "MaxWidth", "MaxHeight", "Fps", "IncludeAudio", "FilePath"],
                Notes: "Disabled by default (enable ReadVideo in with AI 設定). Uses user-configured resolution, FPS, audio, and duration caps. Prefers NVEncVideoWriterPlugin when installed and falls back automatically to built-in MediaFoundation/FFmpeg MP4 writers. Returns filePath and metadata."),
            ["snapshot"] = new(BridgePermission.EditTimeline, "Save a full-project rollback snapshot before editing.", [], ["Text"],
                Notes: "Stores a temporary .ymmp snapshot without modifying the active project file path or recent files list. Returns snapshot id and metadata."),
            ["snapshots"] = new(BridgePermission.ReadTimeline, "List available project rollback snapshots.", []),
            ["rollback"] = new(BridgePermission.EditTimeline, "Restore the entire project to a previously saved snapshot (undoes all changes since that snapshot).", [], ["SnapshotId"],
                Notes: "Omit SnapshotId to restore the latest snapshot. Saves a safety snapshot of the current state before restoring. Not allowed inside batch. Item IDs change after rollback."),
            ["batch"] = new(null, "Execute up to 50 commands sequentially in a single bridge call. Each sub-command is checked against its own permission.", ["Commands"],
                Notes: "Commands is an array of request objects (e.g. @{ command='add-text'; frame=0; length=60; layer=2; text='Hi' }). Subsequent commands can set itemId to '$0', '$1', etc. to reference the itemId returned by an earlier step. Stops on first error and returns per-step results."),
            ["seek"] = new(BridgePermission.Playback, "Move the preview playhead to a timeline frame.", ["Frame"]),
            ["play"] = new(BridgePermission.Playback, "Play the preview from its current position.", []),
            ["pause"] = new(BridgePermission.Playback, "Pause preview playback.", []),
            ["add-text"] = new(BridgePermission.EditTimeline, "Add a text item to the active timeline.", ["Frame", "Length", "Layer", "Text"], ["Properties"]),
            ["add-media"] = new(BridgePermission.EditTimeline, "Import a local image, video, or audio file.", ["Frame", "Layer", "FilePath"], ["Length", "Properties"],
                Notes: "Omit Length to use the duration selected by YMM4."),
            ["add-voice"] = new(BridgePermission.EditTimeline, "Synthesize and add a voice item using an existing or cloned character.", ["CharacterName", "Frame", "Layer", "Text"], ["Hatsuon", "Properties"],
                Notes: "Text is the displayed subtitle. Supply Hatsuon separately for a custom reading. Length is determined by the synthesized voice audio. Existing characters can be used as speakers without enabling EditCharacters."),
            ["add-item"] = new(BridgePermission.EditTimeline, "Add a native YMM4 item (shape, effect, group, transition, scene, framebuffer, tachie, or face).", ["Kind", "Frame", "Layer"], ["Length", "ShapeType", "TransitionType", "CharacterName", "SceneName", "Properties"],
                Notes: "Kind must be one of: shape, effect, group, transition, scene, framebuffer, tachie, face. Use plugins to inspect ShapeType/TransitionType names and parameter keys."),
            ["add-effect"] = new(BridgePermission.EditTimeline, "Attach a video or audio effect to an item.", ["ItemId", "EffectName"], ["EffectTarget", "Properties"],
                Notes: "EffectName is a name or typeName from plugins. EffectTarget (video, audio, jimaku, before, after, face) is auto-detected when omitted."),
            ["set-effect"] = new(BridgePermission.EditTimeline, "Update properties or enabled state of an attached effect by zero-based index.", ["ItemId", "EffectIndex", "Properties"], ["EffectTarget"]),
            ["remove-effect"] = new(BridgePermission.EditTimeline, "Remove an attached effect by zero-based index.", ["ItemId", "EffectIndex"], ["EffectTarget"]),
            ["set-text"] = new(BridgePermission.EditTimeline, "Change the text of an existing text item.", ["ItemId", "Text"]),
            ["set-voice"] = new(BridgePermission.EditTimeline, "Update an existing VoiceItem in place. For pronunciation-only corrections, supply Hatsuon and omit Text to preserve subtitles.", ["ItemId"], ["Text", "Hatsuon"],
                Notes: "Read get-item properties.serif (subtitle) and properties.hatsuon (pronunciation). Replace only the requested part of the full pronunciation. Do not hide or recreate the subtitle. Text alone regenerates pronunciation. Supply both to change spelling while keeping the original pronunciation. Audio is resynthesized and length may change."),
            ["set-item"] = new(BridgePermission.EditTimeline, "Update visual, text, jimaku, audio, shape, transition, group, effect, or framebuffer properties of an item.", ["ItemId", "Properties"],
                Notes: "Properties is a key-value map. For ShapeItem/EffectItem/TransitionItem, shapeType/transitionType and parameter properties from plugins are also accepted."),
            ["move"] = new(BridgePermission.EditTimeline, "Move an item to the given frame and timeline layer.", ["ItemId", "Frame", "Layer"]),
            ["trim"] = new(BridgePermission.EditTimeline, "Move the start of an item or change its duration.", ["ItemId"],
                ExactlyOneOf: ["Frame", "Length"], Notes: "Frame moves the start and must precede the current end. Length sets the duration from the current start."),
            ["split"] = new(BridgePermission.EditTimeline, "Split an item at a frame strictly inside it.", ["ItemId", "Frame"]),
            ["delete"] = new(BridgePermission.EditTimeline, "Remove an item from the active timeline.", ["ItemId"]),
            ["undo"] = new(BridgePermission.EditTimeline, "Undo the latest YMM4 history entry if available.", []),
            ["redo"] = new(BridgePermission.EditTimeline, "Redo the latest undone YMM4 history entry if available.", []),
            ["clone-character"] = new(BridgePermission.EditCharacters, "Clone an existing character so the clone can be edited by AI.", ["CharacterName"], ["NewName"],
                Notes: "Requires EditCharacters permission (disabled by default). Existing characters cannot be modified or deleted."),
            ["update-character"] = new(BridgePermission.EditCharacters, "Update properties of a character previously cloned by AI.", ["CharacterName", "Properties"],
                Notes: "Only characters cloned via clone-character in this session can be edited."),
            ["save-as"] = new(BridgePermission.SaveAs, "Save the active project to a new .ymmp file.", ["FilePath"],
                Notes: "Give an unused path in an existing directory.")
        };

    private static readonly IReadOnlyDictionary<string, object> Parameters =
        new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["Ymm4Directory"] = new { type = "string", description = "Directory that contains YukkuriMovieMaker.exe. Pass it to the PowerShell client for an external installation." },
            ["ProcessId"] = new { type = "integer", minimum = 1, description = "ID shown under Tools > with AI 設定. Required when multiple processes match the installation." },
            ["Frame"] = new { type = "integer", minimum = 0, description = "Zero-based frame. Use timeline.fps to convert seconds to frames." },
            ["Length"] = new { type = "integer", minimum = 1, description = "Duration measured in frames." },
            ["Layer"] = new { type = "integer", minimum = 0, maximum = 1000, description = "Zero-based timeline layer." },
            ["Text"] = new { type = "string", maxLength = 4096, description = "Non-blank text for a text item or serif for a voice item." },
            ["Kind"] = new { type = "string", description = "Item kind for add-item (shape, effect, group, transition, scene, framebuffer, tachie, face) or plugin category for plugins." },
            ["ShapeType"] = new { type = "string", description = "Shape plugin name or typeName from plugins -Kind shapes." },
            ["TransitionType"] = new { type = "string", description = "Transition plugin name or typeName from plugins -Kind transitions." },
            ["SceneName"] = new { type = "string", description = "Scene name or GUID from scenes for add-item -Kind scene." },
            ["EffectName"] = new { type = "string", description = "Video or audio effect name or typeName from plugins." },
            ["PropertyName"] = new { type = "string", description = "Native animation name from get-animation, e.g. X, Zoom or JimakuX." },
            ["EffectTarget"] = new { type = "string", description = "Optional effect list target: video, audio, jimaku, before, after, or face." },
            ["EffectIndex"] = new { type = "integer", minimum = 0, description = "Zero-based index in the target effect list." },
            ["CharacterName"] = new { type = "string", description = "Exact name of a YMM4 character (from characters)." },
            ["NewName"] = new { type = "string", description = "Optional name for a cloned character." },
            ["Hatsuon"] = new { type = "string", maxLength = 4096, description = "Full pronunciation for the entire VoiceItem, not just the corrected word. With set-voice, omit Text to keep the original subtitle." },
            ["Properties"] = new { type = "object", description = "Key-value map of properties to apply to an item, effect, or cloned character. Colors accept #RRGGBB or #AARRGGBB." },
            ["ItemId"] = new { type = "uuid", description = "ID returned by this running bridge. Refresh item IDs after reopening or changing the timeline." },
            ["FilePath"] = new { type = "string", description = "Absolute path on a local drive." },
            ["Offset"] = new { type = "integer", minimum = 0, @default = 0, description = "Number of items to skip when reading the timeline." },
            ["IncludeDetails"] = new { type = "boolean", @default = false, description = "When true, timeline returns full properties and effects for each item (like get-item)." },
            ["ItemIds"] = new { type = "array", description = "Array of item UUIDs (up to 50) for get-items." },
            ["Commands"] = new { type = "array", description = "Array of up to 50 command objects for batch execution. Use '$0', '$1', ... as itemId to reference earlier step outputs." },
            ["InstructionId"] = new { type = "uuid", description = "ID of an instruction received from wait-instruction or instructions." },
            ["TimeoutSeconds"] = new { type = "integer", minimum = 0, maximum = 300, @default = 30, description = "Maximum seconds for wait-instruction to wait before returning timedOut=true." },
            ["PendingOnly"] = new { type = "boolean", @default = false, description = "When true, instructions returns only unclaimed pending instructions." },
            ["Status"] = new { type = "string", description = "Reply status for reply-instruction: completed (default), in-progress, or failed." },
            ["StartFrame"] = new { type = "integer", minimum = 0, description = "Zero-based start frame for export-audio timeline range." },
            ["EndFrame"] = new { type = "integer", minimum = 1, description = "Exclusive end frame for export-audio timeline range." },
            ["MaxWidth"] = new { type = "integer", minimum = 64, maximum = 3840, @default = 960, description = "Maximum width in pixels for capture-preview (aspect ratio preserved)." },
            ["MaxHeight"] = new { type = "integer", minimum = 64, maximum = 2160, @default = 960, description = "Maximum height in pixels for capture-preview (aspect ratio preserved)." },
            ["Quality"] = new { type = "integer", minimum = 10, maximum = 100, @default = 75, description = "JPEG compression quality (10-100) for capture-preview." },
            ["Format"] = new { type = "string", @default = "jpeg", description = "Output image format for capture-preview: jpeg (default) or png." },
            ["SampleRate"] = new { type = "integer", minimum = 8000, maximum = 48000, @default = 16000, description = "Output WAV sample rate in Hz for export-audio." },
            ["Channels"] = new { type = "integer", minimum = 1, maximum = 2, @default = 1, description = "Output WAV channels (1=mono, 2=stereo) for export-audio." },
            ["Fps"] = new { type = "integer", minimum = 1, maximum = 120, description = "Target FPS for export-video (clamped to the user-configured VideoFps cap)." },
            ["IncludeAudio"] = new { type = "boolean", @default = true, description = "Include timeline audio in export-video (only when enabled in settings)." },
            ["SnapshotId"] = new { type = "uuid", description = "Snapshot ID returned by snapshot or snapshots for rollback." }
        };

    public static bool TryGet(string command, out CommandInfo? info) => Commands.TryGetValue(command, out info);

    // Check every operation before accepting a batch, including those after a valid edit.
    internal static void CheckCliRequest(System.Text.Json.JsonElement root, BridgePermissions permissions, bool nested = false)
    {
        if (root.ValueKind != System.Text.Json.JsonValueKind.Object ||
            !root.TryGetProperty("command", out var field) || field.ValueKind != System.Text.Json.JsonValueKind.String ||
            root.EnumerateObject().GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1))
            throw new InvalidDataException("操作要求の形式が正しくありません。");
        var command = field.GetString()!;
        if (!TryGet(command, out var info) || info == null ||
            command is "wait-instruction" or "instructions" or "reply-instruction")
            throw new InvalidDataException($"内部チャットでは使用できない操作です。{command}");
        if (!permissions.Allows(info.Permission))
            throw new UnauthorizedAccessException($"「with AI 設定」で {command} の操作が許可されていません。");
        if (nested && command == "rollback")
            throw new InvalidDataException("rollbackはbatch内で実行できません。");
        if (command != "batch") return;
        if (nested || !root.TryGetProperty("commands", out var list) ||
            list.ValueKind != System.Text.Json.JsonValueKind.Array || list.GetArrayLength() is < 1 or > 50)
            throw new InvalidDataException("batchには1～50件の単独操作を指定してください。");
        foreach (var item in list.EnumerateArray()) CheckCliRequest(item, permissions, true);
    }

    public static object Describe(BridgePermissions permissions) => new
    {
        schemaVersion = 7,
        processId = Environment.ProcessId,
        commonRequired = Array.Empty<string>(),
        commonOptional = new[] { "Ymm4Directory", "ProcessId" },
        parameters = Parameters,
        commands = Commands.Select(entry => new
        {
            command = entry.Key,
            allowed = permissions.Allows(entry.Value.Permission),
            description = entry.Value.Description,
            required = entry.Value.Required,
            optional = entry.Value.Optional ?? [],
            exactlyOneOf = entry.Value.ExactlyOneOf ?? [],
            notes = entry.Value.Notes
        }).ToArray()
    };
}
