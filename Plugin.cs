using System;
using System.Collections.Generic;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FrenzyTweaks.Modules;
using FrenzyTweaks.Modules.AlliedSocieties;
using FrenzyTweaks.Modules.KeyboundBrawler;
using FrenzyTweaks.Modules.MemoryOptimizer;
using FrenzyTweaks.Windows;

namespace FrenzyTweaks;

public sealed class Plugin : IDalamudPlugin
{
    public static readonly string CurrentVersion =
        System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString(4) ?? "1.1.0.0";

    private const string CommandPrimary = "/ftweaks";
    private const string CommandAlias = "/frenzytweaks";
    private const string CommandDigitas = "/digitas";
    private const string CommandKbToggle = "/ftkb";
    private const string CommandKbLoop = "/ftloop";
    private const string CommandTribes = "/fttribes";
    private const string CommandRamTrim = "/ftram";
    private const string CommandVramToggle = "/ftvram";

    [PluginService] internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] internal static ICommandManager CommandManager { get; private set; } = null!;
    [PluginService] internal static IClientState ClientState { get; private set; } = null!;
    [PluginService] internal static IDataManager DataManager { get; private set; } = null!;
    [PluginService] internal static IGameGui GameGui { get; private set; } = null!;
    [PluginService] internal static IGameConfig GameConfig { get; private set; } = null!;
    [PluginService] internal static IFramework Framework { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;
    [PluginService] internal static IChatGui ChatGui { get; private set; } = null!;
    [PluginService] internal static ITargetManager TargetManager { get; private set; } = null!;
    [PluginService] internal static IObjectTable ObjectTable { get; private set; } = null!;
    [PluginService] internal static ICondition Condition { get; private set; } = null!;
    [PluginService] internal static ISigScanner SigScanner { get; private set; } = null!;
    [PluginService] internal static IGameInteropProvider GameInteropProvider { get; private set; } = null!;

    public static Configuration Configuration { get; private set; } = null!;
    public WindowSystem WindowSystem { get; } = new("FrenzyTweaks");

    public IReadOnlyList<ITweakModule> Modules { get; }
    public KeyboundBrawlerModule KeyboundBrawler { get; }
    public AlliedSocietyModule AlliedSocieties { get; }
    public MemoryOptimizerModule MemoryOptimizer { get; }
    public MainWindow MainWindow { get; }

    public Plugin()
    {
        Configuration = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        Configuration.KeyboundBrawler ??= new KeyboundBrawlerConfig();
        Configuration.AlliedSocieties ??= new AlliedSocietiesConfig();
        Configuration.MemoryOptimizer ??= new MemoryOptimizerConfig();

        KeyboundBrawler = new KeyboundBrawlerModule(Configuration.KeyboundBrawler);
        AlliedSocieties = new AlliedSocietyModule(Configuration.AlliedSocieties);
        MemoryOptimizer = new MemoryOptimizerModule(Configuration.MemoryOptimizer);
        Modules = [KeyboundBrawler, AlliedSocieties, MemoryOptimizer];

        MainWindow = new MainWindow(Modules, Configuration);
        WindowSystem.AddWindow(MainWindow);

        CommandManager.AddHandler(CommandPrimary, new CommandInfo(OnMainCommand)
        {
            HelpMessage = "Open or close FrenzyTweaks."
        });
        CommandManager.AddHandler(CommandAlias, new CommandInfo(OnMainCommand)
        {
            HelpMessage = "Open or close FrenzyTweaks."
        });
        CommandManager.AddHandler(CommandDigitas, new CommandInfo(OnMainCommand)
        {
            HelpMessage = "Open FrenzyTweaks (Keybound Brawler)."
        });
        CommandManager.AddHandler(CommandKbToggle, new CommandInfo((_, _) => KeyboundBrawler.ToggleTyper())
        {
            HelpMessage = "Toggle Keybound Brawler Auto-Typer."
        });
        CommandManager.AddHandler(CommandKbLoop, new CommandInfo((_, _) => KeyboundBrawler.ToggleLoop())
        {
            HelpMessage = "Toggle Keybound Brawler Auto-Loop Farm."
        });
        CommandManager.AddHandler(CommandTribes, new CommandInfo((_, _) => AlliedSocieties.ToggleRun())
        {
            HelpMessage = "Start or stop Allied Societies (Beast Tribes) daily runner."
        });
        CommandManager.AddHandler(CommandRamTrim, new CommandInfo((_, _) => MemoryOptimizer.TrimMemoryNow("Command"))
        {
            HelpMessage = "Trim FFXIV Working Set RAM and compact .NET heap immediately."
        });
        CommandManager.AddHandler(CommandVramToggle, new CommandInfo((_, _) => MemoryOptimizer.ToggleVramSaverManual())
        {
            HelpMessage = "Toggle VRAM Saver mode (lowers GPU shadows/LOD/effects/render scale & trims DXGI)."
        });

        PluginInterface.UiBuilder.Draw += DrawUI;
        PluginInterface.UiBuilder.OpenConfigUi += OpenMainUi;
        PluginInterface.UiBuilder.OpenMainUi += OpenMainUi;
        Framework.Update += OnFrameworkUpdate;

        Log.Information($"FrenzyTweaks v{CurrentVersion} initialized ({Modules.Count} module loaded).");
    }

    private void OnMainCommand(string command, string args)
    {
        if (args.Trim().Equals("toggle", StringComparison.OrdinalIgnoreCase))
        {
            KeyboundBrawler.ToggleTyper();
            return;
        }
        MainWindow.Toggle();
    }

    private void OnFrameworkUpdate(IFramework framework)
    {
        foreach (var mod in Modules)
            mod.Update();
    }

    private void DrawUI() => WindowSystem.Draw();
    private void OpenMainUi() => MainWindow.IsOpen = true;

    public void Dispose()
    {
        Framework.Update -= OnFrameworkUpdate;
        PluginInterface.UiBuilder.Draw -= DrawUI;
        PluginInterface.UiBuilder.OpenConfigUi -= OpenMainUi;
        PluginInterface.UiBuilder.OpenMainUi -= OpenMainUi;

        CommandManager.RemoveHandler(CommandPrimary);
        CommandManager.RemoveHandler(CommandAlias);
        CommandManager.RemoveHandler(CommandDigitas);
        CommandManager.RemoveHandler(CommandKbToggle);
        CommandManager.RemoveHandler(CommandKbLoop);
        CommandManager.RemoveHandler(CommandTribes);
        CommandManager.RemoveHandler(CommandRamTrim);
        CommandManager.RemoveHandler(CommandVramToggle);

        WindowSystem.RemoveAllWindows();
        MainWindow.Dispose();

        foreach (var mod in Modules)
            mod.Dispose();

        Log.Information("FrenzyTweaks disposed.");
    }
}
