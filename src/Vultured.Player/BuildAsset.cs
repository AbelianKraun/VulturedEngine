namespace Vultured.Player;

internal enum BuildAssetKind { Raw, Native, Color, Linear, Normal, Pixels, Heightmap }

internal readonly record struct BuildAsset(string Key, BuildAssetKind Kind)
{
    public string Entry => Kind == BuildAssetKind.Raw ? "assets/" + Key : PackageEntries.NativeEntry(Key, Kind);
}
