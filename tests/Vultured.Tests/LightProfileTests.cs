using System.Numerics;

namespace Vultured.Tests;

public class LightProfileTests
{
    internal static string File(string angles, string type = "1", string header = "IESNA:LM-63-2002", string tilt = "TILT=NONE",
        string scale = "1", string factors = "1 1 40") =>
        $"{header}\n[MANUFAC] Test\n[LUMINAIRE] A lamp\n[MORE] with two lines\n{tilt}\n1 1000 {scale} {angles.Split('|')[0].Trim()} {type} 2 0 0 0\n{factors}\n{angles.Split('|')[1].Trim()}\n";

    [Fact]
    public void A_file_gives_its_candela_keywords_and_measures()
    {
        var profile = LightProfile.Parse(File("3 1 | 0 45 90\n 0\n 100 50\n 0", scale: "2"));
        Assert.Equal(PhotometricType.C, profile.Type);
        Assert.Equal((200f, 40f), (profile.MaxCandela, profile.Watts));
        Assert.Equal("Test", profile.Keywords["MANUFAC"]);
        Assert.Equal("A lamp\nwith two lines", profile.Luminaire);
        Assert.Equal(150, profile.Candela(22.5f, 77), 3);
        Assert.Equal(0, profile.Candela(120, 0));
        Assert.Equal(90, profile.BeamAngle);
    }

    [Fact]
    public void The_light_of_an_even_profile_adds_up_to_its_lumens()
    {
        var bulb = LightProfile.Create([0, 180], [0], [10, 10]);
        Assert.InRange(bulb.Lumens, 10 * 4 * MathF.PI - 0.5f, 10 * 4 * MathF.PI + 0.5f);
    }

    [Theory]
    [InlineData("0 90", "10 20", 0, 10)]          // Quarter: every quadrant mirrors the first.
    [InlineData("0 90", "10 20", 180, 10)]
    [InlineData("0 90", "10 20", 270, 20)]
    [InlineData("0 90", "10 20", 135, 15)]
    [InlineData("0 90 180", "10 20 30", 270, 20)] // Half: mirrored across the plane through 0 and 180.
    [InlineData("0 90 180", "10 20 30", 225, 25)]
    [InlineData("90 180 270", "10 20 30", 0, 20)] // Half: mirrored across the plane through 90 and 270.
    [InlineData("90 180 270", "10 20 30", 45, 15)]
    [InlineData("90 180 270", "10 20 30", 315, 25)]
    [InlineData("0 90 180 270 360", "10 20 30 40 10", 315, 25)]
    [InlineData("0 90 180 270", "10 20 30 40", 315, 25)] // 360 left out.
    public void Horizontal_symmetry_fills_the_directions_the_file_leaves_out(string angles, string candela, float horizontal, float expected)
    {
        var values = candela.Split(' ');
        var rows = string.Join('\n', values.Select(value => $"{value} {value}"));
        var profile = LightProfile.Parse(File($"2 {values.Length} | 0 180\n{angles}\n{rows}"));
        Assert.Equal(expected, profile.Candela(60, horizontal), 3);
        Assert.Equal(expected, profile.Candela(60, horizontal - 360), 3);
    }

    [Fact]
    public void Directions_follow_the_node_the_light_is_on()
    {
        // 0 degrees around is local +X and 90 is local +Y.
        var profile = LightProfile.Create([0, 90], [0, 90, 180, 270], [1, 10, 1, 20, 1, 30, 1, 40]);
        Assert.Equal(1, profile.Candela(-Vector3.UnitZ), 3);
        Assert.Equal(10, profile.Candela(Vector3.UnitX), 3);
        Assert.Equal(20, profile.Candela(Vector3.UnitY), 3);
        Assert.Equal(30, profile.Candela(-Vector3.UnitX), 3);
        Assert.Equal(40, profile.Candela(-Vector3.UnitY), 3);
        Assert.Equal(0, profile.Candela(Vector3.UnitZ));
    }

    [Fact]
    public void Types_A_and_B_turn_their_planes_around_the_other_axes()
    {
        var a = LightProfile.Parse(File("3 3 | -90 0 90\n -90 0 90\n 0 0 0\n 0 100 0\n 0 0 0", type: "3"));
        Assert.Equal(PhotometricType.A, a.Type);
        Assert.Equal(100, a.Candela(-Vector3.UnitZ), 2);
        Assert.Equal(50, a.Candela(Vector3.Normalize(new(1, 0, -1))), 2);
        Assert.Equal(50, a.Candela(Vector3.Normalize(new(0, 1, -1))), 2);
        Assert.Equal(0, a.Candela(Vector3.UnitX), 2);

        // Zero to 90 alone describes both sides; the spread is wide sideways and narrow upwards.
        var b = LightProfile.Parse(File("2 2 | 0 30\n 0 90\n 100 0\n 100 0", type: "2"));
        Assert.Equal(PhotometricType.B, b.Type);
        Assert.Equal(100, b.Candela(Vector3.Normalize(new(-1, 0, -1))), 2);
        Assert.Equal(0, b.Candela(Vector3.Normalize(new(0, 1, -1))), 2);
    }

    [Fact]
    public void Old_and_new_headers_scale_by_the_factors_their_form_defines()
    {
        const string angles = "2 1 | 0 90\n 0\n 100 0";
        Assert.Equal(40, LightProfile.Parse(File(angles, header: "IESNA91", factors: "0.5 0.8 10")).MaxCandela, 3);
        Assert.Equal(50, LightProfile.Parse(File(angles, header: "IES:LM-63-2019", factors: "0.5 0.8 10")).MaxCandela, 3);
        // The 1986 form starts without a header line.
        Assert.Equal(40, LightProfile.Parse(File(angles, header: "A lamp from 1986", factors: "0.5 0.8 10")).MaxCandela, 3);
        // A tilt table inside the file does not shift what follows; numbers break anywhere and lines end as they like.
        var tilted = File("2 1 | 0\n90 0 100\n 0", tilt: "TILT=INCLUDE\n1\n3\n0 45 90\n1 0.9 0.8").Replace("\n", "\r\n");
        Assert.Equal(100, LightProfile.Parse(tilted).MaxCandela);
    }

    [Theory]
    [InlineData("hello", "TILT")]
    [InlineData("IESNA:LM-63-2002\nTILT=NONE\n1 1000 1 2 1 1 2 0 0 0\n1 1 40\n0 90\n0\n100", "candela values")]
    [InlineData("IESNA:LM-63-2002\nTILT=NONE\n1 1000 1 2 1 1 2 0 0 0\n1 1 40\n0 90\n0\n100 bright", "bright")]
    [InlineData("IESNA:LM-63-2002\nTILT=NONE\n1 1000 1 99999999 1 1 2 0 0 0\n1 1 40\n0", "vertical angles")]
    [InlineData("IESNA:LM-63-2002\nTILT=NONE\n1 1000 1 2 1 7 2 0 0 0\n1 1 40\n0 90\n0\n1 1", "photometric type")]
    [InlineData("IESNA:LM-63-2002\nTILT=NONE\n1 1000 1 2 1 1 2 0 0 0\n1 1 40\n90 0\n0\n1 1", "increase")]
    [InlineData("IESNA:LM-63-2002\nTILT=NONE\n1 1000 1 2 2 1 2 0 0 0\n1 1 40\n0 90\n0 45\n1 1 1 1", "Horizontal")]
    public void A_broken_file_says_what_is_wrong(string text, string reason) =>
        Assert.Contains(reason, Assert.Throws<InvalidDataException>(() => LightProfile.Parse(text)).Message);

    [Fact]
    public void The_shader_table_follows_the_candela_of_every_built_in_profile()
    {
        foreach (var key in LightProfile.BuiltInKeys)
        {
            var profile = LightProfile.BuiltIn(key);
            Assert.Equal(key, profile.Key);
            Assert.Same(profile, LightProfile.BuiltIn(key));
            var random = new Random(4);
            for (var i = 0; i < 500; i++)
            {
                var local = Vector3.Normalize(new(random.NextSingle() - 0.5f, random.NextSingle() - 0.5f, random.NextSingle() - 0.5f));
                Assert.Equal(profile.Candela(local) / profile.MaxCandela, profile.Relative(local, -Vector3.UnitZ, Vector3.UnitX), 0.02f);
            }
        }
        Assert.True(LightProfile.BuiltIn("builtin:NarrowSpot").BeamAngle < 15);
        var washer = LightProfile.BuiltIn("builtin:WallWasher");
        Assert.True(washer.Candela(50, 0) > 5 * washer.Candela(50, 180));
        var shade = LightProfile.BuiltIn("builtin:ShadedBulb");
        Assert.True(shade.Candela(0, 0) > 5 * shade.Candela(90, 0) && shade.Candela(180, 0) > 5 * shade.Candela(90, 0));
        Assert.Throws<FileNotFoundException>(() => LightProfile.BuiltIn("builtin:Sun"));
    }
}
