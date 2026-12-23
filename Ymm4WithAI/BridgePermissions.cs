using System.IO;
using System.Text.Json;

namespace Ymm4WithAI;

internal enum BridgePermission { ReadTimeline, Playback, EditTimeline, SaveAs, EditCharacters, ReadPreview, ReadAudio, ReadVideo }

internal sealed record BridgePermissions(
    bool ReadTimeline,
    bool Playback,
    bool EditTimeline,
    bool SaveAs,
    bool EditCharacters = false,
    ChatMode Mode = ChatMode.External,
    string CliModel = "",
    string CliEffort = "medium",
    bool ReadPreview = true,
    bool ReadAudio = true,
    bool CompressPreview = true,
    bool ReadVideo = false,
    int VideoMaxWidth = 854,
    int VideoMaxHeight = 480,
    int VideoFps = 5,
    bool VideoIncludeAudio = true,
    int VideoMaxSeconds = 60,
    string VideoWriterPreference = "auto",
    bool SuppressNvencPrompt = false)
{
    private static readonly string PathToSettings = Path.Combine(
        AppContext.BaseDirectory, "user", "plugin", "Ymm4WithAI", "permissions.json");
    private static readonly BridgePermissions Disabled = new(false, false, false, false, false, ReadPreview: false, ReadAudio: false, ReadVideo: false);

    public static BridgePermissions Current { get; private set; } = Load();

    public bool Allows(BridgePermission? permission) => permission switch
    {
        null => true,
        BridgePermission.ReadTimeline => ReadTimeline,
        BridgePermission.Playback => Playback,
        BridgePermission.EditTimeline => EditTimeline,
        BridgePermission.SaveAs => SaveAs,
        BridgePermission.EditCharacters => EditCharacters,
        BridgePermission.ReadPreview => ReadPreview,
        BridgePermission.ReadAudio => ReadAudio,
        BridgePermission.ReadVideo => ReadVideo,
        _ => false
    };

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(PathToSettings)!);
        string temporaryPath = PathToSettings + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(this));
            File.Move(temporaryPath, PathToSettings, overwrite: true);
            Current = this;
            CliChat.Configure(CliModel, CliEffort);
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }

    private static BridgePermissions Load()
    {
        BridgePermissions loaded;
        try
        {
            var raw = JsonSerializer.Deserialize<BridgePermissions>(File.ReadAllText(PathToSettings));
            loaded = raw is null
                ? Disabled
                : raw with
                {
                    CliModel = raw.CliModel ?? "",
                    CliEffort = string.IsNullOrWhiteSpace(raw.CliEffort) ? "medium" : raw.CliEffort,
                    VideoMaxWidth = raw.VideoMaxWidth is 0 ? 0 : Math.Clamp(raw.VideoMaxWidth, 128, 3840),
                    VideoMaxHeight = raw.VideoMaxHeight is 0 ? 0 : Math.Clamp(raw.VideoMaxHeight, 128, 2160),
                    VideoFps = raw.VideoFps is 0 ? 0 : Math.Clamp(raw.VideoFps, 1, 120),
                    VideoMaxSeconds = Math.Clamp(raw.VideoMaxSeconds <= 0 ? 60 : raw.VideoMaxSeconds, 1, 600),
                    VideoWriterPreference = raw.VideoWriterPreference is "nvenc" or "mf" or "ffmpeg" ? raw.VideoWriterPreference : "auto"
                };
        }
        catch (FileNotFoundException)
        {
            loaded = new(true, true, true, true, false);
        }
        catch (DirectoryNotFoundException)
        {
            loaded = new(true, true, true, true, false);
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
        {
            loaded = Disabled;
        }
        CliChat.Configure(loaded.CliModel, loaded.CliEffort);
        return loaded;
    }
}
