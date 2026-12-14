using System;
using System.Linq;
using System.Numerics;
using Dalamud.Plugin.Ipc;

namespace FrenzyTweaks.Modules.AlliedSocieties;

/// <summary>
/// Safe IPC + command bridge for Questionable / QuestFlow, vnavmesh, Lifestream, TextAdvance, and Artisan.
/// Uses Questionable.StartSingleQuest / QuestFlow.StartSingleQuest to execute each accepted Allied Society
/// daily quest individually, matching how full-auto SND scripts orchestrate Questionable.
/// </summary>
public sealed class AlliedSocietyIpc
{
    // Questionable IPCs
    private readonly ICallGateSubscriber<bool> qstIsRunning;
    private readonly ICallGateSubscriber<string?> qstCurrentQuest;
    private readonly ICallGateSubscriber<string, bool> qstStartSingleQuest;
    private readonly ICallGateSubscriber<object> qstStop;

    // QuestFlow IPCs (fork of Questionable with QuestFlow.* prefix)
    private readonly ICallGateSubscriber<bool> qfIsRunning;
    private readonly ICallGateSubscriber<string?> qfCurrentQuest;
    private readonly ICallGateSubscriber<string, bool> qfStartSingleQuest;
    private readonly ICallGateSubscriber<object> qfStop;

    // Navigation & Teleport IPCs
    private readonly ICallGateSubscriber<bool> vnavIsReady;
    private readonly ICallGateSubscriber<bool> vnavPathIsRunning;
    private readonly ICallGateSubscriber<bool> vnavPathfindInProgress;
    private readonly ICallGateSubscriber<Vector3, bool, bool> vnavMoveTo;
    private readonly ICallGateSubscriber<Vector3, float, float, Vector3?> vnavNearestPoint;
    private readonly ICallGateSubscriber<object> vnavStop;
    private readonly ICallGateSubscriber<bool> lsIsBusy;

    public AlliedSocietyIpc()
    {
        var pi = Plugin.PluginInterface;

        qstIsRunning = pi.GetIpcSubscriber<bool>("Questionable.IsRunning");
        qstCurrentQuest = pi.GetIpcSubscriber<string?>("Questionable.GetCurrentQuestId");
        qstStartSingleQuest = pi.GetIpcSubscriber<string, bool>("Questionable.StartSingleQuest");
        qstStop = pi.GetIpcSubscriber<object>("Questionable.Stop");

        qfIsRunning = pi.GetIpcSubscriber<bool>("QuestFlow.IsRunning");
        qfCurrentQuest = pi.GetIpcSubscriber<string?>("QuestFlow.GetCurrentQuestId");
        qfStartSingleQuest = pi.GetIpcSubscriber<string, bool>("QuestFlow.StartSingleQuest");
        qfStop = pi.GetIpcSubscriber<object>("QuestFlow.Stop");

        vnavIsReady = pi.GetIpcSubscriber<bool>("vnavmesh.Nav.IsReady");
        vnavPathIsRunning = pi.GetIpcSubscriber<bool>("vnavmesh.Path.IsRunning");
        vnavPathfindInProgress = pi.GetIpcSubscriber<bool>("vnavmesh.SimpleMove.PathfindInProgress");
        vnavMoveTo = pi.GetIpcSubscriber<Vector3, bool, bool>("vnavmesh.SimpleMove.PathfindAndMoveTo");
        vnavNearestPoint = pi.GetIpcSubscriber<Vector3, float, float, Vector3?>("vnavmesh.Query.Mesh.NearestPoint");
        vnavStop = pi.GetIpcSubscriber<object>("vnavmesh.Path.Stop");
        lsIsBusy = pi.GetIpcSubscriber<bool>("Lifestream.IsBusy");
    }

    public static bool IsPluginLoaded(string internalName)
    {
        return Plugin.PluginInterface.InstalledPlugins.Any(
            p => p.IsLoaded && string.Equals(p.InternalName, internalName, StringComparison.OrdinalIgnoreCase));
    }

    public bool HasQuestionable => IsPluginLoaded("Questionable");
    public bool HasQuestFlow => IsPluginLoaded("QuestFlow");
    public bool HasQuestRunner => HasQuestionable || HasQuestFlow;
    public bool HasVnavmesh => IsPluginLoaded("vnavmesh");
    public bool HasLifestream => IsPluginLoaded("Lifestream");
    public bool HasTextAdvance => IsPluginLoaded("TextAdvance");
    public bool HasArtisan => IsPluginLoaded("Artisan");

    public bool IsQuestionableRunning()
    {
        if (HasQuestionable)
        {
            try { if (qstIsRunning.InvokeFunc()) return true; }
            catch { }
        }
        if (HasQuestFlow)
        {
            try { if (qfIsRunning.InvokeFunc()) return true; }
            catch { }
        }
        return false;
    }

    public string? GetQuestionableCurrentQuest()
    {
        if (HasQuestionable)
        {
            try
            {
                var q = qstCurrentQuest.InvokeFunc();
                if (!string.IsNullOrWhiteSpace(q)) return q;
            }
            catch { }
        }
        if (HasQuestFlow)
        {
            try
            {
                var q = qfCurrentQuest.InvokeFunc();
                if (!string.IsNullOrWhiteSpace(q)) return q;
            }
            catch { }
        }
        return null;
    }

    /// <summary>
    /// Instructs Questionable (or QuestFlow) to run a single specific quest by its 16-bit quest ID.
    /// </summary>
    public bool StartSingleQuest(ushort questId)
    {
        if (questId == 0) return false;
        var idStr = questId.ToString();

        if (HasQuestionable)
        {
            try
            {
                if (qstStartSingleQuest.InvokeFunc(idStr))
                {
                    Plugin.Log.Info($"[AlliedSocieties] Questionable.StartSingleQuest({idStr}) -> started.");
                    return true;
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.Warning(ex, $"[AlliedSocieties] Questionable.StartSingleQuest({idStr}) failed.");
            }
        }

        if (HasQuestFlow)
        {
            try
            {
                if (qfStartSingleQuest.InvokeFunc(idStr))
                {
                    Plugin.Log.Info($"[AlliedSocieties] QuestFlow.StartSingleQuest({idStr}) -> started.");
                    return true;
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.Warning(ex, $"[AlliedSocieties] QuestFlow.StartSingleQuest({idStr}) failed.");
            }
        }

        return false;
    }

    public void StopQuestRunner(string cmdPrefix)
    {
        if (HasQuestionable)
        {
            try { qstStop.InvokeAction(); } catch { }
        }
        if (HasQuestFlow)
        {
            try { qfStop.InvokeAction(); } catch { }
        }

        var cmd = string.IsNullOrWhiteSpace(cmdPrefix) ? "/qst" : cmdPrefix.Trim();
        ExecuteCommand($"{cmd} stop");
    }

    public void TeleportViaLifestream(string aetheryteName)
    {
        if (string.IsNullOrWhiteSpace(aetheryteName)) return;
        ExecuteCommand($"/li tp {aetheryteName}");
    }

    public bool IsLifestreamBusy()
    {
        try { return lsIsBusy.InvokeFunc(); }
        catch { return false; }
    }

    public bool IsVnavReady()
    {
        try { return vnavIsReady.InvokeFunc(); }
        catch { return false; }
    }

    public bool IsVnavMoving()
    {
        try { return vnavPathIsRunning.InvokeFunc() || vnavPathfindInProgress.InvokeFunc(); }
        catch { return false; }
    }

    public Vector3? NearestNavPoint(Vector3 pos, float halfExtentXZ = 6f, float halfExtentY = 6f)
    {
        try { return vnavNearestPoint.InvokeFunc(pos, halfExtentXZ, halfExtentY); }
        catch { return null; }
    }

    public bool MoveTo(Vector3 dest, bool fly = true)
    {
        try { return vnavMoveTo.InvokeFunc(dest, fly); }
        catch { return false; }
    }

    public void StopMovement()
    {
        try { vnavStop.InvokeAction(); }
        catch { }
    }

    public void SetTextAdvanceEnabled(bool enable)
    {
        if (!HasTextAdvance) return;
        ExecuteCommand(enable ? "/at y" : "/at n");
    }

    public static void ExecuteCommand(string command)
    {
        try
        {
            Plugin.CommandManager.ProcessCommand(command);
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, $"[FrenzyTweaks] Failed to process command '{command}'.");
        }
    }
}
