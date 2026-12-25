using System.Text.Json;

namespace Vultured;

/// <summary>Reads what the page's <c>frames.js</c> writes of a frame. WebGPU has no nested passes and tells no names of targets.</summary>
internal static class WebFrame
{
    public static FrameReport Read(string json, int width, int height)
    {
        using var document = JsonDocument.Parse(json);
        var builder = new FrameReportBuilder();
        foreach (var pass in document.RootElement.EnumerateArray())
        {
            var id = builder.BeginPass(pass.GetProperty("name").GetString()!);
            foreach (var draw in pass.GetProperty("draws").EnumerateArray())
                builder.Add(new()
                {
                    Kind = draw.GetProperty("kind").GetString() == "Dispatch" ? FrameDrawKind.Dispatch : FrameDrawKind.Draw,
                    Pipeline = draw.GetProperty("pipeline").GetString()!.Replace("Vultured Web ", "", StringComparison.Ordinal),
                    Instances = draw.GetProperty("instances").GetInt32(), Triangles = draw.GetProperty("triangles").GetInt64(),
                    IsIndirect = draw.GetProperty("indirect").GetBoolean(),
                }, "");
            builder.EndPass(id);
        }
        return builder.Build(width, height);
    }
}
