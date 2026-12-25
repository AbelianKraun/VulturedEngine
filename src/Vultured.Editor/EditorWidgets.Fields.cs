using System.Numerics;
using ImGuiNET;

namespace Vultured.Editor;

internal static partial class EditorWidgets
{
    private static string FieldId(string label, float minimumValueWidth = 0)
    {
        if (label.StartsWith("##", StringComparison.Ordinal)) return label;
        PropertyValue(label, minimumValueWidth: minimumValueWidth);
        return "##" + label;
    }

    internal static bool InputText(string label, ref string value, uint capacity, ImGuiInputTextFlags flags = ImGuiInputTextFlags.None)
    {
        var changed = ImGui.InputText(FieldId(label), ref value, capacity, flags);
        OutlineActiveField();
        return changed;
    }

    internal static bool InputTextWithHint(string id, string hint, ref string value, uint capacity,
        ImGuiInputTextFlags flags = ImGuiInputTextFlags.None)
    {
        var changed = ImGui.InputTextWithHint(id, hint, ref value, capacity, flags);
        OutlineActiveField();
        return changed;
    }

    internal static unsafe bool CommandInput(ref string query)
    {
        // Claim Up and Down for the result list without letting ImGui move focus out of the query.
        ImGui.SetNextItemWidth(-1);
        var enter = ImGui.InputTextWithHint("##query", "Find a command or shortcut", ref query, 128,
            ImGuiInputTextFlags.EnterReturnsTrue | ImGuiInputTextFlags.CallbackHistory, static _ => 0);
        OutlineActiveField();
        return enter;
    }

    internal static bool InputTextMultiline(string label, ref string value, uint capacity, Vector2 size)
    {
        var changed = ImGui.InputTextMultiline(FieldId(label), ref value, capacity, size);
        OutlineActiveField();
        return changed;
    }

    internal static bool CheckProperty(string label, ref bool value) => Toggle(FieldId(label), ref value);

    /// <summary>The side of a checkbox. It stays this size in every row, whatever the row's field height.</summary>
    private const float CheckboxSize = 16;

    /// <summary>
    /// A checkbox <see cref="CheckboxSize"/> wide, centred in a row one field high, with the visible part of
    /// <paramref name="label"/> after it. ImGui's checkbox is as tall as a field, so it would grow with the row's padding.
    /// </summary>
    internal static bool Toggle(string label, ref bool value)
    {
        var text = VisibleLabel(label);
        var box = CheckboxSize * Scale;
        var height = ImGui.GetFrameHeight();
        var textWidth = text.Length == 0 ? 0 : ImGui.GetStyle().ItemInnerSpacing.X + ImGui.CalcTextSize(text).X;
        // Gives the row the baseline of a field, so a label before the box and text after it line up with it.
        ImGui.AlignTextToFramePadding();
        var start = ImGui.GetCursorScreenPos();
        var changed = ImGui.InvisibleButton(label, new Vector2(box + textWidth, height), ImGuiButtonFlags.EnableNav);
        if (changed) value = !value;

        var draw = ImGui.GetWindowDrawList();
        var min = start + new Vector2(0, MathF.Round((height - box) / 2));
        var fill = value ? Color(ImGuiCol.SliderGrab) : Color(ImGuiCol.FrameBg);
        if (ImGui.IsItemActive()) fill = Color(ImGuiCol.HeaderActive);
        else if (ImGui.IsItemHovered()) fill = value ? Vector4.Lerp(fill, Vector4.One, .08f) : Color(ImGuiCol.HeaderHovered);
        var rounding = 3 * Scale;
        draw.AddRectFilled(min, min + new Vector2(box), ImGui.GetColorU32(fill), rounding);
        if (!value) draw.AddRect(min, min + new Vector2(box), ImGui.GetColorU32(ImGuiCol.ScrollbarGrab), rounding, ImDrawFlags.None, Scale);
        if (value) DrawCheckMark(draw, min, box, EditorPalette.PrimaryText(fill));
        if (text.Length > 0)
            draw.AddText(start + new Vector2(box + ImGui.GetStyle().ItemInnerSpacing.X, (height - ImGui.GetFontSize()) / 2),
                ImGui.GetColorU32(ImGuiCol.Text), text);
        return changed;
    }

    /// <summary>ImGui's check mark (RenderCheckMark), which ImGui.NET does not expose.</summary>
    private static void DrawCheckMark(ImDrawListPtr draw, Vector2 min, float box, Vector4 ink)
    {
        var pad = MathF.Max(1, MathF.Floor(box / 6));
        var size = box - 2 * pad;
        var thickness = MathF.Max(size / 5, 1);
        size -= thickness * .5f;
        var origin = min + new Vector2(pad + thickness * .25f);
        var third = size / 3;
        var bottom = origin + new Vector2(third, size - third * .5f);
        draw.PathLineTo(bottom - new Vector2(third, third));
        draw.PathLineTo(bottom);
        draw.PathLineTo(bottom + new Vector2(third * 2, -third * 2));
        draw.PathStroke(ImGui.GetColorU32(ink), ImDrawFlags.None, thickness);
    }

    internal static bool InputInt(string label, ref int value)
    {
        var id = FieldId(label);
        ImGui.PushFont(EditorFonts.Mono);
        var changed = ImGui.InputInt(id, ref value, 0);
        ImGui.PopFont();
        OutlineActiveField();
        return changed;
    }

    internal static bool DragInt(string label, ref int value, float speed, int min = 0, int max = 0, string format = "%d",
        ImGuiSliderFlags flags = ImGuiSliderFlags.None)
    {
        var id = FieldId(label);
        ImGui.PushFont(EditorFonts.Mono);
        var changed = ImGui.DragInt(id, ref value, speed, min, max, format, flags);
        ImGui.PopFont();
        OutlineActiveField();
        return changed;
    }

    /// <summary>0 for the negative numbers that a field with three digits would show as -0.000.</summary>
    internal static float ShownZero(float value) => value is <= 0 and > -0.0005f ? 0 : value;

    /// <summary>What an edit of one number of a vector stores: the others stay as they were, also when the field showed them as 0.</summary>
    internal static Vector4 Written(Vector4 own, Vector4 edited)
    {
        for (var axis = 0; axis < 4; axis++)
            if (edited[axis] == ShownZero(own[axis])) edited[axis] = own[axis];
        return edited;
    }

    internal static bool DragFloat(string label, ref float value, float speed, float min = 0, float max = 0,
        string format = "%.3f", ImGuiSliderFlags flags = ImGuiSliderFlags.None)
    {
        var id = FieldId(label);
        var shown = format == "%.3f" ? ShownZero(value) : value;
        ImGui.PushFont(EditorFonts.Mono);
        var changed = ImGui.DragFloat(id, ref shown, speed, min, max, format, flags);
        ImGui.PopFont();
        if (changed) value = shown;
        OutlineActiveField();
        return changed;
    }

    internal static bool DragFloat2(string label, ref Vector2 value, float speed, float min = 0, float max = 0,
        ImGuiSliderFlags flags = ImGuiSliderFlags.None)
    {
        var id = FieldId(label);
        var shown = new Vector2(ShownZero(value.X), ShownZero(value.Y));
        ImGui.PushFont(EditorFonts.Mono);
        var changed = ImGui.DragFloat2(id, ref shown, speed, min, max, "%.3f", flags);
        ImGui.PopFont();
        if (changed) value = Written(new(value, 0, 0), new(shown, 0, 0)).AsVector2();
        OutlineActiveField();
        return changed;
    }

    internal static bool DragFloat3(string label, ref Vector3 value, float speed, float min = 0, float max = 0)
    {
        var id = FieldId(label, Vector3Width);
        var shown = new Vector3(ShownZero(value.X), ShownZero(value.Y), ShownZero(value.Z));
        ImGui.PushFont(EditorFonts.Mono);
        var changed = ImGui.DragFloat3(id, ref shown, speed, min, max);
        ImGui.PopFont();
        if (changed) value = Written(new(value, 0), new(shown, 0)).AsVector3();
        OutlineActiveField();
        return changed;
    }

    internal static bool DragFloat4(string label, ref Vector4 value, float speed, float min = 0, float max = 0)
    {
        var id = FieldId(label, 224);
        var shown = new Vector4(ShownZero(value.X), ShownZero(value.Y), ShownZero(value.Z), ShownZero(value.W));
        ImGui.PushFont(EditorFonts.Mono);
        var changed = ImGui.DragFloat4(id, ref shown, speed, min, max);
        ImGui.PopFont();
        if (changed) value = Written(value, shown);
        OutlineActiveField();
        return changed;
    }

    internal static bool SliderFloat(string label, ref float value, float min, float max)
    {
        var changed = ImGui.SliderFloat(FieldId(label), ref value, min, max);
        NoteBegun();
        return changed;
    }

    internal static bool ColorEdit3(string label, ref Vector3 value, ImGuiColorEditFlags flags = ImGuiColorEditFlags.None)
    {
        var color = new Vector4(value, 1);
        if (!ColorField(label, ref color, flags | ImGuiColorEditFlags.NoAlpha)) return false;
        value = new Vector3(color.X, color.Y, color.Z);
        return true;
    }

    internal static bool ColorEdit4(string label, ref Vector4 value, ImGuiColorEditFlags flags = ImGuiColorEditFlags.None) =>
        ColorField(label, ref value, flags);

    /// <summary>A swatch as wide as a field that opens a picker, so a color never squeezes four numbers into a narrow inspector.</summary>
    private static bool ColorField(string label, ref Vector4 value, ImGuiColorEditFlags flags)
    {
        var id = FieldId(label);
        var size = new Vector2(ImGui.CalcItemWidth(), ImGui.GetFrameHeight());
        if (ImGui.ColorButton(id, value, (flags & ImGuiColorEditFlags.NoAlpha) | ImGuiColorEditFlags.AlphaPreviewHalf, size))
            ImGui.OpenPopup(id + "Picker");
        OutlineActiveField();
        if (!BeginPopup(id + "Picker")) return false;
        var changed = ImGui.ColorPicker4("##picker", ref value, flags | ImGuiColorEditFlags.AlphaBar);
        NoteBegun();
        ImGui.EndPopup();
        return changed;
    }


    /// <summary>
    /// A bit mask as a combo of named toggles, so masks read the same everywhere: the preview names the set bits
    /// instead of showing the raw number.
    /// </summary>
    internal static bool MaskCombo(string label, ref uint mask, int bits, Func<int, string> name)
    {
        if (!BeginCombo(label, MaskSummary(mask, bits, name))) return false;
        var before = mask;
        for (var bit = 0; bit < bits; bit++)
        {
            var on = (mask & (1u << bit)) != 0;
            if (Toggle($"{name(bit)}##bit{bit}", ref on)) mask ^= 1u << bit;
        }
        ImGui.EndCombo();
        return mask != before;
    }

    /// <summary>"Everything", "Nothing", the names of up to two set bits, or how many are set.</summary>
    internal static string MaskSummary(uint mask, int bits, Func<int, string> name)
    {
        var all = bits >= 32 ? uint.MaxValue : (1u << bits) - 1;
        mask &= all;
        if (mask == all) return "Everything";
        if (mask == 0) return "Nothing";
        var set = Enumerable.Range(0, bits).Where(bit => (mask & (1u << bit)) != 0).ToArray();
        return set.Length <= 2 ? string.Join(", ", set.Select(name)) : $"{set.Length} of {bits}";
    }

    /// <summary>Ray tracing visibility groups: an instance is hit when its mask shares a bit with the scene's ray mask.</summary>
    internal static string RayGroup(int bit) => $"Ray group {bit + 1}";

    /// <summary>A rotation shown as Euler angles in degrees (X pitch, Y yaw, Z roll), edited without exposing the quaternion.</summary>
    internal static bool RotationField(string label, ref Quaternion rotation)
    {
        var field = ImGui.GetID(label);
        var degrees = ShownEuler(field, rotation);
        if (!DragFloat3(label, ref degrees, 0.5f)) return false;
        KeepEuler(field, degrees);
        rotation = FromEulerDegrees(degrees);
        return true;
    }

    /// <summary>The angles last written in each rotation field. A quaternion only gives back a pitch from -90 to 90.</summary>
    private static readonly Dictionary<uint, Vector3> _writtenEuler = [];

    /// <summary>The angles to show in a field: those written there while they still make the rotation, or else its own.</summary>
    internal static Vector3 ShownEuler(uint field, Quaternion rotation)
    {
        if (!_writtenEuler.TryGetValue(field, out var written)) return EulerDegrees(rotation);
        if (MakesRotation(written, rotation)) return written;
        _writtenEuler.Remove(field);
        return EulerDegrees(rotation);
    }

    internal static void KeepEuler(uint field, Vector3 degrees) => _writtenEuler[field] = degrees;

    internal static bool MakesRotation(Vector3 degrees, Quaternion rotation)
    {
        var made = FromEulerDegrees(degrees);
        // Some 0.0005 degrees. A quaternion and its negative are the same rotation.
        return MathF.Min((made - rotation).Length(), (made + rotation).Length()) < 4e-6f;
    }

    internal static Vector3 EulerDegrees(Quaternion q)
    {
        // Inverse of Quaternion.CreateFromYawPitchRoll: X is pitch, Y is yaw, Z is roll.
        var sinPitch = 2 * (q.W * q.X - q.Y * q.Z);
        var pitch = MathF.Abs(sinPitch) >= 1 ? MathF.CopySign(MathF.PI / 2, sinPitch) : MathF.Asin(sinPitch);
        var yaw = MathF.Atan2(2 * (q.W * q.Y + q.X * q.Z), 1 - 2 * (q.X * q.X + q.Y * q.Y));
        var roll = MathF.Atan2(2 * (q.W * q.Z + q.X * q.Y), 1 - 2 * (q.X * q.X + q.Z * q.Z));
        return new Vector3(float.RadiansToDegrees(pitch), float.RadiansToDegrees(yaw), float.RadiansToDegrees(roll));
    }

    internal static Quaternion FromEulerDegrees(Vector3 degrees) => Quaternion.CreateFromYawPitchRoll(
        float.DegreesToRadians(degrees.Y), float.DegreesToRadians(degrees.X), float.DegreesToRadians(degrees.Z));
}
