using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

namespace FrenzyTweaks.Windows;

/// <summary>
/// PetFrenzy / FateFrenzy-style sidebar navigation item with FontAwesome icon,
/// electric-yellow active bar, subtle royal-purple glow, and live status dot.
/// </summary>
public static class SidebarTab
{
    public static readonly Vector4 SidebarBg = new(0.075f, 0.032f, 0.140f, 0.98f); // #130824
    public static readonly Vector4 TopBarBg  = new(0.068f, 0.028f, 0.128f, 0.99f); // #110721
    public static readonly Vector4 WindowBg  = new(0.055f, 0.024f, 0.105f, 0.98f); // #0E061B
    public static readonly Vector4 Hairline  = new(0.780f, 0.620f, 1.000f, 0.12f);

    public static void DrawSectionHeader(string text)
    {
        var scale = ImGuiHelpers.GlobalScale;
        ImGui.Dummy(new Vector2(0f, 4f * scale));
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 10f * scale);
        ImGui.TextColored(new Vector4(0.58f, 0.52f, 0.72f, 1f), text);
        ImGui.Dummy(new Vector2(0f, 2f * scale));
    }

    public static void DrawAmbientDotGrid(ImDrawListPtr dl, Vector2 min, Vector2 max)
    {
        var step = 18f * ImGuiHelpers.GlobalScale;
        var col = Theme.Rgba(0.72f, 0.52f, 1.00f, 0.055f);
        for (var y = min.Y + step * 0.5f; y < max.Y; y += step)
        {
            for (var x = min.X + step * 0.5f; x < max.X; x += step)
            {
                dl.AddCircleFilled(new Vector2(x, y), 1.0f, col);
            }
        }
    }

    public static bool Draw(string label, FontAwesomeIcon icon, bool selected, bool isActiveModule = false)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var height = 34f * scale;
        var width = ImGui.GetContentRegionAvail().X;

        var origin = ImGui.GetCursorScreenPos();
        var end = origin + new Vector2(width, height);
        var dl = ImGui.GetWindowDrawList();
        var hovered = ImGui.IsMouseHoveringRect(origin, end);

        if (selected)
        {
            var bg = new Vector4(Theme.PurpleMain.X, Theme.PurpleMain.Y, Theme.PurpleMain.Z, 0.38f);
            dl.AddRectFilled(origin, end, Theme.ColU32(bg), 7f * scale);
            dl.AddRect(origin, end, Theme.Rgba(0.56f, 0.26f, 0.95f, 0.50f), 7f * scale, ImDrawFlags.None, 1f);

            // Crisp electric-yellow left accent indicator bar
            var barMin = new Vector2(origin.X + 2f * scale, origin.Y + 6f * scale);
            var barMax = new Vector2(origin.X + 5f * scale, end.Y - 6f * scale);
            dl.AddRectFilled(barMin, barMax, Theme.ColU32(Theme.YellowMain), 2f * scale);
        }
        else if (hovered)
        {
            var bg = new Vector4(Theme.PurpleMain.X, Theme.PurpleMain.Y, Theme.PurpleMain.Z, 0.18f);
            dl.AddRectFilled(origin, end, Theme.ColU32(bg), 7f * scale);
        }

        var padX = 13f * scale;
        var iconStr = icon.ToIconString();
        Vector2 iconSize;
        using (ImRaii.PushFont(UiBuilder.IconFont))
            iconSize = ImGui.CalcTextSize(iconStr);

        var iconPos = new Vector2(origin.X + padX, origin.Y + (height - iconSize.Y) * 0.5f);
        ImGui.SetCursorScreenPos(iconPos);
        using (ImRaii.PushFont(UiBuilder.IconFont))
        using (ImRaii.PushColor(ImGuiCol.Text, selected ? Theme.YellowMain : (hovered ? new Vector4(0.76f, 0.58f, 1f, 1f) : Theme.TextMuted)))
            ImGui.TextUnformatted(iconStr);

        var labelSize = ImGui.CalcTextSize(label);
        var labelPos = new Vector2(
            origin.X + padX + 23f * scale,
            origin.Y + (height - labelSize.Y) * 0.5f);
        ImGui.SetCursorScreenPos(labelPos);
        using (ImRaii.PushColor(ImGuiCol.Text, selected ? Theme.TextWhite : (hovered ? Theme.TextLight : Theme.TextMuted)))
            ImGui.TextUnformatted(label);

        if (isActiveModule)
        {
            var dotCenter = new Vector2(end.X - 12f * scale, origin.Y + height * 0.5f);
            dl.AddCircleFilled(dotCenter, 4f * scale, Theme.ColU32(Theme.GreenAccent));
        }

        ImGui.SetCursorScreenPos(origin);
        ImGui.Dummy(new Vector2(width, height));

        if (hovered)
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
                return true;
        }
        return false;
    }
}
