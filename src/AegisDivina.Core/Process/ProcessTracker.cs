using System.Text;
using System.Text.Json;

namespace AegisDivina.Core.Process;

public sealed record TrackedProcess(int Pid, DateTime StartTimeUtc, string Role);

/// <summary>
/// Tracks child processes spawned by Aegis Divina with optional local JSON persistence so running
/// state survives closing and reopening the launcher while stale/reused PIDs are pruned via StartTimeUtc.
/// </summary>
public sealed class ProcessTracker
{
    private sealed record PersistedTrackedItem(string AppId, int Pid, DateTime StartTimeUtc, string Role);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private readonly object _gate = new();
    private readonly Dictionary<string, List<TrackedProcess>> _byApp = new(StringComparer.OrdinalIgnoreCase);
    private readonly string? _stateFilePath;

    public ProcessTracker(string? stateFilePath = null)
    {
        _stateFilePath = string.IsNullOrWhiteSpace(stateFilePath) ? null : Path.GetFullPath(stateFilePath);
        LoadFromDisk();
    }

    public void Record(string appId, int pid, DateTime startTimeUtc, string role = "primary")
    {
        if (string.IsNullOrWhiteSpace(appId) || pid <= 0)
            return;

        lock (_gate)
        {
            if (!_byApp.TryGetValue(appId, out var list))
            {
                list = new List<TrackedProcess>();
                _byApp[appId] = list;
            }

            list.RemoveAll(t => t.Pid == pid);
            list.Add(new TrackedProcess(pid, startTimeUtc, role));
            SaveToDiskUnsafe();
        }
    }

    public IReadOnlyList<TrackedProcess> GetAliveForApp(string appId, IProcessRuntime runtime)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        if (string.IsNullOrWhiteSpace(appId))
            return Array.Empty<TrackedProcess>();

        lock (_gate)
        {
            if (!_byApp.TryGetValue(appId, out var list) || list.Count == 0)
                return Array.Empty<TrackedProcess>();

            var before = list.Count;
            var alive = list.Where(t => runtime.IsAlive(t.Pid, t.StartTimeUtc)).ToList();
            if (alive.Count != before)
            {
                list.Clear();
                list.AddRange(alive);
                SaveToDiskUnsafe();
            }
            return alive;
        }
    }

    public void PruneDead(IProcessRuntime runtime)
    {
        ArgumentNullException.ThrowIfNull(runtime);

        lock (_gate)
        {
            var changed = false;
            foreach (var list in _byApp.Values)
            {
                if (list.RemoveAll(t => !runtime.IsAlive(t.Pid, t.StartTimeUtc)) > 0)
                    changed = true;
            }

            if (changed)
                SaveToDiskUnsafe();
        }
    }

    private void LoadFromDisk()
    {
        if (string.IsNullOrEmpty(_stateFilePath) || !File.Exists(_stateFilePath))
            return;

        try
        {
            var json = File.ReadAllText(_stateFilePath, Utf8NoBom);
            if (string.IsNullOrWhiteSpace(json))
                return;

            var items = JsonSerializer.Deserialize<List<PersistedTrackedItem>>(json, JsonOptions);
            if (items is null)
                return;

            foreach (var item in items)
            {
                if (string.IsNullOrWhiteSpace(item.AppId) || item.Pid <= 0)
                    continue;

                if (!_byApp.TryGetValue(item.AppId, out var list))
                {
                    list = new List<TrackedProcess>();
                    _byApp[item.AppId] = list;
                }
                list.RemoveAll(t => t.Pid == item.Pid);
                list.Add(new TrackedProcess(item.Pid, item.StartTimeUtc.ToUniversalTime(), item.Role));
            }
        }
        catch
        {
            // Ignore unreadable or corrupt transient runtime state files.
        }
    }

    private void SaveToDiskUnsafe()
    {
        if (string.IsNullOrEmpty(_stateFilePath))
            return;

        try
        {
            var dir = Path.GetDirectoryName(_stateFilePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            var flat = new List<PersistedTrackedItem>();
            foreach (var (appId, list) in _byApp)
            {
                foreach (var item in list)
                {
                    flat.Add(new PersistedTrackedItem(appId, item.Pid, item.StartTimeUtc, item.Role));
                }
            }

            var tmp = $"{_stateFilePath}.{Guid.NewGuid():N}.tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(flat, JsonOptions) + "\n", Utf8NoBom);
            File.Move(tmp, _stateFilePath, overwrite: true);
        }
        catch
        {
            // Runtime tracking persistence is best-effort.
        }
    }
}
