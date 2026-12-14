using System;
using Dalamud.Interface;

namespace FrenzyTweaks.Modules;

/// <summary>
/// Contract for every modular tweak inside FrenzyTweaks.
/// Adding a new tweak in the future only requires implementing this interface
/// and registering it in Plugin.cs.
/// </summary>
public interface ITweakModule : IDisposable
{
    string Id { get; }
    FontAwesomeIcon Icon { get; }
    string CategoryEn { get; }
    string CategoryPt { get; }
    string NameEn { get; }
    string NamePt { get; }
    string SummaryEn { get; }
    string SummaryPt { get; }

    bool IsActive { get; }
    bool SupportsMiniHud { get; }

    void Update();
    void DrawSettings();
    void DrawMiniHud();
}
