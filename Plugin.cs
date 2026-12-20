using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using HousingAlert.Shared;

namespace HousingAlert;

/// <summary>
/// The standalone Housing Alert plugin. It runs the same housing alert runtime as the
/// Azu's Secret Vault module, but completely on its own.
/// </summary>
public sealed class Plugin : IDalamudPlugin
{
    private const string CommandName = "/housingalert";

    private readonly IDalamudPluginInterface _pluginInterface;
    private readonly ICommandManager _commandManager;
    private readonly IFramework _framework;
    private readonly IClientState _clientState;
    private readonly Configuration _configuration;
    private readonly HousingAlertController _controller;
    private readonly WindowSystem _windowSystem = new("HousingAlert");
    private readonly MainWindow _window;

    public Plugin(
        IDalamudPluginInterface pluginInterface,
        ICommandManager commandManager,
        IDataManager dataManager,
        IChatGui chatGui,
        INotificationManager notificationManager,
        IFramework framework,
        IClientState clientState,
        IPluginLog log)
    {
        ArgumentNullException.ThrowIfNull(pluginInterface);
        ArgumentNullException.ThrowIfNull(commandManager);
        ArgumentNullException.ThrowIfNull(dataManager);
        ArgumentNullException.ThrowIfNull(chatGui);
        ArgumentNullException.ThrowIfNull(notificationManager);
        ArgumentNullException.ThrowIfNull(framework);
        ArgumentNullException.ThrowIfNull(clientState);
        ArgumentNullException.ThrowIfNull(log);

        _pluginInterface = pluginInterface;
        _commandManager = commandManager;
        _framework = framework;
        _clientState = clientState;
        _configuration = pluginInterface.GetPluginConfig() as Configuration ?? new Configuration();

        _controller = new HousingAlertController(new HousingAlertHost
        {
            DisplayName = "Housing Alert",
            WindowId = "housingAlertFavorite",
            PluginInterface = pluginInterface,
            DataManager = dataManager,
            ChatGui = chatGui,
            NotificationManager = notificationManager,
            PluginLog = log,
            Framework = framework,
            Settings = _configuration.Settings,
            SaveSettings = SaveConfiguration,
        });

        _window = new MainWindow(_controller);
        _windowSystem.AddWindow(_window);

        pluginInterface.UiBuilder.Draw += Draw;
        pluginInterface.UiBuilder.OpenMainUi += OpenMainUi;
        pluginInterface.UiBuilder.OpenConfigUi += OpenMainUi;
        framework.Update += OnFrameworkUpdate;
        clientState.Login += OnLogin;

        commandManager.AddHandler(CommandName, new CommandInfo(OnCommand)
        {
            HelpMessage = "Toggle the Housing Alert window.",
        });
    }

    public void Dispose()
    {
        _commandManager.RemoveHandler(CommandName);
        _framework.Update -= OnFrameworkUpdate;
        _clientState.Login -= OnLogin;
        _pluginInterface.UiBuilder.Draw -= Draw;
        _pluginInterface.UiBuilder.OpenMainUi -= OpenMainUi;
        _pluginInterface.UiBuilder.OpenConfigUi -= OpenMainUi;
        _controller.Dispose();
        _windowSystem.RemoveAllWindows();
    }

    private void Draw()
    {
        _windowSystem.Draw();
        _controller.DrawFavoritePopup();
    }

    private void OnFrameworkUpdate(IFramework framework) => _controller.OnFrameworkUpdate();

    private void OnLogin() => _controller.OnLogin();

    private void OpenMainUi() => _window.IsOpen = true;

    private void OnCommand(string command, string args) => _window.Toggle();

    private bool SaveConfiguration()
    {
        _pluginInterface.SavePluginConfig(_configuration);
        return true;
    }
}
