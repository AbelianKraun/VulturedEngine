using Silk.NET.Input;
using Vultured;
using Vultured.Ui;

namespace Scripts;

/// <summary>
/// A sign and a panel that speak four languages with the string table Texts/web.strings.csv. Period shows them and then goes on
/// to the next language. The title, the button and the sign only name a key; the script fills in the label with the number.
/// </summary>
public sealed class LanguageBoard : Behaviour
{
    private int _shells = 1;
    private bool _wasDown;

    public override void Start()
    {
        var shells = App.GetWidget<Label>(Node.Find("Language shells")!)!;
        App.Localization.Bind(Show);
        App.GetWidget<Vultured.Ui.Button>(Node.Find("Language button")!)!.Clicked += () =>
        {
            _shells++;
            Show();
        };
        App.Localization.Changed += texts => Log.Info($"Language {texts.Language}: {texts.Text("web.title")}, {shells.Text}");

        void Show() => shells.Text = App.Localization.Plural("web.shells", _shells);
    }

    public override void Update(Time time)
    {
        var down = Input.Keyboards[0].IsKeyPressed(Key.Period);
        if (down && !_wasDown && Node.Find("Language panel") is { } panel && Node.Find("Language sign") is { } sign)
        {
            var texts = App.Localization;
            if (panel.Visible)
            {
                var next = 0;
                for (var i = 0; i < texts.Languages.Count; i++)
                    if (texts.Languages[i] == texts.Language) next = (i + 1) % texts.Languages.Count;
                texts.Language = texts.Languages[next];
            }
            panel.Visible = sign.Visible = true;
        }
        _wasDown = down;
    }
}
