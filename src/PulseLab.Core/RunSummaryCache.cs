namespace PulseLab.Core;

/// <summary>Session cache. Retains only summary fields, never raw events or sorted interval arrays.</summary>
public sealed class RunSummaryCache
{
    private sealed record Entry(long Length, long Modified, RunSummary? Run);
    private readonly Dictionary<string, Entry> _entries = new(OperatingSystem.IsWindows() ?
        StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private readonly Lock _gate = new();

    public IReadOnlyList<RunSummary> Load(string directory, CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(directory)) return [];
        var folder = new DirectoryInfo(directory);
        if (!folder.Exists) return [];
        lock (_gate)
        {
            var files = new HashSet<string>(_entries.Comparer);
            var runs = new List<RunSummary>();
            foreach (var file in folder.EnumerateFiles("*.plab"))
            {
                token.ThrowIfCancellationRequested();
                string path = file.FullName;
                files.Add(path);
                try
                {
                    long length = file.Length, modified = file.LastWriteTimeUtc.Ticks;
                    if (!_entries.TryGetValue(path, out var entry) || entry.Length != length || entry.Modified != modified)
                    {
                        RunSummary? run = null;
                        try
                        {
                            var data = TraceFile.ReadFromFile(path, token);
                            token.ThrowIfCancellationRequested();
                            var full = RunStore.Summarize(path, data);
                            run = full with { Metrics = full.Metrics with { IntervalsMs = [], LateReports = [], ReportsPerDevice = [] } };
                        }
                        catch (InvalidDataException) { /* retry malformed traces only if changed */ }
                        _entries[path] = entry = new Entry(length, modified, run);
                    }
                    if (entry.Run != null) runs.Add(entry.Run);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _entries.Remove(path);
                }
            }
            foreach (string path in _entries.Keys.Where(path => !files.Contains(path) &&
                _entries.Comparer.Equals(Path.GetDirectoryName(path), Path.TrimEndingDirectorySeparator(folder.FullName))).ToArray())
                _entries.Remove(path);
            return runs.OrderByDescending(r => r.RecordedUtc).ThenByDescending(r => r.Path, StringComparer.OrdinalIgnoreCase).ToList();
        }
    }
}
