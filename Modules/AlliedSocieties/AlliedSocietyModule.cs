using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

namespace FrenzyTweaks.Modules.AlliedSocieties;

public sealed class AlliedSocietyModule : ITweakModule
{
    private static readonly Vector4 ColGold = new(0.98f, 0.85f, 0.25f, 1.0f);
    private static readonly Vector4 ColGreen = new(0.25f, 0.95f, 0.50f, 1.0f);
    private static readonly Vector4 ColAmber = new(1.00f, 0.72f, 0.22f, 1.0f);
    private static readonly Vector4 ColRed = new(0.95f, 0.35f, 0.38f, 1.0f);

    private static readonly string[] ExpansionFilters = ["All", "DT", "EW", "ShB", "SB", "HW", "ARR"];

    private readonly AlliedSocietiesConfig config;
    private readonly AlliedSocietyIpc ipc;
    private readonly AlliedSocietyRunner runner;

    private string selectedExpansion = "All";
    private List<GearsetEntry> cachedGearsets = [];
    private DateTime lastGearsetRefreshUtc = DateTime.MinValue;

    public string Id => "allied_societies";
    public FontAwesomeIcon Icon => FontAwesomeIcon.Handshake;
    public string CategoryEn => "Dailies";
    public string CategoryPt => "Diárias";
    public string NameEn => "Allied Societies";
    public string NamePt => "Allied Societies";
    public string SummaryEn => "Automated Beast Tribe / Allied Society daily runner with per-tribe Gearset switching (uses Questionable + vnavmesh + Lifestream).";
    public string SummaryPt => "Automatizador de Beast Tribes / Allied Societies com troca automática de Gearset por tribo (usa Questionable + vnavmesh + Lifestream).";

    public bool IsActive => runner.IsRunning;
    public bool SupportsMiniHud => true;

    public AlliedSocietyModule(AlliedSocietiesConfig config)
    {
        this.config = config;
        ipc = new AlliedSocietyIpc();
        runner = new AlliedSocietyRunner(config, ipc);
    }

    private static string T(string pt, string en) => Plugin.Configuration.Language == "en" ? en : pt;

    public void ToggleRun()
    {
        if (runner.IsRunning) runner.Stop();
        else runner.Start();
    }

    public void Update()
    {
        runner.Update();
    }

    private void RefreshGearsetsIfNeeded()
    {
        var now = DateTime.UtcNow;
        if ((now - lastGearsetRefreshUtc).TotalSeconds < 3.0) return;
        lastGearsetRefreshUtc = now;
        cachedGearsets = GearsetHelper.EnumerateAllGearsets();
    }

    public void DrawMiniHud()
    {
        ImGui.BeginChild("###ASCompactCard", new Vector2(-1, -1), true);

        if (runner.IsRunning)
            ImGui.TextColored(ColGreen, $"● [{T("RODANDO", "RUNNING")}] {runner.CompletedTribesCount}/{runner.TotalQueuedTribes}");
        else
            ImGui.TextColored(new Vector4(0.65f, 0.65f, 0.72f, 1f), $"○ [{T("PARADO", "IDLE")}]");

        ImGui.SameLine();
        ImGui.TextDisabled($"| {T(runner.StatusPt, runner.StatusEn)}");

        ImGui.Spacing();
        var btnW = (ImGui.GetContentRegionAvail().X - 6f) * 0.5f;
        if (runner.IsRunning)
        {
            ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.82f, 0.22f, 0.25f, 1f));
            if (ImGui.Button(T("■ Parar", "■ Stop"), new Vector2(btnW, 28))) runner.Stop();
            ImGui.PopStyleColor();
            ImGui.SameLine();
            if (ImGui.Button(T("Pular Tribo »", "Skip Tribe »"), new Vector2(btnW, 28))) runner.SkipCurrentTribe();
        }
        else
        {
            ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.14f, 0.64f, 0.36f, 1f));
            if (ImGui.Button(T("▶ Iniciar Dailies", "▶ Start Dailies"), new Vector2(-1, 28))) runner.Start();
            ImGui.PopStyleColor();
        }

        ImGui.EndChild();
    }

    public void DrawSettings()
    {
        RefreshGearsetsIfNeeded();

        DrawDependencyStrip();
        ImGui.Spacing();
        DrawRunnerBannerAndButtons();
        ImGui.Spacing();
        DrawTribeSelectionTable();
        ImGui.Spacing();
        DrawExtraSettings();
    }

    private void DrawDependencyStrip()
    {
        ImGui.PushStyleColor(ImGuiCol.ChildBg, new Vector4(0.11f, 0.08f, 0.20f, 0.90f));
        ImGui.BeginChild("###ASDeps", new Vector2(-1, 38), true, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);

        ImGui.TextDisabled(T("Dependências:", "Dependencies:"));
        ImGui.SameLine();
        DrawDepPill("Questionable/QuestFlow", ipc.HasQuestRunner, required: true);
        ImGui.SameLine();
        DrawDepPill("vnavmesh", ipc.HasVnavmesh, required: true);
        ImGui.SameLine();
        DrawDepPill("Lifestream", ipc.HasLifestream, required: true);
        ImGui.SameLine();
        DrawDepPill("TextAdvance", ipc.HasTextAdvance, required: false);
        ImGui.SameLine();
        DrawDepPill("Artisan", ipc.HasArtisan, required: false);

        ImGui.EndChild();
        ImGui.PopStyleColor();
    }

    private static void DrawDepPill(string name, bool ok, bool required)
    {
        var col = ok ? ColGreen : (required ? ColRed : ColAmber);
        ImGui.TextColored(col, $"{(ok ? "✓" : "✗")} {name}");
    }

    private void DrawRunnerBannerAndButtons()
    {
        var selectedCount = AlliedSocietyCatalog.All.Count(t => config.EnabledTribes.TryGetValue(t.Id, out var en) && en);
        var activeDailies = AlliedSocietyRunner.CountActiveDailyQuests();
        var allowances = AlliedSocietyRunner.GetRemainingAllowances();
        var allowStr = allowances >= 0 ? $"  |  {T("Permissões", "Allowances")}: {allowances}/12" : string.Empty;

        ImGui.PushStyleColor(ImGuiCol.ChildBg, new Vector4(0.12f, 0.09f, 0.22f, 0.85f));
        ImGui.BeginChild("###ASStatus", new Vector2(-1, 42), true, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        ImGui.TextColored(runner.IsRunning ? ColGreen : ColGold,
            runner.IsRunning
                ? $"● {T("RODANDO", "RUNNING")} ({runner.CompletedTribesCount}/{runner.TotalQueuedTribes})"
                : $"○ {T("PRONTO", "READY")} ({selectedCount} {T("tribos marcadas", "tribes selected")})");
        ImGui.SameLine();
        ImGui.TextDisabled($"|  {T(runner.StatusPt, runner.StatusEn)}  |  {T("Quests ativas", "Active")}: {activeDailies}{allowStr}");
        ImGui.EndChild();
        ImGui.PopStyleColor();

        ImGui.Spacing();
        var availW = ImGui.GetContentRegionAvail().X;
        if (runner.IsRunning)
        {
            var halfW = (availW - 8f) * 0.5f;
            ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.82f, 0.22f, 0.25f, 1f));
            if (ImGui.Button(T("■ PARAR DAILIES", "■ STOP DAILIES"), new Vector2(halfW, 36)))
                runner.Stop();
            ImGui.PopStyleColor();
            ImGui.SameLine();
            if (ImGui.Button(T("Pular Tribo Atual »", "Skip Current Tribe »"), new Vector2(halfW, 36)))
                runner.SkipCurrentTribe();
        }
        else
        {
            ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.14f, 0.64f, 0.36f, 1f));
            if (ImGui.Button(T("▶ INICIAR ALLIED SOCIETIES SELECIONADAS", "▶ START SELECTED ALLIED SOCIETIES"), new Vector2(-1, 36)))
                runner.Start();
            ImGui.PopStyleColor();
        }
    }

    private void DrawTribeSelectionTable()
    {
        // Expansion filter tabs + quick actions
        for (var i = 0; i < ExpansionFilters.Length; i++)
        {
            if (i > 0) ImGui.SameLine(0, 4f);
            var exp = ExpansionFilters[i];
            var active = selectedExpansion == exp;
            ImGui.PushStyleColor(ImGuiCol.Button, active ? new Vector4(0.45f, 0.22f, 0.85f, 0.95f) : new Vector4(0.18f, 0.14f, 0.30f, 0.75f));
            if (ImGui.Button($"{exp}##as_exp_{exp}", new Vector2(44, 24)))
                selectedExpansion = exp;
            ImGui.PopStyleColor();
        }

        ImGui.SameLine(0, 14f);
        if (ImGui.SmallButton(T("Limpar Seleção", "Clear All")))
        {
            config.EnabledTribes.Clear();
            Plugin.Configuration.Save();
        }

        ImGui.Spacing();

        // Scrollable tribe list with per-tribe Gearset dropdown
        var listHeight = MathF.Max(180f, ImGui.GetContentRegionAvail().Y - 92f);
        ImGui.PushStyleColor(ImGuiCol.ChildBg, new Vector4(0.09f, 0.06f, 0.16f, 0.80f));
        ImGui.BeginChild("###ASTribeList", new Vector2(-1, listHeight), true);
        ImGui.PopStyleColor();

        var tribes = selectedExpansion == "All"
            ? AlliedSocietyCatalog.All
            : AlliedSocietyCatalog.All.Where(t => t.Expansion == selectedExpansion).ToList();

        foreach (var tribe in tribes)
        {
            var isEnabled = config.EnabledTribes.TryGetValue(tribe.Id, out var en) && en;
            var isCurrent = runner.IsRunning && runner.CurrentTribe?.Id == tribe.Id;

            if (isCurrent)
                ImGui.PushStyleColor(ImGuiCol.Text, ColGreen);

            if (ImGui.Checkbox($"##as_chk_{tribe.Id}", ref isEnabled))
            {
                config.EnabledTribes[tribe.Id] = isEnabled;
                Plugin.Configuration.Save();
            }

            ImGui.SameLine();
            ImGui.TextDisabled($"[{tribe.Expansion}]");
            ImGui.SameLine();
            ImGui.TextUnformatted(T(tribe.NamePt, tribe.NameEn));

            if (isCurrent)
                ImGui.PopStyleColor();

            ImGui.SameLine();
            var roleCol = tribe.Role switch
            {
                TribeRoleType.Combat => new Vector4(0.95f, 0.45f, 0.45f, 1f),
                TribeRoleType.Crafter => new Vector4(0.55f, 0.78f, 1.00f, 1f),
                _ => new Vector4(0.45f, 0.90f, 0.55f, 1f),
            };
            var roleTag = tribe.Role switch
            {
                TribeRoleType.Combat => T("Combate", "Combat"),
                TribeRoleType.Crafter => "Craft",
                _ => T("Coleta", "Gather"),
            };
            ImGui.TextColored(roleCol, $"({roleTag})");

            // Right-aligned Gearset picker for this tribe
            var comboW = 200f;
            var rightX = ImGui.GetWindowContentRegionMax().X - comboW;
            if (rightX > ImGui.GetCursorPosX() + 10f)
                ImGui.SameLine(rightX);
            else
                ImGui.SameLine();

            var selectedGs = config.TribeGearsets.TryGetValue(tribe.Id, out var gs) ? gs : 0;
            // Ensure any previously saved gearset still matches the tribe's allowed role
            if (selectedGs > 0)
            {
                var savedJobId = GearsetHelper.GetJobIdForUserIndex(selectedGs);
                if (!GearsetHelper.IsJobAllowedForRole(savedJobId, tribe.Role))
                    selectedGs = 0;
            }

            var preview = selectedGs <= 0
                ? T("Manter Job atual", "Keep current Job")
                : GearsetHelper.GetLabelForUserIndex(selectedGs);

            ImGui.SetNextItemWidth(comboW);
            if (ImGui.BeginCombo($"##as_gs_{tribe.Id}", preview))
            {
                if (ImGui.Selectable(T("Manter Job atual", "Keep current Job"), selectedGs == 0))
                {
                    config.TribeGearsets[tribe.Id] = 0;
                    Plugin.Configuration.Save();
                }

                var eligibleCount = 0;
                foreach (var entry in cachedGearsets)
                {
                    if (entry.Role != tribe.Role) continue;
                    eligibleCount++;
                    var sel = entry.UserIndex == selectedGs;
                    if (ImGui.Selectable(entry.DisplayLabel, sel))
                    {
                        config.TribeGearsets[tribe.Id] = entry.UserIndex;
                        Plugin.Configuration.Save();
                    }
                }

                if (eligibleCount == 0)
                {
                    ImGui.TextDisabled(T($"Nenhum gearset de {roleTag} encontrado", $"No {roleTag} gearsets found"));
                }
                ImGui.EndCombo();
            }
        }

        ImGui.EndChild();
    }

    private void DrawExtraSettings()
    {
        var autoTa = config.AutoEnableTextAdvance;
        if (ImGui.Checkbox(T("Ativar TextAdvance automaticamente durante as dailies", "Auto-enable TextAdvance while running dailies"), ref autoTa))
        {
            config.AutoEnableTextAdvance = autoTa;
            Plugin.Configuration.Save();
        }

        var idleSec = config.IdleConfirmSeconds;
        ImGui.SetNextItemWidth(160f);
        if (ImGui.SliderInt(T("Espera para trocar de tribo (seg)", "Idle confirm before next tribe (sec)"), ref idleSec, 3, 15))
        {
            config.IdleConfirmSeconds = idleSec;
            Plugin.Configuration.Save();
        }
    }

    public void Dispose()
    {
        runner.Dispose();
    }
}
