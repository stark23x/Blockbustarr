using System.Text.Json;
using System.Text.Json.Nodes;

namespace Mediarr.Core;

/// <summary>An upcoming release from TMDB, for Coming Soon.</summary>
public sealed class UpItem
{
    public string Kind { get; set; } = "movie";        // movie | tv
    public int Id { get; set; }                         // TMDB id
    public string Title { get; set; } = "";
    public string? Original { get; set; }               // original title, when it differs
    public string Lang { get; set; } = "en";            // original language (TMDB code)
    public int? Year { get; set; }
    public string? Poster { get; set; }
    public string? Overview { get; set; }
    public List<string> Genres { get; set; } = new();
    public double Pop { get; set; }
    public List<string> Services { get; set; } = new(); // normalized service / network names (empty = not announced)
    public string? Network { get; set; }                // display name of the network or service
    public string Date { get; set; } = "";              // next release date in the window
    public string DateKind { get; set; } = "";          // In theaters | Digital | Disc | Series premiere | Season N premiere
    public string? Theatrical { get; set; }
    public string? Digital { get; set; }
    public string? Disc { get; set; }
    public int? Season { get; set; }
}

public sealed class UpLang
{
    public DateTime FetchedUtc { get; set; }
    public List<UpItem> Items { get; set; } = new();
}

/// <summary>Fetches upcoming movies and shows from TMDB for each chosen language (about once a day) and keeps them in upcoming.json.</summary>
public sealed class UpcomingService
{
    public static readonly string[] Languages = { "en", "ja", "ko", "zh", "cn", "hi", "ta", "te", "id", "th", "tl", "es", "fr", "de", "it", "pt", "tr" };
    public static readonly string[] Streaming = { "Netflix", "Prime Video", "Disney+", "Max", "Hulu", "Apple TV+", "Paramount+", "Peacock", "Crunchyroll" };
    public static readonly string[] Networks = { "ABC", "NBC", "CBS", "FOX", "FX", "AMC", "The CW" };
    public const int WindowDays = 186;
    static readonly TimeSpan MaxAge = TimeSpan.FromHours(20);
    static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    readonly string _file; readonly Func<TmdbClient> _tmdb; readonly Log _log; readonly object _lock = new();
    Dictionary<string, UpLang> _cache;
    int _running;
    public string? Phase { get; private set; }
    public string? Error { get; private set; }
    public bool Fetching => _running != 0;
    public event Action? Fetched;

    public UpcomingService(string folder, Func<TmdbClient> tmdb, Log log)
    {
        _file = Path.Combine(folder, "upcoming.json"); _tmdb = tmdb; _log = log;
        try { _cache = File.Exists(_file) ? JsonSerializer.Deserialize<Dictionary<string, UpLang>>(File.ReadAllText(_file)) ?? new() : new(); }
        catch { _cache = new(); }
    }

    public DateTime? FetchedUtc(IEnumerable<string> langs)
    {
        lock (_lock) { var l = langs.Select(x => _cache.GetValueOrDefault(x)).ToList(); return l.All(x => x != null) && l.Count > 0 ? l.Min(x => x!.FetchedUtc) : null; }
    }

    public List<UpItem> Items(IEnumerable<string> langs)
    {
        lock (_lock)
            return langs.SelectMany(l => _cache.GetValueOrDefault(l)?.Items ?? new()).GroupBy(i => (i.Kind, i.Id)).Select(g => g.First()).ToList();
    }

    public UpItem? Find(string kind, int id)
    {
        lock (_lock) return _cache.Values.SelectMany(v => v.Items).FirstOrDefault(i => i.Kind == kind && i.Id == id);
    }

    /// <summary>Starts a background fetch for languages that are missing or a day old. False if nothing was due or one is already running.</summary>
    public bool EnsureFresh(IEnumerable<string> langs, bool force = false)
    {
        var tm = _tmdb();
        if (!tm.Enabled) return false;
        List<string> due;
        lock (_lock) due = langs.Where(l => Languages.Contains(l) && (force || !_cache.TryGetValue(l, out var c) || DateTime.UtcNow - c.FetchedUtc > MaxAge)).Distinct().ToList();
        if (due.Count == 0 || Interlocked.CompareExchange(ref _running, 1, 0) != 0) return false;
        Error = null;
        _ = Task.Run(async () =>
        {
            try
            {
                foreach (var l in due)
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(10));
                    var block = new UpLang { FetchedUtc = DateTime.UtcNow, Items = await FetchLangAsync(tm, l, cts.Token) };
                    lock (_lock) { _cache[l] = block; Save(); }
                    _log.Write($"Coming soon: {block.Items.Count} upcoming titles in {l}");
                }
            }
            catch (Exception e) { Error = e.Message; _log.Write("Coming soon fetch failed: " + e.Message); }
            finally { Phase = null; Interlocked.Exchange(ref _running, 0); Fetched?.Invoke(); }
        });
        return true;
    }

    void Save()
    {
        try { var tmp = _file + ".tmp"; File.WriteAllBytes(tmp, JsonSerializer.SerializeToUtf8Bytes(_cache, Json)); File.Move(tmp, _file, true); } catch { }
    }

    async Task<List<UpItem>> FetchLangAsync(TmdbClient tm, string lang, CancellationToken ct)
    {
        var today = DateTime.Today; var t = today.ToString("yyyy-MM-dd"); var end = today.AddDays(WindowDays).ToString("yyyy-MM-dd");
        bool en = lang == "en";
        async Task<List<int>> Discover(string path, int pages)
        {
            var ids = new List<int>();
            for (int p = 1; p <= pages; p++)
            {
                var n = await tm.RawAsync($"{path}&with_original_language={lang}&include_adult=false&sort_by=popularity.desc&page={p}", ct);
                var r = J.Arr(n, "results").Select(x => J.Int(x, "id")).Where(x => x != null).Select(x => x!.Value).ToList();
                ids.AddRange(r);
                if (r.Count < 20 || J.Int(n, "total_pages") is int tp && p >= tp) break;
            }
            return ids;
        }
        Phase = $"Upcoming movies ({lang})";
        var movieIds = (await Discover($"/discover/movie?primary_release_date.gte={t}&primary_release_date.lte={end}", en ? 8 : 2))
            .Concat(await Discover($"/discover/movie?region=US&with_release_type=4|5&release_date.gte={t}&release_date.lte={end}", en ? 3 : 1)).Distinct().ToList();
        Phase = $"Upcoming shows ({lang})";
        var tvIds = (await Discover($"/discover/tv?first_air_date.gte={t}&first_air_date.lte={end}", en ? 6 : 2))
            .Concat(await Discover($"/discover/tv?air_date.gte={t}&air_date.lte={end}", en ? 6 : 2)).Distinct().ToList();
        var items = new List<UpItem>();
        await Parallel.ForEachAsync(movieIds.Select(i => ("movie", i)).Concat(tvIds.Select(i => ("tv", i))),
            new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = ct }, async (job, c) =>
            {
                try
                {
                    var it = job.Item1 == "movie" ? await MovieAsync(tm, job.Item2, t, end, c) : await ShowAsync(tm, job.Item2, t, end, c);
                    if (it != null) lock (items) items.Add(it);
                }
                catch (UnauthorizedAccessException) { throw; }
                catch (OperationCanceledException) { throw; }
                catch (Exception e) { _log.Write($"Coming soon {job.Item1} {job.Item2}: {e.Message}"); }
            });
        return items.OrderBy(i => i.Date).ThenByDescending(i => i.Pop).ToList();
    }

    static bool InWindow(string? d, string from, string to) => d != null && string.CompareOrdinal(d, from) >= 0 && string.CompareOrdinal(d, to) <= 0;

    /// <summary>2.3.3: the year a movie first showed anywhere (premiere, limited or theatrical, any country), which is
    /// the year Plex/IMDb use. TMDB's main release_date is sometimes the later wide release (The Evil Dead: 1981 vs 1983).</summary>
    public static int? FirstYear(JsonNode? n)
    {
        var first = J.Arr(n?["release_dates"], "results").SelectMany(c => J.Arr(c, "release_dates"))
            .Where(r => J.Int(r, "type") is 1 or 2 or 3).Select(r => J.Date(J.Str(r, "release_date"))).Where(d => d != null).OrderBy(d => d).FirstOrDefault();
        var rd = first ?? J.Str(n, "release_date");
        return rd is { Length: >= 4 } && int.TryParse(rd[..4], out var y) ? y : null;
    }

    /// <summary>US theater / digital / disc dates from a TMDB movie with release_dates appended (theaters falls back to the main release date).</summary>
    public static (string? Theatrical, string? Digital, string? Disc) ReleaseDates(JsonNode n)
    {
        string? Min(params int[] types)
        {
            var us = J.Arr(n["release_dates"], "results").FirstOrDefault(r => J.Str(r, "iso_3166_1") == "US");
            return J.Arr(us, "release_dates").Where(r => J.Int(r, "type") is int ty && types.Contains(ty))
                .Select(r => J.Date(J.Str(r, "release_date"))).Where(d => d != null).OrderBy(d => d).FirstOrDefault();
        }
        return (Min(2, 3) ?? J.Date(J.Str(n, "release_date")), Min(4), Min(5));
    }

    static async Task<UpItem?> MovieAsync(TmdbClient tm, int id, string from, string to, CancellationToken ct)
    {
        var n = await tm.RawAsync($"/movie/{id}?language=en-US&append_to_response=release_dates,watch/providers", ct);
        if (n == null) return null;
        var (theatrical, digital, disc) = ReleaseDates(n);
        var next = new[] { (theatrical, "In theaters"), (digital, "Digital"), (disc, "Disc") }.Where(x => InWindow(x.Item1, from, to)).OrderBy(x => x.Item1).FirstOrDefault();
        if (next.Item1 == null) return null;
        var providers = J.Arr(n["watch/providers"]?["results"]?["US"], "flatrate").Select(p => J.Str(p, "provider_name")).Where(p => p != null).Cast<string>().ToList();
        var svc = providers.Select(Service).Distinct().ToList();
        var (title, orig) = Titles(J.Str(n, "title"), J.Str(n, "original_title"));
        return new UpItem
        {
            Kind = "movie", Id = id, Title = title, Original = orig, Lang = J.Str(n, "original_language") ?? "", Year = Year(theatrical),
            Poster = J.Str(n, "poster_path"), Overview = J.Str(n, "overview"), Genres = Genres(n), Pop = Pop(n),
            Services = svc, Network = providers.FirstOrDefault(), Date = next.Item1, DateKind = next.Item2,
            Theatrical = theatrical, Digital = digital, Disc = disc
        };
    }

    static async Task<UpItem?> ShowAsync(TmdbClient tm, int id, string from, string to, CancellationToken ct)
    {
        var n = await tm.RawAsync($"/tv/{id}?language=en-US", ct);
        if (n == null) return null;
        var first = J.Date(J.Str(n, "first_air_date"));
        var nx = n["next_episode_to_air"];
        string? date = null; string kind = ""; int? season = null;
        if (InWindow(first, from, to)) { date = first; kind = "Series premiere"; season = 1; }
        else if (J.Int(nx, "episode_number") == 1 && J.Int(nx, "season_number") is int sn && sn > 1 && InWindow(J.Date(J.Str(nx, "air_date")), from, to))
        { date = J.Date(J.Str(nx, "air_date")); kind = $"Season {sn} premiere"; season = sn; }
        if (date == null) return null;
        var nets = J.Arr(n, "networks").Select(x => J.Str(x, "name")).Where(x => x != null).Cast<string>().ToList();
        var (title, orig) = Titles(J.Str(n, "name"), J.Str(n, "original_name"));
        return new UpItem
        {
            Kind = "tv", Id = id, Title = title, Original = orig, Lang = J.Str(n, "original_language") ?? "", Year = Year(first),
            Poster = J.Str(n, "poster_path"), Overview = J.Str(n, "overview"), Genres = Genres(n), Pop = Pop(n),
            Services = nets.Select(Service).Distinct().ToList(), Network = nets.FirstOrDefault(), Date = date, DateKind = kind, Season = season
        };
    }

    static (string, string?) Titles(string? title, string? original)
    {
        var t = title ?? original ?? "?";
        return (t, original != null && !string.Equals(original, t, StringComparison.OrdinalIgnoreCase) ? original : null);
    }
    static int? Year(string? d) => d is { Length: >= 4 } && int.TryParse(d[..4], out var y) ? y : null;
    static double Pop(JsonNode n) => n["popularity"] is JsonValue v && v.TryGetValue<double>(out var p) ? p : 0;
    static List<string> Genres(JsonNode n) => J.Arr(n, "genres").Select(g => J.Str(g, "name")).Where(g => g != null).Cast<string>()
        .SelectMany(g => g.Split(" & ")).Select(g => g == "Sci-Fi" ? "Science Fiction" : g).Distinct().ToList();

    /// <summary>A streaming service or network name as one of the Coming Soon filter names, or "Other".</summary>
    public static string Service(string name)
    {
        var n = name.Trim().ToLowerInvariant();
        if (n.Contains("netflix")) return "Netflix";
        if (n.Contains("prime video") || n.StartsWith("amazon")) return "Prime Video";
        if (n.Contains("disney+") || n.Contains("disney plus")) return "Disney+";
        if (n == "max" || n.StartsWith("hbo") || n.Contains("max amazon")) return "Max";
        if (n.Contains("hulu")) return "Hulu";
        if (n.StartsWith("apple tv")) return "Apple TV+";
        if (n.Contains("paramount+") || n.Contains("paramount plus")) return "Paramount+";
        if (n.Contains("peacock")) return "Peacock";
        if (n.Contains("crunchyroll")) return "Crunchyroll";
        if (n is "abc") return "ABC";
        if (n is "nbc") return "NBC";
        if (n is "cbs") return "CBS";
        if (n is "fox") return "FOX";
        if (n is "fx" or "fxx" or "fx on hulu") return n == "fx on hulu" ? "Hulu" : "FX";
        if (n is "amc" or "amc+") return "AMC";
        if (n is "the cw") return "The CW";
        return "Other";
    }

    /// <summary>The date a watched title can actually be had: digital for movies (else theaters + the wait setting), the air date for TV.</summary>
    public static string? AvailableOn(WatchItem w, int waitDays) =>
        w.Kind == "tv" ? w.Date : w.Digital ?? (w.Theatrical is string th && DateTime.TryParse(th, out var d) ? d.AddDays(waitDays).ToString("yyyy-MM-dd") : w.Date);

    public static WatchItem ToWatch(UpItem i) => new()
    {
        Kind = i.Kind, Id = i.Id, Title = i.Title, Year = i.Year, Poster = i.Poster, Date = i.Date, DateKind = i.DateKind,
        Theatrical = i.Theatrical, Digital = i.Digital, Network = i.Network
    };
}
