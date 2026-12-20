using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using HousingAlert.Shared;
using System.Numerics;

namespace HousingAlert;

/// <summary>The settings window; its content is drawn by the shared runtime.</summary>
internal sealed class MainWindow : Window
{
    private readonly HousingAlertController _controller;

    public MainWindow(HousingAlertController controller)
        : base("Housing Alert###HousingAlertMain")
    {
        ArgumentNullException.ThrowIfNull(controller);
        _controller = controller;
        Size = new Vector2(780f, 720f);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    public override void Draw() => _controller.DrawSettings();
}
