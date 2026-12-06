using System.Numerics;
using Vultured;
using Vultured.Ui;

internal sealed class GuiScene : DemoScene
{
    private Panel _gallery = null!;
    private Theme _previousTheme = null!;

    public override string Name => "gui";
    public override string Description => "Galleria di widget con focus, layout e temi chiaro e scuro.";

    protected override void OnLoad()
    {
        PlaceCamera(new(6, 3.8f, 7), new(0, 0.5f, 0));
        AddGround(new(0.24f, 0.34f, 0.46f, 1), checkered: false);
        var teal = Paint(new(0.09f, 0.58f, 0.55f, 1), metallic: 0.15f);
        Add("Left backdrop sphere", Shared.Sphere, teal, new(-3, 0.8f, 0), new(1.6f));
        Add("Right backdrop sphere", Shared.Sphere, teal, new(3, 0.8f, 0), new(1.6f));
        _previousTheme = App.Gui.Theme;
        _gallery = App.Gui.Root.Add(GuiGallery.Build(App.Gui));
        if (App.ShowStats && App.Window.Size.X >= 1200)
            _gallery.Margin = new Thickness(320, 16, 16, 16);
    }

    protected override void OnUnload()
    {
        App.Gui.ClosePopup();
        while (App.Gui.Modals.Count > 0) App.Gui.CloseModal(App.Gui.Modals[^1]);
        App.Gui.Root.Remove(_gallery);
        App.Gui.Theme = _previousTheme;
    }

    public override void Update(float deltaSeconds) =>
        DrawHint("Click or Tab / arrows  focus    Enter  activate    Esc  close popup or exit    Light theme  switch palette");
}
