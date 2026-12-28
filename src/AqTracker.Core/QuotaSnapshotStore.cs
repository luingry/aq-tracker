using System.Text.Json;

namespace AqTracker.Core;

/// <summary>Small local cache of official app-server readings, independent of user settings and raw rollouts.</summary>
public sealed class QuotaSnapshotStore
{
    private readonly string _path;
    private readonly string _initialPath;
    private readonly bool _persistent;
    private readonly List<TimedQuotaUsage> _memory = [];
    private readonly List<TimedQuotaUsage> _initialMemory = [];
    public QuotaSnapshotStore(string? path = null, bool persistent = true) { _persistent = persistent; _path = path ?? Path.Combine(UserFolders.ApplicationData, "AqTracker", "quota-history.json"); _initialPath = Path.ChangeExtension(_path, "initial.json"); }

    private enum FileState { Missing, Read, Unreadable, Corrupt }

    public IReadOnlyList<TimedQuotaUsage> Read() => Read(out _);

    private IReadOnlyList<TimedQuotaUsage> Read(out FileState state) =>
        Load(_path, _memory, out state).OrderBy(x => x.At).ToArray();

    public IReadOnlyList<TimedQuotaUsage> Append(DateTimeOffset at, double usedPercent)
    {
        if (!Net48Compatibility.IsFinite(usedPercent)) return Read();
        var previous = Read(out var state);
        var values = previous.Append(new TimedQuotaUsage(at, Net48Compatibility.Clamp(usedPercent, 0, 100)))
            .Where(x => x.At >= at.AddDays(-62)).GroupBy(x => x.At.LocalDateTime.Date)
            .Select(group => group.OrderBy(x => x.At).Last()).OrderBy(x => x.At).ToArray();
        if (previous.SequenceEqual(values)) return values;
        Write(_path, _memory, values, state);
        return values;
    }

    public IReadOnlyList<TimedQuotaUsage> ReadInitial() => ReadInitial(out _);

    /// <summary>Records only the first observed valid weekly snapshot on the actual local day.</summary>
    public IReadOnlyList<TimedQuotaUsage> CaptureInitial(DateTimeOffset at, double usedPercent, DateTimeOffset now)
    {
        var current = ReadInitial(out var state);
        if (!Net48Compatibility.IsFinite(usedPercent) || at > now || at.LocalDateTime.Date != now.LocalDateTime.Date || current.Any(x => x.At.LocalDateTime.Date == now.LocalDateTime.Date)) return current;
        var values = current.Append(new TimedQuotaUsage(at, Net48Compatibility.Clamp(usedPercent, 0, 100))).Where(x => x.At >= now.AddDays(-62)).OrderBy(x => x.At).ToArray();
        Write(_initialPath, _initialMemory, values, state); return values;
    }

    private IReadOnlyList<TimedQuotaUsage> ReadInitial(out FileState state) =>
        Load(_initialPath, _initialMemory, out state).GroupBy(x => x.At.LocalDateTime.Date).Select(group => group.OrderBy(x => x.At).First()).OrderBy(x => x.At).ToArray();

    private IReadOnlyList<TimedQuotaUsage> Load(string path, List<TimedQuotaUsage> memory, out FileState state)
    {
        state = FileState.Read;
        if (!_persistent) return memory.ToArray();
        try { return JsonSerializer.Deserialize<List<TimedQuotaUsage>>(File.ReadAllText(path))?.Where(x => x is not null).Where(IsValid).ToArray() ?? []; }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { state = FileState.Missing; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { state = FileState.Unreadable; }
        catch (JsonException) { state = FileState.Corrupt; }
        return [];
    }

    /// <summary>Replaces the history only when it was read: an unreadable file is left for a later reading, a corrupt one is kept aside first.</summary>
    private void Write(string path, List<TimedQuotaUsage> memory, IReadOnlyList<TimedQuotaUsage> values, FileState state)
    {
        if (!_persistent) { memory.Clear(); memory.AddRange(values); return; }
        if (state == FileState.Unreadable) return;
        try
        {
            if (state == FileState.Corrupt)
            {
                File.Copy(path, path + ".corrupt", overwrite: true);
                SanitizedLogger.Write("Quota history was corrupt and restarted; copy kept as " + Path.GetFileName(path) + ".corrupt");
            }
            AtomicFile.Write(path, JsonSerializer.SerializeToUtf8Bytes(values));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private static bool IsValid(TimedQuotaUsage value) => value.At != default && Net48Compatibility.IsFinite(value.UsedPercent);
}
