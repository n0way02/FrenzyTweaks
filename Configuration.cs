using System;
using Dalamud.Configuration;

namespace FrenzyTweaks;

[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;

    /// <summary>UI language: "en" (default) or "pt".</summary>
    public string Language { get; set; } = "en";

    /// <summary>Currently selected module ID in the sidebar.</summary>
    public string SelectedModuleId { get; set; } = "keybound_brawler";

    /// <summary>When true, displays the compact floating Mini HUD for the active module.</summary>
    public bool CompactMode { get; set; } = false;

    /// <summary>Module 1: Gold Saucer — Keybound Brawler settings.</summary>
    public KeyboundBrawlerConfig KeyboundBrawler { get; set; } = new();

    public void Save()
    {
        Plugin.PluginInterface.SavePluginConfig(this);
    }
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
