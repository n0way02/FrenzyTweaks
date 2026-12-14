using System.Collections.Generic;
using System.Numerics;

namespace FrenzyTweaks.Modules.AlliedSocieties;

public enum TribeRoleType
{
    Combat,
    Crafter,
    Gatherer,
}

public sealed record AlliedSocietyDef(
    string Id,
    uint BeastTribeId,
    string Expansion,
    string NameEn,
    string NamePt,
    TribeRoleType Role,
    uint FallbackTerritoryId,
    string AetheryteName,
    string FallbackNpcName,
    Vector3 FallbackNpcPos);

public static class AlliedSocietyCatalog
{
    /// <summary>
    /// All 20 FFXIV Allied Societies mapped to their exact Lumina BeastTribe RowId (1..20).
    /// Exact Quest Giver NPC DataIds, TerritoryIds, and (X, Y, Z) coordinates are resolved
    /// directly from Lumina's Quest (IssuerStart + IssuerLocation) sheet at runtime.
    /// </summary>
    public static readonly IReadOnlyList<AlliedSocietyDef> All =
    [
        // ── Dawntrail (DT) ──
        new("pelupelu",  18, "DT", "Pelupelu",   "Pelupelu",   TribeRoleType.Combat,   1188, "Dock Poga",            "Liplu",                  new(626.0f, -15.0f, -206.0f)),
        new("mamoolja",  19, "DT", "Mamool Ja",  "Mamool Ja",  TribeRoleType.Gatherer, 1189, "Mamook",               "Kageel Ja",              new(589.3f, -142.9f, 730.2f)),
        new("yokhuy",    20, "DT", "Yok Huy",    "Yok Huy",    TribeRoleType.Crafter,  1187, "Worlar's Echo",        "Vuyargur",               new(495.4f, 142.2f, 784.5f)),

        // ── Endwalker (EW) ──
        new("arkasodara",15, "EW", "Arkasodara", "Arkasodara", TribeRoleType.Combat,    957, "Yedlihmad",            "Maru",                   new(-68.2f, 39.9f, 323.1f)),
        new("omicron",   16, "EW", "Omicron",    "Omicron",    TribeRoleType.Gatherer,  960, "Base Omicron",         "Stigma-4",               new(315.8f, 481.0f, 152.0f)),
        new("loporrits", 17, "EW", "Loporrits",  "Loporrits",  TribeRoleType.Crafter,   959, "Bestways Burrow",      "Managingway",            new(-200.4f, -49.1f, -273.8f)),

        // ── Shadowbringers (ShB) ──
        new("pixies",    12, "ShB","Pixies",     "Pixies",     TribeRoleType.Combat,    816, "Lydha Lran",           "Uin Nee",                new(-453.5f, 71.8f, 573.5f)),
        new("qitari",    13, "ShB","Qitari",     "Qitari",     TribeRoleType.Gatherer,  817, "Fanow",                "Qhoterl Pasol",          new(786.8f, -45.8f, -214.5f)),
        new("dwarves",   14, "ShB","Dwarves",    "Anões",      TribeRoleType.Crafter,   813, "The Ostall Imperative","Regitt",                 new(-615.5f, 65.6f, -423.8f)),

        // ── Stormblood (SB) ──
        new("kojin",      9, "SB", "Kojin",      "Kojin",      TribeRoleType.Combat,    613, "Tamamizu",             "Zukin",                  new(391.2f, -119.5f, -234.6f)),
        new("ananta",    10, "SB", "Ananta",     "Ananta",     TribeRoleType.Combat,    612, "The Peering Stones",   "Eshana",                 new(-26.9f, 56.1f, 233.5f)),
        new("namazu",    11, "SB", "Namazu",     "Namazu",     TribeRoleType.Crafter,   622, "Dhoro Iloh",           "Seigetsu the Enlightened", new(-777.7f, 127.8f, -98.8f)),

        // ── Heavensward (HW) ──
        new("vanuvanu",   6, "HW", "Vanu Vanu",  "Vanu Vanu",  TribeRoleType.Combat,    401, "Ok' Zundu",            "Muna Vanu",              new(-796.4f, -133.3f, -404.3f)),
        new("vath",       7, "HW", "Vath",       "Vath",       TribeRoleType.Combat,    398, "Tailfeather",          "Vath Keeneye",           new(58.8f, -48.0f, -171.6f)),
        new("moogles",    8, "HW", "Moogles",    "Moogles",    TribeRoleType.Crafter,   400, "Zenith",               "Mogek the Marvelous",    new(-335.3f, 58.9f, 316.3f)),

        // ── A Realm Reborn (ARR) ──
        new("amaljaa",    1, "ARR","Amalj'aa",   "Amalj'aa",   TribeRoleType.Combat,    146, "Little Ala Mhigo",     "Fibubb Gah",             new(103.1f, 15.1f, -359.5f)),
        new("sylphs",     2, "ARR","Sylphs",     "Sylphs",     TribeRoleType.Combat,    152, "The Hawthorne Hut",    "Tonaxia",                new(46.4f, -6.1f, 252.9f)),
        new("kobolds",    3, "ARR","Kobolds",    "Kobolds",    TribeRoleType.Combat,    180, "Camp Overlook",        "789th Order Dustman Bo Zu", new(12.6f, 16.2f, -184.0f)),
        new("sahagin",    4, "ARR","Sahagin",    "Sahagin",    TribeRoleType.Combat,    138, "Aleport",              "Houu",                   new(-244.5f, -41.1f, 52.4f)),
        new("ixal",       5, "ARR","Ixal",       "Ixal",       TribeRoleType.Crafter,   154, "Fallgourd Float",      "Tazel Meyean",           new(173.2f, -5.4f, 81.8f)),
    ];
}
