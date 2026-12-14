using System;
using System.Collections.Generic;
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
/// Clean-room Windows, .NET & DirectX 11 RAM + VRAM + Background CPU optimizer for multi-instance FFXIV setups.
/// Uses standard documented Microsoft & Dalamud APIs:
/// - kernel32.dll: GetCurrentProcess, K32EmptyWorkingSet, SetProcessWorkingSetSizeEx, GetProcessHeaps, HeapCompact
/// - DirectX 11 / DXGI: IDXGIDevice1::SetMaximumFrameLatency, IDXGIDevice3::Trim, IDXGIAdapter3::QueryVideoMemoryInfo
/// - Dalamud IGameConfig: Safe reversible VRAM Saver profile (LOD, Shadows, Display Limit, SSAO, 3D Render Scale)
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

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint hWnd, out WinRect lpRect);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(nint hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsZoomed(nint hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(nint hWnd, int nCmdShow);

    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const int SwMaximize = 3;
    private const int SwRestore = 9;

    [StructLayout(LayoutKind.Sequential)]
    private struct WinRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    // ── Standard DXGI COM IIDs & Delegates ──
    private static readonly Guid IidDxgiDevice3 = new("6007896c-3244-4afd-bf18-a6d3beda5023");
    private static readonly Guid IidDxgiAdapter3 = new("645967a4-1392-4310-a798-8053ce3e93fd");

    [StructLayout(LayoutKind.Sequential)]
    private struct DxgiQueryVideoMemoryInfo
    {
        public ulong Budget;
        public ulong CurrentUsage;
        public ulong AvailableForReservation;
        public ulong CurrentReservation;
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int QueryInterfaceDelegate(nint thisPtr, ref Guid riid, out nint ppvObject);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint ReleaseDelegate(nint thisPtr);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetAdapterDelegate(nint thisPtr, out nint pAdapter);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int SetMaximumFrameLatencyDelegate(nint thisPtr, uint maxLatency);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void DxgiTrimDelegate(nint thisPtr);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int QueryVideoMemoryInfoDelegate(nint thisPtr, uint nodeIndex, uint memorySegmentGroup, out DxgiQueryVideoMemoryInfo info);

    // Native FFXIV SystemConfig options that drive the largest VRAM & GPU allocations (Ultra-Potato profile)
    private static readonly (string OptionName, uint LowVramValue, bool IsRenderScale)[] VramSaverProfile =
    [
        ("LODType_DX11",                   1,  false), // Enable LOD for distant objects
        ("ShadowLOD_DX11",                 1,  false), // Enable Shadow LOD
        ("ShadowTextureSizeType_DX11",     0,  false), // Low 512px shadow maps
        ("ShadowSoftShadowType_DX11",      0,  false), // Weak soft shadows
        ("ShadowVisibilityTypeSelf_DX11",  0,  false), // Disable self shadow
        ("ShadowVisibilityTypeParty_DX11", 0,  false), // Disable party shadows
        ("ShadowVisibilityTypeOther_DX11", 0,  false), // Disable other player shadows
        ("ShadowVisibilityTypeEnemy_DX11", 0,  false), // Disable enemy shadows
        ("OcclusionCulling_DX11",          1,  false), // Enable occlusion culling
        ("DisplayObjectLimitType",         4,  false), // Minimum displayed players/objects
        ("SSAO_DX11",                      0,  false), // Disable HBAO+/GTAO
        ("Glare_DX11",                     0,  false), // Disable glare
        ("WaterWet_DX11",                  0,  false), // Disable wet surface buffer
        ("ReflectionType_DX11",            0,  false), // Disable real-time reflections
        ("RadialBlur_DX11",                0,  false), // Disable radial blur
        ("DepthOfField_DX11",              0,  false), // Disable depth of field
        ("AntiAliasing_DX11",              0,  false), // Disable anti-aliasing
        ("ParallaxOcclusion_DX11",         0,  false), // Normal parallax
        ("GrassQuality_DX11",              0,  false), // Off grass
        ("PhysicsTypeSelf_DX11",           0,  false), // Off self physics
        ("PhysicsTypeParty_DX11",          0,  false), // Off party physics
        ("PhysicsTypeOther_DX11",          0,  false), // Off other physics
        ("MapResolution_DX11",             0,  false), // Lowest map resolution
        ("TextureFilterQuality_DX11",      0,  false), // Bilinear texture filter
        ("TextureAnisotropicQuality_DX11", 0,  false), // Minimum anisotropic filtering
        ("DynamicRezoType",                1,  true),  // Enable Dynamic Resolution
        ("GraphicsRezoScale",              50, true),  // 50% 3D Resolution Scale (75% fewer render target pixels!)
    ];

    private readonly MemoryOptimizerConfig cfg;
    private readonly Dx11PotatoHook potatoHook;
    private readonly int currentPid;
    private readonly Stopwatch clock = Stopwatch.StartNew();

    private bool disposed;
    private bool isWindowFocused = true;
    private double lostFocusAtSec = -1;
    private bool trimmedSinceFocusLost;
    private bool vramSaverAppliedNow;
    private bool vramSaverAppliedByBackground;
    private bool windowShrunkNow;
    private bool windowWasZoomed;
    private nint shrunkHwnd;
    private WinRect savedWindowRect;
    private double nextAutoTrimSec;
    private double nextStatsSampleSec;
    private uint lastTerritoryId;
    private bool pendingZoneTrim;
    private double zoneTrimAtSec;

    // Live telemetry metrics
    public long WorkingSetBytes { get; private set; }
    public long PrivateBytes { get; private set; }
    public long ManagedHeapBytes { get; private set; }
    public long VramUsageBytes { get; private set; }
    public long VramBudgetBytes { get; private set; }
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
    public string NameEn => "RAM & VRAM Optimizer";
    public string NamePt => "Otimizador RAM & VRAM";
    public string SummaryEn => "Flushes idle physical RAM (K32EmptyWorkingSet + HeapCompact + .NET GC), trims DX11 VRAM, and provides reversible VRAM Saver mode.";
    public string SummaryPt => "Libera RAM física ociosa (K32EmptyWorkingSet + HeapCompact + .NET GC), faz DXGI Trim e oferece Modo Economia de VRAM reversível.";

    public bool IsActive => cfg.Enabled || vramSaverAppliedNow || cfg.VramSaverOnBackground || cfg.PotatoTexturesEnabled || cfg.ShrinkWindowOnBackground;
    public bool SupportsMiniHud => true;

    public MemoryOptimizerModule(MemoryOptimizerConfig config)
    {
        cfg = config;
        cfg.SavedVramOriginalSettings ??= new Dictionary<string, uint>(StringComparer.Ordinal);
        currentPid = Environment.ProcessId;
        potatoHook = new Dx11PotatoHook(cfg);
        SampleMemoryStats();
        nextAutoTrimSec = clock.Elapsed.TotalSeconds + Math.Max(5, cfg.IntervalSeconds);

        // If the user explicitly left manual VRAM Saver enabled, honor it on startup
        if (cfg.VramSaverEnabled)
            ApplyVramSaver(byBackground: false);
    }

    private static bool IsPt => string.Equals(Plugin.Configuration.Language, "pt", StringComparison.OrdinalIgnoreCase);
    private static string T(string en, string pt) => IsPt ? pt : en;

    public void ToggleVramSaverManual()
    {
        if (vramSaverAppliedNow && !vramSaverAppliedByBackground)
        {
            cfg.VramSaverEnabled = false;
            RestoreVramSaverSettings();
            Plugin.ChatGui.Print(T("[FrenzyTweaks] VRAM Saver OFF — original graphics restored.", "[FrenzyTweaks] Economia de VRAM DESLIGADA — gráficos originais restaurados."));
        }
        else
        {
            cfg.VramSaverEnabled = true;
            ApplyVramSaver(byBackground: false);
            Plugin.ChatGui.Print(T("[FrenzyTweaks] VRAM Saver ON — low-VRAM profile applied & DXGI trimmed!", "[FrenzyTweaks] Economia de VRAM LIGADA — perfil leve aplicado e DXGI limpo!"));
        }
        Plugin.Configuration.Save();
    }

    public void Update()
    {
        if (disposed) return;

        var now = clock.Elapsed.TotalSeconds;

        // 1. Sample live RAM + VRAM stats once per second
        if (now >= nextStatsSampleSec)
        {
            nextStatsSampleSec = now + 1.0;
            SampleMemoryStats();
            UpdateWindowFocusState(now);
        }

        // 2. Automatic Background VRAM Saver (even if periodic RAM auto-trim is off)
        if (cfg.VramSaverOnBackground && !cfg.VramSaverEnabled)
        {
            if (!isWindowFocused && !vramSaverAppliedNow && lostFocusAtSec >= 0
                && (now - lostFocusAtSec) >= Math.Max(1, cfg.BackgroundDelaySeconds))
            {
                var inCombat = Plugin.ClientState.IsLoggedIn && Plugin.Condition[ConditionFlag.InCombat];
                if (!cfg.SkipInCombat || !inCombat)
                {
                    ApplyVramSaver(byBackground: true);
                }
            }
            else if (isWindowFocused && vramSaverAppliedNow && vramSaverAppliedByBackground)
            {
                RestoreVramSaverSettings();
            }
        }

        // 2b. Automatic Tiny Window in Background (cuts 80-90% of GPU Render Target VRAM!)
        if (cfg.ShrinkWindowOnBackground)
        {
            if (!isWindowFocused && !windowShrunkNow && lostFocusAtSec >= 0
                && (now - lostFocusAtSec) >= Math.Max(1, cfg.BackgroundDelaySeconds))
            {
                ShrinkGameWindow();
            }
            else if (isWindowFocused && windowShrunkNow)
            {
                RestoreGameWindow();
            }
        }
        else if (windowShrunkNow)
        {
            RestoreGameWindow();
        }

        if (!cfg.Enabled) return;

        // 3. Background FPS / CPU throttle when unfocused (multi-box friendly)
        if (cfg.BackgroundCpuThrottle && !isWindowFocused && cfg.BackgroundSleepMs > 0)
        {
            var inCombat = Plugin.ClientState.IsLoggedIn && Plugin.Condition[ConditionFlag.InCombat];
            if (!cfg.SkipInCombat || !inCombat)
            {
                Thread.Sleep(Math.Clamp(cfg.BackgroundSleepMs, 5, 120));
            }
        }

        // 4. Zone change detection -> delayed trim once new zone settles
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

        // 5. Trim shortly after window loses focus (Multi-box mode)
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

        // 6. Periodic auto-trim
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

    // ════════════════════════════════════════════════════════════════════════
    //  VRAM SAVER (SAFE NATIVE FFXIV SYSTEMCONFIG + DXGI TRIM)
    // ════════════════════════════════════════════════════════════════════════

    private void ApplyVramSaver(bool byBackground)
    {
        try
        {
            var appliedCount = 0;
            var savedNewBackup = false;

            foreach (var (optName, lowVal, isRenderScale) in VramSaverProfile)
            {
                if (isRenderScale && !cfg.VramReduceRenderScale) continue;

                if (Plugin.GameConfig.System.TryGetUInt(optName, out var currentVal))
                {
                    // Only save the user's true original value if not already backed up
                    if (!cfg.SavedVramOriginalSettings.ContainsKey(optName))
                    {
                        cfg.SavedVramOriginalSettings[optName] = currentVal;
                        savedNewBackup = true;
                    }

                    if (currentVal != lowVal)
                    {
                        Plugin.GameConfig.System.Set(optName, lowVal);
                        appliedCount++;
                    }
                }
            }

            if (savedNewBackup)
                Plugin.Configuration.Save();

            vramSaverAppliedNow = true;
            vramSaverAppliedByBackground = byBackground;

            var dxgiOk = TryTrimDxgiDevice(cfg.VramLowFrameLatency);
            SampleVramStats();
            Plugin.Log.Info($"[MemoryOptimizer] VRAM Saver applied (bg={byBackground}, changed={appliedCount}, dxgiTrim={dxgiOk}, vram={FormatMb(VramUsageBytes)}).");
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "[MemoryOptimizer] Failed to apply VRAM Saver.");
        }
    }

    public void RestoreVramSaverSettings()
    {
        try
        {
            var restoredCount = 0;
            foreach (var (optName, origVal) in cfg.SavedVramOriginalSettings)
            {
                if (Plugin.GameConfig.System.TryGetUInt(optName, out var curVal) && curVal != origVal)
                {
                    Plugin.GameConfig.System.Set(optName, origVal);
                    restoredCount++;
                }
            }

            cfg.SavedVramOriginalSettings.Clear();
            cfg.VramSaverEnabled = false;
            vramSaverAppliedNow = false;
            vramSaverAppliedByBackground = false;
            Plugin.Configuration.Save();

            Plugin.Log.Info($"[MemoryOptimizer] Restored {restoredCount} original graphics settings.");
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "[MemoryOptimizer] Failed to restore original VRAM Saver settings.");
        }
    }

    // ════════════════════════════════════════════════════════════════════════
    //  TINY BACKGROUND WINDOW (SHRINKS DX11 RENDER TARGETS BY ~80-90%)
    // ════════════════════════════════════════════════════════════════════════

    private void ShrinkGameWindow()
    {
        try
        {
            // Block only Exclusive Fullscreen (ScreenMode == 1); works in Windowed (0) AND Borderless Windowed (2)!
            if (Plugin.GameConfig.System.TryGetUInt("ScreenMode", out var screenMode) && screenMode == 1)
                return;

            using var proc = Process.GetCurrentProcess();
            var hwnd = proc.MainWindowHandle;
            if (hwnd == nint.Zero || IsIconic(hwnd)) return;

            if (!GetWindowRect(hwnd, out var rect)) return;
            var curW = rect.Right - rect.Left;
            var curH = rect.Bottom - rect.Top;
            var targetW = Math.Clamp(cfg.ShrinkWindowWidth, 240, 800);
            var targetH = Math.Clamp(cfg.ShrinkWindowHeight, 135, 450);
            if (curW <= targetW + 20 && curH <= targetH + 20) return;

            windowWasZoomed = IsZoomed(hwnd);
            savedWindowRect = rect;
            shrunkHwnd = hwnd;

            if (windowWasZoomed)
                ShowWindow(hwnd, SwRestore);

            if (SetWindowPos(hwnd, nint.Zero, rect.Left, rect.Top, targetW, targetH, SwpNoZOrder | SwpNoActivate))
            {
                windowShrunkNow = true;
                _ = TryTrimDxgiDevice(cfg.VramLowFrameLatency);
                Plugin.Log.Info($"[MemoryOptimizer] Shrunk background window {curW}x{curH} -> {targetW}x{targetH} (mode={screenMode}).");
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "[MemoryOptimizer] Failed to shrink background window.");
        }
    }

    private void RestoreGameWindow()
    {
        if (!windowShrunkNow) return;
        try
        {
            var hwnd = shrunkHwnd != nint.Zero ? shrunkHwnd : Process.GetCurrentProcess().MainWindowHandle;
            var origW = savedWindowRect.Right - savedWindowRect.Left;
            var origH = savedWindowRect.Bottom - savedWindowRect.Top;
            if (hwnd != nint.Zero && origW >= 300 && origH >= 200)
            {
                SetWindowPos(hwnd, nint.Zero, savedWindowRect.Left, savedWindowRect.Top, origW, origH, SwpNoZOrder | SwpNoActivate);
                if (windowWasZoomed)
                    ShowWindow(hwnd, SwMaximize);
                Plugin.Log.Info($"[MemoryOptimizer] Restored window size to {origW}x{origH} (zoomed={windowWasZoomed}).");
            }
        }
        catch { }
        finally
        {
            windowShrunkNow = false;
            windowWasZoomed = false;
            shrunkHwnd = nint.Zero;
        }
    }

    // ════════════════════════════════════════════════════════════════════════
    //  RAM + DXGI TRIM ENGINE
    // ════════════════════════════════════════════════════════════════════════

    public void TrimMemoryNow(string reason = "Manual")
    {
        try
        {
            using var proc = Process.GetCurrentProcess();
            proc.Refresh();
            var before = proc.WorkingSet64;
            var vramBefore = VramUsageBytes;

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

            // 3. DirectX 11 / DXGI Trim (slot 17) + optional SetMaximumFrameLatency(1) (slot 12)
            var dxgiOk = TryTrimDxgiDevice(cfg.VramLowFrameLatency);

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
            SampleVramStats();

            var vramDelta = vramBefore > 0 && VramUsageBytes > 0 ? Math.Max(0, vramBefore - VramUsageBytes) : 0;

            LastBeforeBytes = before;
            LastAfterBytes = after;
            LastFreedBytes = freed;
            SessionTotalFreedBytes += freed;
            TrimCount++;
            LastTrimLocalTime = DateTime.Now;
            LastTrimReason = reason;
            LastTrimDetail = $"WS:{(k32Ok || wsSizeOk ? "OK" : $"ERR({k32Err}/{wsSizeErr})")} • DXGI:{(dxgiOk ? "OK" : "N/A")}{(vramDelta > 0 ? $" (-{FormatMb(vramDelta)})" : "")} • Heaps:{heapsCompacted}";

            Plugin.Log.Info($"[MemoryOptimizer] Trim ({reason}): RAM {FormatMb(before)} -> {FormatMb(after)} (-{FormatMb(freed)}) | VRAM {FormatMb(VramUsageBytes)} [{LastTrimDetail}]");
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

    private static bool TryTrimDxgiDevice(bool setLowFrameLatency)
    {
        try
        {
            var gfxDevice = Device.Instance();
            if (gfxDevice == null) return false;

            var d3d11Dev = (nint)gfxDevice->D3D11Forwarder;
            if (d3d11Dev == nint.Zero) return false;

            // IUnknown::QueryInterface(IID_IDXGIDevice3) via vtable slot 0
            var vtable = *(nint*)d3d11Dev;
            if (vtable == nint.Zero) return false;

            var qiPtr = *(nint*)vtable;
            var qi = Marshal.GetDelegateForFunctionPointer<QueryInterfaceDelegate>(qiPtr);
            var iid = IidDxgiDevice3;
            var hr = qi(d3d11Dev, ref iid, out var dxgiDev3);
            if (hr != 0 || dxgiDev3 == nint.Zero) return false;

            try
            {
                var dxgiVtable = *(nint*)dxgiDev3;

                // Optional: IDXGIDevice1::SetMaximumFrameLatency(1) is vtable slot 12
                if (setLowFrameLatency)
                {
                    var latPtr = *((nint*)dxgiVtable + 12);
                    var latFn = Marshal.GetDelegateForFunctionPointer<SetMaximumFrameLatencyDelegate>(latPtr);
                    _ = latFn(dxgiDev3, 1);
                }

                // IDXGIDevice3::Trim() is vtable slot 17:
                // IUnknown(3) + IDXGIObject(4) + IDXGIDevice(5) + IDXGIDevice1(2) + IDXGIDevice2(3) = 17
                var trimPtr = *((nint*)dxgiVtable + 17);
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

    private void SampleVramStats()
    {
        try
        {
            var gfxDevice = Device.Instance();
            if (gfxDevice == null) return;

            var d3d11Dev = (nint)gfxDevice->D3D11Forwarder;
            if (d3d11Dev == nint.Zero) return;

            var vtable = *(nint*)d3d11Dev;
            if (vtable == nint.Zero) return;

            var qi = Marshal.GetDelegateForFunctionPointer<QueryInterfaceDelegate>(*(nint*)vtable);
            var iidDev3 = IidDxgiDevice3;
            if (qi(d3d11Dev, ref iidDev3, out var dxgiDev) != 0 || dxgiDev == nint.Zero) return;

            try
            {
                // IDXGIDevice::GetAdapter is slot 7
                var devVtable = *(nint*)dxgiDev;
                var getAdapter = Marshal.GetDelegateForFunctionPointer<GetAdapterDelegate>(*((nint*)devVtable + 7));
                if (getAdapter(dxgiDev, out var adapter) != 0 || adapter == nint.Zero) return;

                try
                {
                    var adVtable = *(nint*)adapter;
                    var adQi = Marshal.GetDelegateForFunctionPointer<QueryInterfaceDelegate>(*(nint*)adVtable);
                    var iidAd3 = IidDxgiAdapter3;
                    if (adQi(adapter, ref iidAd3, out var adapter3) != 0 || adapter3 == nint.Zero) return;

                    try
                    {
                        // IDXGIAdapter3::QueryVideoMemoryInfo is slot 14:
                        // IUnknown(3) + IDXGIObject(4) + IDXGIAdapter(3) + IDXGIAdapter1(1) + IDXGIAdapter2(1) + Reg/UnregHcp(2) = 14
                        var ad3Vtable = *(nint*)adapter3;
                        var qvmi = Marshal.GetDelegateForFunctionPointer<QueryVideoMemoryInfoDelegate>(*((nint*)ad3Vtable + 14));
                        if (qvmi(adapter3, 0, 0 /* LOCAL VRAM */, out var info) == 0 && info.Budget > 0)
                        {
                            VramUsageBytes = (long)info.CurrentUsage;
                            VramBudgetBytes = (long)info.Budget;
                        }
                    }
                    finally
                    {
                        var ad3Vtable = *(nint*)adapter3;
                        Marshal.GetDelegateForFunctionPointer<ReleaseDelegate>(*((nint*)ad3Vtable + 2))(adapter3);
                    }
                }
                finally
                {
                    var adVtable = *(nint*)adapter;
                    Marshal.GetDelegateForFunctionPointer<ReleaseDelegate>(*((nint*)adVtable + 2))(adapter);
                }
            }
            finally
            {
                var devVtable = *(nint*)dxgiDev;
                Marshal.GetDelegateForFunctionPointer<ReleaseDelegate>(*((nint*)devVtable + 2))(dxgiDev);
            }
        }
        catch
        {
            // Keep last valid VRAM sample on transient errors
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

        SampleVramStats();
    }

    private static string FormatMb(long bytes)
    {
        if (bytes <= 0) return "—";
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
        var availW = MathF.Max(360f, ImGui.GetContentRegionAvail().X - 4f * scale);

        // ── Top Telemetry Metric Tiles (4 equal-width tiles: RAM, Private, .NET, VRAM) ──
        var gap = 8f * scale;
        var tileW = (availW - gap * 3f) / 4f;
        UiControls.DrawMetricTile(T("PHYSICAL RAM", "RAM FÍSICA"), FormatMb(WorkingSetBytes), Theme.GreenAccent, tileW);
        ImGui.SameLine(0f, gap);
        UiControls.DrawMetricTile(T("COMMITTED", "ALOCADA"), FormatMb(PrivateBytes), Theme.CyanAccent, tileW);
        ImGui.SameLine(0f, gap);
        UiControls.DrawMetricTile(T(".NET HEAP", "HEAP .NET"), FormatMb(ManagedHeapBytes), Theme.YellowMain, tileW);
        ImGui.SameLine(0f, gap);
        var vramText = VramUsageBytes > 0
            ? (VramBudgetBytes > 0 ? $"{FormatMb(VramUsageBytes)} / {FormatMb(VramBudgetBytes)}" : FormatMb(VramUsageBytes))
            : "N/A";
        UiControls.DrawMetricTile(T("GPU VRAM", "VRAM GPU"), vramText, new Vector4(0.86f, 0.45f, 1.00f, 1f), tileW);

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
            if (ImGui.Button(T("Trim RAM & VRAM (/ftram)", "Limpar RAM & VRAM (/ftram)"), new Vector2(220f * scale, 32f * scale)))
                TrimMemoryNow("Manual");
            ImGui.PopStyleColor(2);

            ImGui.SameLine(0f, 10f * scale);
            var vramBtnCol = vramSaverAppliedNow ? new Vector4(0.82f, 0.24f, 0.28f, 1f) : Theme.PurpleMain;
            var vramBtnHov = vramSaverAppliedNow ? new Vector4(0.94f, 0.34f, 0.38f, 1f) : Theme.PurpleBright;
            ImGui.PushStyleColor(ImGuiCol.Button, vramBtnCol);
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, vramBtnHov);
            if (ImGui.Button(vramSaverAppliedNow
                    ? T("Disable VRAM Saver (/ftvram)", "Desligar Economia VRAM (/ftvram)")
                    : T("Enable VRAM Saver (/ftvram)", "Ativar Economia VRAM (/ftvram)"),
                new Vector2(225f * scale, 32f * scale)))
            {
                ToggleVramSaverManual();
            }
            ImGui.PopStyleColor(2);

            if (!string.IsNullOrEmpty(LastTrimDetail) && LastTrimLocalTime.HasValue)
            {
                ImGui.Dummy(new Vector2(0f, 4f * scale));
                UiControls.InsetNote($"[{LastTrimLocalTime:HH:mm:ss}]  {LastTrimDetail}  •  " +
                    T($"Session: {TrimCount} trims (-{FormatMb(SessionTotalFreedBytes)})",
                      $"Sessão: {TrimCount} limpezas (-{FormatMb(SessionTotalFreedBytes)})"));
            }

            ImGui.Dummy(new Vector2(0f, 4f * scale));
            var enabled = cfg.Enabled;
            if (UiControls.SettingToggleRow(
                "ram_enabled",
                T("Enable Automatic RAM Optimization", "Ativar Otimização Automática de RAM"),
                ref enabled,
                T("Off by default. Turn on to automatically keep RAM low in background, on zone change, or periodically.",
                  "Desligado por padrão. Ative para manter a RAM baixa automaticamente em segundo plano, ao trocar de zona ou periodicamente.")))
            {
                cfg.Enabled = enabled;
                dirty = true;
            }
        }

        // ── Card 2: VRAM Saver & GPU Optimizer (DirectX 11) ──
        using (UiCard.Begin(T("VRAM Saver & GPU Optimizer (DirectX 11)", "Economia de VRAM & Otimizador GPU (DirectX 11)")))
        {
            var vramBg = cfg.VramSaverOnBackground;
            if (UiControls.SettingToggleRow(
                "vram_bg",
                T("Auto VRAM Saver when window loses focus (Multi-Box)", "Economia de VRAM automática em segundo plano (Multi-Box)"),
                ref vramBg,
                T("Off by default. Lowers shadow maps, LOD, display limit, SSAO & 3D scale in background, and restores 100% when focused.",
                  "Desligado por padrão. Reduz sombras, LOD, limite de jogadores, SSAO e escala 3D em segundo plano e restaura 100% ao focar.")))
            {
                cfg.VramSaverOnBackground = vramBg;
                if (!vramBg && vramSaverAppliedNow && vramSaverAppliedByBackground)
                    RestoreVramSaverSettings();
                dirty = true;
            }

            var redScale = cfg.VramReduceRenderScale;
            if (UiControls.SettingToggleRow(
                "vram_scale",
                T("Drop 3D Resolution Scale to 50% during VRAM Saver", "Reduzir Escala de Resolução 3D para 50% na Economia de VRAM"),
                ref redScale,
                T("Biggest VRAM savings (cuts 75% of GPU render target pixels). Restored automatically when VRAM Saver turns off.",
                  "Maior ganho de VRAM (corta 75% dos pixels nos render targets da GPU). Restaurado automaticamente ao desligar.")))
            {
                cfg.VramReduceRenderScale = redScale;
                dirty = true;
            }

            var lowLat = cfg.VramLowFrameLatency;
            if (UiControls.SettingToggleRow(
                "vram_lat",
                T("DX11 Low Frame Latency (1 frame) + IDXGIDevice3::Trim", "Latência Mínima DX11 (1 frame) + IDXGIDevice3::Trim"),
                ref lowLat,
                T("Reduces queued GPU backbuffers and flushes DirectX driver caches during trims.",
                  "Reduz backbuffers enfileirados na GPU e esvazia caches do driver DirectX durante limpezas.")))
            {
                cfg.VramLowFrameLatency = lowLat;
                dirty = true;
            }

            if (cfg.SavedVramOriginalSettings.Count > 0)
            {
                ImGui.Dummy(new Vector2(0f, 4f * scale));
                if (ImGui.SmallButton(T("Restore Original Graphics Settings Now", "Restaurar Configurações Gráficas Originais Agora")))
                    RestoreVramSaverSettings();
            }
        }

        // ── Card 2b: Ultra-Potato Mode (PS1 Smooth Textures + Tiny Background Window) ──
        using (UiCard.Begin(T("Ultra-Potato Mode (PS1 Smooth Map & Tiny Window)", "Modo Ultra-Batata (Mapa Liso PS1 & Janela Minúscula)")))
        {
            var potatoTex = cfg.PotatoTexturesEnabled;
            if (UiControls.SettingToggleRow(
                "vram_potato_tex",
                T("PS1 Smooth 3D Textures (Instant DX11 LOD Override)", "Texturas 3D Lisas / PS1 (LOD DX11 Instantâneo)"),
                ref potatoTex,
                T("Off by default. Forces 3D world/map/gear textures to ultra-low mipmaps instantly (no teleport needed!) while keeping UI, fonts & icons crisp.",
                  "Desligado por padrão. Deixa o mapa/terreno/armaduras lisos na hora (sem precisar teleportar!) mantendo UI, fontes e ícones nítidos.")))
            {
                cfg.PotatoTexturesEnabled = potatoTex;
                potatoHook.SyncState();
                dirty = true;
            }

            if (cfg.PotatoTexturesEnabled)
            {
                var mipSkip = cfg.PotatoTextureMipSkip;
                var levelLabel = mipSkip switch
                {
                    1 => T("1 — Mild Smooth (LOD 2)", "1 — Leve (LOD 2)"),
                    2 => T("2 — Low Poly Smooth (LOD 3.5)", "2 — Liso Médio (LOD 3.5)"),
                    3 => T("3 — PS1 Smooth (LOD 5)", "3 — PS1 Liso (LOD 5)"),
                    _ => T("4 — Extreme Pixel/Smooth Potato (LOD 7)", "4 — Batata Extrema PS1 (LOD 7)"),
                };
                if (UiControls.SettingSliderIntRow(
                    "vram_mip_skip",
                    T("Smoothness Intensity (Instant)", "Intensidade do Modo Liso (Instantâneo)"),
                    ref mipSkip, 1, 4, "%d", levelLabel))
                {
                    cfg.PotatoTextureMipSkip = mipSkip;
                    dirty = true;
                }

                UiControls.InsetNote(
                    T($"DX11 Sampler Hook: {(potatoHook.IsHooked ? "ACTIVE" : "IDLE")}  •  Potato samplers: {potatoHook.CachedPotatoSamplers}  •  Draws overridden: {potatoHook.InterceptedCalls:N0}",
                      $"Hook DX11 Sampler: {(potatoHook.IsHooked ? "ATIVO" : "INATIVO")}  •  Samplers lisos: {potatoHook.CachedPotatoSamplers}  •  Chamadas aplicadas: {potatoHook.InterceptedCalls:N0}"),
                    potatoHook.IsHooked ? Theme.GreenAccent : Theme.TextMuted);
            }

            var shrinkWin = cfg.ShrinkWindowOnBackground;
            if (UiControls.SettingToggleRow(
                "vram_shrink_win",
                T("Shrink window to tiny size in background (Windowed & Borderless)", "Encolher janela em segundo plano (Janela e Sem Bordas)"),
                ref shrinkWin,
                T("Off by default. Resizes unfocused window to 360×202 to cut ~80–90% of GPU Render Target VRAM, then restores exact size on focus!",
                  "Desligado por padrão. Reduz a janela sem foco para 360×202 cortando ~80–90% da VRAM dos Render Targets, e restaura o tamanho exato ao clicar de volta!")))
            {
                cfg.ShrinkWindowOnBackground = shrinkWin;
                if (!shrinkWin && windowShrunkNow)
                    RestoreGameWindow();
                dirty = true;
            }
        }

        // ── Card 3: Multi-Box & Auto-Trim Rules ──
        using (UiCard.Begin(T("Multi-Box & Auto-Trim Rules", "Regras de Multi-Box & Limpeza Automática")))
        {
            var trimBg = cfg.TrimOnBackground;
            if (UiControls.SettingToggleRow(
                "ram_bg",
                T("Trim RAM when window loses focus (Multi-Box)", "Limpar RAM ao tirar o foco da janela (Multi-Box)"),
                ref trimBg,
                T("Automatically flushes idle RAM shortly after you alt-tab to another FFXIV client.",
                  "Libera a RAM ociosa logo após você dar alt-tab para outra janela do FFXIV.")))
            {
                cfg.TrimOnBackground = trimBg;
                dirty = true;
            }

            if (cfg.TrimOnBackground || cfg.VramSaverOnBackground)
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

        // ── Card 4: Engine & Background CPU Saver ──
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
        if (VramUsageBytes > 0)
        {
            ImGui.SameLine(0, 8f);
            ImGui.TextColored(new Vector4(0.86f, 0.45f, 1.00f, 1f), $"VRAM: {FormatMb(VramUsageBytes)}");
        }
        ImGui.SameLine(0, 10f);
        ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.14f, 0.56f, 0.36f, 1f));
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.18f, 0.68f, 0.44f, 1f));
        if (ImGui.SmallButton(T("Trim", "Limpar")))
            TrimMemoryNow("MiniHUD");
        ImGui.PopStyleColor(2);
    }

    public void Dispose()
    {
        disposed = true;
        potatoHook.Dispose();
        if (windowShrunkNow)
            RestoreGameWindow();
        // Restore user's original graphics if background VRAM Saver was temporarily active
        if (vramSaverAppliedNow && vramSaverAppliedByBackground)
            RestoreVramSaverSettings();
    }
}
