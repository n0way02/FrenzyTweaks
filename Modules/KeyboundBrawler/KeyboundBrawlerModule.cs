using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

namespace FrenzyTweaks.Modules.KeyboundBrawler;

public sealed class KeyboundBrawlerModule : ITweakModule
{
    private readonly KeyboundBrawlerConfig config;

    public KeyboundScanner Scanner { get; }
    public AutoTyperService AutoTyper { get; }
    public AutoQueueService AutoQueue { get; }

    public string Id => "keybound_brawler";
    public FontAwesomeIcon Icon => FontAwesomeIcon.Keyboard;
    public string CategoryEn => "Gold Saucer";
    public string CategoryPt => "Gold Saucer";
    public string NameEn => "Keybound Brawler";
    public string NamePt => "Keybound Brawler";
    public string SummaryEn => "Smart Auto-Typer (Saucy Direct Engine) & Solo/Party Auto-Loop farmer for the Keybound Brawler minigame.";
    public string SummaryPt => "Auto-Typer inteligente (Motor Saucy) & Auto-Loop Farm (Solo/Party) para o minigame Keybound Brawler.";

    public bool IsActive => config.Enabled || config.AutoLoopEnabled;
    public bool SupportsMiniHud => true;

    public KeyboundBrawlerModule(KeyboundBrawlerConfig config)
    {
        this.config = config;
        try { KeyboardSimulator.TimeBeginPeriod(1); } catch { }

        Scanner = new KeyboundScanner();
        AutoTyper = new AutoTyperService(Scanner, config);
        AutoQueue = new AutoQueueService(config, Scanner, AutoTyper);
    }

    private static string T(string pt, string en) => Plugin.Configuration.Language == "en" ? en : pt;

    public void ToggleTyper()
    {
        config.Enabled = !config.Enabled;
        Plugin.Configuration.Save();
        var status = config.Enabled ? T("ATIVADO", "ENABLED") : T("DESATIVADO", "DISABLED");
        Plugin.ChatGui.Print($"[FrenzyTweaks] Keybound Brawler Auto-Typer {status}!");
    }

    public void ToggleLoop() => AutoQueue.ToggleLoop();

    public void Update()
    {
        AutoQueue.Update();
        AutoTyper.Update();
    }

    public void DrawMiniHud()
    {
        ImGui.BeginChild("###KBCompactCard", new Vector2(-1, -1), true);

        if (config.Enabled)
        {
            if (AutoTyper.IsCurrentlyForbiddenCast)
                ImGui.TextColored(new Vector4(1.0f, 0.45f, 0.1f, 1.0f), $"● [{T("PAUSADO", "PAUSED")}] {AutoTyper.ActiveForbiddenCastName ?? "Gaze"}");
            else if (AutoTyper.IsCurrentlyLetterlocked)
                ImGui.TextColored(new Vector4(1.0f, 0.35f, 0.35f, 1.0f), $"● [{T("PAUSADO", "PAUSED")}] LETTERLOCK");
            else
                ImGui.TextColored(new Vector4(0.25f, 0.95f, 0.50f, 1.0f), $"● [{T("ATIVO", "ACTIVE")} - SAUCY]");
        }
        else
        {
            ImGui.TextColored(new Vector4(0.65f, 0.65f, 0.72f, 1.0f), $"○ [{T("DESATIVADO", "DISABLED")}]");
        }

        ImGui.SameLine();
        ImGui.TextDisabled($"| {AutoTyper.CurrentStatus}");

        ImGui.Spacing();
        if (!string.IsNullOrWhiteSpace(AutoTyper.LastDetectedWord))
        {
            ImGui.TextColored(new Vector4(0.98f, 0.85f, 0.25f, 1.0f), $"{T("Alvo", "Target")}: {AutoTyper.LastDetectedWord}");
            ImGui.SameLine();
        }
        ImGui.TextDisabled($"{T("Digitadas", "Typed")}: {AutoTyper.TotalWordsTyped} | {T("Partidas", "Runs")}: {config.CompletedLoops}");

        ImGui.Spacing();
        var btnWidth = (ImGui.GetContentRegionAvail().X - 6f) / 2f;

        if (config.Enabled)
        {
            ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.85f, 0.22f, 0.22f, 0.9f));
            if (ImGui.Button(T("■ Desligar", "■ Stop"), new Vector2(btnWidth, 28)))
            {
                config.Enabled = false;
                Plugin.Configuration.Save();
            }
            ImGui.PopStyleColor();
        }
        else
        {
            ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.15f, 0.65f, 0.35f, 0.9f));
            if (ImGui.Button(T("▶ Ligar", "▶ Start"), new Vector2(btnWidth, 28)))
            {
                config.Enabled = true;
                Plugin.Configuration.Save();
            }
            ImGui.PopStyleColor();
        }

        ImGui.SameLine();

        if (config.AutoLoopEnabled)
        {
            ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.85f, 0.22f, 0.22f, 0.9f));
            if (ImGui.Button(T("■ Parar Farm", "■ Stop Farm"), new Vector2(btnWidth, 28)))
                AutoQueue.StopLoop();
            ImGui.PopStyleColor();
        }
        else
        {
            ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.45f, 0.24f, 0.82f, 0.95f));
            if (ImGui.Button("Auto-Loop", new Vector2(btnWidth, 28)))
                AutoQueue.StartLoop();
            ImGui.PopStyleColor();
        }

        ImGui.EndChild();
    }

    public void DrawSettings()
    {
        DrawStatusBanner();
        ImGui.Spacing();
        DrawMainActionButtons();
        ImGui.Spacing();
        DrawTargetWordCard();
        ImGui.Spacing();
        DrawSpeedSection();
        ImGui.Spacing();
        DrawOptionsSection();
        ImGui.Spacing();

        if (ImGui.CollapsingHeader(T("Últimas Palavras Digitadas", "Typed Words History")))
        {
            ImGui.BeginChild("###KBHistoryBox", new Vector2(-1, 95), true);
            if (AutoTyper.History.Count == 0)
            {
                ImGui.TextDisabled(T("Nenhuma palavra digitada ainda nesta sessão...", "No words typed yet this session..."));
            }
            else
            {
                foreach (var item in AutoTyper.History)
                    ImGui.BulletText(item);
            }
            ImGui.EndChild();
        }
    }

    private void DrawStatusBanner()
    {
        var height = config.AutoLoopEnabled ? 56f : 42f;
        ImGui.PushStyleColor(ImGuiCol.ChildBg, new Vector4(0.11f, 0.08f, 0.20f, 0.92f));
        ImGui.BeginChild("###KBStatusBanner", new Vector2(-1, height), true);

        if (config.Enabled)
        {
            if (AutoTyper.IsCurrentlyForbiddenCast)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(1.0f, 0.45f, 0.1f, 1.0f));
                ImGui.TextUnformatted(T(
                    $"● [PAUSADO] CAST PROIBIDO ({AutoTyper.ActiveForbiddenCastName ?? "Gaze"}) [{AutoTyper.ForbiddenCastRemainingMs}ms]",
                    $"● [PAUSED] FORBIDDEN CAST ({AutoTyper.ActiveForbiddenCastName ?? "Gaze"}) [{AutoTyper.ForbiddenCastRemainingMs}ms]"));
            }
            else if (AutoTyper.IsCurrentlyLetterlocked)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(1.0f, 0.35f, 0.35f, 1.0f));
                ImGui.TextUnformatted(T("● [PAUSADO] LETTERLOCK ATIVO", "● [PAUSED] LETTERLOCK ACTIVE"));
            }
            else if (AutoTyper.IsCurrentlyGazeHolding)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(1.0f, 0.75f, 0.2f, 1.0f));
                ImGui.TextUnformatted(T(
                    $"● [PAUSADO] GAZE ATIVO ({AutoTyper.CurrentGazeSpell ?? "Cursed Gaze"})",
                    $"● [PAUSED] GAZE ACTIVE ({AutoTyper.CurrentGazeSpell ?? "Cursed Gaze"})"));
            }
            else
            {
                ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(0.25f, 0.95f, 0.50f, 1.0f));
                ImGui.TextUnformatted(T("● [ATIVO - MOTOR SAUCY]", "● [ACTIVE - SAUCY ENGINE]"));
            }
        }
        else
        {
            ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(0.65f, 0.65f, 0.72f, 1.0f));
            ImGui.TextUnformatted(T("○ [DESATIVADO]", "○ [DISABLED]"));
        }
        ImGui.PopStyleColor();

        ImGui.SameLine();
        ImGui.TextDisabled($"|  {AutoTyper.CurrentStatus}");

        if (config.AutoLoopEnabled)
        {
            var remainingStr = config.InfiniteLoops ? T("Infinito", "Infinite") : $"{config.RemainingLoops} {T("restantes", "remaining")}";
            ImGui.TextColored(new Vector4(0.98f, 0.85f, 0.25f, 1.0f),
                $"FARM: {AutoQueue.StatusText}  |  {T("Partidas", "Runs")}: {config.CompletedLoops} ({remainingStr})");
        }

        ImGui.EndChild();
        ImGui.PopStyleColor();
    }

    private void DrawMainActionButtons()
    {
        var btnWidth = (ImGui.GetContentRegionAvail().X - 8f) / 2f;

        if (config.Enabled)
        {
            ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.82f, 0.22f, 0.25f, 1.0f));
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.92f, 0.30f, 0.32f, 1.0f));
            ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(0.68f, 0.15f, 0.18f, 1.0f));
            if (ImGui.Button(T("■ DESLIGAR", "■ STOP TYPER"), new Vector2(btnWidth, 40)))
            {
                config.Enabled = false;
                Plugin.Configuration.Save();
            }
            ImGui.PopStyleColor(3);
        }
        else
        {
            ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.14f, 0.64f, 0.36f, 1.0f));
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.20f, 0.74f, 0.44f, 1.0f));
            ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(0.10f, 0.52f, 0.28f, 1.0f));
            if (ImGui.Button(T("▶ LIGAR DIGITAÇÃO", "▶ START TYPER"), new Vector2(btnWidth, 40)))
            {
                config.Enabled = true;
                Plugin.Configuration.Save();
            }
            ImGui.PopStyleColor(3);
        }

        ImGui.SameLine();

        if (config.AutoLoopEnabled)
        {
            ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.82f, 0.22f, 0.25f, 0.90f));
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.92f, 0.30f, 0.32f, 1.0f));
            ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(0.68f, 0.15f, 0.18f, 1.0f));
            if (ImGui.Button(T("■ PARAR FARM", "■ STOP FARM"), new Vector2(btnWidth, 40)))
                AutoQueue.StopLoop();
            ImGui.PopStyleColor(3);
        }
        else
        {
            ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.45f, 0.22f, 0.85f, 0.95f));
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.55f, 0.30f, 0.95f, 1.0f));
            ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(0.36f, 0.16f, 0.72f, 1.0f));
            if (ImGui.Button("AUTO-LOOP FARM", new Vector2(btnWidth, 40)))
                AutoQueue.StartLoop();
            ImGui.PopStyleColor(3);
        }

        var isSoloOrLeader = config.IsPartyLeaderOrSolo;

        ImGui.PushStyleColor(ImGuiCol.Button, isSoloOrLeader ? new Vector4(0.42f, 0.24f, 0.78f, 0.95f) : new Vector4(0.18f, 0.15f, 0.28f, 0.75f));
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, isSoloOrLeader ? new Vector4(0.52f, 0.32f, 0.88f, 1.0f) : new Vector4(0.26f, 0.22f, 0.38f, 0.9f));
        if (ImGui.Button(isSoloOrLeader ? "✓ Solo / Party Leader" : "Solo / Party Leader", new Vector2(btnWidth, 26)))
        {
            config.IsPartyLeaderOrSolo = true;
            Plugin.Configuration.Save();
        }
        ImGui.PopStyleColor(2);
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(T(
                "Modo Solo ou Líder do Grupo:\nClica no NPC Keybound Registrar, puxa a fila, aceita o Commence, joga e sai.",
                "Solo or Party Leader mode:\nInteracts with the Keybound Registrar NPC, queues up, accepts Commence, plays, and exits."));
        }

        ImGui.SameLine();

        ImGui.PushStyleColor(ImGuiCol.Button, !isSoloOrLeader ? new Vector4(0.42f, 0.24f, 0.78f, 0.95f) : new Vector4(0.18f, 0.15f, 0.28f, 0.75f));
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, !isSoloOrLeader ? new Vector4(0.52f, 0.32f, 0.88f, 1.0f) : new Vector4(0.26f, 0.22f, 0.38f, 0.9f));
        if (ImGui.Button(!isSoloOrLeader ? "✓ Group / No Party Leader" : "Group / No Party Leader", new Vector2(btnWidth, 26)))
        {
            config.IsPartyLeaderOrSolo = false;
            Plugin.Configuration.Save();
        }
        ImGui.PopStyleColor(2);
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(T(
                "Modo Grupo (Sem Líder):\nNÃO fala com o NPC! Apenas aguarda o líder puxar a fila, clica em Commence, joga e clica em Exit.",
                "Group (Not Party Leader) mode:\nDoes NOT interact with the NPC! Waits for party leader to queue, clicks Commence, plays, and clicks Exit."));
        }
    }

    private void DrawTargetWordCard()
    {
        ImGui.PushStyleColor(ImGuiCol.ChildBg, new Vector4(0.12f, 0.09f, 0.22f, 0.80f));
        ImGui.BeginChild("###KBDetectedWordCard", new Vector2(-1, 52), true);

        if (!string.IsNullOrWhiteSpace(AutoTyper.LastDetectedWord))
        {
            ImGui.TextColored(new Vector4(0.98f, 0.85f, 0.25f, 1.0f), $"{T("ALVO ATUAL", "TARGET")}: {AutoTyper.LastDetectedWord}");
            ImGui.TextDisabled($"{T("Tamanho", "Length")}: {AutoTyper.LastDetectedWord.Length} {T("letras", "chars")}  |  {T("Palavras digitadas", "Words typed")}: {AutoTyper.TotalWordsTyped}");
        }
        else
        {
            ImGui.TextDisabled(T("Aguardando próximo monstro ou wave...", "Waiting for next monster or wave..."));
            ImGui.TextDisabled($"{T("Palavras digitadas na sessão", "Words typed in session")}: {AutoTyper.TotalWordsTyped}");
        }

        ImGui.EndChild();
        ImGui.PopStyleColor();
    }

    private void DrawSpeedSection()
    {
        ImGui.TextColored(new Vector4(0.98f, 0.85f, 0.25f, 1.0f), T("Velocidade de Digitação", "Typing Speed"));
        ImGui.Separator();

        var minCharDelay = config.MinCharDelayMs;
        if (ImGui.SliderInt(T("Delay Mínimo (ms)###KBMinDelay", "Min Delay (ms)###KBMinDelay"), ref minCharDelay, 5, 400))
        {
            config.MinCharDelayMs = minCharDelay;
            if (config.MaxCharDelayMs < minCharDelay) config.MaxCharDelayMs = minCharDelay;
            Plugin.Configuration.Save();
        }

        var maxCharDelay = config.MaxCharDelayMs;
        if (ImGui.SliderInt(T("Delay Máximo (ms)###KBMaxDelay", "Max Delay (ms)###KBMaxDelay"), ref maxCharDelay, 5, 400))
        {
            config.MaxCharDelayMs = Math.Max(config.MinCharDelayMs, maxCharDelay);
            Plugin.Configuration.Save();
        }

        var currentAvg = (config.MinCharDelayMs + config.MaxCharDelayMs) / 2;
        var estWpm = currentAvg > 0 ? (12000 / currentAvg) : 999;
        ImGui.TextColored(new Vector4(0.76f, 0.62f, 1.0f, 1.0f),
            $"{T("Ritmo Estimado", "Estimated Speed")}: ~{estWpm} WPM ({config.MinCharDelayMs}–{config.MaxCharDelayMs} ms/char)");

        ImGui.Spacing();
        var btnWidth = (ImGui.GetContentRegionAvail().X - 18f) / 4f;

        if (ImGui.Button($"{T("Humano", "Human")}\n(80 WPM)", new Vector2(btnWidth, 36)))
        {
            config.MinCharDelayMs = 80; config.MaxCharDelayMs = 130; Plugin.Configuration.Save();
        }
        ImGui.SameLine();
        if (ImGui.Button($"{T("Rápido", "Fast")}\n(140 WPM)", new Vector2(btnWidth, 36)))
        {
            config.MinCharDelayMs = 40; config.MaxCharDelayMs = 70; Plugin.Configuration.Save();
        }
        ImGui.SameLine();
        if (ImGui.Button($"Pro\n(200 WPM)", new Vector2(btnWidth, 36)))
        {
            config.MinCharDelayMs = 18; config.MaxCharDelayMs = 30; Plugin.Configuration.Save();
        }
        ImGui.SameLine();
        if (ImGui.Button($"Turbo\n(Inst.)", new Vector2(btnWidth, 36)))
        {
            config.MinCharDelayMs = 5; config.MaxCharDelayMs = 12; Plugin.Configuration.Save();
        }
    }

    private void DrawOptionsSection()
    {
        ImGui.TextColored(new Vector4(0.98f, 0.85f, 0.25f, 1.0f), T("Opções Essenciais", "Essential Options"));
        ImGui.Separator();

        var respectForbidden = config.RespectForbiddenCasts;
        if (ImGui.Checkbox(T("Pausar em Casts Proibidos (Cursed Gaze & Sensory Jammer)", "Pause on Forbidden Casts (Cursed Gaze & Sensory Jammer)"), ref respectForbidden))
        {
            config.RespectForbiddenCasts = respectForbidden;
            Plugin.Configuration.Save();
        }

        var prioritizeBarrier = config.PrioritizeBarrier;
        if (ImGui.Checkbox(T("Priorizar Barreira de Proteção (Escudo da equipe)", "Prioritize Shield Barrier (Party shield first)"), ref prioritizeBarrier))
        {
            config.PrioritizeBarrier = prioritizeBarrier;
            Plugin.Configuration.Save();
        }

        var infinite = config.InfiniteLoops;
        if (ImGui.Checkbox(T("Auto-Loop Infinito (Farma continuamente sem parar)", "Infinite Auto-Loop (Farm non-stop)"), ref infinite))
        {
            config.InfiniteLoops = infinite;
            Plugin.Configuration.Save();
        }

        if (!config.InfiniteLoops)
        {
            ImGui.SameLine();
            var loops = config.RemainingLoops;
            ImGui.SetNextItemWidth(110);
            if (ImGui.InputInt(T("Partidas restantes", "Remaining runs"), ref loops))
            {
                config.RemainingLoops = Math.Max(1, loops);
                config.LoopCount = config.RemainingLoops;
                Plugin.Configuration.Save();
            }
        }
    }

    public void Dispose()
    {
        AutoQueue.Dispose();
        AutoTyper.Dispose();
        try { KeyboardSimulator.TimeEndPeriod(1); } catch { }
    }
}
