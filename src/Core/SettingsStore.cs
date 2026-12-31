using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Windows.Threading;

namespace ShourZnotch.Core;

/// data\settings.json: one JSON object per section. In-memory mode (snapshot, bench, demo) never touches the disk.
sealed class SettingsStore : ISettingsStore
{
    static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    string? _file;
    readonly Dictionary<string, object> _live = new();
    readonly DispatcherTimer _timer;
    JsonObject _root = new();
    bool _dirty;

    public SettingsStore(string dataDirectory, bool inMemory)
    {
        DataDirectory = dataDirectory;
        _file = inMemory ? null : Path.Combine(dataDirectory, "settings.json");
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _timer.Tick += (_, _) => Flush();
        Load();
    }

    public string DataDirectory { get; }
    public event Action<string>? Changed;

    void Load()
    {
        if (_file == null || !File.Exists(_file)) return;
        try { _root = JsonNode.Parse(File.ReadAllText(_file)) as JsonObject ?? throw new JsonException("Not an object"); }
        catch (JsonException ex)
        {
            Log.Write($"settings.json is damaged, using defaults: {ex.Message}");
            Log.Try("rename damaged settings", () => File.Move(_file, _file + ".bad", true));
            _root = new JsonObject();
        }
        catch (Exception ex)
        {
            Log.Write($"settings.json could not be read, so changes will not be saved: {ex.Message}");
            _file = null;       // writing now would replace the user's settings with defaults
        }
    }

    public T Get<T>(string section) where T : class, new()
    {
        if (_live.TryGetValue(section, out var cached) && cached is T hit) return hit;
        T? value = null;
        try { value = _root[section]?.Deserialize<T>(Options); }
        catch (Exception ex) { Log.Write($"Settings section {section} ignored: {ex.Message}"); }
        value ??= new T();
        _live[section] = value;
        return value;
    }

    public void Save(string section)
    {
        _dirty = true;
        _timer.Stop(); _timer.Start();
        Changed?.Invoke(section);
    }

    public void Flush()
    {
        _timer.Stop();
        if (!_dirty || _file == null) return;
        _dirty = false;
        try
        {
            foreach (var (name, value) in _live) _root[name] = JsonSerializer.SerializeToNode(value, value.GetType(), Options);
            Directory.CreateDirectory(DataDirectory);
            var temp = _file + ".tmp";
            File.WriteAllText(temp, _root.ToJsonString(Options));
            File.Move(temp, _file, true);
        }
        catch (Exception ex) { Log.Write($"Settings not saved: {ex.Message}"); _dirty = true; }
    }
}
