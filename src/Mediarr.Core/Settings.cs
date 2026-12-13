using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Mediarr.Core;

/// <summary>Saved to %APPDATA%\Mediarr\settings.json. Secrets are encrypted with Windows DPAPI (current user).</summary>
public sealed class PathMap
{
    public string Plex { get; set; } = "";
    public string Local { get; set; } = "";

    /// <summary>Apply the longest matching prefix (case-insensitive, either slash). No match: the path as Plex has it.</summary>
    public static string Apply(IEnumerable<PathMap> maps, string path)
    {
        static string N(string x) => x.Replace('/', '\\');
        var p = N(path);
        foreach (var m in maps.Where(m => m.Plex.Length > 0).OrderByDescending(m => m.Plex.Length))
        {
            var from = N(m.Plex);
            if (!p.StartsWith(from, StringComparison.OrdinalIgnoreCase)) continue;
            var rest = p[from.Length..];
            var to = N(m.Local);
            if (to.Length > 0 && rest.Length > 0 && !to.EndsWith('\\') && !rest.StartsWith('\\')) to += "\\";
            return to + rest;
        }
        return path;
    }
}

public sealed class MediarrSettings
{
    public string PlexUrl { get; set; } = "http://192.168.1.201:32400";
    public List<PathMap> PathMaps { get; set; } = new();
    public List<string> ExcludedLibraries { get; set; } = new();   // Plex library ids left out of Mediarr (unticked in Settings)   // Plex path prefix → same folder on this PC (e.g. W:\ → S:\)
    public string PlexTokenProtected { get; set; } = "";
    public string TmdbKeyProtected { get; set; } = "";
    public string TvdbKeyProtected { get; set; } = "";
    public string TvdbPinProtected { get; set; } = "";
    public int Port { get; set; } = 47823;
    public bool LanEnabled { get; set; } = true;
    public string? PasswordHash { get; set; }
    public int RefreshHours { get; set; } = 6;
    public int RememberDays { get; set; } = 30;            // "Keep me signed in" lasts this long after last use
    public string EpisodeSource { get; set; } = "Auto";      // Auto (TVDB if a key is set, then TVMaze, then TMDB) | TVMaze (then TMDB) | TMDB
    public int MovieMissingAfterDays { get; set; } = 90;     // a released movie counts as missing this long after its release date
    public bool KeepInTray { get; set; } = true;
    public bool StartWithWindows { get; set; }
    public string? CertThumbprint { get; set; }
    public bool ImportedFromNfoForge { get; set; }
    public string DesktopTheme { get; set; } = "System";
    public double WindowWidth { get; set; } = 1400;
    public double WindowHeight { get; set; } = 900;
    // 2.3.0: backups
    public bool BackupOn { get; set; }
    public string BackupFreq { get; set; } = "daily";      // daily | weekly
    public int BackupDay { get; set; }                     // weekly: 0 = Sunday … 6 = Saturday
    public string BackupTime { get; set; } = "03:00";      // HH:mm, local time
    public string BackupFolder { get; set; } = "";
    public int BackupKeep { get; set; } = 14;
    public DateTime? BackupLastUtc { get; set; }
    public string? BackupLastError { get; set; }
    public string? BackupLastFile { get; set; }
}

public interface ISecretProtector
{
    string Protect(string plain);
    string Unprotect(string stored);
}

/// <summary>DPAPI on Windows. Elsewhere (tests on Linux only) it stores base64.</summary>
public sealed class DpapiProtector : ISecretProtector
{
    public string Protect(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var b = Encoding.UTF8.GetBytes(s);
        return Convert.ToBase64String(OperatingSystem.IsWindows() ? ProtectedData.Protect(b, null, DataProtectionScope.CurrentUser) : b);
    }
    public string Unprotect(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        try
        {
            var b = Convert.FromBase64String(s);
            return Encoding.UTF8.GetString(OperatingSystem.IsWindows() ? ProtectedData.Unprotect(b, null, DataProtectionScope.CurrentUser) : b);
        }
        catch { return ""; }
    }
}

public sealed class SettingsStore
{
    readonly string _file;
    readonly ISecretProtector _p;
    readonly object _lock = new();
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    public MediarrSettings Current { get; private set; }

    public SettingsStore(string folder, ISecretProtector protector)
    {
        Directory.CreateDirectory(folder);
        _file = Path.Combine(folder, "settings.json");
        _p = protector;
        Current = Load();
    }

    MediarrSettings Load()
    {
        try { if (File.Exists(_file)) return JsonSerializer.Deserialize<MediarrSettings>(File.ReadAllText(_file)) ?? new(); }
        catch { }
        return new MediarrSettings();
    }

    public void Update(Action<MediarrSettings> change)
    {
        lock (_lock)
        {
            var copy = JsonSerializer.Deserialize<MediarrSettings>(JsonSerializer.Serialize(Current))!;
            change(copy);
            var tmp = _file + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(copy, Json));
            File.Move(tmp, _file, true);
            Current = copy;
        }
    }

    /// <summary>Restore settings from a backup. Keeps this PC's backup schedule, certificate and window size, and keeps the
    /// current key/token when the backup's copy can't be read (it was encrypted for another Windows account).</summary>
    public void RestoreFrom(MediarrSettings b)
    {
        Update(cur =>
        {
            string Keep(string backup, string current) => !string.IsNullOrEmpty(backup) && _p.Unprotect(backup).Length > 0 ? backup : current;
            var plex = Keep(b.PlexTokenProtected, cur.PlexTokenProtected); var tmdb = Keep(b.TmdbKeyProtected, cur.TmdbKeyProtected);
            var tvdb = Keep(b.TvdbKeyProtected, cur.TvdbKeyProtected); var pin = Keep(b.TvdbPinProtected, cur.TvdbPinProtected);
            cur.PlexUrl = b.PlexUrl; cur.PathMaps = b.PathMaps; cur.ExcludedLibraries = b.ExcludedLibraries;
            cur.PlexTokenProtected = plex; cur.TmdbKeyProtected = tmdb; cur.TvdbKeyProtected = tvdb; cur.TvdbPinProtected = pin;
            cur.LanEnabled = b.LanEnabled; cur.PasswordHash = b.PasswordHash ?? cur.PasswordHash; cur.RefreshHours = b.RefreshHours;
            cur.RememberDays = b.RememberDays; cur.EpisodeSource = b.EpisodeSource; cur.MovieMissingAfterDays = b.MovieMissingAfterDays;
            cur.KeepInTray = b.KeepInTray; cur.DesktopTheme = b.DesktopTheme;
        });
    }

    public string PlexToken => _p.Unprotect(Current.PlexTokenProtected);
    public string TmdbKey => _p.Unprotect(Current.TmdbKeyProtected);
    public void SetPlexToken(MediarrSettings s, string v) => s.PlexTokenProtected = _p.Protect(v.Trim());
    public void SetTmdbKey(MediarrSettings s, string v) => s.TmdbKeyProtected = _p.Protect(v.Trim());
    public string TvdbKey => _p.Unprotect(Current.TvdbKeyProtected);
    public string TvdbPin => _p.Unprotect(Current.TvdbPinProtected);
    public void SetTvdbKey(MediarrSettings s, string v) => s.TvdbKeyProtected = _p.Protect(v.Trim());
    public void SetTvdbPin(MediarrSettings s, string v) => s.TvdbPinProtected = _p.Protect(v.Trim());

    /// <summary>First run: copy the Plex address, Plex token and TMDB key from NFOForge23x (same Windows user, same DPAPI scope).</summary>
    public bool TryImportFromNfoForge(string nfoForgeSettingsFile)
    {
        if (Current.ImportedFromNfoForge || !File.Exists(nfoForgeSettingsFile)) return false;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(nfoForgeSettingsFile));
            var r = doc.RootElement;
            string Get(string n) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            var url = Get("ServerUrl"); var tok = _p.Unprotect(Get("PlexTokenProtected")); var key = _p.Unprotect(Get("TmdbKeyProtected"));
            Update(s =>
            {
                s.ImportedFromNfoForge = true;
                if (url.StartsWith("http", StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(s.PlexTokenProtected)) s.PlexUrl = url;
                if (tok.Length > 0 && string.IsNullOrEmpty(s.PlexTokenProtected)) SetPlexToken(s, tok);
                if (key.Length > 0 && string.IsNullOrEmpty(s.TmdbKeyProtected)) SetTmdbKey(s, key);
            });
            return tok.Length > 0 || key.Length > 0;
        }
        catch { return false; }
    }
}
