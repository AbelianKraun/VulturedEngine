using System.Numerics;
using Vultured;
using Silk.NET.Input;

/// <summary>
/// The model import station of the materials scene: a glTF (tools/gen-material-model.py) with vertex colors, a clear
/// coat with two variants, sheen, colored glass, emission above 1 and a texture on the second UV set. The Behaviour reads
/// the model's report, V goes through its variants and B turns the vertex colors off.
/// </summary>
internal sealed class ModelImportScript : KeyScript
{
    private Model _model = null!;
    private Material _painted = null!;
    private int _variant;

    public ModelReport Report { get; private set; } = null!;
    public string Variant => _variant == 0 ? "OWN MATERIALS" : _model.Variants[_variant - 1].ToUpperInvariant();
    public bool VertexColors => _painted.VertexColors;

    public override void Start()
    {
        Report = App.GetModelReport(MaterialsScene.ExtendedGltf);
        _model = App.Own(App.Assets.AcquireImportedModel(MaterialsScene.ExtendedGltf)).Asset;
        Node.Add(_model.Root);
        _painted = _model.Root.Children.First(node => node.Name == "Vertex colors").MeshRenderer!.Material!;
        Log.Info(FormattableString.Invariant($"Model import demo: {Report.Triangles} triangles, {Report.Size.X:0.0} m wide, variants {string.Join(", ", Report.Variants)}."));
    }

    public override void Update(Time time)
    {
        if (Pressed(Key.V))
        {
            _variant = (_variant + 1) % (_model.Variants.Count + 1);
            _model.SetVariant(_variant == 0 ? null : _model.Variants[_variant - 1]);
            Log.Info($"Model import demo: variant {Variant}.");
        }
        if (Pressed(Key.B))
        {
            _painted.VertexColors = !_painted.VertexColors;
            Log.Info($"Model import demo: vertex colors {(_painted.VertexColors ? "on" : "off")}.");
        }
    }

    public override void Stop() => Node.Remove(_model.Root);
}
