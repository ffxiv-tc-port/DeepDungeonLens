using System.Diagnostics.CodeAnalysis;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using ECommons;
using DeepDungeonLens.Locations;
using DeepDungeonLens.Model;
using DeepDungeonLens.Radar;
using DeepDungeonLens.Service;
using DeepDungeonLens.Windows;

namespace DeepDungeonLens;

[SuppressMessage("ReSharper", "ClassNeverInstantiated.Global")]
[SuppressMessage("ReSharper", "UnusedType.Global")]
[SuppressMessage("ReSharper", "InconsistentNaming")]
public sealed class DeepDungeonLensPlugin : IDalamudPlugin
{
    private readonly ConfigWindow configWindow;
    private readonly DeepDungeonService deepDungeonService;
    private readonly RunStatsService runStatsService;
    private readonly ESPService espService;
    private readonly MainWindow mainWindow;
    private readonly MobInfoWindow mobInfoWindow;
    private readonly FloorGuideWindow floorGuideWindow;
    private readonly RadarService radarService;
    private readonly RadarWindow radarWindow;
    private readonly LegacyGate legacyGate;
    private readonly PluginCommands pluginCommands;
    private readonly IpcProvider ipcProvider;
    private readonly LocationService locationService;
    private readonly LocationIpc locationIpc;

    public readonly WindowSystem WindowSystem = new("DeepDungeonLens");

    public DeepDungeonLensPlugin(IDalamudPluginInterface? pluginInterface)
    {
        pluginInterface?.Create<PluginService>();
        Plugin = this;

        ECommonsMain.Init(pluginInterface, this);

        Config = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();

        configWindow = new ConfigWindow();
        mainWindow = new MainWindow();
        mobInfoWindow = new MobInfoWindow();
        floorGuideWindow = new FloorGuideWindow();
        radarService = new RadarService();
        radarWindow = new RadarWindow(radarService);

        WindowSystem.AddWindow(mainWindow);
        WindowSystem.AddWindow(configWindow);
        WindowSystem.AddWindow(mobInfoWindow);
        WindowSystem.AddWindow(floorGuideWindow);
        WindowSystem.AddWindow(radarWindow);

        MobService = new MobInfoService();

        espService = new ESPService();
        EspService = espService;

        runStatsService = new RunStatsService();
        RunStats = runStatsService;

        deepDungeonService = new DeepDungeonService();
        DungeonService = deepDungeonService;

        locationService = new LocationService();
        LocationsSvc = locationService;

        legacyGate = new LegacyGate();
        // 事件與指令一律在所有服務指派完之後才接上：建構子不在框架執行緒，提早接會在空窗期拿到 null。
        pluginCommands = new PluginCommands();
        legacyGate.Start();
        espService.Start();
        runStatsService.Start();
        deepDungeonService.Start();
        mobInfoWindow.Start();
        floorGuideWindow.Start();
        radarService.Start();
        locationService.Start();
        PluginInterface.UiBuilder.Draw += DrawUI;
        PluginInterface.UiBuilder.OpenConfigUi += ShowConfigWindow;
        PluginInterface.UiBuilder.OpenMainUi += ShowMainWindow;

        // IPC 放最後：建構子在註冊後擲例外時，Dalamud 會收回本插件的 IPC 委派。
        ipcProvider = new IpcProvider();
        locationIpc = new LocationIpc(locationService);
        LegacyGate.PalacePalChanged += locationIpc.Sync;
    }

    public void Dispose()
    {
        if (locationIpc != null) LegacyGate.PalacePalChanged -= locationIpc.Sync;
        locationIpc?.Dispose();
        ipcProvider?.Dispose();
        WindowSystem.RemoveAllWindows();

        PluginInterface.UiBuilder.Draw -= DrawUI;
        PluginInterface.UiBuilder.OpenConfigUi -= ShowConfigWindow;
        PluginInterface.UiBuilder.OpenMainUi -= ShowMainWindow;

        pluginCommands?.Dispose();
        radarService?.Dispose();
        floorGuideWindow?.Dispose();
        mobInfoWindow?.Dispose();
        configWindow?.Dispose();
        mainWindow?.Dispose();
        espService?.Dispose();
        locationService?.Dispose();
        deepDungeonService?.Dispose();
        runStatsService?.Dispose();
        legacyGate?.Dispose();

        ECommonsMain.Dispose();
    }

    private void DrawUI()
    {
        WindowSystem.Draw();
    }

    public void ShowMainWindow()
    {
        mainWindow.IsOpen = true;
    }

    public void CloseMainWindow()
    {
        mainWindow.IsOpen = false;
    }

    public void ShowConfigWindow()
    {
        configWindow.IsOpen = true;
    }
}
