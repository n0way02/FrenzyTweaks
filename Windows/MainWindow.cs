using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using FrenzyTweaks.Modules;

namespace FrenzyTweaks.Windows;

public sealed class MainWindow : Window, IDisposable
{
    private readonly IReadOnlyList<ITweakModule> modules;
    private readonly Configuration config;

    public MainWindow(IReadOnlyList<ITweakModule> modules, Configuration config)
        : base("FrenzyTweaks — All-in-One QoL Suite###FrenzyTweaksMain", ImGuiWindowFlags.NoScrollbar)
    {
        this.modules = modules;
        this.config = config;

        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(360, 150),
            MaximumSize = new Vector2(1600, 1100),
        };
        Size = new Vector2(880, 620);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    private string T(string pt, string en) => config.Language == "en" ? en : pt;

    private ITweakModule GetSelectedModule()
    {
        return modules.FirstOrDefault(m => string.Equals(m.Id, config.SelectedModuleId, StringComparison.Ordinal))
            ?? modules[0];
    }

    public override void PreDraw()
    {
        var activeModule = GetSelectedModule();
        var isCompact = config.CompactMode && activeModule.SupportsMiniHud;

        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = isCompact ? new Vector2(340, 140) : new Vector2(720, 480),
            MaximumSize = new Vector2(1600, 1100),
        };

        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.PushStyleColor(ImGuiCol.WindowBg, SidebarTab.WindowBg);
        ImGui.PushStyleColor(ImGuiCol.TitleBg, new Vector4(0.24f, 0.04f, 0.48f, 1.00f));
        ImGui.PushStyleColor(ImGuiCol.TitleBgActive, Theme.PurpleMain);
        ImGui.PushStyleColor(ImGuiCol.TitleBgCollapsed, new Vector4(0.24f, 0.04f, 0.48f, 0.92f));
    }

    public override void PostDraw()
    {
        ImGui.PopStyleColor(4);
        ImGui.PopStyleVar(1);
    }

    public override void Draw()
    {
        var pushedColors = Theme.PushTheme();
        var pushedVars = Theme.PushStyleVars();

        try
        {
            var scale = ImGuiHelpers.GlobalScale;
            var activeModule = GetSelectedModule();
            var avail = ImGui.GetContentRegionAvail();
            var topBarH = 46f * scale;

            // 1. TOP BRAND BAR (PetFrenzy-inspired)
            DrawTopBar(activeModule, avail.X, topBarH);

            var bodyH = MathF.Max(80f, avail.Y - topBarH);

            if (config.CompactMode && activeModule.SupportsMiniHud)
            {
                using (ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, new Vector2(12f, 10f) * scale))
                using (ImRaii.Child("##ft_compact_body", new Vector2(avail.X, bodyH), border: false,
                    flags: ImGuiWindowFlags.AlwaysUseWindowPadding | ImGuiWindowFlags.NoScrollbar))
                {
                    activeModule.DrawMiniHud();
                }
            }
            else
            {
                DrawModularLayout(activeModule, avail.X, bodyH);
            }
        }
        finally
        {
            ImGui.PopStyleVar(pushedVars);
            ImGui.PopStyleColor(pushedColors);
        }
    }

    private void DrawTopBar(ITweakModule activeModule, float totalWidth, float height)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var origin = ImGui.GetCursorScreenPos();
        var end = origin + new Vector2(totalWidth, height);
        var dl = ImGui.GetWindowDrawList();

        dl.AddRectFilled(origin, end, Theme.ColU32(SidebarTab.TopBarBg));
        dl.AddLine(new Vector2(origin.X, end.Y - 1f), new Vector2(end.X, end.Y - 1f), Theme.ColU32(SidebarTab.Hairline), 1f);

        var padX = 16f * scale;
        var midY = origin.Y + height * 0.5f;
        var textH = ImGui.GetTextLineHeight();

        // Brand title: FRENZY (white) + TWEAKS (electric yellow) + version + active count
        ImGui.SetCursorScreenPos(new Vector2(origin.X + padX, midY - textH * 0.5f));
        ImGui.TextColored(Theme.TextWhite, "FRENZY");
        ImGui.SameLine(0, 0);
        ImGui.TextColored(Theme.YellowMain, "TWEAKS");
        ImGui.SameLine(0, 8f * scale);
        ImGui.TextColored(Theme.TextMuted, $"v{Plugin.CurrentVersion}");

        if (!config.CompactMode)
        {
            var activeCount = modules.Count(m => m.IsActive);
            ImGui.SameLine(0, 8f * scale);
            ImGui.TextColored(Theme.TextMuted, "•");
            ImGui.SameLine(0, 8f * scale);
            if (activeCount > 0)
            {
                ImGui.TextColored(Theme.GreenAccent,
                    T($"{activeCount} ativo{(activeCount > 1 ? "s" : "")}", $"{activeCount} active"));
            }
            else
            {
                ImGui.TextColored(Theme.TextMuted, T("Nenhum módulo ativo", "All modules idle"));
            }
        }

        // Right-aligned controls: Mini HUD + EN/PT + Ko-fi
        var btnH = ImGui.GetFrameHeight();
        var kofiW = 94f * scale;
        var langW = 64f * scale;
        var miniW = activeModule.SupportsMiniHud ? 82f * scale : 0f;
        var gap = 8f * scale;
        var totalRight = kofiW + langW + gap + (miniW > 0 ? miniW + gap : 0f);
        var rightStartX = MathF.Max(origin.X + 200f * scale, end.X - padX - totalRight);

        ImGui.SetCursorScreenPos(new Vector2(rightStartX, midY - btnH * 0.5f));

        if (activeModule.SupportsMiniHud)
        {
            var isCompact = config.CompactMode;
            ImGui.PushStyleColor(ImGuiCol.Button, isCompact ? Theme.PurpleMain : Theme.BgSurface);
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, Theme.PurpleBright);
            if (ImGui.Button(isCompact ? T("Expandir", "Expand") : "Mini HUD", new Vector2(miniW, btnH)))
            {
                config.CompactMode = !config.CompactMode;
                config.Save();
            }
            ImGui.PopStyleColor(2);
            ImGui.SameLine(0, gap);
        }

        var isEn = config.Language == "en";
        if (ImGui.Button(isEn ? "EN / PT" : "PT / EN", new Vector2(langW, btnH)))
        {
            config.Language = isEn ? "pt" : "en";
            config.Save();
        }

        ImGui.SameLine(0, gap);
        ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.95f, 0.32f, 0.38f, 0.92f));
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(1.00f, 0.44f, 0.49f, 1.00f));
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(0.80f, 0.22f, 0.28f, 1.00f));
        if (ImGui.Button(T("♥ Apoiar", "♥ Support"), new Vector2(kofiW, btnH)))
            ImGui.OpenPopup("##FtSupportMenu");
        ImGui.PopStyleColor(3);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Support me on Ko-fi or Patreon");
        if (ImGui.BeginPopup("##FtSupportMenu"))
        {
            if (ImGui.MenuItem("Ko-fi  (ko-fi.com/n0way02)"))
                try { Process.Start(new ProcessStartInfo("https://ko-fi.com/n0way02") { UseShellExecute = true }); } catch { }
            if (ImGui.MenuItem("Patreon  (patreon.com/cw/n0way02)"))
                try { Process.Start(new ProcessStartInfo("https://www.patreon.com/cw/n0way02") { UseShellExecute = true }); } catch { }
            ImGui.EndPopup();
        }

        ImGui.SetCursorScreenPos(new Vector2(origin.X, end.Y));
    }

    private void DrawModularLayout(ITweakModule activeModule, float totalWidth, float bodyH)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var sidebarW = 204f * scale;
        var contentW = MathF.Max(320f * scale, totalWidth - sidebarW);

        // 2. LEFT SIDEBAR (dot-grid + grouped vertical nav with FontAwesome icons)
        using (ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, new Vector2(10f, 12f) * scale))
        using (ImRaii.Child("##ft_sidebar", new Vector2(sidebarW, bodyH), border: false,
            flags: ImGuiWindowFlags.AlwaysUseWindowPadding | ImGuiWindowFlags.NoScrollbar))
        {
            var dl = ImGui.GetWindowDrawList();
            var pMin = ImGui.GetWindowPos();
            var pMax = pMin + ImGui.GetWindowSize();
            dl.AddRectFilled(pMin, pMax, Theme.ColU32(SidebarTab.SidebarBg));
            SidebarTab.DrawAmbientDotGrid(dl, pMin, pMax);
            dl.AddLine(new Vector2(pMax.X - 1f, pMin.Y), new Vector2(pMax.X - 1f, pMax.Y), Theme.ColU32(SidebarTab.Hairline), 1f);

            var grouped = modules.GroupBy(m => config.Language == "en" ? m.CategoryEn : m.CategoryPt);
            foreach (var group in grouped)
            {
                SidebarTab.DrawSectionHeader(group.Key.ToUpperInvariant());
                foreach (var mod in group)
                {
                    var selected = mod.Id == activeModule.Id;
                    var label = config.Language == "en" ? mod.NameEn : mod.NamePt;
                    if (SidebarTab.Draw(label, mod.Icon, selected, mod.IsActive))
                    {
                        config.SelectedModuleId = mod.Id;
                        config.Save();
                    }
                }
            }

            // Bottom subtle footer inside sidebar
            var footerY = pMax.Y - 40f * scale;
            if (ImGui.GetCursorScreenPos().Y < footerY - 10f * scale)
            {
                ImGui.SetCursorScreenPos(new Vector2(pMin.X + 12f * scale, footerY));
                dl.AddLine(new Vector2(pMin.X + 12f * scale, footerY - 8f * scale), new Vector2(pMax.X - 12f * scale, footerY - 8f * scale), Theme.ColU32(SidebarTab.Hairline), 1f);
                ImGui.PushTextWrapPos(pMax.X - 12f * scale);
                ImGui.TextColored(new Vector4(0.55f, 0.50f, 0.68f, 1f), T("Mais módulos em breve!", "More tweaks coming soon!"));
                ImGui.PopTextWrapPos();
            }
        }

        ImGui.SameLine(0, 0);

        // 3. RIGHT CONTENT AREA
        // Push generous outer padding ONLY for ##ft_content, then immediately restore compact card padding inside
        // so nested child cards inside modules never inherit oversized outer padding!
        using (ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, new Vector2(20f, 14f) * scale))
        using (ImRaii.Child("##ft_content", new Vector2(contentW, bodyH), border: false,
            flags: ImGuiWindowFlags.AlwaysUseWindowPadding))
        {
            using var innerCardPadding = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, new Vector2(12f, 9f) * scale);

            DrawPageHeader(activeModule);
            activeModule.DrawSettings();
        }
    }

    private void DrawPageHeader(ITweakModule mod)
    {
        var title = config.Language == "en" ? mod.NameEn : mod.NamePt;
        var subtitle = config.Language == "en" ? mod.SummaryEn : mod.SummaryPt;

        ImGui.SetWindowFontScale(1.18f);
        ImGui.TextColored(Theme.TextWhite, title);
        ImGui.SetWindowFontScale(1.0f);

        if (mod.IsActive)
        {
            ImGui.SameLine(0, 10f * ImGuiHelpers.GlobalScale);
            ImGui.TextColored(Theme.GreenAccent, T("● ATIVO", "● ACTIVE"));
        }

        ImGui.TextColored(Theme.TextMuted, subtitle);

        var dl = ImGui.GetWindowDrawList();
        var lineY = ImGui.GetCursorScreenPos().Y + 4f;
        var minX = ImGui.GetCursorScreenPos().X;
        var maxX = minX + ImGui.GetContentRegionAvail().X;
        dl.AddLine(new Vector2(minX, lineY), new Vector2(maxX, lineY), Theme.ColU32(SidebarTab.Hairline), 1f);
        ImGui.Dummy(new Vector2(0f, 10f));
    }

    public void Dispose() { }
}
