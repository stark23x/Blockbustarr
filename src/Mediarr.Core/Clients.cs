using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;

namespace Mediarr.Core;

static class J
{
    public static IEnumerable<JsonNode> Arr(JsonNode? n, string key) =>
        n?[key] is JsonArray a ? a.Where(x => x != null)! : Enumerable.Empty<JsonNode>();
    public static string? Str(JsonNode? n, string key) => Val(n?[key]);
    public static string? Val(JsonNode? v)
    {
        if (v == null) return null;
        var s = v is JsonValue jv && jv.TryGetValue<string>(out var str) ? str : v.ToJsonString();
        return string.IsNullOrWhiteSpace(s) || s == "null" ? null : s;
    }
    public static int? Int(JsonNode? n, string key)
    {
        if (n?[key] is JsonValue jv)
        {
            if (jv.TryGetValue<int>(out var i)) return i;
            if (jv.TryGetValue<long>(out var l)) return (int)l;
            if (jv.TryGetValue<string>(out var s) && int.TryParse(s, out var p)) return p;
        }
        return null;
    }
    public static string? Date(string? s) => s is { Length: >= 10 } && DateOnly.TryParse(s[..10], out _) ? s[..10] : null;
}

/// <summary>Keeps requests to a service at or under a fixed rate.</summary>
public sealed class Pacer
{
    readonly TimeSpan _gap; readonly SemaphoreSlim _gate = new(1, 1); DateTime _next = DateTime.MinValue;
    public Pacer(TimeSpan gap) => _gap = gap;
    public async Task WaitAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var now = DateTime.UtcNow;
            if (_next > now) await Task.Delay(_next - now, ct);
            _next = DateTime.UtcNow + _gap;
        }
        finally { _gate.Release(); }
    }
}

public sealed record PlexSection(string Key, string Title, string Type);

/// <summary>Plex client. Only GET requests, except setting your star rating when you click the stars. Only to the configured server.</summary>
public sealed class PlexClient
{
    readonly HttpClient _http; readonly string _base; readonly string _token;
    public PlexClient(HttpClient http, string baseUrl, string token) { _http = http; _base = baseUrl.TrimEnd('/'); _token = token; }

    HttpRequestMessage Req(string pathAndQuery, string accept = "application/json")
    {
        var m = new HttpRequestMessage(HttpMethod.Get, _base + pathAndQuery);
        m.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(accept));
        m.Headers.Add("X-Plex-Token", _token);
        m.Headers.Add("X-Plex-Product", "Blockbustarr");
        m.Headers.Add("X-Plex-Client-Identifier", "mediarr-23x");
        return m;
    }

    public async Task<JsonObject> GetAsync(string path, CancellationToken ct)
    {
        Exception? last = null;
        for (int i = 0; i < 3; i++)
        {
            try
            {
                using var r = await _http.SendAsync(Req(path), ct);
                if (r.StatusCode == HttpStatusCode.Unauthorized) throw new UnauthorizedAccessException("Plex rejected the token. Check it in Settings.");
                r.EnsureSuccessStatusCode();
                var node = JsonNode.Parse(await r.Content.ReadAsStringAsync(ct))!;
                return node["MediaContainer"]!.AsObject();
            }
            catch (UnauthorizedAccessException) { throw; }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception e) { last = e; await Task.Delay(1000 * (i + 1), ct); }
        }
        throw new Exception($"Couldn't reach Plex at {_base} ({last?.Message})", last);
    }

    public async Task<List<JsonNode>> PagedAsync(string path, CancellationToken ct, int size = 2000)
    {
        var all = new List<JsonNode>();
        for (int start = 0; ; start += size)
        {
            var mc = await GetAsync($"{path}{(path.Contains('?') ? "&" : "?")}X-Plex-Container-Start={start}&X-Plex-Container-Size={size}", ct);
            var page = J.Arr(mc, "Metadata").Select(n => n.DeepClone()).ToList();
            all.AddRange(page);
            if (page.Count < size || (J.Int(mc, "totalSize") is int t && all.Count >= t)) break;
        }
        return all;
    }

    /// <summary>Your star rating on an item (Plex userRating, 0–10), or null if unrated.</summary>
    public static double? UserRating(JsonNode n) =>
        n["userRating"] is JsonValue v && (v.TryGetValue<double>(out var d) || (v.TryGetValue<string>(out var s) && double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out d))) && d > 0 ? d : null;

    /// <summary>Set (0.5–10) or clear (null) your star rating on an item. The one change Mediarr ever makes in Plex, and only when you click the stars.</summary>
    public async Task RateAsync(string key, double? rating, CancellationToken ct)
    {
        var r10 = rating is double x ? Math.Clamp(Math.Round(x), 1, 10).ToString(System.Globalization.CultureInfo.InvariantCulture) : "-1";
        var m = Req($"/:/rate?key={Uri.EscapeDataString(key)}&identifier=com.plexapp.plugins.library&rating={r10}");
        m.Method = HttpMethod.Put;
        using var r = await _http.SendAsync(m, ct);
        if (r.StatusCode == HttpStatusCode.Unauthorized) throw new UnauthorizedAccessException("Plex rejected the token. Check it in Settings.");
        r.EnsureSuccessStatusCode();
    }

    public async Task<string> ServerNameAsync(CancellationToken ct) => J.Str(await GetAsync("/", ct), "friendlyName") ?? "Plex Media Server";

    public async Task<List<PlexSection>> SectionsAsync(CancellationToken ct) =>
        J.Arr(await GetAsync("/library/sections", ct), "Directory")
         .Select(d => new PlexSection(J.Str(d, "key") ?? "", J.Str(d, "title") ?? "", J.Str(d, "type") ?? "")).ToList();

    public static Dictionary<string, string> Guids(JsonNode n)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in J.Arr(n, "Guid"))
        {
            var id = J.Str(g, "id") ?? ""; var i = id.IndexOf("://", StringComparison.Ordinal);
            if (i > 0) d[id[..i]] = id[(i + 3)..];
        }
        return d;
    }

    /// <summary>Parts (files) of an item: (part id or file path, size). Used to total size without counting a shared file twice.</summary>
    public static IEnumerable<(string Key, long Size)> Parts(JsonNode n) =>
        J.Arr(n, "Media").SelectMany(m => J.Arr(m, "Part"))
         .Select(p => (J.Str(p, "id") ?? J.Str(p, "file") ?? "", p["size"] is JsonValue v && v.TryGetValue<long>(out var sz) ? sz : 0L))
         .Where(x => x.Item1 != "");

    /// <summary>Every file of an item with its own size, resolution and codec.</summary>
    public static List<FileRec> FileList(JsonNode n) =>
        J.Arr(n, "Media").SelectMany(m => J.Arr(m, "Part").Select(p => new FileRec
        {
            P = J.Str(p, "file") ?? "", Sz = p["size"] is JsonValue v && v.TryGetValue<long>(out var sz) ? sz : 0L,
            R = BestResolution(new JsonObject { ["Media"] = new JsonArray(new JsonObject { ["videoResolution"] = J.Str(m, "videoResolution") }) }),
            C = CodecLabel(J.Str(m, "videoCodec"))
        })).Where(f => f.P.Length > 0).DistinctBy(f => f.P).ToList();

    /// <summary>Plex videoResolution ("4k", "1080", "720", "576", "480", "sd") as a label, best of all versions.</summary>
    public static string? BestResolution(JsonNode n)
    {
        int Rank(string r) => r switch { "8k" => 4320, "4k" => 2160, "sd" => 1, _ => int.TryParse(r, out var v) ? v : 0 };
        var best = J.Arr(n, "Media").Select(m => (J.Str(m, "videoResolution") ?? "").Trim().ToLowerInvariant()).Where(r => r.Length > 0)
                    .OrderByDescending(Rank).FirstOrDefault();
        return best switch { null => null, "8k" => "8K", "4k" => "4K", "sd" => "SD", _ when int.TryParse(best, out _) => best + "p", _ => best.ToUpperInvariant() };
    }

    /// <summary>The folders Plex has for a show (its Location entries).</summary>
    public static List<string> Folders(JsonNode n) =>
        J.Arr(n, "Location").Select(l => J.Str(l, "path")).Where(p => !string.IsNullOrWhiteSpace(p)).Cast<string>().Distinct().ToList();

    static int ResRank(string? r) => (r ?? "").Trim().ToLowerInvariant() switch { "8k" => 4320, "4k" => 2160, "sd" => 1, var x => int.TryParse(x, out var v) ? v : 0 };

    /// <summary>The best version Plex has (highest resolution, then biggest file).</summary>
    public static JsonNode? BestMedia(JsonNode n) =>
        J.Arr(n, "Media").OrderByDescending(m => ResRank(J.Str(m, "videoResolution")))
            .ThenByDescending(m => J.Arr(m, "Part").Sum(p => p["size"] is JsonValue v && v.TryGetValue<long>(out var sz) ? sz : 0L)).FirstOrDefault();

    public static string? CodecLabel(string? c) => (c ?? "").ToLowerInvariant() switch
    {
        "" => null, "hevc" or "h265" => "HEVC", "h264" or "avc" => "H.264", "av1" => "AV1", "vp9" => "VP9",
        "mpeg2video" => "MPEG-2", "mpeg4" => "MPEG-4", "vc1" => "VC-1", var x => x.ToUpperInvariant()
    };

    /// <summary>Could this version be HDR? Only those are worth asking Plex about (10-bit HEVC/AV1/VP9 or 4K).</summary>
    public static bool MaybeHdr(JsonNode? media)
    {
        if (media == null) return false;
        var prof = (J.Str(media, "videoProfile") ?? "").ToLowerInvariant();
        var codec = (J.Str(media, "videoCodec") ?? "").ToLowerInvariant();
        var res = (J.Str(media, "videoResolution") ?? "").ToLowerInvariant();
        return res is "4k" or "8k" || prof.Contains("10") || prof.Contains("dolby") || codec is "av1" or "vp9";
    }

    /// <summary>HDR label from the video stream of a movie's best version: DV, HDR10, HDR10+, HLG (DV with a fallback is "DV · HDR10").</summary>
    public static string? HdrLabel(JsonNode item)
    {
        var media = BestMedia(item);
        var v = J.Arr(media, "Part").SelectMany(p => J.Arr(p, "Stream")).FirstOrDefault(st => J.Int(st, "streamType") == 1);
        if (v == null) return null;
        bool Flag(string k) => v[k] is JsonValue jv && ((jv.TryGetValue<bool>(out var b) && b) || (jv.TryGetValue<int>(out var i) && i == 1) || (jv.TryGetValue<string>(out var s) && s is "1" or "true"));
        var trc = (J.Str(v, "colorTrc") ?? "").ToLowerInvariant();
        var title = ((J.Str(v, "extendedDisplayTitle") ?? "") + " " + (J.Str(v, "displayTitle") ?? "")).ToUpperInvariant();
        var dv = Flag("DOVIPresent") || title.Contains("DOVI") || title.Contains("DOLBY VISION");
        string? hdr = title.Contains("HDR10+") ? "HDR10+" : trc == "smpte2084" || title.Contains("HDR10") ? "HDR10" : trc == "arib-std-b67" || title.Contains("HLG") ? "HLG" : null;
        return dv ? (hdr != null ? "DV · " + hdr : "DV") : hdr;
    }

    public static long? AddedAt(JsonNode n) => n["addedAt"] is JsonValue v && v.TryGetValue<long>(out var a) ? a : null;

    /// <summary>Poster bytes, resized by Plex.</summary>
    /// <summary>A poster from Plex: first Plex's image resizer (small copy); if that fails or is slow (Plex busy,
    /// scanning, NAS slow), 2.3.5 asks for Plex's stored artwork itself, which doesn't need the resizer (saved at its
    /// original size).</summary>
    public async Task<byte[]?> PosterAsync(string thumb, int width, CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct); cts.CancelAfter(TimeSpan.FromSeconds(20));
            var url = $"/photo/:/transcode?width={width}&height={width * 3 / 2}&minSize=1&upscale=1&url={Uri.EscapeDataString(thumb)}";
            using var r = await _http.SendAsync(Req(url, "image/jpeg"), cts.Token);
            if (r.IsSuccessStatusCode) { var b = await r.Content.ReadAsByteArrayAsync(cts.Token); if (b.Length > 0) return b; }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        catch (HttpRequestException) { }
        if (!thumb.StartsWith('/')) return null;   // only Plex's own artwork paths
        using var r2 = await _http.SendAsync(Req(thumb, "image/*"), ct);
        if (!r2.IsSuccessStatusCode) return null;
        var o = await r2.Content.ReadAsByteArrayAsync(ct);
        return o.Length > 0 ? o : null;
    }
}

public sealed record SourceShow(string Source, string Id, string? Status, string? Network, List<SrcEp> Episodes, string? Imdb = null, string? Tmdb = null, string? Name = null, int? Year = null, string? Summary = null);

/// <summary>A search result for the Fix match screen.</summary>
public sealed record ShowHit(string Source, string Id, string Name, int? Year, string? Network, string? Status, string? Poster, string? Summary, string? Tvdb, string? Imdb,
    bool NoEnglish = false, string? Original = null);

/// <summary>TVMaze (no key). Limit is 20 calls per 10 seconds; we stay under it.</summary>
public sealed class TvMazeClient
{
    readonly HttpClient _http; readonly string _base;
    static readonly Pacer Pace = new(TimeSpan.FromMilliseconds(560));
    public TvMazeClient(HttpClient http, string baseUrl = "https://api.tvmaze.com") { _http = http; _base = baseUrl.TrimEnd('/'); }

    async Task<JsonNode?> Get(string path, CancellationToken ct)
    {
        for (int i = 0; i < 4; i++)
        {
            await Pace.WaitAsync(ct);
            using var req = new HttpRequestMessage(HttpMethod.Get, _base + path);
            req.Headers.UserAgent.ParseAdd("Blockbustarr/1.0");
            using var r = await _http.SendAsync(req, ct);
            if (r.StatusCode == HttpStatusCode.NotFound) return null;
            if ((int)r.StatusCode == 429) { await Task.Delay(3000 * (i + 1), ct); continue; }
            r.EnsureSuccessStatusCode();
            return JsonNode.Parse(await r.Content.ReadAsStringAsync(ct));
        }
        return null;
    }

    public async Task<string?> LookupAsync(IReadOnlyDictionary<string, string> ids, CancellationToken ct)
    {
        foreach (var (k, q) in new[] { ("tvdb", "thetvdb"), ("imdb", "imdb") })
        {
            if (!ids.TryGetValue(k, out var id)) continue;
            var n = await Get($"/lookup/shows?{q}={Uri.EscapeDataString(id)}", ct);
            if (J.Str(n, "id") is string sid) return sid;
        }
        return null;
    }

    public async Task<SourceShow?> ShowAsync(string id, CancellationToken ct)
    {
        var n = await Get($"/shows/{Uri.EscapeDataString(id)}?embed=episodes", ct);
        if (n == null) return null;
        var eps = J.Arr(n["_embedded"], "episodes")
            .Where(e => J.Int(e, "number") != null && J.Int(e, "season") is > 0)
            .Select(e => new SrcEp
            {
                S = J.Int(e, "season")!.Value, E = J.Int(e, "number")!.Value, Title = J.Str(e, "name"),
                Air = J.Date(J.Str(e, "airdate")),
                Stamp = DateTimeOffset.TryParse(J.Str(e, "airstamp"), out var st) ? st : null
            }).ToList();
        return new SourceShow("TVMaze", id, J.Str(n, "status"), J.Str(n["network"], "name") ?? J.Str(n["webChannel"], "name"), eps, J.Str(n["externals"], "imdb"),
            null, J.Str(n, "name"), Year(J.Str(n, "premiered")), Plain(J.Str(n, "summary")));
    }

    static string? Plain(string? html) => html == null ? null : WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Replace(html, "<[^>]+>", "")).Trim() is { Length: > 0 } t ? t : null;

    static int? Year(string? d) => d is { Length: >= 4 } && int.TryParse(d[..4], out var y) ? y : null;

    public async Task<List<ShowHit>> SearchAsync(string q, CancellationToken ct)
    {
        var n = await Get($"/search/shows?q={Uri.EscapeDataString(q)}", ct) as JsonArray;
        return (n ?? new JsonArray()).Select(r => r?["show"]).Where(s => s != null && J.Str(s, "id") != null).Select(s => new ShowHit(
            "TVMaze", J.Str(s, "id")!, J.Str(s, "name") ?? "?", Year(J.Str(s, "premiered")),
            J.Str(s!["network"], "name") ?? J.Str(s["webChannel"], "name"), J.Str(s, "status"),
            J.Str(s["image"], "medium"), Summary(J.Str(s, "summary")), J.Str(s["externals"], "thetvdb"), J.Str(s["externals"], "imdb"))).Take(12).ToList();
    }

    static string? Summary(string? html)
    {
        if (html == null) return null;
        var t = WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Replace(html, "<[^>]+>", "")).Trim();
        return t.Length > 220 ? t[..220] + "…" : t;
    }
}

/// <summary>TMDB v3. Accepts a v3 API key or a v4 read-access token.</summary>
public sealed class TmdbClient
{
    readonly HttpClient _http; readonly string _key; readonly bool _bearer; readonly string _base;
    static readonly Pacer Pace = new(TimeSpan.FromMilliseconds(40));
    public bool Enabled => _key.Length > 0;
    public TmdbClient(HttpClient http, string key, string baseUrl = "https://api.themoviedb.org/3")
    { _http = http; _key = (key ?? "").Trim(); _bearer = _key.StartsWith("eyJ", StringComparison.Ordinal); _base = baseUrl.TrimEnd('/'); }

    async Task<JsonNode?> Get(string path, CancellationToken ct)
    {
        if (!Enabled) return null;
        var url = _base + path;
        if (!_bearer) url += (path.Contains('?') ? "&" : "?") + "api_key=" + Uri.EscapeDataString(_key);
        for (int i = 0; i < 4; i++)
        {
            await Pace.WaitAsync(ct);
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            if (_bearer) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _key);
            using var r = await _http.SendAsync(req, ct);
            if (r.StatusCode == HttpStatusCode.NotFound) return null;
            if (r.StatusCode == HttpStatusCode.Unauthorized) throw new UnauthorizedAccessException("TMDB rejected the API key. Check it in Settings.");
            if ((int)r.StatusCode == 429) { await Task.Delay(2000 * (i + 1), ct); continue; }
            r.EnsureSuccessStatusCode();
            return JsonNode.Parse(await r.Content.ReadAsStringAsync(ct));
        }
        return null;
    }

    public async Task<bool> TestAsync(CancellationToken ct) => await Get("/configuration", ct) != null;
    public Task<JsonNode?> RawAsync(string path, CancellationToken ct) => Get(path, ct);

    public async Task<string?> FindTvAsync(IReadOnlyDictionary<string, string> ids, CancellationToken ct)
    {
        if (ids.TryGetValue("tmdb", out var t)) return t;
        foreach (var (k, src) in new[] { ("tvdb", "tvdb_id"), ("imdb", "imdb_id") })
        {
            if (!ids.TryGetValue(k, out var id)) continue;
            var f = await Get($"/find/{Uri.EscapeDataString(id)}?external_source={src}", ct);
            if (J.Arr(f, "tv_results").FirstOrDefault() is JsonNode hit && J.Str(hit, "id") is string tid) return tid;
        }
        return null;
    }

    public async Task<SourceShow?> ShowAsync(string id, CancellationToken ct)
    {
        var n = await Get($"/tv/{Uri.EscapeDataString(id)}?append_to_response=external_ids", ct);
        if (n == null) return null;
        var eps = new List<SrcEp>();
        foreach (var s in J.Arr(n, "seasons"))
        {
            if (J.Int(s, "season_number") is not int sn || sn < 0) continue;   // 2.4.0: season 0 = specials
            var sj = await Get($"/tv/{Uri.EscapeDataString(id)}/season/{sn}", ct);
            eps.AddRange(J.Arr(sj, "episodes").Where(e => J.Int(e, "episode_number") != null).Select(e => new SrcEp
            {
                S = sn, E = J.Int(e, "episode_number")!.Value, Title = J.Str(e, "name"), Air = J.Date(J.Str(e, "air_date"))
            }));
        }
        return new SourceShow("TMDB", id, J.Str(n, "status"), J.Arr(n, "networks").Select(x => J.Str(x, "name")).FirstOrDefault(x => x != null), eps, J.Str(n["external_ids"], "imdb_id"), id,
            J.Str(n, "name"), J.Str(n, "first_air_date") is { Length: >= 4 } fa && int.TryParse(fa[..4], out var fy) ? fy : null, J.Str(n, "overview"));
    }

    public async Task<List<ShowHit>> SearchAsync(string q, CancellationToken ct)
    {
        var n = await Get($"/search/tv?query={Uri.EscapeDataString(q)}&language=en-US", ct);
        return J.Arr(n, "results").Where(r => J.Str(r, "id") != null).Select(r =>
        {
            var ov = J.Str(r, "overview");
            var (name, noEng, orig) = TitleMatch.TmdbTitle(J.Str(r, "name"), J.Str(r, "original_name"), J.Str(r, "original_language"));
            return new ShowHit("TMDB", J.Str(r, "id")!, name,
                J.Str(r, "first_air_date") is { Length: >= 4 } d && int.TryParse(d[..4], out var y) ? y : null,
                null, null, Analysis.TmdbImg(J.Str(r, "poster_path")), ov is { Length: > 220 } ? ov[..220] + "…" : ov, null, null, noEng, orig);
        }).Take(20).ToList();
    }

    public async Task<int?> FindMovieAsync(IReadOnlyDictionary<string, string> ids, CancellationToken ct)
    {
        if (ids.TryGetValue("tmdb", out var t) && int.TryParse(t, out var ti)) return ti;
        if (ids.TryGetValue("imdb", out var imdb))
        {
            var f = await Get($"/find/{Uri.EscapeDataString(imdb)}?external_source=imdb_id", ct);
            if (J.Arr(f, "movie_results").FirstOrDefault() is JsonNode hit && J.Int(hit, "id") is int id) return id;
        }
        return null;
    }

    public sealed record MovieInfo(string? Title, int? Year, string? Poster, string? Imdb, int? ColId, string? ColName, string? ColPoster, string? Overview = null);

    /// <summary>Title, year and collection of a TMDB movie. Throws KeyNotFound if the movie doesn't exist.</summary>
    public async Task<MovieInfo> MovieInfoAsync(int tmdbId, CancellationToken ct)
    {
        var n = await Get($"/movie/{tmdbId}?append_to_response=release_dates", ct) ?? throw new KeyNotFoundException($"TMDB has no movie {tmdbId}");
        var c = n["belongs_to_collection"] as JsonObject;
        return new MovieInfo(J.Str(n, "title"), UpcomingService.FirstYear(n), J.Str(n, "poster_path"),
            J.Str(n, "imdb_id"), J.Int(c, "id"), c == null ? null : J.Str(c, "name") ?? "Collection", c == null ? null : J.Str(c, "poster_path"), J.Str(n, "overview"));
    }

    public async Task<List<ShowHit>> SearchMoviesAsync(string q, CancellationToken ct)
    {
        var n = await Get($"/search/movie?query={Uri.EscapeDataString(q)}&language=en-US", ct);
        return J.Arr(n, "results").Where(r => J.Str(r, "id") != null).Select(r =>
        {
            var ov = J.Str(r, "overview"); var rd = J.Str(r, "release_date");
            var (name, noEng, orig) = TitleMatch.TmdbTitle(J.Str(r, "title"), J.Str(r, "original_title"), J.Str(r, "original_language"));
            return new ShowHit("TMDB", J.Str(r, "id")!, name, rd is { Length: >= 4 } && int.TryParse(rd[..4], out var y) ? y : null,
                null, null, Analysis.TmdbImg(J.Str(r, "poster_path")), ov is { Length: > 220 } ? ov[..220] + "…" : ov, null, null, noEng, orig);
        }).Take(20).ToList();
    }

    public async Task<CollectionRec?> CollectionAsync(int id, CancellationToken ct)
    {
        var n = await Get($"/collection/{id}", ct);
        if (n == null) return null;
        return new CollectionRec
        {
            Id = id, Name = J.Str(n, "name") ?? "Collection", Poster = J.Str(n, "poster_path"),
            Parts = J.Arr(n, "parts").Where(p => J.Int(p, "id") != null).Select(p => new PartRec
            {
                TmdbId = J.Int(p, "id")!.Value, Title = J.Str(p, "title") ?? "", Release = J.Date(J.Str(p, "release_date")), Poster = J.Str(p, "poster_path")
            }).OrderBy(p => p.Release ?? "9999").ToList()
        };
    }
}

/// <summary>TheTVDB v4. Signs in with the project API key (and the subscriber PIN for user-supported keys); the token lasts a month and is cached.</summary>
public sealed class TvdbClient
{
    readonly HttpClient _http; readonly string _key, _pin, _base;
    static readonly Pacer Pace = new(TimeSpan.FromMilliseconds(60));
    static readonly SemaphoreSlim LoginGate = new(1, 1);
    static (string Key, string Token, DateTime Expires)? _token;
    public bool Enabled => _key.Length > 0;
    public static readonly string[] Orders = { "official", "dvd", "absolute", "alternate", "regional" };

    public TvdbClient(HttpClient http, string key, string pin, string baseUrl = "https://api4.thetvdb.com/v4")
    { _http = http; _key = (key ?? "").Trim(); _pin = (pin ?? "").Trim(); _base = baseUrl.TrimEnd('/'); }

    public static void ForgetToken() => _token = null;

    async Task<string> TokenAsync(CancellationToken ct, bool fresh = false)
    {
        var id = _base + "|" + _key + "|" + _pin;
        if (!fresh && _token is { } t && t.Key == id && t.Expires > DateTime.UtcNow) return t.Token;
        await LoginGate.WaitAsync(ct);
        try
        {
            if (!fresh && _token is { } t2 && t2.Key == id && t2.Expires > DateTime.UtcNow) return t2.Token;
            var body = new System.Text.Json.Nodes.JsonObject { ["apikey"] = _key };
            if (_pin.Length > 0) body["pin"] = _pin;
            using var req = new HttpRequestMessage(HttpMethod.Post, _base + "/login") { Content = new StringContent(body.ToJsonString(), System.Text.Encoding.UTF8, "application/json") };
            using var r = await _http.SendAsync(req, ct);
            var txt = await r.Content.ReadAsStringAsync(ct);
            if (r.StatusCode == HttpStatusCode.Unauthorized || r.StatusCode == HttpStatusCode.Forbidden || (int)r.StatusCode == 400)
                throw new UnauthorizedAccessException("TVDB didn't accept the API key" + (_pin.Length > 0 ? " and PIN." : ". If it's a user-supported key, add your subscriber PIN."));
            r.EnsureSuccessStatusCode();
            var tok = J.Str(JsonNode.Parse(txt)?["data"], "token") ?? throw new Exception("TVDB login returned no token.");
            _token = (id, tok, DateTime.UtcNow.AddDays(25));
            return tok;
        }
        finally { LoginGate.Release(); }
    }

    async Task<JsonNode?> Get(string path, CancellationToken ct)
    {
        if (!Enabled) return null;
        for (int i = 0; i < 4; i++)
        {
            await Pace.WaitAsync(ct);
            using var req = new HttpRequestMessage(HttpMethod.Get, _base + path);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await TokenAsync(ct, fresh: i > 0 && _token == null));
            using var r = await _http.SendAsync(req, ct);
            if (r.StatusCode == HttpStatusCode.NotFound) return null;
            if (r.StatusCode == HttpStatusCode.Unauthorized) { _token = null; if (i == 0) continue; throw new UnauthorizedAccessException("TVDB rejected the sign-in. Check the key and PIN in Settings."); }
            if ((int)r.StatusCode == 429) { await Task.Delay(2000 * (i + 1), ct); continue; }
            r.EnsureSuccessStatusCode();
            return JsonNode.Parse(await r.Content.ReadAsStringAsync(ct));
        }
        return null;
    }

    public async Task<bool> TestAsync(CancellationToken ct) { await TokenAsync(ct, fresh: true); return true; }

    /// <summary>TVDB series id from the ids Plex has (tvdb, else imdb/tmdb via TVDB's remote-id search).</summary>
    public async Task<string?> FindAsync(IReadOnlyDictionary<string, string> ids, CancellationToken ct)
    {
        if (ids.TryGetValue("tvdb", out var t) && t.All(char.IsDigit)) return t;
        foreach (var k in new[] { "imdb", "tmdb" })
        {
            if (!ids.TryGetValue(k, out var v)) continue;
            var n = await Get($"/search/remoteid/{Uri.EscapeDataString(v)}", ct);
            foreach (var hit in J.Arr(n, "data"))
                if (J.Str(hit["series"], "id") is string sid) return sid;
        }
        return null;
    }

    /// <summary>Series info + episodes in the given season type (official = aired order, dvd, absolute, alternate, regional).</summary>
    public async Task<SourceShow?> ShowAsync(string id, string order, CancellationToken ct)
    {
        if (!Orders.Contains(order)) order = "official";
        var info = await Get($"/series/{Uri.EscapeDataString(id)}/extended?short=true", ct);
        if (info == null) return null;
        var d = info["data"];
        var eps = new List<SrcEp>();
        for (int page = 0; page < 40; page++)
        {
            var n = await Get($"/series/{Uri.EscapeDataString(id)}/episodes/{order}?page={page}", ct);
            var list = J.Arr(n?["data"], "episodes").ToList();
            foreach (var e in list)
            {
                var s = J.Int(e, "seasonNumber"); var num = J.Int(e, "number");
                if (order == "absolute") { s = 1; num = J.Int(e, "absoluteNumber") is int a && a > 0 ? a : num; }
                if (s is not >= 0 || num is not > 0) continue;   // 2.4.0: season 0 = specials
                eps.Add(new SrcEp { S = s.Value, E = num.Value, Title = J.Str(e, "name"), Air = J.Date(J.Str(e, "aired")) });
            }
            if (list.Count == 0 || J.Str(n?["links"], "next") == null) break;
        }
        eps = eps.GroupBy(e => (e.S, e.E)).Select(g => g.First()).OrderBy(e => e.S).ThenBy(e => e.E).ToList();
        // 2.5.0: TVDB sends episode titles in the show's original language (Japanese for most anime). Ask for the English
        // list too and use its title wherever there is one; episodes with no English title keep the original.
        if (J.Str(d, "originalLanguage") is string lang && lang != "eng" && eps.Count > 0)
        {
            try
            {
                var en = new Dictionary<(int, int), string>();
                for (int page = 0; page < 40; page++)
                {
                    var n = await Get($"/series/{Uri.EscapeDataString(id)}/episodes/{order}/eng?page={page}", ct);
                    var list = J.Arr(n?["data"], "episodes").ToList();
                    foreach (var e in list)
                    {
                        var s = J.Int(e, "seasonNumber"); var num = J.Int(e, "number");
                        if (order == "absolute") { s = 1; num = J.Int(e, "absoluteNumber") is int a && a > 0 ? a : num; }
                        if (s is >= 0 && num is > 0 && J.Str(e, "name") is { Length: > 0 } nm && !LooksForeign(nm)) en.TryAdd((s.Value, num.Value), nm);
                    }
                    if (list.Count == 0 || J.Str(n?["links"], "next") == null) break;
                }
                foreach (var e in eps) if (en.TryGetValue((e.S, e.E), out var nm)) e.Title = nm;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { /* no English list: keep the original titles */ }
        }
        var first = J.Str(d, "firstAired");
        var imdb = J.Arr(d, "remoteIds").FirstOrDefault(r => J.Str(r, "sourceName")?.Contains("IMDB", StringComparison.OrdinalIgnoreCase) == true);
        var tmdb = J.Arr(d, "remoteIds").FirstOrDefault(r => J.Str(r, "sourceName")?.Contains("TheMovieDB", StringComparison.OrdinalIgnoreCase) == true);
        return new SourceShow("TVDB", id, J.Str(d?["status"], "name"), J.Str(d?["originalNetwork"], "name") ?? J.Str(d?["latestNetwork"], "name"), eps,
            J.Str(imdb, "id"), J.Str(tmdb, "id"), J.Str(d, "name"), first is { Length: >= 4 } && int.TryParse(first[..4], out var y) ? y : null);
    }

    /// <summary>TVDB's "English" list can still carry the original title when no translation exists: mostly CJK script.</summary>
    static bool LooksForeign(string s) => s.Count(ch => ch >= 0x3040 && ch <= 0x30FF || ch >= 0x4E00 && ch <= 0x9FFF || ch >= 0xAC00 && ch <= 0xD7AF) * 2 > s.Length;

    public async Task<List<ShowHit>> SearchAsync(string q, CancellationToken ct)
    {
        var n = await Get($"/search?query={Uri.EscapeDataString(q)}&type=series&limit=20", ct);
        return J.Arr(n, "data").Where(r => (J.Str(r, "tvdb_id") ?? J.Str(r, "id")) != null).Select(r =>
        {
            var id = J.Str(r, "tvdb_id") ?? (J.Str(r, "id") ?? "").Replace("series-", "");
            var eng = J.Str(r["translations"], "eng");
            var ov = J.Str(r["overviews"], "eng") ?? (eng != null || J.Str(r, "primary_language") == "eng" ? J.Str(r, "overview") : null) ?? J.Str(r, "overview");
            var (name, noEng, orig) = TitleMatch.TvdbTitle(J.Str(r, "name"), eng, J.Str(r, "primary_language"));
            return new ShowHit("TVDB", id, name, J.Str(r, "year") is string ys && int.TryParse(ys, out var y) ? y : null,
                J.Str(r, "network"), J.Str(r, "status"), J.Str(r, "image_url") ?? J.Str(r, "thumbnail"), ov is { Length: > 220 } ? ov[..220] + "…" : ov, id, null, noEng, orig);
        }).Where(h => h.Id.All(char.IsDigit) && h.Id.Length > 0).Take(20).ToList();
    }
}
