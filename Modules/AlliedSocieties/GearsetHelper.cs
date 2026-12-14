using System.Collections.Generic;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using Lumina.Excel.Sheets;

namespace FrenzyTweaks.Modules.AlliedSocieties;

public readonly record struct GearsetEntry(int UserIndex, byte JobId, string JobAbbr, string Name, TribeRoleType? Role)
{
    public string DisplayLabel => $"[{UserIndex}] {JobAbbr} — {Name}";
}

public static unsafe class GearsetHelper
{
    private const int MaxGearsetCount = 100;

    /// <summary>
    /// Maps an FFXIV ClassJob RowId to its Allied Society role (Combat / Crafter / Gatherer).
    /// Returns null for Blue Mage (36) or invalid IDs that cannot participate in Allied Society dailies.
    /// </summary>
    public static TribeRoleType? GetRoleForJob(byte jobId)
    {
        if (jobId == 0 || jobId == 36) return null; // 36 = BLU (restricted from Allied Societies)
        if (jobId is >= 8 and <= 15) return TribeRoleType.Crafter;   // CRP..CUL (DoH)
        if (jobId is >= 16 and <= 18) return TribeRoleType.Gatherer; // MIN, BTN, FSH (DoL)
        return TribeRoleType.Combat;                                 // DoW / DoM
    }

    public static bool IsJobAllowedForRole(byte jobId, TribeRoleType requiredRole)
    {
        return GetRoleForJob(jobId) == requiredRole;
    }

    public static List<GearsetEntry> EnumerateAllGearsets()
    {
        var result = new List<GearsetEntry>();
        var mod = RaptureGearsetModule.Instance();
        if (mod == null) return result;

        var jobSheet = Plugin.DataManager.GetExcelSheet<ClassJob>();
        for (var i = 0; i < MaxGearsetCount; i++)
        {
            if (!mod->IsValidGearset(i)) continue;
            var entry = mod->GetGearset(i);
            if (entry == null) continue;

            var jobId = entry->ClassJob;
            var row = jobSheet?.GetRowOrDefault(jobId);
            var abbr = row?.Abbreviation.ExtractText();
            if (string.IsNullOrWhiteSpace(abbr)) abbr = $"#{jobId}";

            var name = entry->NameString ?? string.Empty;
            result.Add(new GearsetEntry(i + 1, jobId, abbr, name, GetRoleForJob(jobId)));
        }
        return result;
    }

    public static bool TryEquipUserIndex(int userIndex)
    {
        if (userIndex <= 0 || userIndex > MaxGearsetCount) return false;
        var mod = RaptureGearsetModule.Instance();
        if (mod == null) return false;
        var idx = userIndex - 1;
        if (!mod->IsValidGearset(idx)) return false;

        return mod->EquipGearset(idx) == 0;
    }

    public static byte GetJobIdForUserIndex(int userIndex)
    {
        if (userIndex <= 0 || userIndex > MaxGearsetCount) return 0;
        var mod = RaptureGearsetModule.Instance();
        if (mod == null) return 0;
        var idx = userIndex - 1;
        if (!mod->IsValidGearset(idx)) return 0;
        var entry = mod->GetGearset(idx);
        return entry == null ? (byte)0 : entry->ClassJob;
    }

    public static string GetLabelForUserIndex(int userIndex)
    {
        if (userIndex <= 0) return string.Empty;
        var mod = RaptureGearsetModule.Instance();
        if (mod == null) return $"#{userIndex}";
        var idx = userIndex - 1;
        if (!mod->IsValidGearset(idx)) return $"#{userIndex}";
        var entry = mod->GetGearset(idx);
        if (entry == null) return $"#{userIndex}";

        var jobSheet = Plugin.DataManager.GetExcelSheet<ClassJob>();
        var abbr = jobSheet?.GetRowOrDefault(entry->ClassJob)?.Abbreviation.ExtractText();
        if (string.IsNullOrWhiteSpace(abbr)) abbr = $"#{entry->ClassJob}";
        return $"[{userIndex}] {abbr} — {entry->NameString}";
    }
}
