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
            ["timeline"] = new(BridgePermission.ReadTimeline, "Read up to 50 items and hidden layer indices from the active timeline.", [], ["Offset"],
                Notes: "Use the returned itemCount and your current Offset to request further pages."),
            ["characters"] = new(BridgePermission.ReadTimeline, "List registered YMM4 characters available as speakers.", []),
            ["scenes"] = new(BridgePermission.ReadTimeline, "List scenes (timelines) in the active project.", []),
            ["plugins"] = new(BridgePermission.ReadTimeline, "List available shape, transition, video-effect, and audio-effect plugins with editable parameter schemas.", [], ["Kind"],
                Notes: "Kind can be all, shapes, transitions, video-effects, or audio-effects."),
            ["get-item"] = new(BridgePermission.ReadTimeline, "Read detailed properties and attached effects of an item on the active timeline.", ["ItemId"]),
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
            ["EffectTarget"] = new { type = "string", description = "Optional effect list target: video, audio, jimaku, before, after, or face." },
            ["EffectIndex"] = new { type = "integer", minimum = 0, description = "Zero-based index in the target effect list." },
            ["CharacterName"] = new { type = "string", description = "Exact name of a YMM4 character (from characters)." },
            ["NewName"] = new { type = "string", description = "Optional name for a cloned character." },
            ["Hatsuon"] = new { type = "string", maxLength = 4096, description = "Full pronunciation for the entire VoiceItem, not just the corrected word. With set-voice, omit Text to keep the original subtitle." },
            ["Properties"] = new { type = "object", description = "Key-value map of properties to apply to an item, effect, or cloned character. Colors accept #RRGGBB or #AARRGGBB." },
            ["ItemId"] = new { type = "uuid", description = "ID returned by this running bridge. Refresh item IDs after reopening or changing the timeline." },
            ["FilePath"] = new { type = "string", description = "Absolute path on a local drive." },
            ["Offset"] = new { type = "integer", minimum = 0, @default = 0, description = "Number of items to skip when reading the timeline." },
            ["InstructionId"] = new { type = "uuid", description = "ID of an instruction received from wait-instruction or instructions." },
            ["TimeoutSeconds"] = new { type = "integer", minimum = 0, maximum = 300, @default = 30, description = "Maximum seconds for wait-instruction to wait before returning timedOut=true." },
            ["PendingOnly"] = new { type = "boolean", @default = false, description = "When true, instructions returns only unclaimed pending instructions." },
            ["Status"] = new { type = "string", description = "Reply status for reply-instruction: completed (default), in-progress, or failed." }
        };

    public static bool TryGet(string command, out CommandInfo? info) => Commands.TryGetValue(command, out info);

    public static object Describe(BridgePermissions permissions) => new
    {
        schemaVersion = 3,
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
