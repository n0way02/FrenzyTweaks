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
    string Expansion,
    string NameEn,
    string NamePt,
    TribeRoleType Role,
    uint TerritoryId,
    string AetheryteName,
    string QuestGiverNpc,
    Vector3 FallbackNpcPos);

public static class AlliedSocietyCatalog
{
    public static readonly IReadOnlyList<AlliedSocietyDef> All =
    [
        // ── Dawntrail (DT) ──
        new("pelupelu",  "DT", "Pelupelu",     "Pelupelu",     TribeRoleType.Combat,   1187, "Wachunpelo",        "Yubli",           new(17.1f, -14.0f, 15.8f)),
        new("mamoolja",  "DT", "Mamool Ja",    "Mamool Ja",    TribeRoleType.Gatherer, 1189, "Mamook",            "Kageel Ja",       new(589.3f, -142.9f, 730.2f)),
        new("yokhuy",    "DT", "Yok Huy",      "Yok Huy",      TribeRoleType.Crafter,  1187, "Worlar's Echo",     "Vuyargur",        new(495.4f, 142.2f, 784.5f)),

        // ── Endwalker (EW) ──
        new("arkasodara","EW", "Arkasodara",   "Arkasodara",   TribeRoleType.Combat,    957, "Yedlihmad",         "Marulu",          new(-68.2f, 39.9f, 323.1f)),
        new("omicron",   "EW", "Omicron",      "Omicron",      TribeRoleType.Gatherer,  960, "Base Omicron",      "Stigma-4",        new(315.8f, 481.0f, 152.0f)),
        new("loporrits", "EW", "Loporrits",    "Loporrits",    TribeRoleType.Crafter,   959, "Bestways Burrow",   "Managingway",     new(-200.4f, -49.1f, -273.8f)),

        // ── Shadowbringers (ShB) ──
        new("pixies",    "ShB","Pixies",       "Pixies",       TribeRoleType.Combat,    816, "Lydha Lran",        "Uin Nee",         new(-453.5f, 71.8f, 573.5f)),
        new("qitari",    "ShB","Qitari",       "Qitari",       TribeRoleType.Gatherer,  817, "Fanow",             "Qhotarl",         new(786.8f, -45.8f, -214.5f)),
        new("dwarves",   "ShB","Dwarves",      "Anões",        TribeRoleType.Crafter,   813, "The Ostall Imperative", "Regitt",      new(-615.5f, 65.6f, -423.8f)),

        // ── Stormblood (SB) ──
        new("kojin",     "SB", "Kojin",        "Kojin",        TribeRoleType.Combat,    613, "Tamamizu",          "Zukin",           new(391.2f, -119.5f, -234.6f)),
        new("ananta",    "SB", "Ananta",       "Ananta",       TribeRoleType.Combat,    612, "The Peering Stones","Alpa",            new(-26.9f, 56.1f, 233.5f)),
        new("namazu",    "SB", "Namazu",       "Namazu",       TribeRoleType.Crafter,   622, "Dhoro Iloh",        "Seigetsu the Enlightened", new(-777.7f, 127.8f, -98.8f)),

        // ── Heavensward (HW) ──
        new("vanuvanu",  "HW", "Vanu Vanu",    "Vanu Vanu",    TribeRoleType.Combat,    401, "Ok' Zundu",         "Muna Vanu",       new(-796.4f, -133.3f, -404.3f)),
        new("vath",      "HW", "Vath",         "Vath",         TribeRoleType.Combat,    398, "Tailfeather",       "Vath Keeneye",    new(58.8f, -48.0f, -171.6f)),
        new("moogles",   "HW", "Moogles",      "Moogles",      TribeRoleType.Crafter,   400, "Zenith",            "Mogek the Marvelous", new(-335.3f, 58.9f, 316.3f)),

        // ── A Realm Reborn (ARR) ──
        new("amaljaa",   "ARR","Amalj'aa",     "Amalj'aa",     TribeRoleType.Combat,    146, "Little Ala Mhigo",  "Fibubb Gah",      new(103.1f, 15.1f, -359.5f)),
        new("sylphs",    "ARR","Sylphs",       "Sylphs",       TribeRoleType.Combat,    152, "The Hawthorne Hut", "Tonaxia",         new(46.4f, -6.1f, 252.9f)),
        new("kobolds",   "ARR","Kobolds",      "Kobolds",      TribeRoleType.Combat,    180, "Camp Overlook",     "789th Order Dustman Bo Zu", new(12.6f, 16.2f, -184.0f)),
        new("sahagin",   "ARR","Sahagin",      "Sahagin",      TribeRoleType.Combat,    138, "Aleport",           "Houu",            new(-244.5f, -41.1f, 52.4f)),
        new("ixal",      "ARR","Ixal",         "Ixal",         TribeRoleType.Crafter,   154, "Fallgourd Float",   "Ehcatl Nine",     new(173.2f, -5.4f, 81.8f)),
    ];
}
