using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using FrenzyTweaks.Modules;

namespace FrenzyTweaks.Windows;

public sealed class MainWindow : Window, IDisposable
{
    private static readonly Vector4 ColGold = new(0.98f, 0.85f, 0.25f, 1.0f);
    private static readonly Vector4 ColPurpleAccent = new(0.55f, 0.28f, 0.95f, 1.0f);
    private static readonly Vector4 ColGreen = new(0.25f, 0.95f, 0.50f, 1.0f);
    private static readonly Vector4 ColSidebarBg = new(0.09f, 0.06f, 0.16f, 0.92f);

    private readonly IReadOnlyList<ITweakModule> modules;
    private readonly Configuration config;

    public MainWindow(IReadOnlyList<ITweakModule> modules, Configuration config)
        : base("FrenzyTweaks###FrenzyTweaksMain", ImGuiWindowFlags.None)
    {
        this.modules = modules;
        this.config = config;

        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(360, 150),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue)
        };
        Size = new Vector2(700, 560);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    private string T(string pt, string en) => config.Language == "en" ? en : pt;

    private ITweakModule GetSelectedModule()
    {
        return modules.FirstOrDefault(m => string.Equals(m.Id, config.SelectedModuleId, StringComparison.Ordinal))
            ?? modules[0];
    }

    public override void Draw()
    {
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(14, 12));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(8, 8));
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 6f);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 8f);

        try
        {
            var activeModule = GetSelectedModule();
            DrawHeader(activeModule);

            if (config.CompactMode && activeModule.SupportsMiniHud)
            {
                activeModule.DrawMiniHud();
            }
            else
            {
                DrawModularLayout(activeModule);
            }
        }
        finally
        {
            ImGui.PopStyleVar(4);
        }
    }

    private void DrawHeader(ITweakModule activeModule)
    {
        ImGui.BeginGroup();
        ImGui.TextColored(ColGold, "★ FRENZYTWEAKS");
        ImGui.SameLine();
        ImGui.TextDisabled($"v{Plugin.CurrentVersion}");
        ImGui.EndGroup();

        ImGui.SameLine();
        var availWidth = ImGui.GetContentRegionAvail().X;
        var kofiW = 92f;
        var langW = 62f;
        var miniW = activeModule.SupportsMiniHud ? 78f : 0f;
        var totalRight = kofiW + langW + miniW + (miniW > 0 ? 12f : 6f);
        if (availWidth > totalRight)
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + (availWidth - totalRight));

        if (activeModule.SupportsMiniHud)
        {
            var isCompact = config.CompactMode;
            ImGui.PushStyleColor(ImGuiCol.Button, isCompact ? ColPurpleAccent : new Vector4(0.22f, 0.18f, 0.34f, 0.85f));
            if (ImGui.Button(isCompact ? T("Expandir", "Expand") : "Mini HUD", new Vector2(miniW, 24)))
            {
                config.CompactMode = !config.CompactMode;
                config.Save();
            }
            ImGui.PopStyleColor();
            ImGui.SameLine();
        }

        var isEn = config.Language == "en";
        if (ImGui.Button(isEn ? "EN / PT" : "PT / EN", new Vector2(langW, 24)))
        {
            config.Language = isEn ? "pt" : "en";
            config.Save();
        }

        ImGui.SameLine();
        ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.95f, 0.32f, 0.38f, 0.88f));
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(1.0f, 0.44f, 0.48f, 1.0f));
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(0.80f, 0.22f, 0.28f, 1.0f));
        if (ImGui.Button("♥ Ko-fi", new Vector2(kofiW, 24)))
        {
            try { Process.Start(new ProcessStartInfo("https://ko-fi.com/n0way02") { UseShellExecute = true }); }
            catch { }
        }
        ImGui.PopStyleColor(3);

        ImGui.Separator();
        ImGui.Spacing();
    }

    private void DrawModularLayout(ITweakModule activeModule)
    {
        var sidebarWidth = 185f;

        // Left: Categorized Module Sidebar
        ImGui.PushStyleColor(ImGuiCol.ChildBg, ColSidebarBg);
        ImGui.BeginChild("###FTModuleSidebar", new Vector2(sidebarWidth, -1), true);
        ImGui.PopStyleColor();

        ImGui.TextColored(ColGold, T("MÓDULOS", "MODULES"));
        ImGui.Separator();
        ImGui.Spacing();

        var grouped = modules.GroupBy(m => config.Language == "en" ? m.CategoryEn : m.CategoryPt);
        foreach (var group in grouped)
        {
            ImGui.TextDisabled(group.Key.ToUpperInvariant());
            foreach (var mod in group)
            {
                var selected = mod.Id == activeModule.Id;
                var label = config.Language == "en" ? mod.NameEn : mod.NamePt;
                var dot = mod.IsActive ? "● " : "○ ";

                if (selected)
                    ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.45f, 0.22f, 0.85f, 0.92f));
                else
                    ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.16f, 0.12f, 0.26f, 0.65f));

                ImGui.PushStyleColor(ImGuiCol.Text, mod.IsActive ? ColGreen : new Vector4(0.92f, 0.90f, 0.98f, 1f));
                if (ImGui.Button($"{dot}{label}##mod_{mod.Id}", new Vector2(-1, 30)))
                {
                    config.SelectedModuleId = mod.Id;
                    config.Save();
                }
                ImGui.PopStyleColor(2);
            }
            ImGui.Spacing();
        }

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.TextWrapped(T("Mais tweaks e utilidades em breve!", "More QoL tweaks coming soon!"));
        ImGui.EndChild();

        ImGui.SameLine();

        // Right: Active Module Content Panel
        ImGui.BeginChild("###FTModuleContent", new Vector2(-1, -1), false);
        ImGui.TextColored(ColGold, config.Language == "en" ? activeModule.NameEn : activeModule.NamePt);
        ImGui.TextDisabled(config.Language == "en" ? activeModule.SummaryEn : activeModule.SummaryPt);
        ImGui.Spacing();
        activeModule.DrawSettings();
        ImGui.EndChild();
    }

    public void Dispose() { }
}
