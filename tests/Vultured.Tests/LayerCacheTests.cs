namespace Vultured.Tests;

public class LayerCacheTests
{
    private sealed class Key;

    [Fact]
    public void A_key_keeps_its_layer_and_is_uploaded_once()
    {
        var cache = new LayerCache<Key>(2);
        var key = new Key();
        cache.BeginFrame();

        var first = cache.Acquire(key, out var assigned);
        Assert.True(assigned);
        cache.BeginFrame();
        Assert.Equal(first, cache.Acquire(key, out assigned));
        Assert.False(assigned);
    }

    [Fact]
    public void When_full_the_layer_unused_for_longest_goes_to_the_new_key()
    {
        var cache = new LayerCache<Key>(2);
        Key a = new(), b = new(), c = new();
        cache.BeginFrame();
        var layerA = cache.Acquire(a, out _);
        cache.Acquire(b, out _);
        cache.BeginFrame();
        cache.Acquire(b, out _); // a is now the stalest.
        cache.BeginFrame();

        Assert.Equal(layerA, cache.Acquire(c, out var assigned));
        Assert.True(assigned);
        // a lost its layer, so asking again assigns it anew (taking b's, the stalest now).
        cache.BeginFrame();
        cache.Acquire(a, out assigned);
        Assert.True(assigned);
    }

    [Fact]
    public void Layers_used_this_frame_are_never_taken()
    {
        var cache = new LayerCache<Key>(2);
        cache.BeginFrame();
        cache.Acquire(new Key(), out _);
        cache.Acquire(new Key(), out _);

        Assert.Equal(-1, cache.Acquire(new Key(), out var assigned));
        Assert.False(assigned);
    }

    [Fact]
    public void Repeated_scene_changes_never_run_out_of_layers()
    {
        var cache = new LayerCache<Key>(3);
        for (var scene = 0; scene < 50; scene++)
        {
            // Each "scene" brings two new textures and uses them for a few frames.
            Key x = new(), y = new();
            for (var frame = 0; frame < 3; frame++)
            {
                cache.BeginFrame();
                Assert.InRange(cache.Acquire(x, out _), 0, 2);
                Assert.InRange(cache.Acquire(y, out _), 0, 2);
            }
        }
    }
}
