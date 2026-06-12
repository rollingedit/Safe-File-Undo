namespace SafeOps.Storage;

public interface ISettingsRepository
{
    void Set(string key, string valueJson);

    string? Get(string key);
}
