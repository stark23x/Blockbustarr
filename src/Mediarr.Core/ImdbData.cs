using System.IO.Compression;
using System.Text.Json;

namespace Mediarr.Core;

public sealed record ImdbEp(int? S, int? E, string? Title, int? Year, string Id);
public sealed record ImdbSeries(string Id, string? Title, int? Year, List<ImdbEp> Episodes);

/// <summary>
/// IMDb's free non-commercial datasets (https://datasets.imdbws.com, personal use only). The two files Mediarr needs —
/// title.episode (series → season/episode) and title.basics (titles/years) — are downloaded about weekly, then read once
/// per change for just the shows that use IMDb numbering; the result is cached in imdb-episodes.json.
/// </summary>
public sealed class ImdbData
{
    readonly HttpClient _http; readonly string _dir; readonly string _base; readonly Log _log;
    readonly SemaphoreSlim _lock = new(1, 1);
    Cache? _cache;
    public static TimeSpan MaxAge = TimeSpan.FromDays(7);
    public Action<string>? Progress;

    sealed class Cache
    {
        public DateTime FilesUtc { get; set; }
        public Dictionary<string, ImdbSeries> Shows { get; set; } = new();
    }

    public ImdbData(HttpClient http, string folder, Log log, string? baseUrl = null)
    { _http = http; _dir = Path.Combine(folder, "imdb"); _log = log; _base = (baseUrl ?? "https://datasets.imdbws.com").TrimEnd('/'); }

    string F(string name) => Path.Combine(_dir, name);
    const string EpFile = "title.episode.tsv.gz", BasicsFile = "title.basics.tsv.gz";

    public static bool IsId(string? id) => id != null && System.Text.RegularExpressions.Regex.IsMatch(id, "^tt[0-9]{5,10}$");

    /// <summary>Episodes for one series (tt id), downloading/reading IMDb's files when needed. Null if IMDb has no such series.</summary>
    public async Task<ImdbSeries?> SeriesAsync(string tt, CancellationToken ct, IEnumerable<string>? alsoKeep = null)
    {
        if (!IsId(tt)) return null;
        await _lock.WaitAsync(ct);
        try
        {
            Directory.CreateDirectory(_dir);
            _cache ??= Load();
            var filesUtc = await EnsureFilesAsync(ct);
            if (_cache.FilesUtc == filesUtc && _cache.Shows.TryGetValue(tt, out var hit)) return hit;
            // Read the files once for every show that uses IMDb (so the next one doesn't need another pass).
            var want = new HashSet<string>(_cache.Shows.Keys.Concat(alsoKeep ?? []).Where(IsId)) { tt };
            var shows = await ReadAsync(want, ct);
            _cache = new Cache { FilesUtc = filesUtc, Shows = shows };
            Save();
            return shows.GetValueOrDefault(tt);
        }
        finally { _lock.Release(); }
    }

    async Task<DateTime> EnsureFilesAsync(CancellationToken ct)
    {
        var stale = !File.Exists(F(EpFile)) || !File.Exists(F(BasicsFile)) || DateTime.UtcNow - File.GetLastWriteTimeUtc(F(BasicsFile)) > MaxAge;
        if (stale)
        {
            foreach (var name in new[] { EpFile, BasicsFile })
            {
                Progress?.Invoke($"Downloading IMDb {name}");
                var tmp = F(name + ".part");
                using (var resp = await _http.GetAsync($"{_base}/{name}", HttpCompletionOption.ResponseHeadersRead, ct))
                {
                    resp.EnsureSuccessStatusCode();
                    await using var src = await resp.Content.ReadAsStreamAsync(ct);
                    await using var dst = File.Create(tmp);
                    await src.CopyToAsync(dst, ct);
                }
                File.Move(tmp, F(name), true);
            }
            _log.Write("IMDb: downloaded the episode and title datasets");
        }
        return File.GetLastWriteTimeUtc(F(BasicsFile));
    }

    static IEnumerable<string[]> Rows(string path, CancellationToken ct)
    {
        using var fs = File.OpenRead(path);
        using var gz = new GZipStream(fs, CompressionMode.Decompress);
        using var r = new StreamReader(gz);
        r.ReadLine();   // header
        string? line; long n = 0;
        while ((line = r.ReadLine()) != null)
        {
            if ((++n & 0xFFFF) == 0) ct.ThrowIfCancellationRequested();
            yield return line.Split('\t');
        }
    }

    static int? Num(string v) => v == "\\N" || !int.TryParse(v, out var x) ? null : x;

    Task<Dictionary<string, ImdbSeries>> ReadAsync(HashSet<string> series, CancellationToken ct) => Task.Run(() =>
    {
        Progress?.Invoke("Reading IMDb episode lists");
        var eps = new Dictionary<string, List<(string id, int? s, int? e)>>();
        foreach (var c in Rows(F(EpFile), ct))
        {
            if (c.Length < 4 || !series.Contains(c[1])) continue;
            (eps.TryGetValue(c[1], out var l) ? l : eps[c[1]] = new()).Add((c[0], Num(c[2]), Num(c[3])));
        }
        var need = new HashSet<string>(eps.Values.SelectMany(l => l.Select(x => x.id)).Concat(series));
        var titles = new Dictionary<string, (string? title, int? year)>();
        foreach (var c in Rows(F(BasicsFile), ct))
        {
            if (c.Length < 6 || !need.Contains(c[0])) continue;
            titles[c[0]] = (c[2] == "\\N" ? null : c[2], Num(c[5]));
        }
        var result = new Dictionary<string, ImdbSeries>();
        foreach (var tt in series)
        {
            if (!titles.ContainsKey(tt) && !eps.ContainsKey(tt)) continue;
            var list = (eps.GetValueOrDefault(tt) ?? new()).Select(x =>
            {
                var t = titles.GetValueOrDefault(x.id);
                return new ImdbEp(x.s, x.e, t.title, t.year, x.id);
            }).OrderBy(x => x.S ?? int.MaxValue).ThenBy(x => x.E ?? int.MaxValue).ToList();
            var st = titles.GetValueOrDefault(tt);
            result[tt] = new ImdbSeries(tt, st.title, st.year, list);
        }
        return result;
    }, ct);

    Cache Load()
    {
        try { return JsonSerializer.Deserialize<Cache>(File.ReadAllText(F("imdb-episodes.json"))) ?? new(); }
        catch { return new(); }
    }

    void Save()
    {
        try { File.WriteAllText(F("imdb-episodes.json"), JsonSerializer.Serialize(_cache)); }
        catch (Exception e) { _log.Write("IMDb cache not saved: " + e.Message); }
    }
}
