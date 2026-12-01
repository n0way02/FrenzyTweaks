using System;
using System.Collections.Generic;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FrenzyTweaks.Modules;
using FrenzyTweaks.Modules.KeyboundBrawler;
using FrenzyTweaks.Windows;

namespace FrenzyTweaks;

public sealed class Plugin : IDalamudPlugin
{
    public static readonly string CurrentVersion =
        System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString(4) ?? "1.0.0.0";

    private const string CommandPrimary = "/ftweaks";
    private const string CommandAlias = "/frenzytweaks";
    private const string CommandDigitas = "/digitas";
    private const string CommandKbToggle = "/ftkb";
    private const string CommandKbLoop = "/ftloop";

    [PluginService] internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] internal static ICommandManager CommandManager { get; private set; } = null!;
    [PluginService] internal static IClientState ClientState { get; private set; } = null!;
    [PluginService] internal static IDataManager DataManager { get; private set; } = null!;
    [PluginService] internal static IGameGui GameGui { get; private set; } = null!;
    [PluginService] internal static IFramework Framework { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;
    [PluginService] internal static IChatGui ChatGui { get; private set; } = null!;
    [PluginService] internal static ITargetManager TargetManager { get; private set; } = null!;
    [PluginService] internal static IObjectTable ObjectTable { get; private set; } = null!;
    [PluginService] internal static ICondition Condition { get; private set; } = null!;
    [PluginService] internal static ISigScanner SigScanner { get; private set; } = null!;

    public static Configuration Configuration { get; private set; } = null!;
    public WindowSystem WindowSystem { get; } = new("FrenzyTweaks");

    public IReadOnlyList<ITweakModule> Modules { get; }
    public KeyboundBrawlerModule KeyboundBrawler { get; }
    public MainWindow MainWindow { get; }

    public Plugin()
    {
        Configuration = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        Configuration.KeyboundBrawler ??= new KeyboundBrawlerConfig();

        KeyboundBrawler = new KeyboundBrawlerModule(Configuration.KeyboundBrawler);
        Modules = [KeyboundBrawler];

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

        WindowSystem.RemoveAllWindows();
        MainWindow.Dispose();

        foreach (var mod in Modules)
            mod.Dispose();

        Log.Information("FrenzyTweaks disposed.");
    }
}
