using System.Numerics;
using Silk.NET.Vulkan;

namespace Vultured;

public sealed unsafe partial class Renderer
{
    private AtmosphereMaps _atmosphere = null!;
    private AtmosphereMaps.Parameters _atmosphereParameters;
    private Vector3 _physicalSunColor;
    private float _exposureMultiplier = 1;

    private TimeOfDay? TimeOfDay => _settings.TimeOfDay;

    private void CreateAtmosphere()
    {
        _atmosphere = new AtmosphereMaps(_gd);
        foreach (var frame in _frames) WriteAtmosphereImages(frame.DescriptorSet);
    }

    private void WriteAtmosphereImages(DescriptorSet set)
    {
        WriteImage(set, 16, _atmosphere.Sampler, _atmosphere.SkyView);
        WriteImage(set, 17, _atmosphere.Sampler, _atmosphere.AerialRadiance);
        WriteImage(set, 18, _atmosphere.Sampler, _atmosphere.AerialTransmittance);
    }

    private FrameLighting PrepareAtmosphere(Camera camera, in FrameLighting lighting, Extent2D extent)
    {
        if (TimeOfDay is not { } clock || _skybox is not null)
        {
            _atmosphereParameters = default;
            _physicalSunColor = default;
            _exposureMultiplier = 1;
            return lighting;
        }

        var bodies = clock.Evaluate();
        var altitude = AtmosphereModel.ObserverAltitude(camera.Position.Y);
        var sunColor = AtmosphereModel.DirectTransmittance(altitude, bodies.Sun.Y, AtmosphereModel.SunRadius)
            * AtmosphereModel.SolarIrradiance;
        var lunarIrradiance = 0.045f * MathF.Pow(bodies.Phase, 1.5f);
        var moonColor = AtmosphereModel.DirectTransmittance(altitude, bodies.Moon.Y, 0.0045f)
            * AtmosphereModel.LunarTint * lunarIrradiance;
        var useMoon = moonColor.LengthSquared() > sunColor.LengthSquared();

        var aspect = (float)extent.Width / extent.Height;
        Matrix4x4.Invert(camera.ViewProjection(aspect, Vector3.Zero), out var inverse);
        var slope = MathF.Tan(camera.FieldOfView * 0.5f);
        var farKm = camera.Far * 0.001f * MathF.Sqrt(1 + slope * slope * (1 + aspect * aspect));
        _atmosphereParameters = new AtmosphereMaps.Parameters
        {
            InverseViewProjection = inverse,
            Sun = new Vector4(bodies.Sun, AtmosphereModel.SolarIrradiance),
            Moon = new Vector4(bodies.Moon, lunarIrradiance),
            View = new Vector4(altitude, farKm, 0, 0),
        };
        _physicalSunColor = sunColor;
        _exposureMultiplier = AtmosphereModel.Exposure(bodies.Sun.Y);

        // The cloud marcher reads the key light and an approximate ambient gradient.
        var daylight = AtmosphereModel.Smooth(-0.15f, 0.45f, bodies.Sun.Y);
        var twilight = AtmosphereModel.Smooth(-0.20f, 0.01f, bodies.Sun.Y) * (1 - daylight);
        var ambient = AtmosphereModel.NightAmbient + moonColor * 0.25f;
        return lighting with
        {
            SunDirection = -(useMoon ? bodies.Moon : bodies.Sun),
            SunColor = useMoon ? moonColor : sunColor,
            SkyZenith = ambient + daylight * new Vector3(0.10f, 0.22f, 0.52f)
                + twilight * new Vector3(0.034f, 0.055f, 0.10f),
            SkyHorizon = ambient + daylight * new Vector3(0.40f, 0.50f, 0.64f)
                + twilight * new Vector3(0.20f, 0.085f, 0.045f),
        };
    }

    private void SetAtmosphereUniforms(ref FrameUniforms uniforms)
    {
        uniforms.PhysicalSun = new Vector4(_atmosphereParameters.Sun.AsVector3(), _atmosphereParameters.View.Y);
        uniforms.PhysicalMoon = _atmosphereParameters.Moon;
        uniforms.PhysicalSunColor = new Vector4(_physicalSunColor, _atmosphereParameters.View.X);
    }

    private void RecordAtmosphere(CommandBuffer cmd)
    {
        var scope = _profiler.Begin(cmd, "Atmosphere LUTs");
        _atmosphere.Record(cmd, _atmosphereParameters);
        _profiler.End(cmd, scope);
    }
}
