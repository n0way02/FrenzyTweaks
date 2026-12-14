using System;
using System.Collections.Generic;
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

/// <summary>
/// Full-auto, frame-driven Allied Societies (Beast Tribes) daily orchestrator.
/// 1. Equips per-tribe Gearset.
/// 2. Teleports to the tribe's Aetheryte via Lifestream.
/// 3. Approaches the tribe's Quest Giver via vnavmesh and dismounts.
/// 4. Interacts with the NPC, reads SelectIconString against Lumina's Quest sheet (BeastTribe != 0),
///    and accepts available daily quests (handling SelectIconString, Talk, JournalAccept, SelectYesno).
/// 5. Feeds each accepted daily quest ID directly to Questionable / QuestFlow via StartSingleQuest IPC
///    until all accepted dailies for the tribe are completed, then advances to the next tribe.
/// </summary>
public sealed unsafe class AlliedSocietyRunner : IDisposable
{
    private readonly AlliedSocietiesConfig config;
    private readonly AlliedSocietyIpc ipc;

    // Cached Lumina lookup of all Allied Society (Beast Tribe) quests & exact NPC coordinates
    private static readonly object QuestCacheLock = new();
    private static bool questCacheBuilt;
    private static readonly HashSet<ushort> AlliedQuestIds = [];
    private static readonly Dictionary<ushort, string> AlliedQuestNameById = [];
    private static readonly Dictionary<string, ushort> AlliedQuestIdByName = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, (uint TerritoryId, Vector3 Pos)> ResolvedNpcByTribeId = new(StringComparer.OrdinalIgnoreCase);

    private readonly List<AlliedSocietyDef> queue = [];
    private readonly HashSet<ushort> failedQuestIds = [];

    private int currentIndex = -1;
    private DateTime phaseEnteredUtc = DateTime.UtcNow;
    private DateTime nextActionUtc = DateTime.MinValue;
    private DateTime runnerIdleSinceUtc = DateTime.MinValue;

    private bool moveIssuedForCurrentTribe;
    private int mountAttemptsForCurrentTribe;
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
                var sheet = Plugin.DataManager.GetExcelSheet<Quest>();
                if (sheet != null)
                {
                    foreach (var row in sheet)
                    {
                        if (row.BeastTribe.RowId == 0) continue;
                        var qId = (ushort)(row.RowId & 0xFFFF);
                        if (qId == 0) continue;
                        var name = row.Name.ExtractText().Trim();
                        AlliedQuestIds.Add(qId);
                        if (!string.IsNullOrEmpty(name))
                        {
                            AlliedQuestNameById[qId] = name;
                            AlliedQuestIdByName.TryAdd(name, qId);
                        }
                    }
                    questCacheBuilt = true;
                    Plugin.Log.Info($"[AlliedSocieties] Cached {AlliedQuestIds.Count} Allied Society quests from Lumina.");
                }

                // Resolve exact Quest Giver NPC coordinates & TerritoryId from Lumina ENpcResident + Level sheets
                var residentSheet = Plugin.DataManager.GetExcelSheet<ENpcResident>();
                var levelSheet = Plugin.DataManager.GetExcelSheet<Level>();
                if (residentSheet != null && levelSheet != null)
                {
                    var npcNameToTribes = AlliedSocietyCatalog.All
                        .GroupBy(t => t.QuestGiverNpc, StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

                    var npcIdToTribes = new Dictionary<uint, List<AlliedSocietyDef>>();
                    foreach (var r in residentSheet)
                    {
                        var singular = r.Singular.ExtractText().Trim();
                        if (string.IsNullOrEmpty(singular)) continue;
                        if (npcNameToTribes.TryGetValue(singular, out var matchingTribes))
                            npcIdToTribes[r.RowId] = matchingTribes;
                    }

                    foreach (var lvl in levelSheet)
                    {
                        if (lvl.Type != 8) continue; // Type 8 = EventNpc
                        if (!npcIdToTribes.TryGetValue(lvl.Object.RowId, out var matchingTribes)) continue;
                        var terrId = lvl.Territory.RowId;
                        if (terrId == 0) continue;
                        var pos = new Vector3(lvl.X, lvl.Y, lvl.Z);

                        foreach (var tribe in matchingTribes)
                        {
                            // Prefer exact catalog TerritoryId match if the NPC appears in multiple territories
                            if (!ResolvedNpcByTribeId.TryGetValue(tribe.Id, out var existing)
                                || (terrId == tribe.TerritoryId && existing.TerritoryId != tribe.TerritoryId))
                            {
                                ResolvedNpcByTribeId[tribe.Id] = (terrId, pos);
                            }
                        }
                    }

                    Plugin.Log.Info($"[AlliedSocieties] Resolved exact Lumina coordinates for {ResolvedNpcByTribeId.Count}/{AlliedSocietyCatalog.All.Count} tribe NPCs.");
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.Warning(ex, "[AlliedSocieties] Failed to build Lumina Allied Society quest cache.");
            }
        }
    }

    private static uint GetResolvedTerritoryId(AlliedSocietyDef tribe)
    {
        return ResolvedNpcByTribeId.TryGetValue(tribe.Id, out var info) && info.TerritoryId != 0
            ? info.TerritoryId
            : tribe.TerritoryId;
    }

    private static Vector3 GetResolvedNpcPos(AlliedSocietyDef tribe)
    {
        return ResolvedNpcByTribeId.TryGetValue(tribe.Id, out var info)
            ? info.Pos
            : tribe.FallbackNpcPos;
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

        moveIssuedForCurrentTribe = false;
        mountAttemptsForCurrentTribe = 0;
        teleportIssuedForCurrentTribe = false;
        noMoreQuestsAtNpc = false;
        interactAttemptsWithoutNewQuest = 0;
        lastAcceptedCountBeforeInteract = 0;
        currentStartedQuestId = 0;
        currentQuestRetries = 0;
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

    // ── PHASE 1: Switch Gearset ──
    private void TickSwitchGearset(AlliedSocietyDef tribe, DateTime now)
    {
        // If 0 allowances left AND 0 active allied quests in journal, stop early with helpful message
        if (GetRemainingAllowances() == 0 && GetActiveAlliedSocietyQuests().Count == 0)
        {
            Stop("0/12 daily allowances remaining today.", "0/12 permissões diárias restantes hoje.");
            Plugin.ChatGui.Print("[FrenzyTweaks] Allied Societies: 0/12 daily allowances left today.");
            return;
        }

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

        var targetTerritory = GetResolvedTerritoryId(tribe);
        if (Plugin.ClientState.TerritoryType == targetTerritory)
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
                SetStatus("Lifestream is required to teleport between tribes!", "Lifestream é necessário para teleportar entre tribos!");
                EnterPhase(RunnerPhase.ApproachingNpc);
            }
        }
        else
        {
            nextActionUtc = now.AddMilliseconds(500);
        }
    }

    // ── PHASE 3: Approach Tribe Quest Giver (Auto-Mount + NavMesh + Dismount) ──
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

        var npc = FindQuestGiverNpc(tribe.QuestGiverNpc);
        var targetPos = npc != null ? npc.Position : GetResolvedNpcPos(tribe);
        var dist = Vector3.Distance(player.Position, targetPos);
        var isMounted = Plugin.Condition[ConditionFlag.Mounted];

        // If we are close enough to the live NPC: dismount if needed, then enter AcceptingQuests
        if (npc != null && dist <= (isMounted ? 6.0f : 4.2f))
        {
            ipc.StopMovement();

            if (isMounted)
            {
                var am = ActionManager.Instance();
                if (am != null) am->UseAction(ActionType.GeneralAction, 23);
                SetStatus($"Dismounting near {tribe.QuestGiverNpc}...", $"Desmontando perto de {tribe.QuestGiverNpc}...");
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

        // Auto-mount before flying if the NPC is far away (>18m)
        if (dist > 18f && !isMounted && !Plugin.Condition[ConditionFlag.Casting] && mountAttemptsForCurrentTribe < 2)
        {
            ipc.StopMovement();
            var am = ActionManager.Instance();
            if (am != null)
            {
                am->UseAction(ActionType.GeneralAction, 9); // Mount Roulette
                mountAttemptsForCurrentTribe++;
                SetStatus($"Mounting up for {tribe.QuestGiverNpc} ({dist:F0}m)...", $"Montando para ir até {tribe.QuestGiverNpc} ({dist:F0}m)...");
                nextActionUtc = now.AddMilliseconds(2200);
                return;
            }
        }

        if (Plugin.Condition[ConditionFlag.Casting])
        {
            nextActionUtc = now.AddMilliseconds(400);
            return;
        }

        if (!moveIssuedForCurrentTribe || !ipc.IsVnavMoving())
        {
            // Project NPC position onto the NavMesh so vnavmesh never rejects elevated/counter NPCs
            var navDest = ipc.NearestNavPoint(targetPos, 8f, 8f) ?? targetPos;
            var shouldFly = dist > 18f && isMounted;
            var ok = ipc.MoveTo(navDest, fly: shouldFly);
            if (!ok && shouldFly)
            {
                // Fallback to ground pathing if aerial pathing isn't available in this zone
                ok = ipc.MoveTo(navDest, fly: false);
            }
            Plugin.Log.Info($"[AlliedSocieties] MoveTo {tribe.QuestGiverNpc} ({navDest.X:F1}, {navDest.Y:F1}, {navDest.Z:F1}, fly={shouldFly}) -> ok={ok}");
            moveIssuedForCurrentTribe = true;
            nextActionUtc = now.AddMilliseconds(1000);
            return;
        }

        SetStatus(
            $"Moving to {tribe.QuestGiverNpc} ({tribe.NameEn}, {dist:F0}m)...",
            $"Indo até {tribe.QuestGiverNpc} ({tribe.NamePt}, {dist:F0}m)...");
        nextActionUtc = now.AddMilliseconds(500);
    }

    // ── PHASE 4: Interact with NPC & Auto-Accept Available Daily Quests ──
    private void TickAcceptingQuests(AlliedSocietyDef tribe, DateTime now)
    {
        var activeQuests = GetActiveAlliedSocietyQuests();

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

                // Match against cached Lumina Allied Society quest names (skip already accepted!)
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

            // No unaccepted Allied Society quests in menu -> close menu!
            FireCallbackInt(rawIconStr, -1);
            noMoreQuestsAtNpc = true;
            nextActionUtc = now.AddMilliseconds(600);
            TransitionAfterAccepting(tribe);
            return;
        }

        // Wait if still inside an NPC quest event / cutscene
        if (Plugin.Condition[ConditionFlag.OccupiedInQuestEvent]
            || Plugin.Condition[ConditionFlag.OccupiedInCutSceneEvent]
            || Plugin.Condition[ConditionFlag.WatchingCutscene])
        {
            nextActionUtc = now.AddMilliseconds(400);
            return;
        }

        // Check if we already accepted 3+ dailies or ran out of allowances
        if (activeQuests.Count >= 3 || GetRemainingAllowances() == 0)
        {
            TransitionAfterAccepting(tribe);
            return;
        }

        // Track whether the previous NPC interaction actually yielded a new quest
        if (activeQuests.Count > lastAcceptedCountBeforeInteract)
        {
            lastAcceptedCountBeforeInteract = activeQuests.Count;
            interactAttemptsWithoutNewQuest = 0;
        }
        else if (interactAttemptsWithoutNewQuest >= 2 || (now - phaseEnteredUtc).TotalSeconds > 35)
        {
            noMoreQuestsAtNpc = true;
            TransitionAfterAccepting(tribe);
            return;
        }

        // Interact with the Quest Giver NPC to pick up the next daily
        var npc = FindQuestGiverNpc(tribe.QuestGiverNpc);
        if (npc == null)
        {
            noMoreQuestsAtNpc = true;
            TransitionAfterAccepting(tribe);
            return;
        }

        var ts = TargetSystem.Instance();
        if (ts != null)
        {
            ts->InteractWithObject((GameObject*)npc.Address);
            interactAttemptsWithoutNewQuest++;
            SetStatus(
                $"Talking to {tribe.QuestGiverNpc} ({activeQuests.Count}/3 accepted)...",
                $"Falando com {tribe.QuestGiverNpc} ({activeQuests.Count}/3 aceitas)...");
        }

        nextActionUtc = now.AddMilliseconds(1000);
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

        // Questionable is idle and player is free!
        if (activeQuests.Count == 0)
        {
            // All accepted quests were turned in!
            if (!noMoreQuestsAtNpc && GetRemainingAllowances() > 0)
            {
                // Re-check NPC once in case we had partial quests or ranked up
                moveIssuedForCurrentTribe = false;
                EnterPhase(RunnerPhase.ApproachingNpc);
                return;
            }

            CompletedTribesCount++;
            Plugin.ChatGui.Print($"[FrenzyTweaks] Finished {tribe.NameEn} ({CompletedTribesCount}/{queue.Count})!");
            AdvanceToNextTribe();
            return;
        }

        // Start the next accepted daily quest via Questionable.StartSingleQuest IPC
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

        // Same quest is still in journal and Questionable went idle -> confirm after IdleConfirmSeconds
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

    private static IGameObject? FindQuestGiverNpc(string npcName)
    {
        foreach (var obj in Plugin.ObjectTable)
        {
            if (obj == null) continue;
            if (string.Equals(obj.Name.TextValue, npcName, StringComparison.OrdinalIgnoreCase))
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
