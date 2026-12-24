using System.Numerics;
using Silk.NET.Input;
using Vultured;
using Vultured.Ui;
using Button = Vultured.Ui.Button;

/// <summary>
/// A ticket board in six languages, among them Greek, Russian and Arabic, which runs from right to left. Its title, buttons,
/// picture and the sign over it only name a key of the string table; the texts with numbers and names follow the language
/// through <see cref="Localization.Bind"/>. 6 looks at the board and then goes on to the next language, and 7 buys a ticket.
/// </summary>
internal sealed class LanguageStation : KeyScript
{
    private const string Table = "Languages/station.strings.csv";
    private const float Price = 12.5f;
    private static readonly Vector3 View = new(0.45f, 1.6f, 2.8f);

    private int _tickets = 1;
    private bool _looking;

    public override void Start()
    {
        var texts = App.Localization;
        texts.Add(Table, StringTable.ParseCsv(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Assets", Table))));
        texts.Changed += _ => Log.Info($"Languages: {texts.NameOf(texts.Language)}, '{texts.Plural("station.tickets", _tickets)}', right to left {texts.IsRightToLeft}.");

        var (intro, tickets, price) = (Widget<Label>("Language intro"), Widget<Label>("Language tickets"), Widget<Label>("Language price"));
        texts.Bind(() => intro.Text = texts.Text("station.intro", ("name", "Ada")));
        texts.Bind(ShowTickets);
        Widget<Button>("Language more").Clicked += Buy;
        Widget<Button>("Language next").Clicked += Next;

        void Buy()
        {
            _tickets++;
            ShowTickets();
        }

        void ShowTickets()
        {
            tickets.Text = texts.Plural("station.tickets", _tickets);
            price.Text = texts.Text("station.price", ("price", _tickets * Price));
        }
    }

    private T Widget<T>(string node) where T : Widget => App.GetWidget<T>(Node.Find(node)!)!;

    public override void Update(Time time)
    {
        if (App.Gui.WantsKeyboard) return;
        if (Pressed(Key.Number6))
        {
            if (_looking) Next();
            else Look();
        }
        if (Pressed(Key.Number7) && _looking) Widget<Button>("Language more").Click();
    }

    private void Look()
    {
        _looking = true;
        var camera = Scene.MainCamera;
        camera.Position = Vector3.Transform(View, Node.WorldMatrix);
        camera.LookAt(Vector3.Transform(View with { Z = 0 }, Node.WorldMatrix));
    }

    private void Next()
    {
        var texts = App.Localization;
        var at = texts.Languages.ToList().IndexOf(texts.Language);
        texts.Language = texts.Languages[(at + 1) % texts.Languages.Count];
    }
}
