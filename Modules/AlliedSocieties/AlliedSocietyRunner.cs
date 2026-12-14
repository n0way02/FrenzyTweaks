using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Memory;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;

namespace FrenzyTweaks.Modules.AlliedSocieties;

public enum RunnerPhase
{
    Idle,
    SwitchGearset,
    Teleporting,
    ApproachingNpc,
    AcceptingQuests,
    RunningQuests,
    Completed,
}

public readonly record struct TribeNpcTarget(uint NpcDataId, string NpcName, uint TerritoryId, Vector3 Position);

/// <summary>
/// Full-auto, Lumina-driven Allied Societies (Beast Tribes) daily orchestrator.
/// Resolves exact Quest Giver NPC DataIds, TerritoryIds, and (X, Y, Z) coordinates directly
/// from Lumina's Quest sheet (BeastTribe + IsRepeatable + IssuerStart + IssuerLocation).
/// </summary>
public sealed unsafe class AlliedSocietyRunner : IDisposable
{
    private readonly AlliedSocietiesConfig config;
    private readonly AlliedSocietyIpc ipc;

    private static readonly object QuestCacheLock = new();
    private static bool questCacheBuilt;
    private static readonly HashSet<ushort> AlliedQuestIds = [];
    private static readonly Dictionary<ushort, string> AlliedQuestNameById = [];
    private static readonly Dictionary<string, ushort> AlliedQuestIdByName = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<uint, List<TribeNpcTarget>> NpcsByBeastTribeId = [];

    private readonly List<AlliedSocietyDef> queue = [];
    private readonly HashSet<ushort> failedQuestIds = [];

    private int currentIndex = -1;
    private int currentNpcIndex;
    private List<TribeNpcTarget> currentTribeNpcs = [];
    private DateTime phaseEnteredUtc = DateTime.UtcNow;
    private DateTime nextActionUtc = DateTime.MinValue;
    private DateTime runnerIdleSinceUtc = DateTime.MinValue;

    private bool moveIssuedForCurrentNpc;
    private int mountAttemptsForCurrentNpc;
    private bool teleportIssuedForCurrentTribe;
    private bool noMoreQuestsAtNpc;
    private int interactAttemptsWithoutNewQuest;
    private int lastAcceptedCountBeforeInteract;
    private ushort currentStartedQuestId;
    private int currentQuestRetries;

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
        EnsureQuestCache();
    }

    private static void EnsureQuestCache()
    {
        if (questCacheBuilt) return;
        lock (QuestCacheLock)
        {
            if (questCacheBuilt) return;
            try
            {
                var questSheet = Plugin.DataManager.GetExcelSheet<Quest>();
                var residentSheet = Plugin.DataManager.GetExcelSheet<ENpcResident>();
                if (questSheet == null) return;

                // Track repeatable quest issuer counts per (BeastTribeId, IssuerDataId) so the main daily NPC comes first!
                var issuerCounts = new Dictionary<(uint TribeId, uint NpcId), (int Count, uint TerritoryId, Vector3 Pos)>();

                foreach (var row in questSheet)
                {
                    var tribeId = row.BeastTribe.RowId;
                    if (tribeId == 0) continue;

                    var qId = (ushort)(row.RowId & 0xFFFF);
                    if (qId == 0) continue;

                    var name = row.Name.ExtractText().Trim();
                    AlliedQuestIds.Add(qId);
                    if (!string.IsNullOrEmpty(name))
                    {
                        AlliedQuestNameById[qId] = name;
                        AlliedQuestIdByName.TryAdd(name, qId);
                    }

                    // Only repeatable daily quests define the daily Quest Giver NPC + exact camp coordinates
                    if (!row.IsRepeatable) continue;

                    var issuerId = row.IssuerStart.RowId;
                    var loc = row.IssuerLocation.ValueNullable;
                    if (issuerId == 0 || loc == null) continue;
                    var terrId = loc.Value.Territory.RowId;
                    if (terrId == 0) continue;

                    var pos = new Vector3(loc.Value.X, loc.Value.Y, loc.Value.Z);
                    var key = (tribeId, issuerId);
                    if (issuerCounts.TryGetValue(key, out var existing))
                        issuerCounts[key] = (existing.Count + 1, existing.TerritoryId, existing.Pos);
                    else
                        issuerCounts[key] = (1, terrId, pos);
                }

                foreach (var group in issuerCounts.GroupBy(kv => kv.Key.TribeId))
                {
                    var list = new List<TribeNpcTarget>();
                    foreach (var entry in group.OrderByDescending(kv => kv.Value.Count))
                    {
                        var npcId = entry.Key.NpcId;
                        var npcName = residentSheet?.GetRowOrDefault(npcId)?.Singular.ExtractText().Trim();
                        if (string.IsNullOrEmpty(npcName)) npcName = $"NPC #{npcId}";
                        list.Add(new TribeNpcTarget(npcId, npcName, entry.Value.TerritoryId, entry.Value.Pos));
                    }
                    NpcsByBeastTribeId[group.Key] = list;
                }

                questCacheBuilt = true;
                Plugin.Log.Info($"[AlliedSocieties] Cached {AlliedQuestIds.Count} Allied Society quests and {NpcsByBeastTribeId.Count} tribe NPC groups from Lumina.");
            }
            catch (Exception ex)
            {
                Plugin.Log.Warning(ex, "[AlliedSocieties] Failed to build Lumina Allied Society quest cache.");
            }
        }
    }

    private static List<TribeNpcTarget> GetNpcTargetsForTribe(AlliedSocietyDef tribe)
    {
        EnsureQuestCache();
        if (NpcsByBeastTribeId.TryGetValue(tribe.BeastTribeId, out var list) && list.Count > 0)
            return list;

        return [new TribeNpcTarget(0, tribe.FallbackNpcName, tribe.FallbackTerritoryId, tribe.FallbackNpcPos)];
    }

    private TribeNpcTarget GetCurrentNpcTarget(AlliedSocietyDef tribe)
    {
        if (currentTribeNpcs.Count == 0)
            currentTribeNpcs = GetNpcTargetsForTribe(tribe);
        var idx = Math.Clamp(currentNpcIndex, 0, currentTribeNpcs.Count - 1);
        return currentTribeNpcs[idx];
    }

    public void Start()
    {
        EnsureQuestCache();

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
        failedQuestIds.Clear();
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
        currentStartedQuestId = 0;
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

            case RunnerPhase.AcceptingQuests:
                TickAcceptingQuests(tribe, now);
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

        var tribe = queue[currentIndex];
        currentTribeNpcs = GetNpcTargetsForTribe(tribe);
        currentNpcIndex = 0;
        moveIssuedForCurrentNpc = false;
        mountAttemptsForCurrentNpc = 0;
        teleportIssuedForCurrentTribe = false;
        noMoreQuestsAtNpc = false;
        interactAttemptsWithoutNewQuest = 0;
        lastAcceptedCountBeforeInteract = 0;
        currentStartedQuestId = 0;
        currentQuestRetries = 0;
        runnerIdleSinceUtc = DateTime.MinValue;

        var primaryNpc = currentTribeNpcs[0];
        Plugin.Log.Info($"[AlliedSocieties] Starting tribe {tribe.NameEn} (BeastTribe={tribe.BeastTribeId}): {currentTribeNpcs.Count} NPC(s), primary='{primaryNpc.NpcName}' (DataId={primaryNpc.NpcDataId}, Terr={primaryNpc.TerritoryId}, Pos={primaryNpc.Position.X:F1},{primaryNpc.Position.Y:F1},{primaryNpc.Position.Z:F1}).");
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

    // ── PHASE 1: Switch Gearset ──
    private void TickSwitchGearset(AlliedSocietyDef tribe, DateTime now)
    {
        if (GetRemainingAllowances() == 0 && GetActiveAlliedSocietyQuests().Count == 0)
        {
            Stop("0/12 daily allowances remaining today.", "0/12 permissões diárias restantes hoje.");
            Plugin.ChatGui.Print("[FrenzyTweaks] Allied Societies: 0/12 daily allowances left today.");
            return;
        }

        var desiredGearset = config.TribeGearsets.TryGetValue(tribe.Id, out var gs) ? gs : 0;
        if (desiredGearset > 0)
        {
            var jobId = GearsetHelper.GetJobIdForUserIndex(desiredGearset);
            if (!GearsetHelper.IsJobAllowedForRole(jobId, tribe.Role))
                desiredGearset = 0;
        }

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
            EnterPhase(RunnerPhase.Teleporting);
    }

    // ── PHASE 2: Teleport via Lifestream ──
    private void TickTeleporting(AlliedSocietyDef tribe, DateTime now)
    {
        if (Plugin.Condition[ConditionFlag.BetweenAreas] || Plugin.Condition[ConditionFlag.BetweenAreas51] || ipc.IsLifestreamBusy())
        {
            SetStatus($"Teleporting to {tribe.AetheryteName} ({tribe.NameEn})...", $"Teleportando para {tribe.AetheryteName} ({tribe.NamePt})...");
            nextActionUtc = now.AddMilliseconds(500);
            return;
        }

        var npcTarget = GetCurrentNpcTarget(tribe);
        var inCorrectZone = Plugin.ClientState.TerritoryType == npcTarget.TerritoryId;
        var player = Plugin.ObjectTable.LocalPlayer;
        var closeEnoughWithoutTp = inCorrectZone && player != null && Vector3.Distance(player.Position, npcTarget.Position) <= 180f;

        if (inCorrectZone && (teleportIssuedForCurrentTribe || closeEnoughWithoutTp))
        {
            moveIssuedForCurrentNpc = false;
            mountAttemptsForCurrentNpc = 0;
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
                nextActionUtc = now.AddSeconds(2.5);
            }
            else
            {
                SetStatus("Lifestream is required to teleport between tribes!", "Lifestream é necessário para teleportar entre tribos!");
                EnterPhase(RunnerPhase.ApproachingNpc);
            }
        }
        else
        {
            nextActionUtc = now.AddMilliseconds(500);
        }
    }

    // ── PHASE 3: Approach Tribe Quest Giver (Auto-Mount + NavMesh + /vnav Fallback + Dismount) ──
    private void TickApproachingNpc(AlliedSocietyDef tribe, DateTime now)
    {
        var player = Plugin.ObjectTable.LocalPlayer;
        if (player == null)
        {
            nextActionUtc = now.AddMilliseconds(500);
            return;
        }

        if (Plugin.Condition[ConditionFlag.BetweenAreas] || Plugin.Condition[ConditionFlag.BetweenAreas51])
        {
            nextActionUtc = now.AddMilliseconds(500);
            return;
        }

        var npcTarget = GetCurrentNpcTarget(tribe);
        var liveNpc = FindQuestGiverNpc(npcTarget);
        var targetPos = liveNpc != null ? liveNpc.Position : npcTarget.Position;
        var dist = Vector3.Distance(player.Position, targetPos);
        var isMounted = Plugin.Condition[ConditionFlag.Mounted];

        if (liveNpc != null && dist <= (isMounted ? 6.0f : 4.2f))
        {
            ipc.StopMovement();

            if (isMounted)
            {
                var am = ActionManager.Instance();
                if (am != null) am->UseAction(ActionType.GeneralAction, 23);
                SetStatus($"Dismounting near {npcTarget.NpcName}...", $"Desmontando perto de {npcTarget.NpcName}...");
                nextActionUtc = now.AddMilliseconds(800);
                return;
            }

            interactAttemptsWithoutNewQuest = 0;
            lastAcceptedCountBeforeInteract = GetActiveAlliedSocietyQuests().Count;
            EnterPhase(RunnerPhase.AcceptingQuests);
            nextActionUtc = now.AddMilliseconds(400);
            return;
        }

        if ((now - phaseEnteredUtc).TotalSeconds > 60)
        {
            ipc.StopMovement();
            EnterPhase(GetActiveAlliedSocietyQuests().Count > 0 ? RunnerPhase.RunningQuests : RunnerPhase.AcceptingQuests);
            return;
        }

        if (!ipc.HasVnavmesh)
        {
            SetStatus("vnavmesh plugin is required to walk to the NPC!", "O plugin vnavmesh é necessário para andar até o NPC!");
            nextActionUtc = now.AddSeconds(1);
            return;
        }

        if (!ipc.IsVnavReady())
        {
            SetStatus($"Waiting for vnavmesh to load {tribe.NameEn} map...", $"Aguardando vnavmesh carregar o mapa de {tribe.NamePt}...");
            nextActionUtc = now.AddMilliseconds(600);
            return;
        }

        // Auto-mount before flying if the NPC is far (>18m)
        if (dist > 18f && !isMounted && !Plugin.Condition[ConditionFlag.Casting] && mountAttemptsForCurrentNpc < 2)
        {
            ipc.StopMovement();
            var am = ActionManager.Instance();
            if (am != null)
            {
                am->UseAction(ActionType.GeneralAction, 9); // Mount Roulette
                mountAttemptsForCurrentNpc++;
                SetStatus($"Mounting up for {npcTarget.NpcName} ({dist:F0}m)...", $"Montando para ir até {npcTarget.NpcName} ({dist:F0}m)...");
                nextActionUtc = now.AddMilliseconds(2200);
                return;
            }
        }

        if (Plugin.Condition[ConditionFlag.Casting])
        {
            nextActionUtc = now.AddMilliseconds(400);
            return;
        }

        if (!moveIssuedForCurrentNpc || !ipc.IsVnavMoving())
        {
            var navDest = ipc.NearestNavPoint(targetPos, 10f, 10f) ?? targetPos;
            var shouldFly = dist > 18f && isMounted;
            var ok = ipc.MoveTo(navDest, fly: shouldFly);
            if (!ok && shouldFly)
                ok = ipc.MoveTo(navDest, fly: false);

            if (!ok)
            {
                // Final fallback via vnavmesh chat command
                var cmd = shouldFly ? "/vnav flyto" : "/vnav moveto";
                AlliedSocietyIpc.ExecuteCommand(string.Create(CultureInfo.InvariantCulture, $"{cmd} {navDest.X:F2} {navDest.Y:F2} {navDest.Z:F2}"));
            }

            Plugin.Log.Info($"[AlliedSocieties] Approach '{npcTarget.NpcName}' dist={dist:F1}m -> ({navDest.X:F1}, {navDest.Y:F1}, {navDest.Z:F1}) fly={shouldFly} ipcOk={ok}");
            moveIssuedForCurrentNpc = true;
            nextActionUtc = now.AddMilliseconds(1100);
            return;
        }

        SetStatus(
            $"Moving to {npcTarget.NpcName} ({tribe.NameEn}, {dist:F0}m)...",
            $"Indo até {npcTarget.NpcName} ({tribe.NamePt}, {dist:F0}m)...");
        nextActionUtc = now.AddMilliseconds(500);
    }

    // ── PHASE 4: Interact with NPC & Auto-Accept Available Daily Quests ──
    private void TickAcceptingQuests(AlliedSocietyDef tribe, DateTime now)
    {
        var activeQuests = GetActiveAlliedSocietyQuests();
        var npcTarget = GetCurrentNpcTarget(tribe);

        // 1. Handle JournalAccept (click Accept!)
        if (TryGetReadyAddon("JournalAccept", out var journalAccept))
        {
            FireCallbackInt(journalAccept, 3);
            SetStatus($"Accepting {tribe.NameEn} daily quest...", $"Aceitando quest diária de {tribe.NamePt}...");
            nextActionUtc = now.AddMilliseconds(750);
            return;
        }

        // 2. Handle SelectYesno confirmation if prompted
        if (TryGetReadyAddon("SelectYesno", out var yesNo))
        {
            FireCallbackInt(yesNo, 0);
            nextActionUtc = now.AddMilliseconds(600);
            return;
        }

        // 3. Handle Talk dialogue (works even if TextAdvance is off)
        if (TryGetReadyAddon("Talk", out var talk))
        {
            talk->FireCallback(0, null, true);
            nextActionUtc = now.AddMilliseconds(350);
            return;
        }

        // 4. Handle SelectIconString menu on Quest Giver NPC
        if (TryGetReadyAddon("SelectIconString", out var rawIconStr))
        {
            var iconStr = (AddonSelectIconString*)rawIconStr;
            var entryCount = iconStr->PopupMenu.PopupMenu.EntryCount;
            var matchedIdx = -1;
            var matchedName = string.Empty;

            for (var i = 0; i < entryCount; i++)
            {
                var namePtr = iconStr->PopupMenu.PopupMenu.EntryNames[i];
                if (namePtr.Value == null) continue;
                var text = MemoryHelper.ReadSeStringNullTerminated((nint)namePtr.Value).TextValue.Trim();
                if (string.IsNullOrEmpty(text)) continue;

                if (AlliedQuestIdByName.TryGetValue(text, out var qId) && !activeQuests.Contains(qId))
                {
                    matchedIdx = i;
                    matchedName = text;
                    break;
                }
            }

            if (matchedIdx >= 0)
            {
                FireCallbackInt(rawIconStr, matchedIdx);
                SetStatus($"Selecting daily: {matchedName}", $"Selecionando diária: {matchedName}");
                nextActionUtc = now.AddMilliseconds(750);
                return;
            }

            FireCallbackInt(rawIconStr, -1);
            nextActionUtc = now.AddMilliseconds(600);
            AdvanceNpcOrRunQuests(tribe);
            return;
        }

        if (Plugin.Condition[ConditionFlag.OccupiedInQuestEvent]
            || Plugin.Condition[ConditionFlag.OccupiedInCutSceneEvent]
            || Plugin.Condition[ConditionFlag.WatchingCutscene])
        {
            nextActionUtc = now.AddMilliseconds(400);
            return;
        }

        if (activeQuests.Count >= 3 || GetRemainingAllowances() == 0)
        {
            TransitionAfterAccepting(tribe);
            return;
        }

        if (activeQuests.Count > lastAcceptedCountBeforeInteract)
        {
            lastAcceptedCountBeforeInteract = activeQuests.Count;
            interactAttemptsWithoutNewQuest = 0;
        }
        else if (interactAttemptsWithoutNewQuest >= 2 || (now - phaseEnteredUtc).TotalSeconds > 30)
        {
            AdvanceNpcOrRunQuests(tribe);
            return;
        }

        var liveNpc = FindQuestGiverNpc(npcTarget);
        if (liveNpc == null)
        {
            AdvanceNpcOrRunQuests(tribe);
            return;
        }

        var ts = TargetSystem.Instance();
        if (ts != null)
        {
            ts->InteractWithObject((GameObject*)liveNpc.Address);
            interactAttemptsWithoutNewQuest++;
            SetStatus(
                $"Talking to {npcTarget.NpcName} ({activeQuests.Count}/3 accepted)...",
                $"Falando com {npcTarget.NpcName} ({activeQuests.Count}/3 aceitas)...");
        }

        nextActionUtc = now.AddMilliseconds(1000);
    }

    private void AdvanceNpcOrRunQuests(AlliedSocietyDef tribe)
    {
        // For ARR/multi-NPC tribes, check remaining NPCs in the same camp if we still have < 3 quests
        if (currentNpcIndex + 1 < currentTribeNpcs.Count && GetActiveAlliedSocietyQuests().Count < 3 && GetRemainingAllowances() != 0)
        {
            currentNpcIndex++;
            moveIssuedForCurrentNpc = false;
            mountAttemptsForCurrentNpc = 0;
            EnterPhase(RunnerPhase.ApproachingNpc);
            return;
        }

        noMoreQuestsAtNpc = true;
        TransitionAfterAccepting(tribe);
    }

    private void TransitionAfterAccepting(AlliedSocietyDef tribe)
    {
        var activeQuests = GetActiveAlliedSocietyQuests();
        if (activeQuests.Count > 0)
        {
            currentStartedQuestId = 0;
            currentQuestRetries = 0;
            runnerIdleSinceUtc = DateTime.MinValue;
            EnterPhase(RunnerPhase.RunningQuests);
        }
        else
        {
            CompletedTribesCount++;
            Plugin.ChatGui.Print($"[FrenzyTweaks] {tribe.NameEn}: no dailies available today ({CompletedTribesCount}/{queue.Count}).");
            AdvanceToNextTribe();
        }
    }

    // ── PHASE 5: Feed Each Accepted Quest to Questionable via StartSingleQuest IPC ──
    private void TickRunningQuests(AlliedSocietyDef tribe, DateTime now)
    {
        var activeQuests = GetActiveAlliedSocietyQuests()
            .Where(q => !failedQuestIds.Contains(q))
            .ToList();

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
            runnerIdleSinceUtc = DateTime.MinValue;
            var curQ = ipc.GetQuestionableCurrentQuest();
            var label = !string.IsNullOrWhiteSpace(curQ)
                ? curQ
                : (currentStartedQuestId != 0 && AlliedQuestNameById.TryGetValue(currentStartedQuestId, out var qn) ? qn : string.Empty);
            var tag = string.IsNullOrWhiteSpace(label) ? string.Empty : $" [{label}]";
            SetStatus(
                $"Running {tribe.NameEn} ({activeQuests.Count} left){tag}...",
                $"Fazendo {tribe.NamePt} ({activeQuests.Count} restantes){tag}...");
            nextActionUtc = now.AddMilliseconds(800);
            return;
        }

        if (activeQuests.Count == 0)
        {
            if (!noMoreQuestsAtNpc && GetRemainingAllowances() > 0)
            {
                currentNpcIndex = 0;
                moveIssuedForCurrentNpc = false;
                mountAttemptsForCurrentNpc = 0;
                EnterPhase(RunnerPhase.ApproachingNpc);
                return;
            }

            CompletedTribesCount++;
            Plugin.ChatGui.Print($"[FrenzyTweaks] Finished {tribe.NameEn} ({CompletedTribesCount}/{queue.Count})!");
            AdvanceToNextTribe();
            return;
        }

        var nextQuestId = activeQuests[0];
        var nextQuestName = AlliedQuestNameById.TryGetValue(nextQuestId, out var name) ? name : $"#{nextQuestId}";

        if (nextQuestId != currentStartedQuestId)
        {
            currentStartedQuestId = nextQuestId;
            currentQuestRetries = 0;
            runnerIdleSinceUtc = DateTime.MinValue;

            if (ipc.StartSingleQuest(nextQuestId))
            {
                SetStatus($"Starting {nextQuestName} via Questionable...", $"Iniciando {nextQuestName} via Questionable...");
                nextActionUtc = now.AddSeconds(2.5);
                return;
            }

            failedQuestIds.Add(nextQuestId);
            Plugin.ChatGui.PrintError($"[FrenzyTweaks] Questionable does not support or failed to start '{nextQuestName}' (#{nextQuestId}). Skipping.");
            nextActionUtc = now.AddMilliseconds(500);
            return;
        }

        if (runnerIdleSinceUtc == DateTime.MinValue)
        {
            runnerIdleSinceUtc = now;
            SetStatus($"Waiting on {nextQuestName}...", $"Aguardando {nextQuestName}...");
            nextActionUtc = now.AddMilliseconds(500);
            return;
        }

        var idleElapsed = (now - runnerIdleSinceUtc).TotalSeconds;
        var confirmSec = Math.Clamp(config.IdleConfirmSeconds, 3, 20);
        if (idleElapsed >= confirmSec)
        {
            if (currentQuestRetries < 1)
            {
                currentQuestRetries++;
                runnerIdleSinceUtc = DateTime.MinValue;
                if (ipc.StartSingleQuest(nextQuestId))
                {
                    SetStatus($"Retrying {nextQuestName}...", $"Retentando {nextQuestName}...");
                    nextActionUtc = now.AddSeconds(2.5);
                    return;
                }
            }

            failedQuestIds.Add(nextQuestId);
            Plugin.ChatGui.PrintError($"[FrenzyTweaks] '{nextQuestName}' (#{nextQuestId}) stalled in Questionable — skipping to next.");
            currentStartedQuestId = 0;
            runnerIdleSinceUtc = DateTime.MinValue;
        }

        nextActionUtc = now.AddMilliseconds(500);
    }

    // ── Game Memory & Addon Helpers ──

    private static IGameObject? FindQuestGiverNpc(TribeNpcTarget target)
    {
        foreach (var obj in Plugin.ObjectTable)
        {
            if (obj == null) continue;
            if (target.NpcDataId != 0 && obj.BaseId == target.NpcDataId)
                return obj;
        }

        foreach (var obj in Plugin.ObjectTable)
        {
            if (obj == null) continue;
            if (string.Equals(obj.Name.TextValue, target.NpcName, StringComparison.OrdinalIgnoreCase))
                return obj;
        }

        return null;
    }

    private static bool TryGetReadyAddon(string name, out AtkUnitBase* addon)
    {
        addon = null;
        var ptr = Plugin.GameGui.GetAddonByName(name, 1);
        if (ptr.Address == nint.Zero) return false;
        var raw = (AtkUnitBase*)ptr.Address;
        if (raw == null || !raw->IsVisible || !raw->IsReady) return false;
        addon = raw;
        return true;
    }

    private static void FireCallbackInt(AtkUnitBase* addon, int value)
    {
        var vals = stackalloc AtkValue[1];
        vals[0].Type = AtkValueType.Int;
        vals[0].Int = value;
        addon->FireCallback(1, vals, true);
    }

    public static List<ushort> GetActiveAlliedSocietyQuests()
    {
        EnsureQuestCache();
        var list = new List<ushort>();
        try
        {
            var qm = QuestManager.Instance();
            if (qm == null) return list;

            for (var i = 0; i < qm->NormalQuests.Length; i++)
            {
                var qId = qm->NormalQuests[i].QuestId;
                if (qId != 0 && AlliedQuestIds.Contains(qId))
                    list.Add(qId);
            }
        }
        catch { }
        return list;
    }

    public static int CountActiveDailyQuests() => GetActiveAlliedSocietyQuests().Count;

    public static int GetRemainingAllowances()
    {
        try
        {
            var qm = QuestManager.Instance();
            if (qm == null) return -1;
            return (int)qm->GetBeastTribeAllowance();
        }
        catch
        {
            return -1;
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
