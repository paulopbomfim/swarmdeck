using System.Text.Json;

namespace SwarmDeck.Desktop.Services;

public sealed class ClientSettings
{
    public string ServerUrl { get; set; } = "http://127.0.0.1:47821";
    public string? ApiKey { get; set; }
    public bool IsDarkTheme { get; set; } = true;
}

public static class ClientSettingsStore
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    public static string SettingsPath
    {
        get
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(appData, "SwarmDeck", "client-settings.json");
        }
    }

    public static ClientSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var json = File.ReadAllText(SettingsPath);
                var loaded = JsonSerializer.Deserialize<ClientSettings>(json, JsonOpts);
                if (loaded is not null && !string.IsNullOrWhiteSpace(loaded.ServerUrl))
                {
                    loaded.ServerUrl = NormalizeUrl(loaded.ServerUrl);
                    return loaded;
                }
            }
        }
        catch
        {
            // Fall back to defaults / environment variables
        }

        return new ClientSettings
        {
            ServerUrl = NormalizeUrl(Environment.GetEnvironmentVariable("SWARMDECK_SERVER_URL") ?? "http://127.0.0.1:47821"),
            ApiKey = Environment.GetEnvironmentVariable("SWARMDECK_API_KEY"),
            IsDarkTheme = true
        };
    }

    public static void Save(ClientSettings settings)
    {
        try
        {
            settings.ServerUrl = NormalizeUrl(settings.ServerUrl);
            var dir = Path.GetDirectoryName(SettingsPath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var json = JsonSerializer.Serialize(settings, JsonOpts);
            File.WriteAllText(SettingsPath, json);
        }
        catch
        {
            // Ignore IO errors when saving client preferences
        }
    }

    public static string NormalizeUrl(string? raw)
    {
        var trimmed = (raw ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return "http://127.0.0.1:47821";
        }

        if (!trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = "http://" + trimmed;
        }

        return trimmed.TrimEnd('/');
    }
}
