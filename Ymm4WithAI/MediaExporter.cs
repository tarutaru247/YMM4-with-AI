using System.Collections.Immutable;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Vortice;
using Vortice.Direct2D1;
using Vortice.DXGI;
using Vortice.Mathematics;
using YukkuriMovieMaker.Commons;
using YukkuriMovieMaker.Player.Audio;
using YukkuriMovieMaker.Player.Audio.Effects;
using YukkuriMovieMaker.Player.Video;
using YukkuriMovieMaker.Plugin;
using YukkuriMovieMaker.Plugin.FileWriter;
using YukkuriMovieMaker.Project;
using YukkuriMovieMaker.Project.Items;

namespace Ymm4WithAI;

internal static class MediaExporter
{
    private const int DefaultMaxDimension = 960;
    private const int DefaultJpegQuality = 75;
    private const int DefaultSampleRate = 16000;
    private const int DefaultChannels = 1;
    private const double MaxAudioExportSeconds = 600.0;
    private const int MaxTempMediaFiles = 100;

    // Store auto-exported media inside the plugin workspace so internal CLIs (agy/Codex/Claude)
    // can read generated images, audio, and video without hitting out-of-workspace permission denials.
    private static readonly string TempMediaDir = Path.Combine(
        AppContext.BaseDirectory, "user", "plugin", "Ymm4WithAI", "temp-media");

    public static object CapturePreview(Timeline timeline, Scenes projectScenes, EditRequest request)
    {
        int frame = request.Frame ?? timeline.CurrentFrame;
        if (frame < 0)
            throw new ArgumentException("Frame must be nonnegative.");

        bool defaultCompress = BridgePermissions.Current.CompressPreview;
        bool hasExplicitSize = request.MaxWidth.HasValue || request.MaxHeight.HasValue;
        int? maxWidth = request.MaxWidth ?? (!hasExplicitSize && defaultCompress ? DefaultMaxDimension : null);
        int? maxHeight = request.MaxHeight ?? (!hasExplicitSize && defaultCompress ? DefaultMaxDimension : null);
        if (maxWidth is < 64 or > 3840)
            throw new ArgumentException("MaxWidth must be between 64 and 3840.");
        if (maxHeight is < 64 or > 2160)
            throw new ArgumentException("MaxHeight must be between 64 and 2160.");

        int quality = request.Quality ?? DefaultJpegQuality;
        if (quality is < 10 or > 100)
            throw new ArgumentException("Quality must be between 10 and 100.");

        string format = (request.Format ?? (defaultCompress ? "jpeg" : "png")).Trim().ToLowerInvariant();
        string extension, mimeType;
        if (format is "jpg" or "jpeg")
        {
            format = "jpeg";
            extension = ".jpg";
            mimeType = "image/jpeg";
        }
        else if (format == "png")
        {
            extension = ".png";
            mimeType = "image/png";
        }
        else
        {
            throw new ArgumentException("Format must be 'jpeg' or 'png'.");
        }

        bool isCustomPath = !string.IsNullOrWhiteSpace(request.FilePath);
        string outputPath = ResolveOutputPath(
            request.FilePath,
            extension,
            format == "jpeg" ? [".jpg", ".jpeg"] : [".png"],
            $"preview-{Environment.ProcessId}-f{frame}-{Guid.NewGuid().ToString("N")[..8]}{extension}");

        var scene = new Scene(timeline, projectScenes, []);
        if (!scene.TryCreateVideoSource(out var videoSource) || videoSource is null)
            throw new InvalidOperationException("Failed to create YMM4 video source for preview capture.");

        using var disposable = videoSource as IDisposable;
        double fps = timeline.VideoInfo.FPS;
        TimeSpan time = fps > 0 ? timeline.VideoInfo.GetTimeFrom(frame) : TimeSpan.Zero;

        videoSource.Update(time, TimelineSourceUsage.Paused);
        BitmapSource rendered = videoSource.RenderBitmapSource()
            ?? throw new InvalidOperationException("YMM4 returned an empty preview bitmap.");

        int originalWidth = rendered.PixelWidth;
        int originalHeight = rendered.PixelHeight;
        if (originalWidth <= 0 || originalHeight <= 0)
            throw new InvalidOperationException("Preview bitmap has invalid dimensions.");

        double scale = 1.0;
        if (maxWidth.HasValue)
            scale = Math.Min(scale, (double)maxWidth.Value / originalWidth);
        if (maxHeight.HasValue)
            scale = Math.Min(scale, (double)maxHeight.Value / originalHeight);
        BitmapSource outputBitmap = rendered;
        if (scale < 0.9999)
        {
            var scaled = new TransformedBitmap(rendered, new ScaleTransform(scale, scale));
            scaled.Freeze();
            outputBitmap = scaled;
        }
        else if (outputBitmap.CanFreeze && !outputBitmap.IsFrozen)
        {
            outputBitmap.Freeze();
        }

        BitmapEncoder encoder = format == "jpeg"
            ? new JpegBitmapEncoder { QualityLevel = quality }
            : new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(outputBitmap));

        WriteFileSafely(outputPath, isCustomPath, stream => encoder.Save(stream));
        if (!isCustomPath)
            PruneTempMediaFiles();

        var info = new FileInfo(outputPath);
        return new
        {
            filePath = info.FullName,
            mimeType,
            format,
            frame,
            timeSeconds = Math.Round(time.TotalSeconds, 4),
            originalWidth,
            originalHeight,
            width = outputBitmap.PixelWidth,
            height = outputBitmap.PixelHeight,
            compressed = format == "jpeg" || scale < 0.9999,
            quality = format == "jpeg" ? quality : (int?)null,
            bytes = info.Length
        };
    }

    public static object ExportAudio(Timeline timeline, Scenes projectScenes, IItem? targetItem, EditRequest request)
    {
        double fps = timeline.VideoInfo.FPS;
        if (fps <= 0)
            throw new InvalidOperationException("Timeline FPS must be positive.");

        int sampleRate = request.SampleRate ?? DefaultSampleRate;
        if (sampleRate is < 8000 or > 48000)
            throw new ArgumentException("SampleRate must be between 8000 and 48000.");

        int channels = request.Channels ?? DefaultChannels;
        if (channels is not (1 or 2))
            throw new ArgumentException("Channels must be 1 (mono) or 2 (stereo).");

        bool isClipMode = targetItem is not null;
        int startFrame;
        int endFrame;
        if (isClipMode)
        {
            if (request.StartFrame.HasValue || request.EndFrame.HasValue || request.Length.HasValue)
                throw new ArgumentException("StartFrame, EndFrame, and Length cannot be combined with ItemId. Omit them to export the entire clip.");
            startFrame = Math.Max(0, targetItem!.Frame);
            endFrame = checked(targetItem.Frame + Math.Max(1, targetItem.Length));
        }
        else
        {
            if (request.EndFrame.HasValue && request.Length.HasValue)
                throw new ArgumentException("Specify at most one of EndFrame or Length.");
            startFrame = request.StartFrame ?? 0;
            if (startFrame < 0)
                throw new ArgumentException("StartFrame must be nonnegative.");
            if (request.EndFrame.HasValue)
                endFrame = request.EndFrame.Value;
            else if (request.Length.HasValue)
            {
                long endLong = (long)startFrame + request.Length.Value;
                if (endLong > int.MaxValue)
                    throw new ArgumentException("StartFrame + Length exceeds timeline frame limits.");
                endFrame = (int)endLong;
            }
            else
            {
                if (!request.StartFrame.HasValue && timeline.Items.Count == 0)
                    throw new ArgumentException("The active timeline has no items. Specify StartFrame and Length or EndFrame explicitly.");
                endFrame = timeline.Length;
            }

            if (endFrame <= startFrame)
                throw new ArgumentException("The requested audio range is empty (EndFrame must exceed StartFrame).");
        }

        double startSeconds = startFrame / fps;
        double endSeconds = endFrame / fps;
        double durationSeconds = endSeconds - startSeconds;
        if (durationSeconds > MaxAudioExportSeconds)
            throw new ArgumentException($"Audio range ({durationSeconds:F1}s) exceeds the {MaxAudioExportSeconds:F0}s limit per call. Split the request into smaller frame ranges.");

        bool isCustomPath = !string.IsNullOrWhiteSpace(request.FilePath);
        string defaultName = isClipMode
            ? $"audio-{Environment.ProcessId}-clip-{request.ItemId!.Value.ToString("N")[..8]}-{Guid.NewGuid().ToString("N")[..6]}.wav"
            : $"audio-{Environment.ProcessId}-f{startFrame}-{endFrame}-{Guid.NewGuid().ToString("N")[..6]}.wav";
        string outputPath = ResolveOutputPath(request.FilePath, ".wav", [".wav"], defaultName);

        Timeline targetTimeline = timeline;
        Timeline? tempTimeline = null;
        try
        {
            if (isClipMode)
            {
                tempTimeline = new Timeline(
                    "__Ymm4WithAI_AudioExport__",
                    timeline.VideoInfo.Width,
                    timeline.VideoInfo.Height,
                    timeline.VideoInfo.FPS,
                    timeline.VideoInfo.Hz,
                    timeline.VerticalLine,
                    Guid.NewGuid())
                {
                    Items = ImmutableList.Create(targetItem!)
                };
                tempTimeline.RefreshTimelineLengthAndMaxLayer();
                targetTimeline = tempTimeline;
            }

            var scene = new Scene(targetTimeline, projectScenes, []);
            if (!scene.TryCreateAudioSource(out var stream) || stream is null)
                throw new InvalidOperationException("Failed to create YMM4 audio source.");

            using var disposable = stream as IDisposable;
            int sourceChannels = GetChannelCount(stream);
            int sourceHz = stream.Hz > 0 ? stream.Hz : timeline.VideoInfo.Hz;
            if (sourceHz <= 0)
                throw new InvalidOperationException("Invalid audio sample rate from YMM4.");

            long targetFramesWritten = 0;
            float sourcePeak = 0f;
            WriteFileSafely(outputPath, isCustomPath, fileStream =>
            {
                (targetFramesWritten, sourcePeak) = WriteResampledPcm16Wav(
                    fileStream,
                    stream,
                    sourceHz,
                    sourceChannels,
                    startSeconds,
                    durationSeconds,
                    sampleRate,
                    channels);
            });

            if (!isCustomPath)
                PruneTempMediaFiles();

            var info = new FileInfo(outputPath);
            double actualDuration = sampleRate > 0 ? (double)targetFramesWritten / sampleRate : 0.0;
            return new
            {
                filePath = info.FullName,
                mimeType = "audio/wav",
                source = isClipMode ? "clip" : "timeline",
                itemId = isClipMode ? request.ItemId : null,
                itemKind = isClipMode ? targetItem!.GetType().Name : null,
                startFrame,
                endFrame,
                startSeconds = Math.Round(startSeconds, 4),
                endSeconds = Math.Round(startSeconds + actualDuration, 4),
                durationSeconds = Math.Round(actualDuration, 4),
                sampleRate,
                channels,
                sourceSampleRate = sourceHz,
                sourceChannels,
                sourcePeak = Math.Round(sourcePeak, 6),
                bitsPerSample = 16,
                bytes = info.Length
            };
        }
        finally
        {
            if (tempTimeline is not null)
                tempTimeline.Items = ImmutableList<IItem>.Empty;
        }
    }

    private static readonly PropertyInfo? AudioChannelProperty = typeof(AudioStreamBase)
        .GetProperty("Channel", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);

    public static object ExportVideo(Timeline timeline, Scenes projectScenes, EditRequest request)
    {
        var perms = BridgePermissions.Current;
        double sourceFps = timeline.VideoInfo.FPS;
        if (sourceFps <= 0)
            throw new InvalidOperationException("Timeline FPS must be positive.");

        if (request.EndFrame.HasValue && request.Length.HasValue)
            throw new ArgumentException("Specify at most one of EndFrame or Length.");

        int startFrame = request.StartFrame ?? 0;
        if (startFrame < 0)
            throw new ArgumentException("StartFrame must be nonnegative.");

        int endFrame;
        if (request.EndFrame.HasValue)
            endFrame = request.EndFrame.Value;
        else if (request.Length.HasValue)
        {
            long endLong = (long)startFrame + request.Length.Value;
            if (endLong > int.MaxValue)
                throw new ArgumentException("StartFrame + Length exceeds timeline frame limits.");
            endFrame = (int)endLong;
        }
        else
        {
            if (!request.StartFrame.HasValue && timeline.Items.Count == 0)
                throw new ArgumentException("The active timeline has no items. Specify StartFrame and Length or EndFrame explicitly.");
            endFrame = timeline.Length;
        }

        if (endFrame <= startFrame)
            throw new ArgumentException("The requested video range is empty (EndFrame must exceed StartFrame).");

        double startSeconds = startFrame / sourceFps;
        double endSeconds = endFrame / sourceFps;
        double durationSeconds = endSeconds - startSeconds;
        int maxSeconds = Math.Clamp(perms.VideoMaxSeconds, 1, 600);
        if (durationSeconds > maxSeconds)
            throw new ArgumentException($"Video range ({durationSeconds:F1}s) exceeds the configured {maxSeconds}s limit per call. Split the range or increase VideoMaxSeconds in with AI 設定.");

        int origW = timeline.VideoInfo.Width;
        int origH = timeline.VideoInfo.Height;
        if (origW <= 0 || origH <= 0)
            throw new InvalidOperationException("Timeline video dimensions are invalid.");

        int capW = perms.VideoMaxWidth > 0 ? perms.VideoMaxWidth : origW;
        int capH = perms.VideoMaxHeight > 0 ? perms.VideoMaxHeight : origH;
        int reqMaxW = request.MaxWidth.HasValue ? Math.Min(request.MaxWidth.Value, capW) : capW;
        int reqMaxH = request.MaxHeight.HasValue ? Math.Min(request.MaxHeight.Value, capH) : capH;
        if (reqMaxW < 64 || reqMaxH < 64)
            throw new ArgumentException("Effective video max dimensions must be at least 64x64.");

        double scale = Math.Min(1.0, Math.Min((double)reqMaxW / origW, (double)reqMaxH / origH));
        int outW = MakeEven(Math.Max(2, (int)Math.Round(origW * scale)));
        int outH = MakeEven(Math.Max(2, (int)Math.Round(origH * scale)));

        int capFps = perms.VideoFps > 0 ? perms.VideoFps : Math.Max(1, (int)Math.Round(sourceFps));
        int outFps = request.Fps.HasValue ? Math.Clamp(request.Fps.Value, 1, capFps) : Math.Clamp(capFps, 1, 120);

        bool includeAudio = perms.VideoIncludeAudio && (request.IncludeAudio ?? true);
        int targetHz = timeline.VideoInfo.Hz > 0 ? timeline.VideoInfo.Hz : 48000;

        bool isCustomPath = !string.IsNullOrWhiteSpace(request.FilePath);
        string outputPath = ResolveOutputPath(
            request.FilePath,
            ".mp4",
            [".mp4"],
            $"video-{Environment.ProcessId}-f{startFrame}-{endFrame}-{Guid.NewGuid().ToString("N")[..6]}.mp4");

        var candidates = GetCandidateVideoWriters(perms.VideoWriterPreference);
        if (candidates.Count == 0)
            throw new InvalidOperationException("No usable MP4 video writer plugin was found in YMM4.");

        var targetInfo = new VideoInfo
        {
            Width = outW,
            Height = outH,
            FPS = outFps,
            Hz = targetHz,
            BackgroundColor = timeline.VideoInfo.BackgroundColor
        };

        int totalFrames = Math.Max(1, (int)Math.Ceiling(durationSeconds * outFps));
        var fallbackErrors = new List<string>();
        string? usedWriterName = null;
        string? usedWriterType = null;
        bool audioWritten = false;
        var sw = System.Diagnostics.Stopwatch.StartNew();

        foreach (var (kind, plugin) in candidates)
        {
            string writerLabel = $"{kind} ({plugin.Name})";
            if (isCustomPath && File.Exists(outputPath))
                throw new IOException($"Output file already exists: '{outputPath}'.");

            try
            {
                if (plugin.NeedDownloadResources())
                    throw new InvalidOperationException("Writer plugin requires downloading external resources.");

                audioWritten = WriteVideoWithPlugin(
                    plugin,
                    outputPath,
                    timeline,
                    projectScenes,
                    targetInfo,
                    startSeconds,
                    totalFrames,
                    includeAudio);

                var check = new FileInfo(outputPath);
                if (!check.Exists || check.Length == 0)
                    throw new IOException("Writer plugin produced an empty file.");

                usedWriterName = plugin.Name;
                usedWriterType = kind;
                break;
            }
            catch (Exception ex)
            {
                fallbackErrors.Add($"{writerLabel}: {ex.GetBaseException().Message}");
                if (File.Exists(outputPath))
                {
                    try { File.Delete(outputPath); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
        }

        sw.Stop();
        if (usedWriterName is null)
            throw new InvalidOperationException("All MP4 video writers failed: " + string.Join(" | ", fallbackErrors));

        if (!isCustomPath)
            PruneTempMediaFiles();

        var info = new FileInfo(outputPath);
        double actualDuration = (double)totalFrames / outFps;
        return new
        {
            filePath = info.FullName,
            mimeType = "video/mp4",
            startFrame,
            endFrame,
            startSeconds = Math.Round(startSeconds, 4),
            endSeconds = Math.Round(startSeconds + actualDuration, 4),
            durationSeconds = Math.Round(actualDuration, 4),
            originalWidth = origW,
            originalHeight = origH,
            width = outW,
            height = outH,
            fps = outFps,
            frameCount = totalFrames,
            includeAudio = audioWritten,
            sampleRate = audioWritten ? targetHz : (int?)null,
            writer = usedWriterName,
            writerType = usedWriterType,
            fallbackErrors = fallbackErrors.Count > 0 ? fallbackErrors.ToArray() : null,
            elapsedMs = sw.ElapsedMilliseconds,
            bytes = info.Length
        };
    }

    private static bool WriteVideoWithPlugin(
        IVideoFileWriterPlugin plugin,
        string outputPath,
        Timeline timeline,
        Scenes projectScenes,
        VideoInfo targetInfo,
        double startSeconds,
        int totalFrames,
        bool includeAudio)
    {
        using var writer = CreateCompatibleVideoWriter(plugin, outputPath, targetInfo);
        if (writer is not IVideoFileWriter2 writer2)
            throw new InvalidOperationException($"Plugin '{plugin.Name}' does not implement IVideoFileWriter2 (GPU Direct2D1 frame output).");

        bool supportsVideo = writer.SupportedStreams.HasFlag(VideoFileWriterSupportedStreams.Video);
        bool supportsAudio = writer.SupportedStreams.HasFlag(VideoFileWriterSupportedStreams.Audio);
        if (!supportsVideo)
            throw new InvalidOperationException($"Plugin '{plugin.Name}' does not support video stream output.");

        var scene = new Scene(timeline, projectScenes, []);
        if (!scene.TryCreateVideoSource(out var videoSource) || videoSource is null)
            throw new InvalidOperationException("Failed to create YMM4 video source for video export.");
        using var videoDisposable = videoSource as IDisposable;

        using var devices = videoSource.Devices.CreateContext();
        var dc = devices.DeviceContext;

        IAudioStream? audioSource = null;
        IDisposable? audioDisposable = null;
        int sourceAudioChannels = 2;
        int sourceAudioHz = targetInfo.Hz;
        bool writeAudio = includeAudio && supportsAudio;
        if (writeAudio)
        {
            if (scene.TryCreateAudioSource(out var a) && a is not null)
            {
                audioSource = a;
                audioDisposable = a as IDisposable;
                sourceAudioChannels = GetChannelCount(a);
                sourceAudioHz = a.Hz > 0 ? a.Hz : targetInfo.Hz;
                audioSource.Seek(TimeSpan.FromSeconds(Math.Max(0.0, startSeconds)));
            }
            else
            {
                writeAudio = false;
            }
        }

        using var audioScope = audioDisposable;
        int outW = targetInfo.Width;
        int outH = targetInfo.Height;
        int outFps = targetInfo.FPS;
        int targetHz = targetInfo.Hz;
        long audioFramesWritten = 0;

        var bitmapProps = new BitmapProperties1(
            new Vortice.DCommon.PixelFormat(Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Premultiplied),
            96f,
            96f,
            BitmapOptions.Target);
        using var targetBitmap = dc.CreateBitmap(new SizeI(outW, outH), bitmapProps);
        var bg = targetInfo.BackgroundColor;
        var clearColor = new Color4(bg.R / 255f, bg.G / 255f, bg.B / 255f, bg.A / 255f);
        var destRect = new RawRectF(0f, 0f, outW, outH);

        float[] srcAudioScratch = Array.Empty<float>();
        float[] outAudioScratch = Array.Empty<float>();

        for (int i = 0; i < totalFrames; i++)
        {
            TimeSpan time = TimeSpan.FromSeconds(startSeconds + (double)i / outFps);
            videoSource.Update(time, TimelineSourceUsage.Paused);

            using var frameBitmap = videoSource.RenderD2D1Bitmap()
                ?? throw new InvalidOperationException($"YMM4 returned an empty Direct2D1 bitmap at frame index {i}.");

            dc.Target = targetBitmap;
            dc.BeginDraw();
            dc.Clear(clearColor);
            dc.DrawBitmap(
                frameBitmap,
                destRect,
                1.0f,
                BitmapInterpolationMode.Linear,
                new RawRectF(0f, 0f, frameBitmap.PixelSize.Width, frameBitmap.PixelSize.Height));
            dc.EndDraw();
            dc.Target = null;

            writer2.WriteVideo(targetBitmap);

            if (writeAudio && audioSource is not null)
            {
                long targetTotalAudioFrames = (long)Math.Round((double)(i + 1) * targetHz / outFps);
                int outFramesNeeded = (int)Math.Max(0, targetTotalAudioFrames - audioFramesWritten);
                if (outFramesNeeded > 0)
                {
                    int outSamplesNeeded = outFramesNeeded * 2; // YMM4 writers expect stereo interleaved floats
                    if (outAudioScratch.Length != outSamplesNeeded)
                        outAudioScratch = new float[outSamplesNeeded];
                    else
                        Array.Clear(outAudioScratch);

                    if (sourceAudioHz == targetHz)
                    {
                        int srcSamplesNeeded = outFramesNeeded * sourceAudioChannels;
                        if (srcAudioScratch.Length < srcSamplesNeeded)
                            srcAudioScratch = new float[srcSamplesNeeded];
                        int readSamples = audioSource.Read(srcAudioScratch, 0, srcSamplesNeeded);
                        int readFrames = Math.Max(0, readSamples / sourceAudioChannels);
                        for (int f = 0; f < readFrames; f++)
                        {
                            int si = f * sourceAudioChannels;
                            int di = f * 2;
                            if (sourceAudioChannels == 1)
                            {
                                float m = srcAudioScratch[si];
                                outAudioScratch[di] = m;
                                outAudioScratch[di + 1] = m;
                            }
                            else
                            {
                                outAudioScratch[di] = srcAudioScratch[si];
                                outAudioScratch[di + 1] = srcAudioScratch[si + 1];
                            }
                        }
                    }
                    else
                    {
                        double ratio = (double)sourceAudioHz / targetHz;
                        int srcFramesNeeded = Math.Max(1, (int)Math.Ceiling(outFramesNeeded * ratio));
                        int srcSamplesNeeded = srcFramesNeeded * sourceAudioChannels;
                        if (srcAudioScratch.Length < srcSamplesNeeded)
                            srcAudioScratch = new float[srcSamplesNeeded];
                        int readSamples = audioSource.Read(srcAudioScratch, 0, srcSamplesNeeded);
                        int readFrames = Math.Max(0, readSamples / sourceAudioChannels);
                        if (readFrames > 0)
                        {
                            for (int f = 0; f < outFramesNeeded; f++)
                            {
                                double srcPos = f * ratio;
                                int idx0 = Math.Min(readFrames - 1, (int)srcPos);
                                int idx1 = Math.Min(readFrames - 1, idx0 + 1);
                                float frac = (float)(srcPos - idx0);
                                int s0 = idx0 * sourceAudioChannels;
                                int s1 = idx1 * sourceAudioChannels;
                                int di = f * 2;
                                float l0 = srcAudioScratch[s0];
                                float l1 = srcAudioScratch[s1];
                                float r0 = sourceAudioChannels > 1 ? srcAudioScratch[s0 + 1] : l0;
                                float r1 = sourceAudioChannels > 1 ? srcAudioScratch[s1 + 1] : l1;
                                outAudioScratch[di] = l0 + (l1 - l0) * frac;
                                outAudioScratch[di + 1] = r0 + (r1 - r0) * frac;
                            }
                        }
                    }

                    writer.WriteAudio(outAudioScratch);
                    audioFramesWritten += outFramesNeeded;
                }
            }
        }

        return writeAudio;
    }

    private static IVideoFileWriter CreateCompatibleVideoWriter(
        IVideoFileWriterPlugin plugin,
        string outputPath,
        VideoInfo targetInfo)
    {
        // NVEncVideoWriterPlugin's parallel/multi-session writers re-render the full active timeline
        // window and ignore WriteVideo(). Use its single-session NvencVideoFileWriter directly when available.
        var asm = plugin.GetType().Assembly;
        string fullName = plugin.GetType().FullName ?? "";
        if (fullName.Contains("NVEnc", StringComparison.OrdinalIgnoreCase))
        {
            var singleWriterType = asm.GetType("NVEncVideoWriterPlugin.NvencVideoFileWriter");
            var settingsHolderType = asm.GetType("NVEncVideoWriterPlugin.NvencPluginSettings");
            if (singleWriterType is not null && settingsHolderType is not null)
            {
                var defaultProp = settingsHolderType.GetProperty("Default", BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy);
                var settingsHolder = defaultProp?.GetValue(null);
                var createSnapshot = settingsHolderType.GetMethod("CreateSnapshot", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                var snapshot = createSnapshot?.Invoke(settingsHolder, null);
                if (snapshot is not null)
                {
                    var enableParallel = snapshot.GetType().GetProperty("EnableParallelRender", BindingFlags.Public | BindingFlags.Instance);
                    if (enableParallel?.CanWrite == true)
                        enableParallel.SetValue(snapshot, false);
                    var ctor = singleWriterType.GetConstructor([typeof(string), typeof(VideoInfo), snapshot.GetType()]);
                    if (ctor is not null)
                    {
                        return (IVideoFileWriter)ctor.Invoke([outputPath, targetInfo, snapshot]);
                    }
                }
            }
        }

        // Built-in MFVideoFileWriter and FFmpegVideoFileWriter read Width/Height/FPS/Hz from their
        // respective *Settings.Default singleton (normally populated by GetVideoConfigView).
        // Apply target dimensions/FPS/Hz for the lifetime of this writer and restore on Dispose.
        string? settingsTypeName = fullName.Contains("MFVideoFileWriter", StringComparison.OrdinalIgnoreCase)
            ? "YukkuriMovieMaker.Plugin.FileWriter.MediaFoundation.MFVideoFileWriterSettings"
            : fullName.Contains("FFmpegVideoFileWriter", StringComparison.OrdinalIgnoreCase)
                ? "YukkuriMovieMaker.Plugin.FileSource.FFmpeg.FFmpegVideoFileWriterSettings"
                : null;

        Action? restoreSettings = null;
        if (settingsTypeName is not null && asm.GetType(settingsTypeName) is { } settingsType)
        {
            var defaultProp = settingsType.GetProperty("Default", BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy);
            var settingsObj = defaultProp?.GetValue(null);
            if (settingsObj is not null)
            {
                var backups = new List<(PropertyInfo Prop, object? OldValue)>();
                void ApplyInt(string propName, int value)
                {
                    var p = settingsType.GetProperty(propName, BindingFlags.Public | BindingFlags.Instance);
                    if (p is { CanRead: true, CanWrite: true } && p.PropertyType == typeof(int))
                    {
                        backups.Add((p, p.GetValue(settingsObj)));
                        p.SetValue(settingsObj, value);
                    }
                }
                ApplyInt("Width", targetInfo.Width);
                ApplyInt("Height", targetInfo.Height);
                ApplyInt("FPS", targetInfo.FPS);
                ApplyInt("Hz", targetInfo.Hz);
                if (backups.Count > 0)
                {
                    restoreSettings = () =>
                    {
                        foreach (var (prop, oldVal) in backups)
                        {
                            try { prop.SetValue(settingsObj, oldVal); }
                            catch { }
                        }
                    };
                }
            }
        }

        try
        {
            var inner = plugin.CreateVideoFileWriter(outputPath, targetInfo)
                ?? throw new InvalidOperationException($"Plugin '{plugin.Name}' returned a null writer.");
            if (restoreSettings is null)
                return inner;
            if (inner is IVideoFileWriter2 inner2)
                return new SettingsScopedVideoWriter2(inner2, restoreSettings);
            return new SettingsScopedVideoWriter(inner, restoreSettings);
        }
        catch
        {
            restoreSettings?.Invoke();
            throw;
        }
    }

    private sealed class SettingsScopedVideoWriter(IVideoFileWriter inner, Action restore) : IVideoFileWriter
    {
        public VideoFileWriterSupportedStreams SupportedStreams => inner.SupportedStreams;
        public void WriteAudio(float[] samples) => inner.WriteAudio(samples);
#pragma warning disable CS0618
        public void WriteVideo(byte[] frame) => inner.WriteVideo(frame);
#pragma warning restore CS0618
        public void Dispose()
        {
            try { inner.Dispose(); }
            finally { restore(); }
        }
    }

    private sealed class SettingsScopedVideoWriter2(IVideoFileWriter2 inner, Action restore) : IVideoFileWriter2
    {
        public VideoFileWriterSupportedStreams SupportedStreams => inner.SupportedStreams;
        public void WriteAudio(float[] samples) => inner.WriteAudio(samples);
#pragma warning disable CS0618
        public void WriteVideo(byte[] frame) => inner.WriteVideo(frame);
#pragma warning restore CS0618
        public void WriteVideo(ID2D1Bitmap1 frame) => inner.WriteVideo(frame);
        public void Dispose()
        {
            try { inner.Dispose(); }
            finally { restore(); }
        }
    }

    private static List<(string Kind, IVideoFileWriterPlugin Plugin)> GetCandidateVideoWriters(string preference)
    {
        var all = PluginLoader.VideoFileWriterPlugins
            .Where(p => p is not null
                && !p.GetType().Name.Contains("EmptyVideoFileWriter", StringComparison.OrdinalIgnoreCase)
                && !p.GetType().Name.Contains("PngWav", StringComparison.OrdinalIgnoreCase)
                && p.OutputPathMode == VideoFileWriterOutputPath.File
                && string.Equals(p.GetFileExtention()?.TrimStart('.'), "mp4", StringComparison.OrdinalIgnoreCase))
            .ToArray();

        static string Classify(IVideoFileWriterPlugin p)
        {
            string typeName = p.GetType().FullName ?? "";
            string name = p.Name ?? "";
            if (typeName.Contains("NVEnc", StringComparison.OrdinalIgnoreCase) || name.Contains("NVENC", StringComparison.OrdinalIgnoreCase))
                return "nvenc";
            if (typeName.Contains("MFVideoFileWriter", StringComparison.OrdinalIgnoreCase) || name.Contains("MediaFoundation", StringComparison.OrdinalIgnoreCase))
                return "mf";
            if (typeName.Contains("FFmpegVideoFileWriter", StringComparison.OrdinalIgnoreCase) || name.Contains("FFmpeg", StringComparison.OrdinalIgnoreCase))
                return "ffmpeg";
            return "other";
        }

        string[] order = (preference ?? "auto").ToLowerInvariant() switch
        {
            "nvenc" => ["nvenc", "mf", "ffmpeg", "other"],
            "mf" => ["mf", "ffmpeg", "nvenc", "other"],
            "ffmpeg" => ["ffmpeg", "mf", "nvenc", "other"],
            _ => ["nvenc", "mf", "ffmpeg", "other"]
        };

        var result = new List<(string Kind, IVideoFileWriterPlugin Plugin)>();
        foreach (var kind in order)
        {
            foreach (var p in all)
            {
                if (Classify(p) == kind)
                    result.Add((kind, p));
            }
        }
        return result;
    }

    private static int MakeEven(int value) => Math.Max(2, value & ~1);

    private static int GetChannelCount(IAudioStream stream)
    {
        if (stream is AudioStreamBase && AudioChannelProperty?.GetValue(stream) is int ch && ch is > 0 and <= 8)
            return ch;
        return 2;
    }

    private static (long FramesWritten, float SourcePeak) WriteResampledPcm16Wav(
        Stream fileStream,
        IAudioStream source,
        int sourceHz,
        int sourceChannels,
        double startSeconds,
        double durationSeconds,
        int targetHz,
        int targetChannels)
    {
        // Reserve standard 44-byte RIFF/WAVE PCM header; patched at the end.
        fileStream.Write(new byte[44]);

        source.Seek(TimeSpan.FromSeconds(Math.Max(0.0, startSeconds)));

        long totalSourceFramesRequested = Math.Max(1L, (long)Math.Round(durationSeconds * sourceHz));
        const int chunkFrames = 4096;
        float[] srcBuffer = new float[chunkFrames * sourceChannels];
        byte[] pcmBuffer = new byte[chunkFrames * targetChannels * sizeof(short)];

        double step = (double)sourceHz / targetHz;
        double nextOutputSourceFrame = 0.0;
        long totalSourceFramesRead = 0;
        long targetFramesWritten = 0;
        int pcmBytesBuffered = 0;
        float sourcePeak = 0f;

        float[] prevFrame = new float[targetChannels];
        float[] currFrame = new float[targetChannels];
        bool hasPrev = false;

        void FlushPcm()
        {
            if (pcmBytesBuffered > 0)
            {
                fileStream.Write(pcmBuffer, 0, pcmBytesBuffered);
                pcmBytesBuffered = 0;
            }
        }

        void EmitSample(double frac, float[] a, float[] b)
        {
            for (int c = 0; c < targetChannels; c++)
            {
                double s = a[c] + (b[c] - a[c]) * frac;
                if (double.IsNaN(s) || double.IsInfinity(s)) s = 0.0;
                s = Math.Clamp(s, -1.0, 1.0);
                short pcm = (short)Math.Round(s * 32767.0);
                pcmBuffer[pcmBytesBuffered++] = (byte)(pcm & 0xFF);
                pcmBuffer[pcmBytesBuffered++] = (byte)((pcm >> 8) & 0xFF);
            }
            targetFramesWritten++;
            if (pcmBytesBuffered >= pcmBuffer.Length - (targetChannels * sizeof(short)))
                FlushPcm();
        }

        void ReadTargetFrame(float[] src, int srcFrameIdx, float[] dst)
        {
            int baseIdx = srcFrameIdx * sourceChannels;
            if (targetChannels == 1)
            {
                float sum = 0f;
                for (int c = 0; c < sourceChannels; c++)
                    sum += src[baseIdx + c];
                dst[0] = sum / sourceChannels;
            }
            else if (sourceChannels == 1)
            {
                float mono = src[baseIdx];
                dst[0] = mono;
                dst[1] = mono;
            }
            else
            {
                dst[0] = src[baseIdx];
                dst[1] = src[baseIdx + 1];
            }
        }

        while (totalSourceFramesRead < totalSourceFramesRequested)
        {
            long remaining = totalSourceFramesRequested - totalSourceFramesRead;
            int framesToRead = (int)Math.Min(chunkFrames, remaining);
            int samplesToRead = framesToRead * sourceChannels;
            int readSamples = source.Read(srcBuffer, 0, samplesToRead);
            if (readSamples <= 0)
                break;

            int framesRead = readSamples / sourceChannels;
            if (framesRead <= 0)
                break;

            for (int s = 0; s < readSamples; s++)
            {
                float abs = Math.Abs(srcBuffer[s]);
                if (!float.IsNaN(abs) && abs > sourcePeak)
                    sourcePeak = abs;
            }

            for (int i = 0; i < framesRead; i++)
            {
                long absIndex = totalSourceFramesRead + i;
                ReadTargetFrame(srcBuffer, i, currFrame);

                if (!hasPrev)
                {
                    Array.Copy(currFrame, prevFrame, targetChannels);
                    hasPrev = true;
                }

                while (nextOutputSourceFrame <= absIndex)
                {
                    double frac = Math.Clamp(nextOutputSourceFrame - (absIndex - 1), 0.0, 1.0);
                    if (absIndex == 0)
                        EmitSample(0.0, currFrame, currFrame);
                    else
                        EmitSample(frac, prevFrame, currFrame);
                    nextOutputSourceFrame += step;
                }

                Array.Copy(currFrame, prevFrame, targetChannels);
            }

            totalSourceFramesRead += framesRead;
        }

        FlushPcm();

        long dataBytes = targetFramesWritten * targetChannels * sizeof(short);
        if (dataBytes > uint.MaxValue - 36)
            throw new InvalidOperationException("Exported WAV exceeds the 4GB RIFF limit.");

        fileStream.Seek(0, SeekOrigin.Begin);
        using var writer = new BinaryWriter(fileStream, System.Text.Encoding.ASCII, leaveOpen: true);
        writer.Write("RIFF"u8);
        writer.Write((uint)(36 + dataBytes));
        writer.Write("WAVE"u8);
        writer.Write("fmt "u8);
        writer.Write((uint)16);
        writer.Write((ushort)1); // PCM
        writer.Write((ushort)targetChannels);
        writer.Write((uint)targetHz);
        writer.Write((uint)(targetHz * targetChannels * sizeof(short)));
        writer.Write((ushort)(targetChannels * sizeof(short)));
        writer.Write((ushort)16);
        writer.Write("data"u8);
        writer.Write((uint)dataBytes);
        writer.Flush();

        return (targetFramesWritten, sourcePeak);
    }

    private static string ResolveOutputPath(
        string? requestedPath,
        string defaultExtension,
        string[] allowedExtensions,
        string defaultFileName)
    {
        if (string.IsNullOrWhiteSpace(requestedPath))
        {
            Directory.CreateDirectory(TempMediaDir);
            return Path.Combine(TempMediaDir, defaultFileName);
        }

        if (!Path.IsPathFullyQualified(requestedPath) || requestedPath.StartsWith(@"\\"))
            throw new ArgumentException("Supply a full path on a local drive.");

        string fullPath = Path.GetFullPath(requestedPath);
        string ext = Path.GetExtension(fullPath);
        if (!allowedExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase))
            throw new ArgumentException($"Output file extension must be one of: {string.Join(", ", allowedExtensions)} (got '{ext}').");

        string? dir = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
            throw new DirectoryNotFoundException($"Output directory does not exist: '{dir}'.");

        if (File.Exists(fullPath))
            throw new IOException($"Output file already exists: '{fullPath}'. Choose an unused path or omit FilePath.");

        return fullPath;
    }

    private static void WriteFileSafely(string outputPath, bool mustBeNew, Action<Stream> write)
    {
        FileMode mode = mustBeNew ? FileMode.CreateNew : FileMode.Create;
        using var fs = new FileStream(outputPath, mode, FileAccess.Write, FileShare.None);
        try
        {
            write(fs);
        }
        catch
        {
            fs.Dispose();
            try { File.Delete(outputPath); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            throw;
        }
    }

    private static void PruneTempMediaFiles()
    {
        try
        {
            if (!Directory.Exists(TempMediaDir)) return;
            var files = new DirectoryInfo(TempMediaDir)
                .EnumerateFiles()
                .Where(f => f.Extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
                    || f.Extension.Equals(".png", StringComparison.OrdinalIgnoreCase)
                    || f.Extension.Equals(".wav", StringComparison.OrdinalIgnoreCase)
                    || f.Extension.Equals(".mp4", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(f => f.CreationTimeUtc)
                .Skip(MaxTempMediaFiles)
                .ToArray();
            foreach (var file in files)
            {
                try { file.Delete(); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
