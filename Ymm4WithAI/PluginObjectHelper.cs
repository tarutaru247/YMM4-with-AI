using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Windows.Media;
using YukkuriMovieMaker.Commons;
using YukkuriMovieMaker.Plugin;
using YukkuriMovieMaker.Plugin.Brush;
using YukkuriMovieMaker.Plugin.Effects;
using YukkuriMovieMaker.Plugin.Shape;
using YukkuriMovieMaker.Plugin.Transition;
using YmmBrush = YukkuriMovieMaker.Plugin.Brush.Brush;

namespace Ymm4WithAI;

internal static class PluginObjectHelper
{
    private static readonly HashSet<string> IgnoredPropertyNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "HasErrors", "Label", "Description", "PresetDummy", "SetToDefaultDummy",
        "KeyFrames", "SharedData", "IsExoShapeSupported", "IsExoMaskSupported"
    };

    public static object DescribePlugins(string? kind)
    {
        string filter = (kind ?? string.Empty).Trim().ToLowerInvariant();
        var result = new Dictionary<string, object>();

        if (filter is "" or "all" or "shapes" or "shape")
        {
            result["shapes"] = PluginLoader.ShapePlugins.Select(p =>
            {
                IShapeParameter? sample = null;
                try { sample = p.CreateShapeParameter(null); } catch { }
                return new
                {
                    name = p.Name,
                    typeName = p.GetType().Name,
                    group = p.DefaultGroupName,
                    properties = sample is null ? Array.Empty<object>() : DescribeEditableSchema(sample)
                };
            }).ToArray();
        }
        if (filter is "" or "all" or "transitions" or "transition")
        {
            result["transitions"] = PluginLoader.TransitionPlugins.Select(p =>
            {
                ITransitionParameter? sample = null;
                try { sample = p.CreateTransitionParameter(); } catch { }
                return new
                {
                    name = p.Name,
                    typeName = p.GetType().Name,
                    group = p.DefaultGroupName,
                    properties = sample is null ? Array.Empty<object>() : DescribeEditableSchema(sample)
                };
            }).ToArray();
        }
        if (filter is "" or "all" or "video-effects" or "videoeffects" or "video")
        {
            result["videoEffects"] = PluginLoader.VideoEffects.Select(type =>
            {
                IVideoEffect? sample = null;
                try { sample = Activator.CreateInstance(type) as IVideoEffect; } catch { }
                return new
                {
                    name = sample?.Label ?? type.Name,
                    typeName = type.Name,
                    properties = sample is null ? Array.Empty<object>() : DescribeEditableSchema(sample)
                };
            }).ToArray();
        }
        if (filter is "" or "all" or "audio-effects" or "audioeffects" or "audio")
        {
            result["audioEffects"] = PluginLoader.AudioEffects.Select(type =>
            {
                IAudioEffect? sample = null;
                try { sample = Activator.CreateInstance(type) as IAudioEffect; } catch { }
                return new
                {
                    name = sample?.Label ?? type.Name,
                    typeName = type.Name,
                    properties = sample is null ? Array.Empty<object>() : DescribeEditableSchema(sample)
                };
            }).ToArray();
        }

        if (result.Count == 0)
            throw new ArgumentException("Kind must be one of: all, shapes, transitions, video-effects, audio-effects.");

        return result;
    }

    public static IShapePlugin FindShapePlugin(string name)
    {
        var plugin = PluginLoader.ShapePlugins.FirstOrDefault(p =>
            string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(p.GetType().Name, name, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(p.GetType().FullName, name, StringComparison.OrdinalIgnoreCase));
        return plugin ?? throw new ArgumentException($"Shape plugin '{name}' was not found. Call plugins -Kind shapes to list available shapes.");
    }

    public static ITransitionPlugin FindTransitionPlugin(string name)
    {
        var plugin = PluginLoader.TransitionPlugins.FirstOrDefault(p =>
            string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(p.GetType().Name, name, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(p.GetType().FullName, name, StringComparison.OrdinalIgnoreCase));
        return plugin ?? throw new ArgumentException($"Transition plugin '{name}' was not found. Call plugins -Kind transitions to list available transitions.");
    }

    public static IVideoEffect? TryCreateVideoEffect(string name)
    {
        foreach (var type in PluginLoader.VideoEffects)
        {
            if (string.Equals(type.Name, name, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(type.FullName, name, StringComparison.OrdinalIgnoreCase))
                return Activator.CreateInstance(type) as IVideoEffect;
        }
        foreach (var type in PluginLoader.VideoEffects)
        {
            try
            {
                if (Activator.CreateInstance(type) is IVideoEffect instance &&
                    string.Equals(instance.Label, name, StringComparison.OrdinalIgnoreCase))
                    return instance;
            }
            catch { }
        }
        return null;
    }

    public static IAudioEffect? TryCreateAudioEffect(string name)
    {
        foreach (var type in PluginLoader.AudioEffects)
        {
            if (string.Equals(type.Name, name, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(type.FullName, name, StringComparison.OrdinalIgnoreCase))
                return Activator.CreateInstance(type) as IAudioEffect;
        }
        foreach (var type in PluginLoader.AudioEffects)
        {
            try
            {
                if (Activator.CreateInstance(type) is IAudioEffect instance &&
                    string.Equals(instance.Label, name, StringComparison.OrdinalIgnoreCase))
                    return instance;
            }
            catch { }
        }
        return null;
    }

    public static object[] DescribeEditableSchema(object target)
    {
        var list = new List<object>();
        foreach (var prop in target.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!IsSupportedProperty(prop)) continue;
            string kind = prop.PropertyType switch
            {
                var t when t == typeof(Animation) => "number",
                var t when t == typeof(Color) => "color",
                var t when t == typeof(YmmBrush) => "color",
                var t when t == typeof(bool) => "boolean",
                var t when t == typeof(int) => "integer",
                var t when t == typeof(double) || t == typeof(float) => "number",
                var t when t == typeof(string) => "string",
                var t when t.IsEnum => $"enum({string.Join("|", Enum.GetNames(t))})",
                _ => prop.PropertyType.Name
            };
            list.Add(new { name = prop.Name, type = kind });
        }
        return [.. list];
    }

    public static Dictionary<string, object?> ReadObjectProperties(object target)
    {
        var dict = new Dictionary<string, object?>();
        foreach (var prop in target.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!IsSupportedProperty(prop)) continue;
            object? val;
            try { val = prop.GetValue(target); }
            catch { continue; }

            if (val is Animation anim) dict[prop.Name] = anim.GetFirstValue();
            else if (val is Color c) dict[prop.Name] = FormatColor(c);
            else if (val is YmmBrush b) dict[prop.Name] = b.IsSolidColorBrushParameter() ? FormatColor(b.GetSolidColorBrushColor()) : b.Type?.Name;
            else if (val is Enum e) dict[prop.Name] = e.ToString();
            else if (val is bool or int or double or float or string) dict[prop.Name] = val;
        }
        return dict;
    }

    public static bool TryApplyObjectProperty(object target, string rawKey, JsonElement value)
    {
        var prop = target.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .FirstOrDefault(p => string.Equals(p.Name, rawKey, StringComparison.OrdinalIgnoreCase) && IsSupportedProperty(p));
        if (prop is null) return false;

        var type = prop.PropertyType;
        if (type == typeof(Animation))
        {
            if (prop.GetValue(target) is not Animation anim) return false;
            anim.SetFirstValue(ReadDouble(rawKey, value));
            return true;
        }
        if (type == typeof(YmmBrush))
        {
            if (prop.GetValue(target) is not YmmBrush brush) return false;
            ApplySolidColorToBrush(brush, rawKey, value);
            return true;
        }
        if (!prop.CanWrite) return false;

        if (type == typeof(Color))
        {
            prop.SetValue(target, ReadColor(rawKey, value));
            return true;
        }
        if (type == typeof(bool))
        {
            prop.SetValue(target, ReadBool(rawKey, value));
            return true;
        }
        if (type == typeof(int))
        {
            prop.SetValue(target, ReadInt(rawKey, value));
            return true;
        }
        if (type == typeof(double))
        {
            prop.SetValue(target, ReadDouble(rawKey, value));
            return true;
        }
        if (type == typeof(float))
        {
            prop.SetValue(target, (float)ReadDouble(rawKey, value));
            return true;
        }
        if (type == typeof(string))
        {
            prop.SetValue(target, ReadString(rawKey, value, allowEmpty: true));
            return true;
        }
        if (type.IsEnum)
        {
            string raw = ReadString(rawKey, value);
            if (!Enum.TryParse(type, raw, ignoreCase: true, out var parsed) || parsed is null || !Enum.IsDefined(type, parsed))
                throw new ArgumentException($"Property '{rawKey}' must be one of: {string.Join(", ", Enum.GetNames(type))}.");
            prop.SetValue(target, parsed);
            return true;
        }
        return false;
    }

    private static void ApplySolidColorToBrush(YmmBrush brush, string rawKey, JsonElement value)
    {
        var color = ReadColor(rawKey, value);
        if (!brush.IsSolidColorBrushParameter())
        {
            var solidPlugin = PluginLoader.BrushPlugins.FirstOrDefault(p =>
                p.GetType().Name.Contains("SolidColor", StringComparison.OrdinalIgnoreCase));
            if (solidPlugin is not null)
            {
                brush.Type = solidPlugin.GetType();
                brush.Parameter = solidPlugin.CreateBrushParameter();
            }
        }
        var colorProp = brush.Parameter?.GetType().GetProperty("Color", BindingFlags.Public | BindingFlags.Instance);
        if (colorProp is null || !colorProp.CanWrite || colorProp.PropertyType != typeof(Color))
            throw new InvalidOperationException($"Brush property '{rawKey}' does not expose a writable solid Color.");
        colorProp.SetValue(brush.Parameter, color);
    }

    private static bool IsSupportedProperty(PropertyInfo prop)
    {
        if (!prop.CanRead || prop.GetIndexParameters().Length > 0) return false;
        if (IgnoredPropertyNames.Contains(prop.Name)) return false;
        if (prop.IsDefined(typeof(ObsoleteAttribute)) ||
            prop.IsDefined(typeof(Newtonsoft.Json.JsonIgnoreAttribute)) ||
            prop.IsDefined(typeof(System.Text.Json.Serialization.JsonIgnoreAttribute)))
            return false;
        var t = prop.PropertyType;
        if (t == typeof(Animation) || t == typeof(YmmBrush)) return true;
        if (!prop.CanWrite) return false;
        return t == typeof(Color) || t == typeof(bool) || t == typeof(int) || t == typeof(double) || t == typeof(float) || t == typeof(string) || t.IsEnum;
    }

    public static double ReadDouble(string key, JsonElement value)
    {
        double number = value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetDouble(out double d) => d,
            JsonValueKind.String when double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) => d,
            _ => throw new ArgumentException($"Property '{key}' must be a number.")
        };
        if (!double.IsFinite(number))
            throw new ArgumentException($"Property '{key}' must be a finite number.");
        return number;
    }

    public static double ReadNonnegativeDouble(string key, JsonElement value)
    {
        double number = ReadDouble(key, value);
        if (number < 0)
            throw new ArgumentException($"Property '{key}' must be nonnegative.");
        return number;
    }

    public static int ReadInt(string key, JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Number when value.TryGetInt32(out int i) => i,
        JsonValueKind.String when int.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int i) => i,
        _ => throw new ArgumentException($"Property '{key}' must be an integer.")
    };

    public static bool ReadBool(string key, JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.String when bool.TryParse(value.GetString(), out bool b) => b,
        _ => throw new ArgumentException($"Property '{key}' must be a boolean.")
    };

    public static string ReadString(string key, JsonElement value, bool allowEmpty = false)
    {
        if (value.ValueKind != JsonValueKind.String)
            throw new ArgumentException($"Property '{key}' must be a string.");
        string s = value.GetString() ?? string.Empty;
        if (!allowEmpty && string.IsNullOrWhiteSpace(s))
            throw new ArgumentException($"Property '{key}' must not be blank.");
        return s;
    }

    public static Color ReadColor(string key, JsonElement value)
    {
        string raw = ReadString(key, value);
        try
        {
            if (ColorConverter.ConvertFromString(raw) is Color color)
                return color;
        }
        catch (FormatException)
        {
        }
        throw new ArgumentException($"Property '{key}' must be a valid color such as #RRGGBB or #AARRGGBB.");
    }

    public static TEnum ReadEnum<TEnum>(string key, JsonElement value) where TEnum : struct, Enum
    {
        string raw = ReadString(key, value);
        if (Enum.TryParse<TEnum>(raw, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed))
            return parsed;
        throw new ArgumentException($"Property '{key}' must be one of: {string.Join(", ", Enum.GetNames<TEnum>())}.");
    }

    public static string FormatColor(Color c) =>
        c.A == 255 ? $"#{c.R:X2}{c.G:X2}{c.B:X2}" : $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";
}
