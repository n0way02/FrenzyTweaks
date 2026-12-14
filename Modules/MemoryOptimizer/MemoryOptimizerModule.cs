using System;
using System.Diagnostics;
using System.Numerics;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Threading;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using FrenzyTweaks.Windows;

namespace FrenzyTweaks.Modules.MemoryOptimizer;

/// <summary>
/// Clean-room Windows, .NET & DirectX 11 RAM + Background CPU optimizer for multi-instance FFXIV setups.
/// Uses standard documented Microsoft APIs:
/// - kernel32.dll: GetCurrentProcess, K32EmptyWorkingSet, SetProcessWorkingSetSizeEx, GetProcessHeaps, HeapCompact
/// - DirectX 11 / DXGI: IDXGIDevice3::Trim()
/// - .NET: GCSettings.LargeObjectHeapCompactionMode + GC.Collect
/// - user32.dll: GetForegroundWindow + GetWindowThreadProcessId
/// </summary>
public sealed unsafe class MemoryOptimizerModule : ITweakModule
{
    // ── Standard Documented Windows P/Invoke APIs ──
    [DllImport("kernel32.dll")]
    private static extern nint GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool K32EmptyWorkingSet(nint hProcess);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessWorkingSetSizeEx(nint hProcess, nint dwMinimumWorkingSetSize, nint dwMaximumWorkingSetSize, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint GetProcessHeaps(uint numberOfHeaps, nint[] processHeaps);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nuint HeapCompact(nint hHeap, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hWnd, out uint lpdwProcessId);

    // COM delegates for IUnknown::QueryInterface, IUnknown::Release, IDXGIDevice3::Trim
    private static readonly Guid IidDxgiDevice3 = new("6007896c-3244-4afd-bf18-a6d3beda5023");

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int QueryInterfaceDelegate(nint thisPtr, ref Guid riid, out nint ppvObject);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint ReleaseDelegate(nint thisPtr);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void DxgiTrimDelegate(nint thisPtr);

    private readonly MemoryOptimizerConfig cfg;
    private readonly int currentPid;
    private readonly Stopwatch clock = Stopwatch.StartNew();

    private bool disposed;
    private bool isWindowFocused = true;
    private double lostFocusAtSec = -1;
    private bool trimmedSinceFocusLost;
    private double nextAutoTrimSec;
    private double nextStatsSampleSec;
    private uint lastTerritoryId;
    private bool pendingZoneTrim;
    private double zoneTrimAtSec;

    // Live telemetry metrics
    public long WorkingSetBytes { get; private set; }
    public long PrivateBytes { get; private set; }
    public long ManagedHeapBytes { get; private set; }
    public long LastFreedBytes { get; private set; }
    public long LastBeforeBytes { get; private set; }
    public long LastAfterBytes { get; private set; }
    public long SessionTotalFreedBytes { get; private set; }
    public int TrimCount { get; private set; }
    public DateTime? LastTrimLocalTime { get; private set; }
    public string LastTrimReason { get; private set; } = string.Empty;
    public string LastTrimDetail { get; private set; } = string.Empty;

    public string Id => "memory_optimizer";
    public FontAwesomeIcon Icon => FontAwesomeIcon.Microchip;
    public string CategoryEn => "Performance";
    public string CategoryPt => "Desempenho";
    public string NameEn => "RAM Optimizer";
    public string NamePt => "Otimizador de RAM";
    public string SummaryEn => "Flushes idle physical RAM (K32EmptyWorkingSet + DXGI Trim + Native HeapCompact + .NET GC) and lowers background CPU/GPU load.";
    public string SummaryPt => "Libera RAM física ociosa (K32EmptyWorkingSet + DXGI Trim + HeapCompact + .NET GC) e reduz CPU/GPU em segundo plano.";

    public bool IsActive => cfg.Enabled;
    public bool SupportsMiniHud => true;

    public MemoryOptimizerModule(MemoryOptimizerConfig config)
    {
        cfg = config;
        currentPid = Environment.ProcessId;
        SampleMemoryStats();
        nextAutoTrimSec = clock.Elapsed.TotalSeconds + Math.Max(5, cfg.IntervalSeconds);
    }

    private static bool IsPt => string.Equals(Plugin.Configuration.Language, "pt", StringComparison.OrdinalIgnoreCase);
    private static string T(string en, string pt) => IsPt ? pt : en;

    public void Update()
    {
        if (disposed) return;

        var now = clock.Elapsed.TotalSeconds;

        // 1. Sample live memory stats once per second
        if (now >= nextStatsSampleSec)
        {
            nextStatsSampleSec = now + 1.0;
            SampleMemoryStats();
            UpdateWindowFocusState(now);
        }

        if (!cfg.Enabled) return;

        // 2. Background FPS / CPU throttle when unfocused (multi-box friendly)
        if (cfg.BackgroundCpuThrottle && !isWindowFocused && cfg.BackgroundSleepMs > 0)
        {
            var inCombat = Plugin.ClientState.IsLoggedIn && Plugin.Condition[ConditionFlag.InCombat];
            if (!cfg.SkipInCombat || !inCombat)
            {
                Thread.Sleep(Math.Clamp(cfg.BackgroundSleepMs, 5, 120));
            }
        }

        // 3. Zone change detection -> delayed trim once new zone settles
        if (cfg.TrimOnZoneChange && Plugin.ClientState.IsLoggedIn)
        {
            var terr = Plugin.ClientState.TerritoryType;
            if (terr != 0 && lastTerritoryId != 0 && terr != lastTerritoryId)
            {
                pendingZoneTrim = true;
                zoneTrimAtSec = now + 3.5;
            }
            if (terr != 0) lastTerritoryId = terr;

            if (pendingZoneTrim && now >= zoneTrimAtSec && !IsBusyTransitioning())
            {
                pendingZoneTrim = false;
                TrimMemoryNow("Zone Change");
                nextAutoTrimSec = now + Math.Max(5, cfg.IntervalSeconds);
                return;
            }
        }

        // 4. Trim shortly after window loses focus (Multi-box mode)
        if (cfg.TrimOnBackground && !isWindowFocused && !trimmedSinceFocusLost && lostFocusAtSec >= 0)
        {
            if (now - lostFocusAtSec >= Math.Max(1, cfg.BackgroundDelaySeconds))
            {
                trimmedSinceFocusLost = true;
                if (CanAutoTrimNow())
                {
                    TrimMemoryNow("Background");
                    nextAutoTrimSec = now + Math.Max(5, cfg.IntervalSeconds);
                    return;
                }
            }
        }

        // 5. Periodic auto-trim
        if (cfg.AutoTrimPeriodic && now >= nextAutoTrimSec)
        {
            nextAutoTrimSec = now + Math.Max(5, cfg.IntervalSeconds);
            if (!cfg.PeriodicOnlyWhenBackground || !isWindowFocused)
            {
                if (CanAutoTrimNow())
                {
                    TrimMemoryNow(isWindowFocused ? "Periodic" : "Periodic (BG)");
                }
            }
        }
    }

    private void UpdateWindowFocusState(double now)
    {
        var fg = GetForegroundWindow();
        var focused = false;
        if (fg != nint.Zero)
        {
            _ = GetWindowThreadProcessId(fg, out var fgPid);
            focused = fgPid == (uint)currentPid;
        }

        if (isWindowFocused && !focused)
        {
            lostFocusAtSec = now;
            trimmedSinceFocusLost = false;
        }
        else if (!isWindowFocused && focused)
        {
            lostFocusAtSec = -1;
            trimmedSinceFocusLost = false;
        }

        isWindowFocused = focused;
    }

    private bool IsBusyTransitioning()
    {
        if (!Plugin.ClientState.IsLoggedIn) return false;
        return Plugin.Condition[ConditionFlag.BetweenAreas]
            || Plugin.Condition[ConditionFlag.BetweenAreas51]
            || Plugin.Condition[ConditionFlag.OccupiedInCutSceneEvent];
    }

    private bool CanAutoTrimNow()
    {
        if (IsBusyTransitioning()) return false;
        if (cfg.SkipInCombat && Plugin.ClientState.IsLoggedIn && Plugin.Condition[ConditionFlag.InCombat])
            return false;
        if (cfg.MinWorkingSetMb > 0 && (WorkingSetBytes / (1024 * 1024)) < cfg.MinWorkingSetMb)
            return false;
        return true;
    }

    public void TrimMemoryNow(string reason = "Manual")
    {
        try
        {
            using var proc = Process.GetCurrentProcess();
            proc.Refresh();
            var before = proc.WorkingSet64;

            // 1. Full .NET Managed Heap & LOH compaction (frees Dalamud/plugin C# RAM)
            if (cfg.CompactDotNetHeap)
            {
                GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
                GC.WaitForPendingFinalizers();
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            }

            // 2. Compact all native process heaps (coalesces fragmented native allocations)
            var heapsCompacted = CompactNativeProcessHeaps();

            // 3. DirectX 11 / DXGI Trim (asks GPU driver to release temporary video/shared memory caches)
            var dxgiOk = TryTrimDxgiDevice();

            // 4. Flush Windows Working Set using guaranteed PROCESS_ALL_ACCESS pseudo-handle (-1)
            var hProc = GetCurrentProcess();
            var wsSizeOk = SetProcessWorkingSetSizeEx(hProc, (nint)(-1), (nint)(-1), 0);
            var wsSizeErr = wsSizeOk ? 0 : Marshal.GetLastWin32Error();
            var k32Ok = false;
            var k32Err = 0;
            if (cfg.UseEmptyWorkingSet)
            {
                k32Ok = K32EmptyWorkingSet(hProc);
                k32Err = k32Ok ? 0 : Marshal.GetLastWin32Error();
            }

            proc.Refresh();
            var after = proc.WorkingSet64;
            var freed = Math.Max(0, before - after);

            WorkingSetBytes = after;
            PrivateBytes = proc.PrivateMemorySize64;
            ManagedHeapBytes = GC.GetTotalMemory(false);

            LastBeforeBytes = before;
            LastAfterBytes = after;
            LastFreedBytes = freed;
            SessionTotalFreedBytes += freed;
            TrimCount++;
            LastTrimLocalTime = DateTime.Now;
            LastTrimReason = reason;
            LastTrimDetail = $"WS:{(k32Ok || wsSizeOk ? "OK" : $"ERR({k32Err}/{wsSizeErr})")} • DXGI:{(dxgiOk ? "OK" : "N/A")} • Heaps:{heapsCompacted}";

            Plugin.Log.Info($"[MemoryOptimizer] Trim ({reason}): {FormatMb(before)} -> {FormatMb(after)} (-{FormatMb(freed)}) [{LastTrimDetail}]");
        }
        catch (Exception ex)
        {
            LastTrimDetail = $"Error: {ex.Message}";
            Plugin.Log.Warning(ex, "[MemoryOptimizer] RAM trim failed.");
        }
    }

    private static int CompactNativeProcessHeaps()
    {
        try
        {
            var count = GetProcessHeaps(0, Array.Empty<nint>());
            if (count == 0 || count > 256) return 0;

            var heaps = new nint[count];
            var fetched = GetProcessHeaps(count, heaps);
            var compacted = 0;
            for (var i = 0; i < fetched; i++)
            {
                if (heaps[i] != nint.Zero)
                {
                    _ = HeapCompact(heaps[i], 0);
                    compacted++;
                }
            }
            return compacted;
        }
        catch
        {
            return 0;
        }
    }

    private static bool TryTrimDxgiDevice()
    {
        try
        {
            var gfxDevice = Device.Instance();
            if (gfxDevice == null) return false;

            var d3d11Dev = (nint)gfxDevice->D3D11Forwarder;
            if (d3d11Dev == nint.Zero) return false;

            // Call IUnknown::QueryInterface(IID_IDXGIDevice3) via COM vtable slot 0
            var vtable = *(nint*)d3d11Dev;
            if (vtable == nint.Zero) return false;

            var qiPtr = *(nint*)vtable;
            var qi = Marshal.GetDelegateForFunctionPointer<QueryInterfaceDelegate>(qiPtr);
            var iid = IidDxgiDevice3;
            var hr = qi(d3d11Dev, ref iid, out var dxgiDev3);
            if (hr != 0 || dxgiDev3 == nint.Zero) return false;

            try
            {
                // IDXGIDevice3 inherits: IUnknown(3) + IDXGIObject(4) + IDXGIDevice(5) + IDXGIDevice1(2) + IDXGIDevice2(2) -> Trim is slot 16
                var dxgiVtable = *(nint*)dxgiDev3;
                var trimPtr = *((nint*)dxgiVtable + 16);
                var trimFn = Marshal.GetDelegateForFunctionPointer<DxgiTrimDelegate>(trimPtr);
                trimFn(dxgiDev3);
                return true;
            }
            finally
            {
                var dxgiVtable = *(nint*)dxgiDev3;
                var relPtr = *((nint*)dxgiVtable + 2);
                var relFn = Marshal.GetDelegateForFunctionPointer<ReleaseDelegate>(relPtr);
                relFn(dxgiDev3);
            }
        }
        catch
        {
            return false;
        }
    }

    private void SampleMemoryStats()
    {
        try
        {
            using var proc = Process.GetCurrentProcess();
            WorkingSetBytes = proc.WorkingSet64;
            PrivateBytes = proc.PrivateMemorySize64;
            ManagedHeapBytes = GC.GetTotalMemory(false);
        }
        catch { }
    }

    private static string FormatMb(long bytes)
    {
        var mb = bytes / (1024.0 * 1024.0);
        return mb >= 1024.0 ? $"{mb / 1024.0:F2} GB" : $"{mb:F0} MB";
    }

    // ════════════════════════════════════════════════════════════════════════
    //  UI: SETTINGS PANEL (PetFrenzy-style Cards & Pill Toggles)
    // ════════════════════════════════════════════════════════════════════════

    public void DrawSettings()
    {
        var dirty = false;
        var scale = ImGuiHelpers.GlobalScale;
        var availW = MathF.Max(320f, ImGui.GetContentRegionAvail().X - 4f * scale);

        // ── Top Telemetry Metric Tiles (3 equal-width tiles) ──
        var gap = 10f * scale;
        var tileW = (availW - gap * 2f) / 3f;
        UiControls.DrawMetricTile(T("PHYSICAL RAM (WORKING SET)", "RAM FÍSICA (WORKING SET)"), FormatMb(WorkingSetBytes), Theme.GreenAccent, tileW);
        ImGui.SameLine(0f, gap);
        UiControls.DrawMetricTile(T("COMMITTED (PRIVATE)", "ALOCADA (PRIVATE)"), FormatMb(PrivateBytes), Theme.CyanAccent, tileW);
        ImGui.SameLine(0f, gap);
        UiControls.DrawMetricTile(T("DALAMUD .NET HEAP", "HEAP .NET (PLUGINS)"), FormatMb(ManagedHeapBytes), Theme.YellowMain, tileW);

        ImGui.Dummy(new Vector2(0f, 10f * scale));

        // ── Card 1: Quick Control & Live Status ──
        using (UiCard.Begin(T("Live Status & Quick Actions", "Status ao Vivo & Ações Rápidas")))
        {
            var focusCol = isWindowFocused ? Theme.GreenAccent : Theme.OrangeAccent;
            ImGui.TextColored(focusCol, isWindowFocused ? T("● Window Focused", "● Janela em Foco") : T("● Window in Background", "● Janela em Segundo Plano"));

            if (LastTrimLocalTime.HasValue)
            {
                ImGui.SameLine(0f, 10f * scale);
                ImGui.TextColored(Theme.TextLight,
                    T($"Last ({LastTrimReason}): {FormatMb(LastBeforeBytes)} → {FormatMb(LastAfterBytes)} (-{FormatMb(LastFreedBytes)})",
                      $"Última ({LastTrimReason}): {FormatMb(LastBeforeBytes)} → {FormatMb(LastAfterBytes)} (-{FormatMb(LastFreedBytes)})"));
            }

            ImGui.Dummy(new Vector2(0f, 6f * scale));

            ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.14f, 0.56f, 0.36f, 1f));
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.18f, 0.68f, 0.44f, 1f));
            if (ImGui.Button(T("Trim RAM Now (/ftram)", "Limpar RAM Agora (/ftram)"), new Vector2(210f * scale, 32f * scale)))
                TrimMemoryNow("Manual");
            ImGui.PopStyleColor(2);

            ImGui.SameLine(0f, 12f * scale);
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 6f * scale);
            ImGui.TextColored(Theme.TextMuted,
                T($"Session: {TrimCount} trims  •  Cumulative freed: {FormatMb(SessionTotalFreedBytes)}",
                  $"Sessão: {TrimCount} limpezas  •  Total liberado: {FormatMb(SessionTotalFreedBytes)}"));

            if (!string.IsNullOrEmpty(LastTrimDetail) && LastTrimLocalTime.HasValue)
            {
                ImGui.Dummy(new Vector2(0f, 4f * scale));
                UiControls.InsetNote($"[{LastTrimLocalTime:HH:mm:ss}]  {LastTrimDetail}");
            }

            ImGui.Dummy(new Vector2(0f, 4f * scale));
            var enabled = cfg.Enabled;
            if (UiControls.SettingToggleRow(
                "ram_enabled",
                T("Enable Automatic Optimization", "Ativar Otimização Automática"),
                ref enabled,
                T("Off by default. Turn on to automatically keep RAM low in background, on zone change, or periodically.",
                  "Desligado por padrão. Ative para manter a RAM baixa automaticamente em segundo plano, ao trocar de zona ou periodicamente.")))
            {
                cfg.Enabled = enabled;
                dirty = true;
            }
        }

        // ── Card 2: Multi-Box & Auto-Trim Rules ──
        using (UiCard.Begin(T("Multi-Box & Auto-Trim Rules", "Regras de Multi-Box & Limpeza Automática")))
        {
            var trimBg = cfg.TrimOnBackground;
            if (UiControls.SettingToggleRow(
                "ram_bg",
                T("Trim when window loses focus (Multi-Box)", "Limpar ao tirar o foco da janela (Multi-Box)"),
                ref trimBg,
                T("Automatically flushes idle RAM shortly after you alt-tab to another FFXIV client.",
                  "Libera a RAM ociosa logo após você dar alt-tab para outra janela do FFXIV.")))
            {
                cfg.TrimOnBackground = trimBg;
                dirty = true;
            }

            if (cfg.TrimOnBackground)
            {
                var bgDelay = cfg.BackgroundDelaySeconds;
                if (UiControls.SettingSliderIntRow(
                    "ram_bg_delay",
                    T("Delay after losing focus", "Atraso após perder o foco"),
                    ref bgDelay, 1, 30, "%d s"))
                {
                    cfg.BackgroundDelaySeconds = bgDelay;
                    dirty = true;
                }
            }

            var periodic = cfg.AutoTrimPeriodic;
            if (UiControls.SettingToggleRow(
                "ram_periodic",
                T("Periodic Auto-Trim", "Limpeza Periódica Automática"),
                ref periodic,
                T("Keeps Working Set low continuously on a timer.",
                  "Mantém o Working Set baixo continuamente em intervalos regulares.")))
            {
                cfg.AutoTrimPeriodic = periodic;
                dirty = true;
            }

            if (cfg.AutoTrimPeriodic)
            {
                var interval = cfg.IntervalSeconds;
                if (UiControls.SettingSliderIntRow(
                    "ram_interval",
                    T("Trim Interval", "Intervalo de Limpeza"),
                    ref interval, 5, 300, "%d s"))
                {
                    cfg.IntervalSeconds = interval;
                    dirty = true;
                }

                var onlyBg = cfg.PeriodicOnlyWhenBackground;
                if (UiControls.SettingToggleRow(
                    "ram_only_bg",
                    T("Only run periodic trim in background", "Rodar limpeza periódica apenas em segundo plano"),
                    ref onlyBg))
                {
                    cfg.PeriodicOnlyWhenBackground = onlyBg;
                    dirty = true;
                }
            }

            var onZone = cfg.TrimOnZoneChange;
            if (UiControls.SettingToggleRow(
                "ram_zone",
                T("Trim after changing zones / teleporting", "Limpar após trocar de zona / teleporte"),
                ref onZone))
            {
                cfg.TrimOnZoneChange = onZone;
                dirty = true;
            }

            var skipCombat = cfg.SkipInCombat;
            if (UiControls.SettingToggleRow(
                "ram_combat",
                T("Pause auto-trim during combat", "Pausar limpeza automática em combate"),
                ref skipCombat,
                T("Prevents micro-stutters during raids, dungeons, or FATEs.",
                  "Evita micro-travamentos durante raids, dungeons ou FATEs.")))
            {
                cfg.SkipInCombat = skipCombat;
                dirty = true;
            }

            var minMb = cfg.MinWorkingSetMb;
            if (UiControls.SettingSliderIntRow(
                "ram_min_mb",
                T("Minimum RAM threshold for auto-trim", "Limite mínimo de RAM para auto-limpeza"),
                ref minMb, 0, 4096, "%d MB"))
            {
                cfg.MinWorkingSetMb = minMb;
                dirty = true;
            }
        }

        // ── Card 3: Engine & Background CPU Saver ──
        using (UiCard.Begin(T("Engine & Background CPU Saver", "Motor & Economia de CPU em Segundo Plano")))
        {
            var emptyWs = cfg.UseEmptyWorkingSet;
            if (UiControls.SettingToggleRow(
                "ram_ews",
                T("Aggressive Working Set flush", "Flush agressivo de Working Set"),
                ref emptyWs,
                T("Uses K32EmptyWorkingSet + SetProcessWorkingSetSizeEx + Native HeapCompact + DXGI Trim.",
                  "Usa K32EmptyWorkingSet + SetProcessWorkingSetSizeEx + HeapCompact nativo + DXGI Trim.")))
            {
                cfg.UseEmptyWorkingSet = emptyWs;
                dirty = true;
            }

            var gcCompact = cfg.CompactDotNetHeap;
            if (UiControls.SettingToggleRow(
                "ram_gc",
                T("Compact .NET / Dalamud managed heap", "Compactar heap .NET / Dalamud"),
                ref gcCompact,
                T("Runs full Generation 2 GC with Large Object Heap (LOH) compaction.",
                  "Executa GC completo de Geração 2 com compactação de Large Object Heap (LOH).")))
            {
                cfg.CompactDotNetHeap = gcCompact;
                dirty = true;
            }

            var cpuThrottle = cfg.BackgroundCpuThrottle;
            if (UiControls.SettingToggleRow(
                "ram_cpu",
                T("Throttle FPS / CPU when unfocused", "Reduzir FPS / CPU em segundo plano"),
                ref cpuThrottle,
                T("Great for Multi-Box setups; restores 100% FPS immediately when focused.",
                  "Ótimo para Multi-Box; restaura 100% do FPS instantaneamente ao focar.")))
            {
                cfg.BackgroundCpuThrottle = cpuThrottle;
                dirty = true;
            }

            if (cfg.BackgroundCpuThrottle)
            {
                var sleepMs = cfg.BackgroundSleepMs;
                var approxFps = 1000 / Math.Max(1, sleepMs);
                if (UiControls.SettingSliderIntRow(
                    "ram_sleep",
                    T("Background frame sleep", "Pausa por frame em background"),
                    ref sleepMs, 10, 100, "%d ms",
                    T($"Approx. background cap: ~{approxFps} FPS", $"Limite aproximado: ~{approxFps} FPS")))
                {
                    cfg.BackgroundSleepMs = sleepMs;
                    dirty = true;
                }
            }
        }

        if (dirty) Plugin.Configuration.Save();
    }

    public void DrawMiniHud()
    {
        ImGui.TextColored(Theme.GreenAccent, $"RAM: {FormatMb(WorkingSetBytes)}");
        ImGui.SameLine(0, 10f);
        ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.14f, 0.56f, 0.36f, 1f));
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.18f, 0.68f, 0.44f, 1f));
        if (ImGui.SmallButton(T("Trim Now", "Limpar")))
            TrimMemoryNow("MiniHUD");
        ImGui.PopStyleColor(2);
    }

    public void Dispose()
    {
        disposed = true;
    }
}
