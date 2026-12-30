using System.Collections.Immutable;
using System.Numerics;
using System.Reflection;
using System.Text.Json;
using YukkuriMovieMaker.Commons;
using YukkuriMovieMaker.Project.Items;
using static Ymm4WithAI.PluginObjectHelper;

namespace Ymm4WithAI;

internal sealed partial class TimelineEditor
{
    private static Dictionary<string, Animation> AnimationTracks(IItem item, EditRequest request)
    {
        var tracks = new Dictionary<string, Animation>(StringComparer.OrdinalIgnoreCase);
        void Collect(object? source, string prefix = "")
        {
            if (source is null) return;
            foreach (var p in source.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
                if (p.PropertyType == typeof(Animation) && p.GetIndexParameters().Length == 0 &&
                    p.GetMethod?.IsPublic == true && !p.IsDefined(typeof(ObsoleteAttribute)) &&
                    p.GetValue(source) is Animation a)
                    tracks.TryAdd(prefix + p.Name, a);
        }

        if (request.EffectIndex is int index)
        {
            string target = ResolveExistingEffectTarget(item, request.EffectTarget);
            object? effect = target == "audio" ? GetAudioEffects(item).ElementAtOrDefault(index)
                : GetVideoEffects(item, target).ElementAtOrDefault(index);
            Collect(effect ?? throw new ArgumentException("EffectIndex is out of range."));
        }
        else
        {
            if (request.EffectTarget != null) throw new ArgumentException("Specify EffectIndex with EffectTarget.");
            Collect(item);
            Collect(item switch
            {
                ShapeItem s => s.ShapeParameter,
                EffectItem e => e.ShapeParameter,
                TransitionItem t => t.TransitionParameter,
                TachieItem t => t.TachieItemParameter,
                TachieFaceItem f => f.TachieFaceParameter,
                _ => null
            }, "Parameter.");
        }
        return tracks;
    }

    private static bool UsesPoints(AnimationType type) => type is not
        (AnimationType.なし or AnimationType.移動量指定 or AnimationType.反復移動 or AnimationType.ランダム移動);

    private static bool UsesBezier(AnimationType type) =>
        type is AnimationType.Linear_Bezier or AnimationType.Interpolation_Bezier;

    private static float[] Coordinates(Vector2 v) => [v.X, v.Y];

    private static Vector2 ReadVector(string key, JsonElement field)
    {
        if (field.ValueKind != JsonValueKind.Array || field.GetArrayLength() != 2)
            throw new ArgumentException($"{key} requires [x,y].");
        var v = new Vector2((float)ReadDouble(key, field[0]), (float)ReadDouble(key, field[1]));
        if (!float.IsFinite(v.X) || !float.IsFinite(v.Y))
            throw new ArgumentException($"{key} coordinates must be finite floats.");
        return v;
    }

    // Work on detached points so a bad handle cannot partially change the live curve.
    private static ImmutableList<BezierAnimationPoint>? ReadCurve(BezierAnimation curve,
        Dictionary<string, JsonElement> patch)
    {
        bool replace = patch.Remove("BezierPoints", out var list);
        bool edit = patch.Remove("BezierPoint", out var single);
        if (!replace && !edit) return null;
        if (replace && (edit || list.ValueKind != JsonValueKind.Array || list.GetArrayLength() < 2))
            throw new ArgumentException("Supply BezierPoints with at least two anchors or a single BezierPoint.");

        var points = replace ? ImmutableList.CreateBuilder<BezierAnimationPoint>() : curve.Points.ToBuilder();
        IEnumerable<JsonElement> entries = replace ? list.EnumerateArray() : [single];
        foreach (var entry in entries)
        {
            if (entry.ValueKind != JsonValueKind.Object) throw new ArgumentException("Expected a Bezier point object.");
            var fields = entry.EnumerateObject().ToDictionary(p => p.Name, p => p.Value, StringComparer.OrdinalIgnoreCase);
            int index = points.Count;
            if (edit)
            {
                if (!fields.Remove("Index", out var id) || (index = ReadInt("Index", id)) < 0 || index >= points.Count)
                    throw new ArgumentException("Expected an existing zero-based BezierPoint Index.");
                if (fields.Count == 0) throw new ArgumentException("Specify a point or handle to edit.");
            }
            else if (!fields.ContainsKey("Point")) throw new ArgumentException("Each anchor needs Point.");

            var p = edit ? points[index].GetClone() : new BezierAnimationPoint(Vector2.Zero, Vector2.Zero, Vector2.Zero);
            if (fields.Remove("Point", out var anchor)) p.Point = ReadVector("Point", anchor);
            if (fields.Remove("ControlPoint1", out var incoming)) p.ControlPoint1 = ReadVector("ControlPoint1", incoming);
            if (fields.Remove("ControlPoint2", out var outgoing)) p.ControlPoint2 = ReadVector("ControlPoint2", outgoing);
            if (fields.Count > 0) throw new ArgumentException($"Unknown Bezier field: {fields.Keys.First()}");
            if (edit) points[index] = p;
            else points.Add(p);
        }

        if (points[0].Point != Vector2.Zero || points[^1].Point != Vector2.One)
            throw new ArgumentException("The curve must run from [0,0] to [1,1].");
        for (int i = 1; i < points.Count; i++)
        {
            var left = points[i - 1];
            var right = points[i];
            float width = right.Point.X - left.Point.X;
            if (width <= 0 || left.ControlPoint2.X < 0 || left.ControlPoint2.X > width ||
                right.ControlPoint1.X > 0 || -right.ControlPoint1.X > width)
                throw new ArgumentException("Anchor times must increase and relative handles must stay within their segment.");
        }
        return points.ToImmutable();
    }

    private async Task<object> AnimationAsync(EditRequest request)
    {
        var item = FindItem(request.ItemId);
        var tracks = AnimationTracks(item, request);
        if (request.PropertyName is null && request.Command == "get-animation")
            return new { request.ItemId, item.Length, properties = tracks.Keys, types = Enum.GetNames<AnimationType>() };
        if (!tracks.TryGetValue(request.PropertyName ?? "", out var a))
            throw new ArgumentException("Unknown PropertyName. List tracks with get-animation.");
        if (request.Command == "set-animation")
        {
            if (item.IsLocked) throw new InvalidOperationException("The item is locked.");
            if (request.Properties is not { Count: > 0 } patch)
                throw new ArgumentException("Supply animation Properties.");
            await PatchAnimationAsync(a, item.Length, new(patch, StringComparer.OrdinalIgnoreCase));
            History.Record();
        }

        var frames = a.KeyFrames?.Frames ?? [];
        var values = a.ActiveValues.Select(v => v.Value).ToArray();
        bool usesPoints = UsesPoints(a.AnimationType);
        return new
        {
            request.ItemId, request.PropertyName, request.EffectIndex, request.EffectTarget, item.Length,
            type = a.AnimationType.ToString(), from = values[0], to = values.Length > 1 ? values[^1] : (double?)null,
            frames, usesPoints,
            span = a.AnimationType == AnimationType.反復移動 ? a.Span : (double?)null,
            isQuadratic = UsesBezier(a.AnimationType) ? a.Bezier.IsQuadratic : (bool?)null,
            bezierPoints = UsesBezier(a.AnimationType) ? a.Bezier.Points.Select(p => new
            {
                point = Coordinates(p.Point),
                controlPoint1 = Coordinates(p.ControlPoint1),
                controlPoint2 = Coordinates(p.ControlPoint2)
            }).ToArray() : null,
            points = usesPoints ? frames.Zip(values.Skip(1).SkipLast(1), (frame, value) => new { frame, value }).ToArray() : []
        };
    }

    private static async Task PatchAnimationAsync(Animation a, int length, Dictionary<string, JsonElement> patch)
    {
        var keys = a.KeyFrames ?? throw new InvalidOperationException("Animation has no attached keyframe list.");
        int Frame(JsonElement field)
        {
            int f = ReadInt("Frame", field);
            return f > 0 && f < length ? f : throw new ArgumentException("Expected 0 < local frame < item length.");
        }
        double Value(JsonElement field)
        {
            double v = ReadDouble("Value", field);
            return v >= a.MinValue && v <= a.MaxValue ? v : throw new ArgumentException("Value outside animation limits.");
        }
        static Dictionary<string, JsonElement> Pair(JsonElement element, string second)
        {
            if (element.ValueKind == JsonValueKind.Object)
            {
                var fields = element.EnumerateObject().ToDictionary(p => p.Name, p => p.Value, StringComparer.OrdinalIgnoreCase);
                if (fields.Count == 2 && fields.ContainsKey("Frame") && fields.ContainsKey(second)) return fields;
            }
            throw new ArgumentException($"Expected {{Frame,{second}}}.");
        }

        // Frame positions belong to the whole item. Never rebuild the list for a value edit.
        if (patch.Count == 1 && patch.TryGetValue("RemoveFrame", out var remove))
        {
            int frame = Frame(remove);
            if (!keys.Frames.Contains(frame)) throw new ArgumentException("No such intermediate frame.");
            keys.Remove(frame);
            return;
        }
        if (patch.Count == 1 && patch.TryGetValue("MoveFrame", out var move))
        {
            var pair = Pair(move, "NewFrame");
            int index = keys.Frames.IndexOf(Frame(pair["Frame"])), next = Frame(pair["NewFrame"]);
            if (index < 0 || (index > 0 && next <= keys.Frames[index - 1]) ||
                (index + 1 < keys.Count && next >= keys.Frames[index + 1]))
                throw new ArgumentException("Move an existing frame without crossing its neighbors.");
            keys.SetFrame(index, next);
            return;
        }

        var type = a.AnimationType;
        if (patch.Remove("Type", out var mode))
        {
            string name = ReadString("Type", mode);
            if (!Enum.GetNames<AnimationType>().Contains(name, StringComparer.OrdinalIgnoreCase))
                throw new ArgumentException("Unknown animation Type. List types with get-animation.");
            type = Enum.Parse<AnimationType>(name, true);
        }
        double? span = patch.Remove("Span", out var period) ? ReadDouble("Span", period) : null;
        if (span.HasValue && (type != AnimationType.反復移動 || span <= 0))
            throw new ArgumentException("Span requires 反復移動 and a positive period in seconds.");
        bool? quadratic = patch.Remove("IsQuadratic", out var order) ? ReadBool("IsQuadratic", order) : null;
        var curve = ReadCurve(a.Bezier, patch);
        if ((curve != null || quadratic.HasValue) && !UsesBezier(type))
            throw new ArgumentException("Bezier controls require Linear_Bezier or Interpolation_Bezier.");

        double? from = patch.Remove("From", out var start) ? Value(start) : null;
        double? to = patch.Remove("To", out var end) ? Value(end) : null;
        var points = new SortedDictionary<int, double>();
        if (patch.Remove("Points", out var list))
        {
            if (!UsesPoints(type) || list.ValueKind != JsonValueKind.Array || list.GetArrayLength() == 0)
                throw new ArgumentException("Points requires a nonempty array and a compatible Type such as 直線移動.");
            foreach (var entry in list.EnumerateArray())
            {
                var pair = Pair(entry, "Value");
                if (!points.TryAdd(Frame(pair["Frame"]), Value(pair["Value"])))
                    throw new ArgumentException("Duplicate frame.");
            }
        }
        if (patch.Count > 0) throw new ArgumentException($"Unknown or incompatible key: {patch.Keys.First()}");
        if (type == AnimationType.なし && to.HasValue) throw new ArgumentException("To requires an animated Type.");

        // YMM4 allocates the endpoint and intermediate values at EndEditAsync.
        if (type != a.AnimationType)
        {
            a.BeginEdit();
            try { a.AnimationType = type; }
            finally { await a.EndEditAsync(); }
        }
        if (span.HasValue) a.Span = span.Value;
        if (quadratic.HasValue) a.Bezier.IsQuadratic = quadratic.Value;
        if (curve != null) a.Bezier.Points = curve;
        foreach (int frame in points.Keys)
            if (!keys.Frames.Contains(frame)) keys.Insert(frame);
        var values = a.ActiveValues.ToArray();
        if (from.HasValue) values[0].Value = from.Value;
        if (to.HasValue) values[^1].Value = to.Value;
        foreach (var (frame, value) in points)
            values[keys.Frames.IndexOf(frame) + 1].Value = value;
    }
}
