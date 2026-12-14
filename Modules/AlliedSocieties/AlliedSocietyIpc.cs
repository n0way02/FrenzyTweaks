using System;
using System.Linq;
using System.Numerics;
using Dalamud.Plugin.Ipc;

namespace FrenzyTweaks.Modules.AlliedSocieties;

/// <summary>
/// Safe IPC + command bridge for Questionable / QuestFlow, vnavmesh, Lifestream, and TextAdvance.
/// Never throws if any optional companion plugin is missing or unloaded.
/// </summary>
public sealed class AlliedSocietyIpc
{
    private readonly ICallGateSubscriber<bool> qstIsRunning;
    private readonly ICallGateSubscriber<string?> qstCurrentQuest;
    private readonly ICallGateSubscriber<bool> vnavIsReady;
    private readonly ICallGateSubscriber<bool> vnavPathIsRunning;
    private readonly ICallGateSubscriber<bool> vnavPathfindInProgress;
    private readonly ICallGateSubscriber<Vector3, bool, bool> vnavMoveTo;
    private readonly ICallGateSubscriber<object> vnavStop;
    private readonly ICallGateSubscriber<bool> lsIsBusy;

    public AlliedSocietyIpc()
    {
        var pi = Plugin.PluginInterface;
        qstIsRunning = pi.GetIpcSubscriber<bool>("Questionable.IsRunning");
        qstCurrentQuest = pi.GetIpcSubscriber<string?>("Questionable.GetCurrentQuestId");
        vnavIsReady = pi.GetIpcSubscriber<bool>("vnavmesh.Nav.IsReady");
        vnavPathIsRunning = pi.GetIpcSubscriber<bool>("vnavmesh.Path.IsRunning");
        vnavPathfindInProgress = pi.GetIpcSubscriber<bool>("vnavmesh.SimpleMove.PathfindInProgress");
        vnavMoveTo = pi.GetIpcSubscriber<Vector3, bool, bool>("vnavmesh.SimpleMove.PathfindAndMoveTo");
        vnavStop = pi.GetIpcSubscriber<object>("vnavmesh.Path.Stop");
        lsIsBusy = pi.GetIpcSubscriber<bool>("Lifestream.IsBusy");
    }

    public static bool IsPluginLoaded(string internalName)
    {
        return Plugin.PluginInterface.InstalledPlugins.Any(
            p => p.IsLoaded && string.Equals(p.InternalName, internalName, StringComparison.OrdinalIgnoreCase));
    }

    public bool HasQuestRunner => IsPluginLoaded("Questionable") || IsPluginLoaded("QuestFlow");
    public bool HasVnavmesh => IsPluginLoaded("vnavmesh");
    public bool HasLifestream => IsPluginLoaded("Lifestream");
    public bool HasTextAdvance => IsPluginLoaded("TextAdvance");

    public bool IsQuestionableRunning()
    {
        try { return qstIsRunning.InvokeFunc(); }
        catch { return false; }
    }

    public string? GetQuestionableCurrentQuest()
    {
        try { return qstCurrentQuest.InvokeFunc(); }
        catch { return null; }
    }

    public void StartQuestRunner(string cmdPrefix)
    {
        var cmd = string.IsNullOrWhiteSpace(cmdPrefix) ? "/qst" : cmdPrefix.Trim();
        ExecuteCommand($"{cmd} start");
    }

    public void StopQuestRunner(string cmdPrefix)
    {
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
