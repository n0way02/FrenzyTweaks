using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace FrenzyTweaks.Modules.AlliedSocieties;

public enum RunnerPhase
{
    Idle,
    SwitchGearset,
    Teleporting,
    ApproachingNpc,
    RunningQuests,
    Completed,
}

/// <summary>
/// Frame-driven, non-blocking Allied Societies (Beast Tribes) daily orchestrator.
/// Switches to the user's chosen Gearset per tribe, teleports via Lifestream, approaches the
/// tribe's quest giver via vnavmesh, and delegates daily quest execution to Questionable/QuestFlow.
/// </summary>
public sealed class AlliedSocietyRunner : IDisposable
{
    private readonly AlliedSocietiesConfig config;
    private readonly AlliedSocietyIpc ipc;

    private readonly List<AlliedSocietyDef> queue = [];
    private int currentIndex = -1;
    private DateTime phaseEnteredUtc = DateTime.UtcNow;
    private DateTime nextActionUtc = DateTime.MinValue;
    private DateTime runnerIdleSinceUtc = DateTime.MinValue;
    private bool sawRunnerActiveForCurrentTribe;
    private bool moveIssuedForCurrentTribe;
    private bool teleportIssuedForCurrentTribe;

    public RunnerPhase Phase { get; private set; } = RunnerPhase.Idle;
    public bool IsRunning => Phase is not RunnerPhase.Idle and not RunnerPhase.Completed;
    public AlliedSocietyDef? CurrentTribe => currentIndex >= 0 && currentIndex < queue.Count ? queue[currentIndex] : null;
    public int CompletedTribesCount { get; private set; }
    public int TotalQueuedTribes => queue.Count;
    public string StatusEn { get; private set; } = "Idle";
    public string StatusPt { get; private set; } = "Parado";

    public AlliedSocietyRunner(AlliedSocietiesConfig config, AlliedSocietyIpc ipc)
    {
        this.config = config;
        this.ipc = ipc;
    }

    public void Start()
    {
        if (!Plugin.ClientState.IsLoggedIn)
        {
            SetStatus("Log in to a character first.", "Entre em um personagem primeiro.");
            return;
        }

        if (!ipc.HasQuestRunner)
        {
            SetStatus("Questionable (or QuestFlow) is required!", "Instale e ative o plugin Questionable (ou QuestFlow)!");
            Plugin.ChatGui.PrintError("[FrenzyTweaks] Questionable (or QuestFlow) must be installed and enabled to run Allied Society dailies.");
            return;
        }

        queue.Clear();
        foreach (var tribe in AlliedSocietyCatalog.All)
        {
            if (config.EnabledTribes.TryGetValue(tribe.Id, out var enabled) && enabled)
                queue.Add(tribe);
        }

        if (queue.Count == 0)
        {
            SetStatus("Select at least one Allied Society first.", "Selecione pelo menos uma Allied Society primeiro.");
            return;
        }

        CompletedTribesCount = 0;
        currentIndex = -1;

        if (config.AutoEnableTextAdvance)
            ipc.SetTextAdvanceEnabled(true);

        AdvanceToNextTribe();
    }

    public void Stop(string? reasonEn = null, string? reasonPt = null)
    {
        ipc.StopQuestRunner(config.QuestRunnerCommand);
        ipc.StopMovement();
        Phase = RunnerPhase.Idle;
        currentIndex = -1;
        SetStatus(reasonEn ?? "Stopped.", reasonPt ?? "Parado.");
    }

    public void SkipCurrentTribe()
    {
        if (!IsRunning) return;
        ipc.StopQuestRunner(config.QuestRunnerCommand);
        ipc.StopMovement();
        AdvanceToNextTribe();
    }

    public void Update()
    {
        if (!IsRunning) return;
        if (!Plugin.ClientState.IsLoggedIn)
        {
            Stop("Paused (logged out).", "Pausado (deslogado).");
            return;
        }

        var tribe = CurrentTribe;
        if (tribe == null)
        {
            FinishAll();
            return;
        }

        var now = DateTime.UtcNow;
        if (now < nextActionUtc) return;

        switch (Phase)
        {
            case RunnerPhase.SwitchGearset:
                TickSwitchGearset(tribe, now);
                break;

            case RunnerPhase.Teleporting:
                TickTeleporting(tribe, now);
                break;

            case RunnerPhase.ApproachingNpc:
                TickApproachingNpc(tribe, now);
                break;

            case RunnerPhase.RunningQuests:
                TickRunningQuests(tribe, now);
                break;
        }
    }

    private void AdvanceToNextTribe()
    {
        currentIndex++;
        if (currentIndex >= queue.Count)
        {
            FinishAll();
            return;
        }

        sawRunnerActiveForCurrentTribe = false;
        moveIssuedForCurrentTribe = false;
        teleportIssuedForCurrentTribe = false;
        runnerIdleSinceUtc = DateTime.MinValue;
        EnterPhase(RunnerPhase.SwitchGearset);
    }

    private void FinishAll()
    {
        ipc.StopQuestRunner(config.QuestRunnerCommand);
        ipc.StopMovement();
        Phase = RunnerPhase.Completed;
        SetStatus(
            $"All {CompletedTribesCount} selected tribes finished!",
            $"Todas as {CompletedTribesCount} tribos selecionadas concluídas!");
        Plugin.ChatGui.Print($"[FrenzyTweaks] Allied Societies complete ({CompletedTribesCount}/{queue.Count})!");
    }

    private void EnterPhase(RunnerPhase next)
    {
        Phase = next;
        phaseEnteredUtc = DateTime.UtcNow;
        nextActionUtc = DateTime.UtcNow;
    }

    private void TickSwitchGearset(AlliedSocietyDef tribe, DateTime now)
    {
        var desiredGearset = config.TribeGearsets.TryGetValue(tribe.Id, out var gs) ? gs : 0;
        if (desiredGearset <= 0)
        {
            EnterPhase(RunnerPhase.Teleporting);
            return;
        }

        if (Plugin.Condition[ConditionFlag.InCombat]
            || Plugin.Condition[ConditionFlag.Casting]
            || Plugin.Condition[ConditionFlag.BetweenAreas]
            || Plugin.Condition[ConditionFlag.BetweenAreas51])
        {
            SetStatus($"Waiting to switch gearset for {tribe.NameEn}...", $"Aguardando para trocar de job ({tribe.NamePt})...");
            nextActionUtc = now.AddMilliseconds(500);
            return;
        }

        var localPlayer = Plugin.ObjectTable.LocalPlayer;
        var targetJobId = GearsetHelper.GetJobIdForUserIndex(desiredGearset);
        if (localPlayer != null && targetJobId != 0 && localPlayer.ClassJob.RowId == targetJobId)
        {
            EnterPhase(RunnerPhase.Teleporting);
            return;
        }

        SetStatus($"Switching to Gearset #{desiredGearset} for {tribe.NameEn}...", $"Trocando para Gearset #{desiredGearset} ({tribe.NamePt})...");
        GearsetHelper.TryEquipUserIndex(desiredGearset);
        nextActionUtc = now.AddMilliseconds(1400);

        if ((now - phaseEnteredUtc).TotalSeconds > 12)
        {
            // Proceed even if job couldn't verify (e.g. already same job / gearset invalid)
            EnterPhase(RunnerPhase.Teleporting);
        }
    }

    private void TickTeleporting(AlliedSocietyDef tribe, DateTime now)
    {
        if (Plugin.Condition[ConditionFlag.BetweenAreas] || Plugin.Condition[ConditionFlag.BetweenAreas51] || ipc.IsLifestreamBusy())
        {
            SetStatus($"Teleporting to {tribe.AetheryteName} ({tribe.NameEn})...", $"Teleportando para {tribe.AetheryteName} ({tribe.NamePt})...");
            nextActionUtc = now.AddMilliseconds(500);
            return;
        }

        if (Plugin.ClientState.TerritoryType == tribe.TerritoryId)
        {
            EnterPhase(RunnerPhase.ApproachingNpc);
            nextActionUtc = now.AddMilliseconds(900);
            return;
        }

        if (!teleportIssuedForCurrentTribe || (now - phaseEnteredUtc).TotalSeconds > 20)
        {
            ipc.StopMovement();
            if (ipc.HasLifestream)
            {
                ipc.TeleportViaLifestream(tribe.AetheryteName);
                teleportIssuedForCurrentTribe = true;
                phaseEnteredUtc = now;
                SetStatus($"Teleporting to {tribe.AetheryteName}...", $"Teleportando para {tribe.AetheryteName}...");
                nextActionUtc = now.AddSeconds(2);
            }
            else
            {
                // Let Questionable handle teleport if Lifestream isn't installed
                EnterPhase(RunnerPhase.RunningQuests);
            }
        }
        else
        {
            nextActionUtc = now.AddMilliseconds(500);
        }
    }

    private void TickApproachingNpc(AlliedSocietyDef tribe, DateTime now)
    {
        var player = Plugin.ObjectTable.LocalPlayer;
        if (player == null)
        {
            nextActionUtc = now.AddMilliseconds(500);
            return;
        }

        if (!ipc.HasVnavmesh || !ipc.IsVnavReady())
        {
            EnterPhase(RunnerPhase.RunningQuests);
            return;
        }

        // Prefer live NPC position from ObjectTable if loaded, otherwise fallback coordinates
        var targetPos = tribe.FallbackNpcPos;
        foreach (var obj in Plugin.ObjectTable)
        {
            if (obj == null) continue;
            if (string.Equals(obj.Name.TextValue, tribe.QuestGiverNpc, StringComparison.OrdinalIgnoreCase))
            {
                targetPos = obj.Position;
                break;
            }
        }

        var dist = Vector3.Distance(player.Position, targetPos);
        if (dist <= 8.0f || (now - phaseEnteredUtc).TotalSeconds > 35)
        {
            ipc.StopMovement();
            EnterPhase(RunnerPhase.RunningQuests);
            return;
        }

        if (!moveIssuedForCurrentTribe || !ipc.IsVnavMoving())
        {
            ipc.MoveTo(targetPos, fly: true);
            moveIssuedForCurrentTribe = true;
        }

        SetStatus(
            $"Moving to {tribe.QuestGiverNpc} ({tribe.NameEn}, {dist:F0}m)...",
            $"Indo até {tribe.QuestGiverNpc} ({tribe.NamePt}, {dist:F0}m)...");
        nextActionUtc = now.AddMilliseconds(500);
    }

    private void TickRunningQuests(AlliedSocietyDef tribe, DateTime now)
    {
        // Kick off Questionable / QuestFlow on entry
        if (!sawRunnerActiveForCurrentTribe && (now - phaseEnteredUtc).TotalSeconds < 2.0)
        {
            ipc.StartQuestRunner(config.QuestRunnerCommand);
            SetStatus($"Starting {tribe.NameEn} dailies via Questionable...", $"Iniciando dailies de {tribe.NamePt} via Questionable...");
            nextActionUtc = now.AddSeconds(2);
            return;
        }

        var qstRunning = ipc.IsQuestionableRunning();
        var busyInGame = Plugin.Condition[ConditionFlag.InCombat]
            || Plugin.Condition[ConditionFlag.OccupiedInQuestEvent]
            || Plugin.Condition[ConditionFlag.OccupiedInCutSceneEvent]
            || Plugin.Condition[ConditionFlag.WatchingCutscene]
            || Plugin.Condition[ConditionFlag.BetweenAreas]
            || Plugin.Condition[ConditionFlag.BetweenAreas51]
            || ipc.IsVnavMoving()
            || ipc.IsLifestreamBusy();

        if (qstRunning || busyInGame)
        {
            if (qstRunning) sawRunnerActiveForCurrentTribe = true;
            runnerIdleSinceUtc = DateTime.MinValue;
            var curQ = ipc.GetQuestionableCurrentQuest();
            var qTag = string.IsNullOrWhiteSpace(curQ) ? string.Empty : $" [{curQ}]";
            SetStatus(
                $"Running {tribe.NameEn} dailies{qTag}...",
                $"Fazendo dailies de {tribe.NamePt}{qTag}...");
            nextActionUtc = now.AddMilliseconds(800);
            return;
        }

        // Runner is idle — wait for IdleConfirmSeconds before assuming this tribe is finished for today
        if (runnerIdleSinceUtc == DateTime.MinValue)
        {
            runnerIdleSinceUtc = now;
            SetStatus(
                $"Checking if {tribe.NameEn} has more quests...",
                $"Verificando se {tribe.NamePt} tem mais quests...");
            nextActionUtc = now.AddMilliseconds(500);
            return;
        }

        var idleElapsed = (now - runnerIdleSinceUtc).TotalSeconds;
        var confirmSec = Math.Clamp(config.IdleConfirmSeconds, 3, 20);
        if (idleElapsed >= confirmSec)
        {
            CompletedTribesCount++;
            Plugin.ChatGui.Print($"[FrenzyTweaks] Finished {tribe.NameEn} ({CompletedTribesCount}/{queue.Count}).");
            AdvanceToNextTribe();
            return;
        }

        nextActionUtc = now.AddMilliseconds(500);
    }

    public static unsafe int CountActiveDailyQuests()
    {
        try
        {
            var qm = QuestManager.Instance();
            if (qm == null) return 0;
            var count = 0;
            for (var i = 0; i < qm->DailyQuests.Length; i++)
            {
                if (qm->DailyQuests[i].QuestId != 0) count++;
            }
            return count;
        }
        catch
        {
            return 0;
        }
    }

    private void SetStatus(string en, string pt)
    {
        StatusEn = en;
        StatusPt = pt;
    }

    public void Dispose()
    {
        if (IsRunning)
            Stop();
    }
}
