using System;
using System.Collections.Generic;
using Dalamud.Configuration;

namespace FrenzyTweaks;

[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 2;

    /// <summary>UI language: "en" (default) or "pt".</summary>
    public string Language { get; set; } = "en";

    /// <summary>Currently selected module ID in the sidebar.</summary>
    public string SelectedModuleId { get; set; } = "keybound_brawler";

    /// <summary>When true, displays the compact floating Mini HUD for the active module.</summary>
    public bool CompactMode { get; set; } = false;

    /// <summary>Module 1: Gold Saucer — Keybound Brawler settings.</summary>
    public KeyboundBrawlerConfig KeyboundBrawler { get; set; } = new();

    /// <summary>Module 2: Dailies — Allied Societies (Beast Tribes) settings.</summary>
    public AlliedSocietiesConfig AlliedSocieties { get; set; } = new();

    /// <summary>Module 3: Performance — RAM & Multi-Box Optimizer settings.</summary>
    public MemoryOptimizerConfig MemoryOptimizer { get; set; } = new();

    public void Save()
    {
        Plugin.PluginInterface.SavePluginConfig(this);
    }
}

[Serializable]
public sealed class AlliedSocietiesConfig
{
    /// <summary>Per-tribe enabled flag keyed by tribe ID (e.g. "pelupelu").</summary>
    public Dictionary<string, bool> EnabledTribes { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Per-tribe 1-based Gearset index (0 = keep current job).</summary>
    public Dictionary<string, int> TribeGearsets { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Automatically enable TextAdvance while running dailies (if installed).</summary>
    public bool AutoEnableTextAdvance { get; set; } = true;

    /// <summary>Wait time (seconds) after Questionable stops before assuming tribe has no more quests today.</summary>
    public int IdleConfirmSeconds { get; set; } = 6;

    /// <summary>Preferred quest runner command prefix ("/qst" for Questionable/QuestFlow).</summary>
    public string QuestRunnerCommand { get; set; } = "/qst";
}

[Serializable]
public sealed class MemoryOptimizerConfig
{
    public bool Enabled { get; set; } = false;
    public bool TrimOnBackground { get; set; } = true;
    public int BackgroundDelaySeconds { get; set; } = 3;
    public bool AutoTrimPeriodic { get; set; } = true;
    public int IntervalSeconds { get; set; } = 45;
    public bool PeriodicOnlyWhenBackground { get; set; } = true;
    public bool TrimOnZoneChange { get; set; } = true;
    public bool SkipInCombat { get; set; } = true;
    public int MinWorkingSetMb { get; set; } = 700;
    public bool UseEmptyWorkingSet { get; set; } = true;
    public bool CompactDotNetHeap { get; set; } = true;
    public bool BackgroundCpuThrottle { get; set; } = false;
    public int BackgroundSleepMs { get; set; } = 50;

    // VRAM Saver & DX11 GPU Optimizer (all OFF by default)
    public bool VramSaverEnabled { get; set; } = false;
    public bool VramSaverOnBackground { get; set; } = false;
    public bool VramReduceRenderScale { get; set; } = true;
    public bool VramLowFrameLatency { get; set; } = true;
    public bool ShrinkWindowOnBackground { get; set; } = false;
    public int ShrinkWindowWidth { get; set; } = 360;
    public int ShrinkWindowHeight { get; set; } = 202;
    public bool PotatoTexturesEnabled { get; set; } = false;
    public int PotatoTextureMipSkip { get; set; } = 3; // 2 = Low (-93% tex VRAM), 3 = Ultra PS1 (-98% tex VRAM)
    public Dictionary<string, uint> SavedVramOriginalSettings { get; set; } = new(StringComparer.Ordinal);
}

[Serializable]
public sealed class KeyboundBrawlerConfig
{
    public bool Enabled { get; set; } = false;
    public bool OnlyInKeyboundDuty { get; set; } = true;

    // Auto-Loop / Auto-Queue configuration
    public bool AutoLoopEnabled { get; set; } = false;
    public bool IsPartyLeaderOrSolo { get; set; } = true;
    public bool InfiniteLoops { get; set; } = true;
    public int LoopCount { get; set; } = 10;
    public int RemainingLoops { get; set; } = 10;
    public int CompletedLoops { get; set; } = 0;
    public bool AutoAcceptQueue { get; set; } = true;
    public bool AutoRegister { get; set; } = true;
    public bool AutoExitDuty { get; set; } = true;

    // Typing speed configuration (ms per character)
    public int InitialDelayMs { get; set; } = 100;
    public int MinCharDelayMs { get; set; } = 65;
    public int MaxCharDelayMs { get; set; } = 114;
    public int DelayBeforeEnterMs { get; set; } = 100;
    public int DelayPostEnterMs { get; set; } = 120;
    public int DelayAfterWordMs { get; set; } = 50;
    public int ReactionDelayMs { get; set; } = 48;
    public int SameWordRetryDelayMs { get; set; } = 400;

    // Smart priority & safety
    public bool PrioritizeShortWords { get; set; } = false;
    public bool PrioritizeBarrier { get; set; } = true;
    public bool PrioritizeCasts { get; set; } = true;
    public bool FilterCastNames { get; set; } = true;
    public bool RespectGaze { get; set; } = true;
    public bool AutoPressEnter { get; set; } = true;
    public bool RespectLetterlock { get; set; } = true;
    public bool UseSaucyEngine { get; set; } = true;
    public bool RespectForbiddenCasts { get; set; } = true;

    // Input & Anti-AFK
    public int InputMethod { get; set; } = 1;
    public bool AntiAfk { get; set; } = true;
    public int AntiAfkIntervalSec { get; set; } = 15;

    // Addon internals
    public string CustomAddonName { get; set; } = "TurnBreakGame";
    public int WordStringArrayIndex { get; set; } = 128;
}
