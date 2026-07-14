using System.Net;
using System.Text.Json;

namespace ModbusTool.Infrastructure.Configuration;

public sealed class AppSettingsStore
{
    private readonly string _path;
    private readonly JsonSerializerOptions _jsonOptions = new() { WriteIndented = true };

    public AppSettingsStore(string path)
    {
        _path = path;
    }

    public bool TryLoad(out AppSettings settings, out string? error)
    {
        settings = new AppSettings();
        error = null;
        if (!File.Exists(_path))
        {
            return false;
        }

        try
        {
            var loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_path), _jsonOptions);
            if (loaded is null || !IsValid(loaded))
            {
                error = "配置文件内容无效";
                return false;
            }

            settings = loaded;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            error = ex.Message;
            return false;
        }
    }

    public async Task SaveAsync(AppSettings settings, CancellationToken cancellationToken)
    {
        if (!IsValid(settings))
        {
            throw new ArgumentException("配置无效，无法保存", nameof(settings));
        }

        var directory = Path.GetDirectoryName(_path);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temporaryPath = _path + ".tmp";
        var json = JsonSerializer.Serialize(settings, _jsonOptions);
        await File.WriteAllTextAsync(temporaryPath, json, cancellationToken);
        File.Move(temporaryPath, _path, true);
    }

    private static bool IsValid(AppSettings settings)
    {
        return IPAddress.TryParse(settings.StartIpAddress, out _) &&
               settings.StartIpAddress.Count(character => character == '.') == 3 &&
               settings.DeviceCount is >= 1 and <= 254 &&
               settings.Port is >= 1 and <= 65535 &&
               settings.AutomationPeriod >= TimeSpan.Zero;
    }
}
