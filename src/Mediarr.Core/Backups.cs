using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Mediarr.Core;

/// <summary>2.3.0: scheduled backups of your choices (library.json) and settings (settings.json) as small zips in a folder
/// you pick. Runs while Blockbustarr runs; a backup missed while the PC was off runs at the next check.</summary>
public sealed class BackupService
{
    public const string Prefix = "Blockbustarr-backup-";
    static readonly Regex NameRx = new(@"^Blockbustarr-backup-\d{4}-\d{2}-\d{2}-\d{4}(-\d+)?\.zip$", RegexOptions.IgnoreCase);
    readonly SettingsStore _settings; readonly LibraryStore _store; readonly Log _log;
    readonly SemaphoreSlim _one = new(1, 1);
    public bool Running => _one.CurrentCount == 0;

    public BackupService(SettingsStore settings, LibraryStore store, Log log) { _settings = settings; _store = store; _log = log; }

    public static bool ValidTime(string? t) => t != null && Regex.IsMatch(t, "^([01][0-9]|2[0-3]):[0-5][0-9]$");

    /// <summary>The latest scheduled moment at or before now (local time).</summary>
    public static DateTime LastSlot(MediarrSettings s, DateTime nowLocal)
    {
        var parts = (ValidTime(s.BackupTime) ? s.BackupTime : "03:00").Split(':');
        var at = new TimeSpan(int.Parse(parts[0]), int.Parse(parts[1]), 0);
        var slot = nowLocal.Date + at;
        if (s.BackupFreq == "weekly")
        {
            var back = ((int)nowLocal.DayOfWeek - Math.Clamp(s.BackupDay, 0, 6) + 7) % 7;
            slot = nowLocal.Date.AddDays(-back) + at;
            if (slot > nowLocal) slot = slot.AddDays(-7);
        }
        else if (slot > nowLocal) slot = slot.AddDays(-1);
        return slot;
    }

    public static DateTime NextSlot(MediarrSettings s, DateTime nowLocal) => LastSlot(s, nowLocal).AddDays(s.BackupFreq == "weekly" ? 7 : 1);

    public bool Due(DateTime nowLocal)
    {
        var s = _settings.Current;
        if (!s.BackupOn || string.IsNullOrWhiteSpace(s.BackupFolder)) return false;
        var slot = LastSlot(s, nowLocal);
        var last = s.BackupLastUtc?.ToLocalTime();
        // a failed attempt still counts as tried for this slot (it tries again at the next one, or on "Back up now")
        return last == null || last < slot;
    }

    public async Task CheckAsync(DateTime nowLocal)
    {
        if (Due(nowLocal)) await RunAsync("scheduled");
    }

    /// <summary>Make a backup now. Returns the file name, or throws with a readable message.</summary>
    public async Task<string> RunAsync(string why)
    {
        await _one.WaitAsync();
        try
        {
            var s = _settings.Current;
            var folder = s.BackupFolder;
            try
            {
                if (string.IsNullOrWhiteSpace(folder)) throw new InvalidOperationException("Pick a backup folder first.");
                Directory.CreateDirectory(folder);
                var stamp = DateTime.Now.ToString("yyyy-MM-dd-HHmm");
                var name = $"{Prefix}{stamp}.zip";
                for (int n = 2; File.Exists(Path.Combine(folder, name)); n++) name = $"{Prefix}{stamp}-{n}.zip";
                var path = Path.Combine(folder, name);
                var tmp = path + ".tmp";
                using (var fs = File.Create(tmp))
                using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
                {
                    void Add(string entry, byte[] bytes) { var e = zip.CreateEntry(entry, CompressionLevel.Optimal); using var w = e.Open(); w.Write(bytes); }
                    Add("library.json", JsonSerializer.SerializeToUtf8Bytes(_store.Data));
                    Add("settings.json", JsonSerializer.SerializeToUtf8Bytes(_settings.Current));
                    Add("backup-info.json", JsonSerializer.SerializeToUtf8Bytes(new { app = "Blockbustarr", version = MediarrServer.Version, created = DateTime.UtcNow, why }));
                }
                File.Move(tmp, path, true);
                Prune(folder, Math.Clamp(s.BackupKeep, 1, 365));
                _settings.Update(x => { x.BackupLastUtc = DateTime.UtcNow; x.BackupLastError = null; x.BackupLastFile = name; });
                _log.Write($"Backup saved: {path} ({why})");
                return name;
            }
            catch (Exception e)
            {
                var msg = e is InvalidOperationException ? e.Message : $"Couldn't save the backup in {folder}: {e.Message}";
                _settings.Update(x => { x.BackupLastUtc = DateTime.UtcNow; x.BackupLastError = msg; });
                _log.Write("Backup failed: " + msg);
                throw new InvalidOperationException(msg);
            }
        }
        finally { _one.Release(); }
    }

    static void Prune(string folder, int keep)
    {
        foreach (var f in List(folder).Skip(keep)) { try { File.Delete(Path.Combine(folder, f.Name)); } catch { } }
    }

    public sealed record BackupFile(string Name, long Size, DateTime ModifiedUtc);

    /// <summary>Blockbustarr backups in the folder, newest first.</summary>
    public static List<BackupFile> List(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return new();
        return new DirectoryInfo(folder).GetFiles(Prefix + "*.zip").Where(f => NameRx.IsMatch(f.Name))
            .Select(f => new BackupFile(f.Name, f.Length, f.LastWriteTimeUtc))
            .OrderByDescending(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Restore one backup from the backup folder: your choices and settings. The caller starts a refresh after.</summary>
    public async Task RestoreAsync(string name)
    {
        if (!NameRx.IsMatch(name)) throw new InvalidOperationException("That isn't a Blockbustarr backup.");
        var folder = _settings.Current.BackupFolder;
        var path = Path.Combine(folder, name);
        if (!File.Exists(path)) throw new InvalidOperationException("That backup isn't in the backup folder any more.");
        await _one.WaitAsync();
        try
        {
            LibraryData? lib; MediarrSettings? set;
            using (var zip = ZipFile.OpenRead(path))
            {
                T? Read<T>(string entry) { var e = zip.GetEntry(entry); if (e == null) return default; using var r = e.Open(); return JsonSerializer.Deserialize<T>(r); }
                lib = Read<LibraryData>("library.json"); set = Read<MediarrSettings>("settings.json");
            }
            if (lib == null) throw new InvalidOperationException("That backup has no library in it.");
            _store.Restore(lib);
            if (set != null) _settings.RestoreFrom(set);
            _log.Write($"Restored backup {name}");
        }
        catch (Exception e) when (e is not InvalidOperationException) { throw new InvalidOperationException("Couldn't read that backup: " + e.Message); }
        finally { _one.Release(); }
    }
}
