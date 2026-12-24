namespace Vultured;

public sealed partial class SettingsMenu : ISettingsHost
{
    void ISettingsHost.Refresh() => Refresh();
    void ISettingsHost.Rebuild() => Rebuild();
    void ISettingsHost.FollowGame() => FollowGame();
    void ISettingsHost.Set<T>(string key, T value) => Set(key, value);
    void ISettingsHost.Forget(string key) => Forget(key);
    string ISettingsHost.Translate(string key, string own) => Translate(key, own);
}
