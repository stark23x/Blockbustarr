// Mediarr test runner. Starts fake Plex / TVMaze / TMDB servers (from fixtures), runs a refresh, then checks the
// data and the security rules over real HTTP. "serve" keeps the server running afterwards (for UI screenshots).
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mediarr.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

var serve = args.Contains("serve");
var fx = Path.Combine(AppContext.BaseDirectory, "fixtures");
if (!Directory.Exists(fx)) fx = Path.Combine(Directory.GetCurrentDirectory(), "fixtures");
int fails = 0, passes = 0;
void Check(bool ok, string what) { if (ok) passes++; else { fails++; Console.WriteLine("FAIL: " + what); } }

var today = DateTime.Today.ToString("yyyy-MM-dd");
const string Token = "test-plex-token", Key = "test-tmdb-key", Password = "correct horse battery";

// ------------------------------------------------------------------ fixtures
var shows = Directory.GetFiles(Path.Combine(fx, "shows"), "*.json").OrderBy(f => f)
    .Select(f => JsonNode.Parse(File.ReadAllText(f))!).ToList();
// ECW on TNN goes last (keeps the other shows' indices stable). Plex splits it by year (1999 = S01, 2000 = S02);
// TVMaze has 52 + 7. Every episode is in Plex, so nothing should be missing.
var ecw = shows.First(x => x["id"]!.GetValue<int>() == 25029); shows.Remove(ecw); shows.Add(ecw);
// ECW Hardcore TV (1993–2000) goes second to last. Plex has only 1996–2000, numbered like TVDB (one 1997 episode sits in 1998),
// with air dates 3 days later than TVMaze's (syndication).
var hc = shows.First(x => x["id"]!.GetValue<int>() == 25028); shows.Remove(hc); shows.Insert(shows.Count - 1, hc);
var plexShows = new JsonArray(); var plexEps = new JsonArray(); var thumbMap = new Dictionary<string, string>();
var poster235 = new Dictionary<string, string>();   // 2.3.5 test switches: "transcode" / "original" → "down" or "slow"
int expectedMissing = 0; int hcHave = 0; var expectedSize = new Dictionary<string, long>();
for (int i = 0; i < shows.Count; i++)
{
    var s = shows[i]; var rk = (1000 + i).ToString(); var tvmazeId = s["id"]!.ToString();
    thumbMap[rk] = tvmazeId;
    var guids = new JsonArray(new JsonObject { ["id"] = $"tvdb://{s["externals"]!["thetvdb"]}" }, new JsonObject { ["id"] = $"imdb://{s["externals"]!["imdb"]}" });
    plexShows.Add(new JsonObject { ["ratingKey"] = rk, ["title"] = s["name"]!.ToString(), ["year"] = int.Parse(s["premiered"]!.ToString()[..4]), ["thumb"] = $"/library/metadata/{rk}/thumb/1", ["Guid"] = guids, ["addedAt"] = 1700000000L + i * 86400L });
    var aired = s["_embedded"]!["episodes"]!.AsArray()
        .Where(e => e!["number"] != null && e["season"]!.GetValue<int>() > 0 && e["airdate"]?.ToString() is { Length: 10 } a && string.CompareOrdinal(a, today) < 0).ToList();
    var drop = new HashSet<JsonNode?>();
    if (s == hc)
    {
        var eps = aired.Where(e => string.CompareOrdinal(e!["airdate"]!.ToString(), "1996") >= 0).OrderBy(e => e!["airdate"]!.ToString()).ToList();
        var bySeason = eps.GroupBy(e => e!["airdate"]!.ToString()[..4]).ToDictionary(g => g.Key, g => g.ToList());
        var last97 = bySeason["1997"].Last(); bySeason["1997"].Remove(last97); bySeason["1998"].Insert(0, last97);
        foreach (var (yr, list) in bySeason)
            for (int k = 0; k < list.Count; k++)
                plexEps.Add(new JsonObject { ["grandparentRatingKey"] = rk, ["parentIndex"] = int.Parse(yr) - 1992, ["index"] = k + 1,
                    ["originallyAvailableAt"] = DateOnly.Parse(list[k]!["airdate"]!.ToString()).AddDays(3).ToString("yyyy-MM-dd") });
        hcHave = eps.Count; expectedMissing += aired.Count - eps.Count; expectedSize[rk] = 0; continue;
    }
    if (s == ecw)
    {
        int n99 = 0, n00 = 0;
        foreach (var e in aired)
        {
            var a = e!["airdate"]!.ToString(); var y99 = a.StartsWith("1999");
            plexEps.Add(new JsonObject { ["grandparentRatingKey"] = rk, ["parentIndex"] = y99 ? 1 : 2, ["index"] = y99 ? ++n99 : ++n00, ["originallyAvailableAt"] = a });
        }
        expectedSize[rk] = 0; continue;
    }
    if (i % 3 == 0) foreach (var e in aired.TakeLast(2)) drop.Add(e);
    if (i % 5 == 1 && aired.FirstOrDefault(e => e!["season"]!.GetValue<int>() == 1 && e["number"]!.GetValue<int>() == 3) is JsonNode d) drop.Add(d);
    expectedMissing += drop.Count;
    int partId = 0;
    foreach (var e in aired.Where(e => !drop.Contains(e)))
    {
        var se = e!["season"]!.GetValue<int>(); var ep = e["number"]!.GetValue<int>();
        // Show 2: S01E01 and S01E02 share one file (a double episode) — size must be counted once.
        var pid = i == 2 && se == 1 && ep == 2 ? (i * 1000 + partId) : (i * 1000 + ++partId);
        var media = new JsonArray(new JsonObject { ["videoResolution"] = i % 4 == 0 ? "4k" : "1080", ["Part"] = new JsonArray(new JsonObject { ["id"] = pid, ["size"] = 1_000_000_000L, ["file"] = $"W:\\TV\\Show {i}\\Show {i} - S{se:00}E{ep:00}.mkv" }) });
        // Show 3: S01E01 has a second, 720p copy (two files on one episode).
        if (i == 3 && se == 1 && ep == 1) media.Add(new JsonObject { ["videoResolution"] = "720", ["Part"] = new JsonArray(new JsonObject { ["id"] = 99003, ["size"] = 500_000_000L }) });
        plexEps.Add(new JsonObject { ["grandparentRatingKey"] = rk, ["parentIndex"] = se, ["index"] = ep, ["originallyAvailableAt"] = e["airdate"]!.ToString(), ["Media"] = media });
    }
    expectedSize[rk] = 1_000_000_000L * partId + (i == 3 ? 500_000_000L : 0);
    if (i == 1) plexEps.Add(new JsonObject { ["grandparentRatingKey"] = rk, ["parentIndex"] = 1, ["index"] = 99 });   // an "extra"
}
plexShows.Add(new JsonObject { ["ratingKey"] = "1999", ["title"] = "Family Videos", ["year"] = 2010, ["Guid"] = new JsonArray() });
// Guidance: only TVDB has the 27-episode version (6 + 11 + 10). TVMaze/TMDB don't know it in these fakes.
var guidance = new List<(int S, int E, string Air)>();
{ var gStart = new DateOnly(2015, 10, 19); int[] counts = { 6, 11, 10 };
  for (int si = 0; si < 3; si++) for (int e = 1; e <= counts[si]; e++) guidance.Add((si + 1, e, gStart.AddDays(si * 400 + e).ToString("yyyy-MM-dd"))); }
plexShows.Add(new JsonObject { ["ratingKey"] = "1997", ["title"] = "Guidance", ["year"] = 2015, ["thumb"] = "/library/metadata/1997/thumb/1",
    ["Guid"] = new JsonArray(new JsonObject { ["id"] = "tvdb://315122" }, new JsonObject { ["id"] = "imdb://tt5637544" }) });
foreach (var g in guidance) plexEps.Add(new JsonObject { ["grandparentRatingKey"] = "1997", ["parentIndex"] = g.S, ["index"] = g.E, ["originallyAvailableAt"] = g.Air });

// TMDB movies/collections
var cols = new Dictionary<int, (string Name, (int Id, string Title, string Date)[] Parts)>
{
    [264] = ("Back to the Future Collection", new[] { (105, "Back to the Future", "1985-07-03"), (165, "Back to the Future Part II", "1989-11-22"), (196, "Back to the Future Part III", "1990-05-25") }),
    [119] = ("The Lord of the Rings Collection", new[] { (120, "The Fellowship of the Ring", "2001-12-18"), (121, "The Two Towers", "2002-12-18"), (122, "The Return of the King", "2003-12-17") }),
    [726871] = ("Dune Collection", new[] { (438631, "Dune", "2021-09-15"), (693134, "Dune: Part Two", "2024-02-27"), (1170608, "Dune: Part Three", DateTime.Today.AddDays(30).ToString("yyyy-MM-dd")) }),
    [10194] = ("Toy Story Collection", new[] { (862, "Toy Story", "1995-10-30"), (863, "Toy Story 2", "1999-10-30"), (10193, "Toy Story 3", "2010-06-16"), (301528, "Toy Story 4", "2019-06-19"), (1084244, "Toy Story 5", "2026-06-17") }),
    [87096] = ("Avatar Collection", new[] { (19995, "Avatar", "2009-12-15"), (76600, "Avatar: The Way of Water", "2022-12-14"), (83533, "Avatar: Fire and Ash", "2025-12-17"), (216527, "Avatar 4", "2029-12-19") }),
    [2344] = ("The Matrix Collection", new[] { (603, "The Matrix", "1999-03-30"), (604, "The Matrix Reloaded", "2003-05-15"), (605, "The Matrix Revolutions", "2003-11-05"), (624860, "The Matrix Resurrections", "2021-12-16") }),
};
var movieCol = cols.SelectMany(c => c.Value.Parts.Select(p => (p.Id, Col: c.Key))).ToDictionary(x => x.Id, x => x.Col);
var owned = new[] { 105, 165, 120, 121, 122, 438631, 693134, 862, 863, 10193, 19995, 76600, 603, 604, 605, 624860, 329865, 872585 };
var titles = cols.SelectMany(c => c.Value.Parts).ToDictionary(p => p.Id, p => (p.Title, p.Date));
titles[329865] = ("Arrival", "2016-11-10"); titles[872585] = ("Oppenheimer", "2023-07-19");
var plexMovies = new JsonArray();
int movieMetaCalls = 0;
foreach (var (id, n) in owned.Select((id, n) => (id, n)))
    plexMovies.Add(new JsonObject { ["ratingKey"] = (5000 + n).ToString(), ["title"] = titles[id].Title, ["year"] = int.Parse(titles[id].Date[..4]), ["addedAt"] = 1710000000L + n * 3600L,
        ["Guid"] = new JsonArray(new JsonObject { ["id"] = $"tmdb://{id}" }, new JsonObject { ["id"] = $"imdb://tt{id:0000000}" }),
        ["Media"] = new JsonArray((n % 3) switch
        {
            // 1.11.0: Dolby Vision with HDR10 fallback, plain 1080p H.264, and 4K HDR10
            0 => new JsonObject { ["videoResolution"] = "4k", ["videoCodec"] = "hevc", ["videoProfile"] = "main 10",
                ["Part"] = new JsonArray(new JsonObject { ["id"] = 90000 + n, ["size"] = (n + 1) * 2_000_000_000L, ["file"] = $"W:\\Movies\\{titles[id].Title}\\{titles[id].Title}" + (n == 4 ? ".avi" : ".mkv"),
                    ["Stream"] = new JsonArray(new JsonObject { ["streamType"] = 1, ["DOVIPresent"] = true, ["colorTrc"] = "smpte2084" }) }) },
            1 => new JsonObject { ["videoResolution"] = "1080", ["videoCodec"] = "h264", ["videoProfile"] = "high",
                ["Part"] = new JsonArray(new JsonObject { ["id"] = 90000 + n, ["size"] = (n + 1) * 2_000_000_000L, ["file"] = $"W:\\Movies\\{titles[id].Title}\\{titles[id].Title}" + (n == 4 ? ".avi" : ".mkv"),
                    ["Stream"] = new JsonArray(new JsonObject { ["streamType"] = 1, ["colorTrc"] = "bt709" }) }) },
            _ => new JsonObject { ["videoResolution"] = "4k", ["videoCodec"] = "hevc", ["videoProfile"] = "main 10",
                ["Part"] = new JsonArray(new JsonObject { ["id"] = 90000 + n, ["size"] = (n + 1) * 2_000_000_000L, ["file"] = $"W:\\Movies\\{titles[id].Title}\\{titles[id].Title}" + (n == 4 ? ".avi" : ".mkv"),
                    ["Stream"] = new JsonArray(new JsonObject { ["streamType"] = 1, ["colorTrc"] = "smpte2084" }) }) }
        }) });
plexMovies.Add(new JsonObject { ["ratingKey"] = "5999", ["title"] = "Home Video 2003", ["year"] = 2003, ["Guid"] = new JsonArray() });
plexMovies.Add(new JsonObject { ["ratingKey"] = "5998", ["title"] = "Jaws", ["year"] = 1975, ["Guid"] = new JsonArray(new JsonObject { ["id"] = "tmdb://603" }) });   // Plex matched it wrong

// ------------------------------------------------------------------ fake services
static WebApplication Fake(int port, Action<WebApplication> map)
{
    var b = WebApplication.CreateBuilder(); b.Logging.ClearProviders();
    b.WebHost.UseUrls($"http://127.0.0.1:{port}");
    var a = b.Build(); map(a); a.StartAsync().Wait(); return a;
}
// 1.11.0: show 1002's folder, as Plex (on the server) sees it
plexShows.First(x => x!["ratingKey"]!.ToString() == "1002")!["Location"] = new JsonArray(new JsonObject { ["path"] = "W:\\TV\\Silo (2023)" });
// 1.9.0: show 1005 has one episode that the bulk episode list leaves out (as a shifted batch would); allLeaves has it.
{
    var e5 = plexEps.Where(e => e!["grandparentRatingKey"]!.ToString() == "1005").ToList();
    plexShows.First(x => x!["ratingKey"]!.ToString() == "1005")!["leafCount"] = e5.Count;
    e5[0]!["_dropBulk"] = true;
}
// 1.14.0: Plex summaries and your star ratings
plexShows.First(x => x!["ratingKey"]!.ToString() == "1003")!["summary"] = "Plex's own summary for Reacher.";
plexShows.First(x => x!["ratingKey"]!.ToString() == "1003")!["userRating"] = 7.0;
plexMovies.First(x => x!["ratingKey"]!.ToString() == "5000")!["summary"] = "Plex's own summary for this movie.";
plexMovies.First(x => x!["ratingKey"]!.ToString() == "5000")!["userRating"] = 8.0;
var rateCalls = new List<string>();
// 1.14.0: upcoming releases on the fake TMDB (dates relative to today)
string Ahead(int days) => DateTime.Today.AddDays(days).ToString("yyyy-MM-dd");
var upMovies = new Dictionary<int, JsonObject>
{
    [900001] = new() { ["id"] = 900001, ["title"] = "Future Blockbuster", ["original_title"] = "Future Blockbuster", ["original_language"] = "en", ["popularity"] = 100.0, ["overview"] = "A big one.",
        ["release_date"] = Ahead(20), ["genres"] = new JsonArray(new JsonObject { ["name"] = "Action" }),
        ["release_dates"] = new JsonObject { ["results"] = new JsonArray(new JsonObject { ["iso_3166_1"] = "US", ["release_dates"] = new JsonArray(
            new JsonObject { ["type"] = 3, ["release_date"] = Ahead(20) + "T00:00:00.000Z" }, new JsonObject { ["type"] = 4, ["release_date"] = Ahead(60) + "T00:00:00.000Z" }) }) },
        ["watch/providers"] = new JsonObject { ["results"] = new JsonObject { ["US"] = new JsonObject { ["flatrate"] = new JsonArray(new JsonObject { ["provider_name"] = "Netflix" }) } } } },
    [900002] = new() { ["id"] = 900002, ["title"] = "Small Indie", ["original_language"] = "en", ["popularity"] = 1.0, ["release_date"] = Ahead(10), ["genres"] = new JsonArray(new JsonObject { ["name"] = "Drama" }) },
    [900003] = new() { ["id"] = 900003, ["title"] = "Japanese Film", ["original_title"] = "日本の映画", ["original_language"] = "ja", ["popularity"] = 50.0, ["release_date"] = Ahead(30) },
};
var upTv = new Dictionary<int, JsonObject>
{
    [910001] = new() { ["id"] = 910001, ["name"] = "New Series", ["original_language"] = "en", ["popularity"] = 40.0, ["first_air_date"] = Ahead(15),
        ["networks"] = new JsonArray(new JsonObject { ["name"] = "HBO" }), ["genres"] = new JsonArray(new JsonObject { ["name"] = "Sci-Fi & Fantasy" }) },
    [910002] = new() { ["id"] = 910002, ["name"] = "Returning Show", ["original_language"] = "en", ["popularity"] = 30.0, ["first_air_date"] = "2020-01-01",
        ["next_episode_to_air"] = new JsonObject { ["season_number"] = 3, ["episode_number"] = 1, ["air_date"] = Ahead(40) }, ["networks"] = new JsonArray(new JsonObject { ["name"] = "Netflix" }),
        ["overview"] = "A returning show.", ["number_of_seasons"] = 2, ["status"] = "Returning Series",
        ["seasons"] = new JsonArray(new JsonObject { ["season_number"] = 0, ["name"] = "Specials", ["episode_count"] = 1 },
            new JsonObject { ["season_number"] = 1, ["name"] = "Season 1", ["episode_count"] = 8, ["air_date"] = "2020-01-01" },
            new JsonObject { ["season_number"] = 2, ["name"] = "Season 2", ["episode_count"] = 8, ["air_date"] = "2022-01-01" }),
        ["external_ids"] = new JsonObject { ["imdb_id"] = "tt9100002", ["tvdb_id"] = 4100002 } },
    [910003] = new() { ["id"] = 910003, ["name"] = "Running Show", ["original_language"] = "en", ["popularity"] = 20.0, ["first_air_date"] = "2020-01-01",
        ["next_episode_to_air"] = new JsonObject { ["season_number"] = 2, ["episode_number"] = 5, ["air_date"] = Ahead(3) } },
};
JsonObject MC(JsonObject inner) => new() { ["MediaContainer"] = inner };
var plex = Fake(32499, a =>
{
    a.Use(async (c, next) => { if (c.Request.Headers["X-Plex-Token"] != Token) { c.Response.StatusCode = 401; return; } await next(); });
    a.MapGet("/", () => MC(new JsonObject { ["friendlyName"] = "Test Plex" }).ToJsonString());
    a.MapPut("/:/rate", (string key, string identifier, string rating) => { lock (rateCalls) rateCalls.Add($"{key}={rating}"); return Results.Ok(); });
    a.MapGet("/library/sections", () => MC(new JsonObject { ["Directory"] = new JsonArray(
        new JsonObject { ["key"] = "1", ["title"] = "TV Shows", ["type"] = "show" }, new JsonObject { ["key"] = "2", ["title"] = "Movies", ["type"] = "movie" }) }).ToJsonString());
    a.MapGet("/library/sections/{k}/all", (string k, int type) =>
    {
        var arr = type switch { 2 => plexShows, 4 => new JsonArray(plexEps.Where(e => e!["_dropBulk"] == null).Select(e => e!.DeepClone()).ToArray()), 1 => plexMovies, _ => new JsonArray() };
        return MC(new JsonObject { ["totalSize"] = arr.Count, ["Metadata"] = arr.DeepClone() }).ToJsonString();
    });
    a.MapGet("/library/metadata/{rk}", (string rk) =>
    {
        var item = plexShows.Concat(plexMovies).FirstOrDefault(x => x!["ratingKey"]!.ToString() == rk);
        if (rk.StartsWith("5")) Interlocked.Increment(ref movieMetaCalls);
        return item == null ? Results.NotFound() : Results.Text(MC(new JsonObject { ["Metadata"] = new JsonArray(item.DeepClone()) }).ToJsonString(), "application/json");
    });
    a.MapGet("/library/metadata/{rk}/allLeaves", (string rk) =>
    {
        var leaves = new JsonArray(plexEps.Where(e => e!["grandparentRatingKey"]!.ToString() == rk).Select(e => e!.DeepClone()).ToArray());
        return Results.Text(MC(new JsonObject { ["totalSize"] = leaves.Count, ["Metadata"] = leaves }).ToJsonString(), "application/json");
    });
    a.MapGet("/library/metadata/{rk}/thumb/{v}", (string rk, string v) =>   // Plex's stored artwork (2.3.5 fallback)
        poster235.GetValueOrDefault("original") == "down" ? Results.StatusCode(500)
        : Results.Bytes(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4 }, "image/png"));
    a.MapGet("/photo/:/transcode", async (string url) =>
    {
        if (poster235.GetValueOrDefault("transcode") == "down") return Results.StatusCode(503);
        if (poster235.GetValueOrDefault("transcode") == "slow") await Task.Delay(25000);
        var rk = url.Split('/')[3];
        return thumbMap.TryGetValue(rk, out var tm) && File.Exists(Path.Combine(fx, "img", tm + ".jpg"))
            ? Results.File(Path.Combine(fx, "img", tm + ".jpg"), "image/jpeg") : Results.NotFound();
    });
});
var tvmaze = Fake(32497, a =>
{
    a.MapGet("/lookup/shows", (string? thetvdb, string? imdb) =>
    {
        var s = shows.FirstOrDefault(x => x["externals"]!["thetvdb"]?.ToString() == thetvdb || (imdb != null && x["externals"]!["imdb"]?.ToString() == imdb));
        return s == null ? Results.NotFound() : Results.Text(new JsonObject { ["id"] = s["id"]!.GetValue<int>(), ["name"] = s["name"]!.ToString() }.ToJsonString(), "application/json");
    });
    a.MapGet("/search/shows", (string q) => Results.Text(new JsonArray(shows.Where(x => x["name"]!.ToString().Contains(q, StringComparison.OrdinalIgnoreCase))
        .Select(x => (JsonNode)new JsonObject { ["score"] = 1, ["show"] = x.DeepClone().AsObject() }).ToArray()).ToJsonString(), "application/json"));
    a.MapGet("/shows/{id}", (string id) => File.Exists(Path.Combine(fx, "shows", id + ".json"))
        ? Results.Text(File.ReadAllText(Path.Combine(fx, "shows", id + ".json")), "application/json") : Results.NotFound());
});
// 1.13.0: a file Plex has for show 1004 that isn't attached to a numbered episode
plexEps.Add(new JsonObject { ["grandparentRatingKey"] = "1004", ["title"] = "HARDCORE TV 165", ["originallyAvailableAt"] = "1996-06-18",
    ["Media"] = new JsonArray(new JsonObject { ["Part"] = new JsonArray(new JsonObject { ["id"] = 99777, ["size"] = 500_000_000L, ["file"] = "W:\\TV\\Show 4\\HARDCORE TV 165 1996-06-18.mkv" }) }) });
// 1.13.0: stand-in for IMDb's dataset downloads (filled in later, once we know show 1002's episode titles)
byte[] imdbEpisodes = Array.Empty<byte>(), imdbBasics = Array.Empty<byte>();
int imdbDownloads = 0;
static byte[] Gz(string text) { using var ms = new MemoryStream(); using (var gz = new System.IO.Compression.GZipStream(ms, System.IO.Compression.CompressionLevel.Fastest)) { var b = System.Text.Encoding.UTF8.GetBytes(text); gz.Write(b); } return ms.ToArray(); }
var imdbFake = Fake(32495, a =>
{
    a.MapGet("/title.episode.tsv.gz", () => { Interlocked.Increment(ref imdbDownloads); return Results.Bytes(imdbEpisodes, "application/gzip"); });
    a.MapGet("/title.basics.tsv.gz", () => Results.Bytes(imdbBasics, "application/gzip"));
});
const string TvdbKey = "test-tvdb-key", TvdbTok = "tvdb-token-1";
var tvdbLogins = 0;
var tvdbJapanese = false;   // 2.5.0 test switch: Guidance pretends to be a Japanese show
var tvdb = Fake(32496, a =>
{
    a.MapPost("/v4/login", async (HttpContext c) =>
    {
        var b = JsonNode.Parse(await new StreamReader(c.Request.Body).ReadToEndAsync());
        if (b?["apikey"]?.ToString() != TvdbKey) return Results.Text("{\"status\":\"failure\"}", "application/json", statusCode: 401);
        tvdbLogins++;
        return Results.Text(new JsonObject { ["data"] = new JsonObject { ["token"] = TvdbTok } }.ToJsonString(), "application/json");
    });
    a.Use(async (c, next) => { if (c.Request.Path.StartsWithSegments("/v4/login")) { await next(); return; } if (c.Request.Headers.Authorization != "Bearer " + TvdbTok) { c.Response.StatusCode = 401; return; } await next(); });
    a.MapGet("/v4/series/{id}/extended", (string id) => id != "315122" ? Results.NotFound() : Results.Text(new JsonObject { ["data"] = new JsonObject {
        ["name"] = "Guidance", ["firstAired"] = "2015-10-19", ["status"] = new JsonObject { ["name"] = "Ended" }, ["originalNetwork"] = new JsonObject { ["name"] = "go90" },
        ["originalLanguage"] = tvdbJapanese ? "jpn" : "eng",
        ["remoteIds"] = new JsonArray(new JsonObject { ["id"] = "tt5637544", ["sourceName"] = "IMDB" }) } }.ToJsonString(), "application/json"));
    a.MapGet("/v4/series/{id}/episodes/{order}/{lang}", (string id, string order, string lang, int page) =>   // 2.5.0: translated list
    {
        if (id != "315122" || lang != "eng") return Results.NotFound();
        var eps = new JsonArray();
        if (page == 0)
            foreach (var (g, i) in guidance.Select((g, i) => (g, i)))
                eps.Add(new JsonObject { ["seasonNumber"] = g.S, ["number"] = g.E, ["aired"] = g.Air,
                    ["name"] = i == 0 ? "ガイダンス" : i == 1 ? null : $"English {g.S}.{g.E}" });   // 1st: no translation (original script), 2nd: none at all
        return Results.Text(new JsonObject { ["data"] = new JsonObject { ["episodes"] = eps }, ["links"] = new JsonObject { ["next"] = null } }.ToJsonString(), "application/json");
    });
    a.MapGet("/v4/series/{id}/episodes/{order}", (string id, string order, int page) =>
    {
        if (id != "315122") return Results.NotFound();
        var eps = new JsonArray();
        if (page == 0)
            foreach (var (g, i) in guidance.Select((g, i) => (g, i)))
                eps.Add(order == "dvd"
                    ? new JsonObject { ["seasonNumber"] = 1, ["number"] = i + 1, ["name"] = $"Part {i + 1}", ["aired"] = DateOnly.Parse(g.Air).AddDays(60).ToString("yyyy-MM-dd") }   // DVD: one season, other dates
                    : new JsonObject { ["seasonNumber"] = g.S, ["number"] = g.E, ["name"] = tvdbJapanese ? $"第{g.E}話" : $"Episode {g.S}.{g.E}", ["aired"] = g.Air });
        return Results.Text(new JsonObject { ["data"] = new JsonObject { ["episodes"] = eps }, ["links"] = new JsonObject { ["next"] = null } }.ToJsonString(), "application/json");
    });
    a.MapGet("/v4/search", (string query) => Results.Text(new JsonObject { ["data"] = new JsonArray(new JsonObject { ["tvdb_id"] = "315122", ["name"] = "Guidance", ["year"] = "2015",
        ["image_url"] = "https://artworks.thetvdb.com/banners/posters/315122-1.jpg", ["network"] = "go90" },
        new JsonObject { ["tvdb_id"] = "267440", ["name"] = "進撃の巨人", ["year"] = "2013", ["primary_language"] = "jpn",
            ["translations"] = new JsonObject { ["eng"] = "Attack on Titan", ["jpn"] = "進撃の巨人" } },
        new JsonObject { ["tvdb_id"] = "79830", ["name"] = "무한도전", ["year"] = "2005", ["primary_language"] = "kor" }) }.ToJsonString(), "application/json"));
    a.MapGet("/v4/search/remoteid/{rid}", (string rid) => Results.Text("{\"data\":[]}", "application/json"));
});
var tmdb = Fake(32498, a =>
{
    a.Use(async (c, next) => { if (c.Request.Query["api_key"] != Key) { c.Response.StatusCode = 401; return; } await next(); });
    a.MapGet("/3/configuration", () => "{}");
    a.MapGet("/3/search/movie", (string query) => Results.Text(new JsonObject { ["results"] = new JsonArray(titles.Where(t => t.Value.Title.Contains(query, StringComparison.OrdinalIgnoreCase))
        .Select(t => (JsonNode)new JsonObject { ["id"] = t.Key, ["title"] = t.Value.Title, ["release_date"] = t.Value.Date }).ToArray()) }.ToJsonString(), "application/json"));
    a.MapGet("/3/search/tv", (string query) => Results.Text("{\"results\":[{\"id\":95396,\"name\":\"Severance\",\"first_air_date\":\"2022-02-17\",\"poster_path\":\"/abc.jpg\"}]}", "application/json"));
    a.MapGet("/3/find/{id}", (string id, string external_source) =>
        Results.Text(new JsonObject { ["tv_results"] = new JsonArray(new JsonObject { ["id"] = 777000 + (int.TryParse(id, out var x) ? x % 1000 : 1) }), ["movie_results"] = new JsonArray() }.ToJsonString(), "application/json"));
    a.MapGet("/3/discover/movie", (string with_original_language, string? region) =>
        Results.Text(new JsonObject { ["total_pages"] = 1, ["results"] = new JsonArray((region != null ? new List<JsonObject>() : upMovies.Values.Where(m => m["original_language"]!.ToString() == with_original_language).ToList())
            .Select(m => (JsonNode)new JsonObject { ["id"] = m["id"]!.GetValue<int>() }).ToArray()) }.ToJsonString(), "application/json"));
    a.MapGet("/3/discover/tv", (string with_original_language) =>
        Results.Text(new JsonObject { ["total_pages"] = 1, ["results"] = new JsonArray(upTv.Values.Where(m => m["original_language"]!.ToString() == with_original_language)
            .Select(m => (JsonNode)new JsonObject { ["id"] = m["id"]!.GetValue<int>() }).ToArray()) }.ToJsonString(), "application/json"));
    a.MapGet("/3/tv/{id:int}", (int id) => upTv.TryGetValue(id, out var t) ? Results.Text(t.ToJsonString(), "application/json") : Results.NotFound());
    a.MapGet("/3/movie/{id:int}", (int id) =>
    {
        if (upMovies.TryGetValue(id, out var um)) return Results.Text(um.ToJsonString(), "application/json");
        if (!titles.ContainsKey(id)) return Results.NotFound();
        var o = new JsonObject { ["id"] = id, ["title"] = titles[id].Title, ["release_date"] = titles[id].Date, ["imdb_id"] = $"tt{id:0000000}", ["overview"] = $"TMDB overview {id}", ["poster_path"] = $"/p{id}.jpg" };
        if (movieCol.TryGetValue(id, out var c)) o["belongs_to_collection"] = new JsonObject { ["id"] = c, ["name"] = cols[c].Name, ["poster_path"] = null };
        return Results.Text(o.ToJsonString(), "application/json");
    });
    a.MapGet("/3/collection/{id:int}", (int id) => !cols.TryGetValue(id, out var c) ? Results.NotFound() :
        Results.Text(new JsonObject { ["id"] = id, ["name"] = c.Name, ["parts"] = new JsonArray(c.Parts.Select(p => (JsonNode)new JsonObject { ["id"] = p.Id, ["title"] = p.Title, ["release_date"] = p.Date }).ToArray()) }.ToJsonString(), "application/json"));
});

// ------------------------------------------------------------------ Mediarr
var root = Path.Combine(Path.GetTempPath(), "mediarr-test-" + Guid.NewGuid().ToString("N")[..8]);
var protector = new DpapiProtector();
var settings = new SettingsStore(Path.Combine(root, "roaming"), protector);
settings.Update(s => { s.PlexUrl = "http://127.0.0.1:32499"; settings.SetPlexToken(s, Token); settings.SetTmdbKey(s, Key); settings.SetTvdbKey(s, TvdbKey); s.Port = 47823; });
var log = new Log(Path.Combine(root, "local"));
var lib = new LibraryStore(Path.Combine(root, "local"));
var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
var refresher = new Refresher(settings, lib, http, log, "http://127.0.0.1:32497", "http://127.0.0.1:32498/3", "http://127.0.0.1:32496/v4", "http://127.0.0.1:32495");
MediarrServer server = new MediarrServer(settings, lib, refresher, new CertManager(settings, log), log, new NullBridge(), http, Path.Combine(root, "local"))
{ _tvmazeApiBase = "http://127.0.0.1:32497", _tmdbApiBase = "http://127.0.0.1:32498/3", _tvdbApiBase = "http://127.0.0.1:32496/v4" };
await server.StartAsync();
Check(server.LanRunning, "network listener running: " + server.LanError);

var lanBase = "https://localhost:47823";
HttpClient Client(out CookieContainer jar)
{
    jar = new CookieContainer();
    var hnd = new HttpClientHandler { CookieContainer = jar, AllowAutoRedirect = false, ServerCertificateCustomValidationCallback = (_, _, _, _) => true };
    return new HttpClient(hnd) { Timeout = TimeSpan.FromSeconds(30) };
}
HttpRequestMessage Post(string url, object body, bool header = true, string? origin = null)
{
    var m = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
    if (header) m.Headers.Add("X-Mediarr", "1");
    if (origin != null) m.Headers.Add("Origin", origin);
    return m;
}

// --- local window session
var local = Client(out var localJar);
var launch = server.NewLaunchUrl();
var r = await local.GetAsync(launch);
Check(r.StatusCode == HttpStatusCode.Redirect, "launch URL signs the window in");
Check((await local.GetAsync(launch)).StatusCode == HttpStatusCode.Forbidden, "launch token is single-use");
var sess = await local.GetFromJsonAsync<JsonObject>(server.LocalBaseUrl + "/api/session");
Check(sess!["local"]!.GetValue<bool>(), "window session is local");

// --- LAN before password
var lan = Client(out var lanJar);
r = await lan.SendAsync(Post(lanBase + "/api/login", new { password = "anything" }));
Check(r.StatusCode == HttpStatusCode.Forbidden, "no sign-in before a password is set");
Check((await lan.SendAsync(Post(lanBase + "/api/password", new { password = Password }))).StatusCode == HttpStatusCode.Unauthorized, "can't set password from the network");

r = await local.SendAsync(Post(server.LocalBaseUrl + "/api/password", new { password = "short" }));
Check(r.StatusCode == HttpStatusCode.BadRequest, "short password refused");
r = await local.SendAsync(Post(server.LocalBaseUrl + "/api/password", new { password = Password }));
Check(r.IsSuccessStatusCode, "set password from the window");
Check(settings.Current.PasswordHash!.StartsWith("pbkdf2-sha256$600000$") && !settings.Current.PasswordHash.Contains(Password), "password stored only as PBKDF2 hash");
var settingsFile = File.ReadAllText(Path.Combine(root, "roaming", "settings.json"));
Check(!settingsFile.Contains(Token) && !settingsFile.Contains(Password) && !settingsFile.Contains(TvdbKey), "no plain secrets in settings.json (base64 here; DPAPI on Windows)");

// --- LAN auth
Check((await lan.GetAsync(lanBase + "/api/shows")).StatusCode == HttpStatusCode.Unauthorized, "data needs sign-in");
Check((await lan.GetAsync(lanBase + "/img/plex/1000")).StatusCode == HttpStatusCode.Unauthorized, "posters need sign-in");
Check((await lan.GetAsync(lanBase + "/")).IsSuccessStatusCode, "page shell is public");
r = await lan.SendAsync(Post(lanBase + "/api/login", new { password = Password }));
Check(r.IsSuccessStatusCode, "sign in with the right password");
var setCookie = string.Join(";", r.Headers.GetValues("Set-Cookie")).ToLowerInvariant();
Check(setCookie.Contains("httponly") && setCookie.Contains("secure") && setCookie.Contains("samesite=strict"), "cookie is HttpOnly, Secure, SameSite=Strict: " + setCookie);
Check((await lan.GetAsync(lanBase + "/api/shows")).IsSuccessStatusCode, "signed in can read data");

r = await lan.GetAsync(lanBase + "/api/shows");
var csp = r.Headers.TryGetValues("Content-Security-Policy", out var cv) ? cv.First() : "";
Check(csp.Contains("script-src 'self'") && csp.Contains("frame-ancestors 'none'"), "CSP header");
Check(r.Headers.Contains("X-Content-Type-Options") && r.Headers.Contains("X-Frame-Options") && !r.Headers.Contains("Server"), "security headers, no Server header");

// CSRF
Check((await lan.SendAsync(Post(lanBase + "/api/refresh", new { }, header: false))).StatusCode == HttpStatusCode.Forbidden, "POST without X-Mediarr header refused");
Check((await lan.SendAsync(Post(lanBase + "/api/refresh", new { }, origin: "https://evil.example"))).StatusCode == HttpStatusCode.Forbidden, "POST from another origin refused");

// Remote can't change settings / see secrets
Check((await lan.SendAsync(Post(lanBase + "/api/settings", new { port = 50000 }))).StatusCode == HttpStatusCode.Forbidden, "network user can't change settings");
Check((await lan.SendAsync(Post(lanBase + "/api/password", new { password = "another long password" }))).StatusCode == HttpStatusCode.Forbidden, "network user can't change password");
Check((await lan.SendAsync(Post(lanBase + "/api/firewall", new { }))).StatusCode == HttpStatusCode.Forbidden, "network user can't touch firewall");
Check((await lan.GetAsync(lanBase + "/api/security")).StatusCode == HttpStatusCode.Forbidden, "network user can't see sign-in log");
var rs = await lan.GetStringAsync(lanBase + "/api/settings");
Check(!rs.Contains(Token) && !rs.Contains(Key) && !rs.Contains("pbkdf2") && rs.Contains("\"canEdit\":false"), "settings view has no secrets for network users");
var ls = await local.GetStringAsync(server.LocalBaseUrl + "/api/settings");
Check(!ls.Contains(Token) && !ls.Contains(Key) && !ls.Contains("pbkdf2"), "secrets never sent to the browser, even locally");

// Session binding & host checks
var lanCookie = lanJar.GetCookies(new Uri(lanBase))["mediarr_session"]!.Value;
var cross = new HttpRequestMessage(HttpMethod.Get, server.LocalBaseUrl + "/api/shows"); cross.Headers.Add("Cookie", "mediarr_session=" + lanCookie);
Check((await new HttpClient().SendAsync(cross)).StatusCode == HttpStatusCode.Unauthorized, "network session doesn't work on the window listener");
var localCookie = localJar.GetCookies(new Uri(server.LocalBaseUrl))["mediarr_session"]!.Value;
var cross2 = new HttpRequestMessage(HttpMethod.Get, lanBase + "/api/settings"); cross2.Headers.Add("Cookie", "mediarr_session=" + localCookie);
var plain = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true, UseCookies = false });
Check((await plain.SendAsync(cross2)).StatusCode == HttpStatusCode.Unauthorized, "window session doesn't work from the network");
var rebind = new HttpRequestMessage(HttpMethod.Get, server.LocalBaseUrl + "/"); rebind.Headers.Host = "evil.example";
Check((await new HttpClient().SendAsync(rebind)).StatusCode == HttpStatusCode.BadRequest, "window listener rejects other Host names (DNS rebinding)");
Check((await local.SendAsync(Post(server.LocalBaseUrl + "/api/login", new { password = Password }))).StatusCode == HttpStatusCode.Forbidden, "no password sign-in on the window listener");

// Path tricks
Check((await lan.GetAsync(lanBase + "/img/plex/..%2F..%2Fetc")).StatusCode == HttpStatusCode.NotFound, "poster path traversal");
Check((await lan.GetAsync(lanBase + "/img/tmdb/..%2Fsecret.jpg")).StatusCode == HttpStatusCode.NotFound, "tmdb image path traversal");
Check((await lan.GetAsync(lanBase + "/img/plex/424242")).StatusCode == HttpStatusCode.NotFound, "only library posters are proxied");
Check((await lan.GetAsync(lanBase + "/api/calendar?from=x&to=y")).StatusCode == HttpStatusCode.BadRequest, "calendar validates dates");
var big = new HttpRequestMessage(HttpMethod.Post, lanBase + "/api/refresh") { Content = new StringContent(new string('a', 200_000), System.Text.Encoding.UTF8, "application/json") };
big.Headers.Add("X-Mediarr", "1");
var bigClient = Client(out _);
try { Check((int)(await bigClient.SendAsync(big)).StatusCode >= 400, "oversized request refused"); } catch (HttpRequestException) { passes++; }   // server may also just drop the connection

// ------------------------------------------------------------------ refresh + data
r = await lan.SendAsync(Post(lanBase + "/api/refresh", new { }));
Check(r.IsSuccessStatusCode, "network user can start a refresh");
var sw = System.Diagnostics.Stopwatch.StartNew();
while (true)
{
    await Task.Delay(500);
    var st = await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/status");
    if (!st!["refresh"]!["running"]!.GetValue<bool>()) { Check(st["refresh"]!["error"] == null, "refresh ok: " + st["refresh"]!["error"]); break; }
    if (sw.Elapsed > TimeSpan.FromMinutes(3)) { Check(false, "refresh timed out"); break; }
}
var stats = (await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/status"))!["stats"]!;
Console.WriteLine("stats: " + stats.ToJsonString());
Check(stats["shows"]!.GetValue<int>() == shows.Count + 2, "all shows read");
Check(stats["missingEpisodes"]!.GetValue<int>() == expectedMissing, $"missing episodes {stats["missingEpisodes"]} == {expectedMissing}");
Check(stats["missingMovies"]!.GetValue<int>() == 4, "missing movies = BTTF3, Toy Story 4, Toy Story 5, Avatar 3 (got " + stats["missingMovies"] + ")");
Check(stats["collections"]!.GetValue<int>() == 6, "6 collections");
var showList = await lan.GetFromJsonAsync<JsonArray>(lanBase + "/api/shows");
Check(showList!.Any(s => s!["title"]!.ToString() == "Family Videos" && s["error"] != null), "show without ids is flagged");
var det = await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/shows/1001");
Check(det!["extras"]!.AsArray().Any(e => e!["e"]!.GetValue<int>() == 99), "extra Plex episode reported");
var calItems = await lan.GetFromJsonAsync<JsonArray>(lanBase + $"/api/calendar?from={DateTime.Today:yyyy-MM-dd}&to={DateTime.Today.AddDays(60):yyyy-MM-dd}");
Check(calItems!.Any(i => i!["title"]!.ToString() == "Dune: Part Three" && i["state"]!.ToString() == "upcoming"), "Dune Part Three on the calendar as upcoming");
var cl = await lan.GetFromJsonAsync<JsonArray>(lanBase + "/api/collections");
var toy = cl!.First(c => c!["id"]!.GetValue<int>() == 10194)!;
Check(toy["missing"]!.GetValue<int>() == 2, "Toy Story missing 2");
var img = await lan.GetAsync(lanBase + "/img/plex/1000");
if (Directory.Exists(Path.Combine(fx, "img")))   // poster images aren't in the public repo
    Check(img.IsSuccessStatusCode && img.Content.Headers.ContentType!.MediaType == "image/jpeg", "poster served from Plex");
else Check(img.IsSuccessStatusCode && img.Content.Headers.ContentType!.MediaType == "image/png", "no fixture posters: Plex's stored artwork is used (2.3.5 fallback)");

static async Task<JsonArray> showListPre(HttpClient c) => (await c.GetFromJsonAsync<JsonArray>("https://localhost:47823/api/shows"))!;

// 1.2: different season split matched by air date
var ecwKey = (1000 + shows.Count - 1).ToString();
var ecwDet = await lan.GetFromJsonAsync<JsonObject>(lanBase + $"/api/shows/{ecwKey}");
Check(ecwDet!["summary"]!["missing"]!.GetValue<int>() == 0 && ecwDet["summary"]!["have"]!.GetValue<int>() == 59, $"ECW on TNN: all 59 matched by air date (have {ecwDet["summary"]!["have"]}, missing {ecwDet["summary"]!["missing"]})");
Check(ecwDet["extras"]!.AsArray().Count == 0, "ECW: no Plex episodes left over");
Check(ecwDet["seasons"]!.AsArray().SelectMany(x => x!["episodes"]!.AsArray()).Any(e => e!["plex"]?.ToString() == "S02E01"), "ECW: Plex numbering shown where it differs");
Check(ecwDet["summary"]!["sourceTitle"]!.ToString() == "ECW on TNN" && !ecwDet["summary"]!["suspect"]!.GetValue<bool>(), "matched title saved, not flagged");

// 1.2: manual match
var hits = await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/search/shows?q=Severance");
Check(hits!["results"]!.AsArray().Any(h => h!["source"]!.ToString() == "TVMaze"), "search finds TVMaze results");
var wrongKey = "1000"; var wrongBefore = (await lan.GetFromJsonAsync<JsonObject>(lanBase + $"/api/shows/{wrongKey}"))!["summary"]!;
Check((await lan.SendAsync(Post(lanBase + $"/api/shows/{wrongKey}/match", new { source = "TVMaze", id = "../x" }))).StatusCode == HttpStatusCode.BadRequest, "match id validated");
r = await lan.SendAsync(Post(lanBase + $"/api/shows/{wrongKey}/match", new { source = "TVMaze", id = "25029" }));
Check(r.IsSuccessStatusCode, "manual match saved");
var after = (await lan.GetFromJsonAsync<JsonObject>(lanBase + $"/api/shows/{wrongKey}"))!["summary"]!;
Check(after["sourceTitle"]!.ToString() == "ECW on TNN" && after["manual"]!.GetValue<bool>(), "show now uses the chosen match");
Check(lib.Data.Shows.First(x => x.Key == wrongKey).SourceId == "25029", "episode list re-fetched from chosen match");
var sus = await lan.GetFromJsonAsync<JsonArray>(lanBase + "/api/shows");
Check(!sus!.First(x => x!["key"]!.ToString() == wrongKey)!["suspect"]!.GetValue<bool>(), "manual matches aren't flagged");
lib.Publish(LibraryStore.Clone(lib.Data));
Check(lib.Data.ShowMatches.ContainsKey(wrongKey), "manual match survives a refresh publish");
r = await lan.SendAsync(Post(lanBase + $"/api/shows/{wrongKey}/match", new { clear = true }));
var back = (await lan.GetFromJsonAsync<JsonObject>(lanBase + $"/api/shows/{wrongKey}"))!["summary"]!;
Check(back["sourceTitle"]!.ToString() == wrongBefore["sourceTitle"]!.ToString() && !back["manual"]!.GetValue<bool>(), "clearing the match goes back to the automatic one");

// 1.6: TVDB
var gd = await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/shows/1997");
var gs = gd!["summary"]!;
Check(gs["source"]!.ToString() == "TVDB" && gs["sourceTitle"]!.ToString() == "Guidance", $"Guidance matched on TVDB ({gs["source"]})");
Check(gs["have"]!.GetValue<int>() == 27 && gs["missing"]!.GetValue<int>() == 0 && gd["seasons"]!.AsArray().Count == 3, $"Guidance: 27 of 27 in 3 seasons (have {gs["have"]}, missing {gs["missing"]})");
Check(gd["order"]!.ToString() == "official" && !gd["orderChosen"]!.GetValue<bool>(), "default order is aired");
Check(tvdbLogins == 1, $"TVDB token reused across the refresh (logins: {tvdbLogins})");
Check(showListPre(lan).Result.Where(x => x!["key"]!.ToString() != "1997").All(x => x!["source"]?.ToString() != "TVDB"), "shows TVDB doesn't have fall back to TVMaze");
r = await lan.SendAsync(Post(lanBase + "/api/shows/1997/order", new { order = "dvd" }));
gd = await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/shows/1997");
Check(r.IsSuccessStatusCode && gd!["order"]!.ToString() == "dvd" && gd["orderChosen"]!.GetValue<bool>() && gd["summary"]!["missing"]!.GetValue<int>() == 21, $"DVD order fetched (missing {gd!["summary"]!["missing"]})");
Check((await lan.SendAsync(Post(lanBase + "/api/shows/1997/order", new { order = "sideways" }))).StatusCode == HttpStatusCode.BadRequest, "bad order refused");
await lan.SendAsync(Post(lanBase + "/api/shows/1997/order", new { order = (string?)null }));
gd = await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/shows/1997");
Check(gd!["order"]!.ToString() == "official" && gd["summary"]!["missing"]!.GetValue<int>() == 0, "back to aired order");
var gsearch = await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/search/shows?q=Guidance");
var ghit = gsearch!["results"]!.AsArray().FirstOrDefault(x => x!["source"]!.ToString() == "TVDB");
Check(ghit != null && ghit["poster"]!.ToString() == "/img/tvdb/banners/posters/315122-1.jpg" && gsearch["tvdb"]!.GetValue<bool>(), "Fix match searches TVDB; artwork proxied");
Check((await lan.GetAsync(lanBase + "/img/tvdb/banners/..%2F..%2Fx.jpg")).StatusCode == HttpStatusCode.NotFound, "TVDB artwork path checked");
r = await lan.SendAsync(Post(lanBase + "/api/shows/1000/match", new { source = "TVDB", id = "315122" }));
Check(r.IsSuccessStatusCode && (await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/shows/1000"))!["summary"]!["source"]!.ToString() == "TVDB", "manual match to TVDB");
await lan.SendAsync(Post(lanBase + "/api/shows/1000/match", new { clear = true }));
var tvTest = await (await local.SendAsync(Post(server.LocalBaseUrl + "/api/test/tvdb", new { tvdbKey = "wrong" }))).Content.ReadFromJsonAsync<JsonObject>();
Check(tvTest!["ok"]!.GetValue<bool>() == false, "TVDB test reports a wrong key");
var tvTest2 = await (await local.SendAsync(Post(server.LocalBaseUrl + "/api/test/tvdb", new { }))).Content.ReadFromJsonAsync<JsonObject>();
Check(tvTest2!["ok"]!.GetValue<bool>(), "TVDB test with the saved key");
var setJ = await local.GetStringAsync(server.LocalBaseUrl + "/api/settings");
Check(setJ.Contains("\"hasTvdbKey\":true") && !setJ.Contains(TvdbKey), "TVDB key saved but never sent to the browser");

// 1.5: ECW Hardcore TV — shifted dates + one episode in a different season; seasons 1993–95 not in Plex
var hcKey = (1000 + shows.Count - 2).ToString();
var hcD = await lan.GetFromJsonAsync<JsonObject>(lanBase + $"/api/shows/{hcKey}");
var hcS = hcD!["summary"]!;
Check(hcS["have"]!.GetValue<int>() == hcHave, $"ECW Hardcore: all {hcHave} Plex episodes matched (got {hcS["have"]})");
Check(hcD["extras"]!.AsArray().Count == 0, "ECW Hardcore: nothing left over");
var hcEarly = 401 - hcHave;
Check(hcS["missing"]!.GetValue<int>() == hcEarly, $"ECW Hardcore: only 1993–95 missing ({hcS["missing"]} vs {hcEarly})");
r = await lan.SendAsync(Post(lanBase + $"/api/shows/{hcKey}/seasons", new { onlyWithFiles = true }));
hcD = await lan.GetFromJsonAsync<JsonObject>(lanBase + $"/api/shows/{hcKey}");
Check(r.IsSuccessStatusCode && hcD!["summary"]!["missing"]!.GetValue<int>() == 0, "'Only seasons I have' leaves nothing missing");
Check(hcD["seasons"]!.AsArray().Count(x => !x!["monitored"]!.GetValue<bool>()) == 3, "seasons 1–3 not monitored");
var stAfter = (await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/status"))!["stats"]!["missingEpisodes"]!.GetValue<int>();
expectedMissing -= hcEarly;
Check(stAfter == expectedMissing, $"Missing total no longer counts those seasons ({stAfter} vs {expectedMissing})");
lib.Publish(LibraryStore.Clone(lib.Data));
Check(lib.Data.UnmonitoredSeasons.ContainsKey(hcKey), "season choices survive a refresh publish");
await lan.SendAsync(Post(lanBase + $"/api/shows/{hcKey}/seasons", new { seasons = new[] { 1 }, monitored = true }));
Check((await lan.GetFromJsonAsync<JsonObject>(lanBase + $"/api/shows/{hcKey}"))!["summary"]!["missing"]!.GetValue<int>() == 38, "turning season 1 back on counts its 38 episodes");
Check((await lan.SendAsync(Post(lanBase + $"/api/shows/{hcKey}/seasons", new { seasons = Array.Empty<int>() }))).StatusCode == HttpStatusCode.BadRequest, "empty season list refused");
await lan.SendAsync(Post(lanBase + $"/api/shows/{hcKey}/seasons", new { onlyWithFiles = true }));
// Plex seasons named by year with no dates: matched in order within the year
var yrShow = LibraryStore.Clone(lib.Data).Shows.First(x => x.Key == hcKey);
yrShow.Have = yrShow.Have.Select(h => new HaveEp { S = h.S + 1992, E = h.E }).ToList();
var ym = Analysis.MatchEps(yrShow);
Check(ym.Have.Count >= hcHave - 2 && ym.Extras.Count <= 2, $"year-named seasons without dates: {ym.Have.Count}/{hcHave} matched");

// 1.4: refresh one show
var rsKey = "1005"; var rsBefore = (await lan.GetFromJsonAsync<JsonObject>(lanBase + $"/api/shows/{rsKey}"))!["summary"]!["missing"]!.GetValue<int>();
var removed = plexEps.Where(e => e!["grandparentRatingKey"]!.ToString() == rsKey).Take(2).ToList();
foreach (var e in removed) plexEps.Remove(e);
r = await lan.SendAsync(Post(lanBase + $"/api/shows/{rsKey}/refresh", new { }));
Check(r.IsSuccessStatusCode, "refresh one show");
Check((await lan.GetFromJsonAsync<JsonObject>(lanBase + $"/api/shows/{rsKey}"))!["summary"]!["missing"]!.GetValue<int>() == rsBefore + 2, "refresh show picks up episodes removed from Plex");
foreach (var e in removed) plexEps.Add(e);
await lan.SendAsync(Post(lanBase + $"/api/shows/{rsKey}/refresh", new { }));
Check((await lan.GetFromJsonAsync<JsonObject>(lanBase + $"/api/shows/{rsKey}"))!["summary"]!["missing"]!.GetValue<int>() == rsBefore, "and picks them up again when added back");
Check((await lan.SendAsync(Post(lanBase + "/api/shows/999999/refresh", new { }))).StatusCode == HttpStatusCode.NotFound, "refresh unknown show = 404");

// 1.4: movies — detail, suspect, manual match
var mv1 = await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/movies/5000");
Check(mv1!["sourceTitle"]!.ToString() == "Back to the Future" && mv1["collection"]!["id"]!.GetValue<int>() == 264, "movie page: TMDB title and collection");
var mvList = await lan.GetFromJsonAsync<JsonArray>(lanBase + "/api/movies");
Check(mvList!.First(m => m!["key"]!.ToString() == "5998")!["suspect"]!.GetValue<bool>(), "wrongly matched movie flagged (Jaws → The Matrix)");
Check(!mvList!.First(m => m!["key"]!.ToString() == "5000")!["suspect"]!.GetValue<bool>(), "correct movie not flagged");
var ms = await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/search/movies?q=Back");
Check(ms!["results"]!.AsArray().Count >= 3, "movie search");
// ---------- 1.7.0: stricter Fix match search
{
    var mw = TitleMatch.MainWords("The Walking Dead");
    Check(mw.SequenceEqual(new[] { "walking", "dead" }), "small words dropped from search");
    Check(TitleMatch.MainWords("The").SequenceEqual(new[] { "the" }), "search of only small words keeps them");
    Check(TitleMatch.Matches(TitleMatch.MainWords("ECW"), "ECW Hardcore TV"), "whole-word match");
    Check(!TitleMatch.Matches(TitleMatch.MainWords("ECW"), "ECWA Wrestling") && !TitleMatch.Matches(TitleMatch.MainWords("ECW"), "Echo"), "partial word doesn't match");
    Check(TitleMatch.Matches(TitleMatch.MainWords("hardcore"), "HARDCORE TV") && TitleMatch.Matches(TitleMatch.MainWords("pokemon"), "Pokémon"), "case and accents ignored");
    Check(TitleMatch.Matches(TitleMatch.MainWords("greys anatomy"), "Grey's Anatomy") && TitleMatch.Matches(TitleMatch.MainWords("star"), "Star Trek: Picard"), "apostrophes and punctuation ignored");
    Check(!TitleMatch.Matches(TitleMatch.MainWords("the office"), "The Simpsons"), "'the' alone doesn't make a match");
    var (st, lo) = TitleMatch.Filter("315122", new[] { new ShowHit("TVDB", "1", "Anything", null, null, null, null, null, null, null) });
    Check(st.Count == 1 && lo.Count == 0, "id searches aren't filtered");
    Check(TitleMatch.TmdbTitle("Attack on Titan", "進撃の巨人", "ja") == ("Attack on Titan", false, "進撃の巨人"), "TMDB English title used");
    Check(TitleMatch.TmdbTitle("무한도전", "무한도전", "ko").NoEnglish, "TMDB fallback to Korean script = no English title");
    Check(!TitleMatch.TmdbTitle("Lupin", "Lupin", "fr").NoEnglish, "same Latin title counts as English");

    var t1 = await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/search/shows?q=Attack%20on%20Titan");
    var aot = t1!["results"]!.AsArray().FirstOrDefault(x => x!["id"]!.ToString() == "267440");
    Check(aot != null && aot["name"]!.ToString() == "Attack on Titan" && !aot["noEnglish"]!.GetValue<bool>(), "TVDB result shown and matched by English title");
    Check(!t1["results"]!.AsArray().Any(x => x!["name"]!.ToString() == "Guidance") && t1["looser"]!.AsArray().Any(x => x!["name"]!.ToString() == "Guidance"), "non-matching result moved to looser");
    var t2 = await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/search/shows?q=" + Uri.EscapeDataString("무한도전"));
    var kr = t2!["results"]!.AsArray().FirstOrDefault(x => x!["id"]!.ToString() == "79830");
    Check(kr != null && kr["noEnglish"]!.GetValue<bool>(), "show with no English title still shown, tagged");
    var t3 = await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/search/shows?q=Zzyzx");
    Check(t3!["results"]!.AsArray().Count == 0 && t3["looser"]!.AsArray().Count > 0, "nothing passes: looser matches offered");
    var ms2 = await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/search/movies?q=Back");
    Check(ms2!["looser"] is JsonArray, "movie search returns looser list");
}
// ---------- 1.8.0: resolution and size on show pages
{
    var d2 = await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/shows/1002");
    var s1 = d2!["seasons"]!.AsArray().First(x => x!["season"]!.GetValue<int>() == 1)!;
    var e1 = s1["episodes"]!.AsArray().First(x => x!["e"]!.GetValue<int>() == 1)!;
    var e2 = s1["episodes"]!.AsArray().First(x => x!["e"]!.GetValue<int>() == 2)!;
    Check(e1["res"]?.ToString() == "1080p" && e1["size"]!.GetValue<long>() == 1_000_000_000L, "episode resolution and size");
    Check(e1["shared"]?.ToString() == "E01–E02" && e2["shared"]?.ToString() == "E01–E02", "double episode flagged on both rows");
    var haveCount = s1["episodes"]!.AsArray().Count(x => x!["state"]!.ToString() == "have");
    Check(s1["size"]!.GetValue<long>() == (haveCount - 1) * 1_000_000_000L, $"season total counts the shared file once ({s1["size"]})");
    Check(s1["resolutions"]!.AsArray().Select(x => x!.ToString()).SequenceEqual(new[] { "1080p" }), "season resolutions listed");
    var missingEp = d2["seasons"]!.AsArray().SelectMany(x => x!["episodes"]!.AsArray()).FirstOrDefault(x => x!["state"]!.ToString() != "have");
    Check(missingEp == null || (missingEp["res"] == null && missingEp["size"] == null), "no resolution or size on episodes not in Plex");
    var d3 = await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/shows/1003");
    var f1 = d3!["seasons"]!.AsArray().First(x => x!["season"]!.GetValue<int>() == 1)!["episodes"]!.AsArray().First(x => x!["e"]!.GetValue<int>() == 1)!;
    Check(f1["files"]?.GetValue<int>() == 2 && f1["res"]?.ToString() == "1080p" && f1["size"]!.GetValue<long>() == 1_500_000_000L, "two files: best resolution, combined size");
    var d4 = await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/shows/1004");
    Check(d4!["seasons"]!.AsArray().SelectMany(x => x!["episodes"]!.AsArray()).Any(x => x!["res"]?.ToString() == "4K"), "4K label");
    Check(PlexClient.BestResolution(JsonNode.Parse("{\"Media\":[{\"videoResolution\":\"sd\"},{\"videoResolution\":\"576\"}]}")!) == "576p"
        && PlexClient.BestResolution(JsonNode.Parse("{\"Media\":[{\"videoResolution\":\"sd\"}]}")!) == "SD"
        && PlexClient.BestResolution(JsonNode.Parse("{}")!) == null, "resolution labels");
}
// ---------- 1.8.0: ignore individual movies in a collection
{
    var before = MissingMovies();
    Check((await lan.SendAsync(Post(lanBase + "/api/collections/10194/ignore", new { tmdbId = 105, ignored = true }))).StatusCode == HttpStatusCode.BadRequest, "ignore: movie must be in the collection");
    Check((await lan.SendAsync(Post(lanBase + "/api/collections/10194/ignore", new { tmdbId = 301528, ignored = true }))).IsSuccessStatusCode, "ignore Toy Story 4");
    Check(MissingMovies() == before - 1, "ignored movie no longer counted as missing");
    var toy2 = (await lan.GetFromJsonAsync<JsonArray>(lanBase + "/api/collections"))!.First(c => c!["id"]!.GetValue<int>() == 10194)!;
    Check(toy2["parts"]!.AsArray().First(p => p!["tmdbId"]!.GetValue<int>() == 301528)!["state"]!.ToString() == "ignored" && toy2["ignored"]!.GetValue<int>() == 1 && toy2["monitored"]!.GetValue<bool>(),
        "ignored movie listed as ignored; collection still monitored");
    var miss2 = await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/missing");
    Check(!miss2!["collections"]!.AsArray().SelectMany(c => c!["parts"]!.AsArray()).Any(p => p!["tmdbId"]!.GetValue<int>() == 301528 && p["state"]!.ToString() == "missing"), "ignored movie not on Missing page");
    Check((await lan.SendAsync(Post(lanBase + "/api/collections/10194/ignore", new { tmdbId = 301528, ignored = false }))).IsSuccessStatusCode && MissingMovies() == before, "un-ignore restores it");
}
// ---------- 1.9.0: matching by episode number, and short shows re-read
{
    // The Good Place S03 in DVD order: Plex numbers match TVDB's, but Plex's dates for E03–E12 are a week off.
    var src = new List<SrcEp>(); var plexHave = new List<HaveEp>();
    var gp0 = new DateOnly(2018, 9, 27);
    for (int e = 1; e <= 13; e++)
    {
        var air = e <= 2 ? gp0 : gp0.AddDays(7 * (e - 2));
        src.Add(new SrcEp { S = 3, E = e, Title = "Ep " + e, Air = air.ToString("yyyy-MM-dd") });
        plexHave.Add(new HaveEp { S = 3, E = e, Air = (e is >= 3 and <= 12 ? air.AddDays(-7) : air).ToString("yyyy-MM-dd") });
    }
    var gp = new ShowRec { Key = "gp", Title = "The Good Place", Episodes = src, Have = plexHave };
    var ma = Analysis.MatchEps(gp);
    Check(ma.Have.Count == 13 && ma.Extras.Count == 0 && ma.Map.All(kv => kv.Key == (kv.Value.S, kv.Value.E)), "automatic: season numbering lines up, so matched by number despite dates");
    gp.MatchBy = "dates";
    var md = Analysis.MatchEps(gp);
    Check(!md.Have.Contains((3, 12)) && md.Extras.Any(x => x.S == 3 && x.E == 3), "air dates: the old behavior reproduces the bug (S03E12 missing, Plex S03E03 extra)");
    gp.MatchBy = "numbers"; plexHave[5].Air = "2001-01-01";
    var mn = Analysis.MatchEps(gp);
    Check(mn.Have.Count == 13 && mn.Map.All(kv => kv.Key == (kv.Value.S, kv.Value.E)), "numbers only: dates ignored");
    // A season that doesn't line up (Plex number not in the source) still uses dates in automatic.
    gp.MatchBy = null;
    var src2 = src.Select(e => new SrcEp { S = 1, E = e.E, Title = e.Title, Air = e.Air }).ToList();
    var have2 = src.Select(e => new HaveEp { S = 2018, E = e.E, Air = e.Air }).ToList();
    var ecwish = new ShowRec { Key = "y", Title = "Yearly", Episodes = src2, Have = have2 };
    Check(Analysis.MatchEps(ecwish).Have.Count == 13, "automatic: year-named Plex seasons still matched by date");

    var shows0 = await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/shows/1002");
    Check(shows0!["matchBy"]!.ToString() == "auto", "shows start on automatic");
    Check((await lan.SendAsync(Post(lanBase + "/api/shows/1002/matchby", new { by = "numbers" }))).IsSuccessStatusCode
        && (await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/shows/1002"))!["matchBy"]!.ToString() == "numbers", "match setting saved");
    Check((await lan.SendAsync(Post(lanBase + "/api/shows/1002/matchby", new { by = "bogus" }))).StatusCode == HttpStatusCode.BadRequest, "unknown match setting refused");
    await lan.SendAsync(Post(lanBase + "/api/shows/1002/matchby", new { by = "auto" }));
    Check((await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/shows/1002"))!["matchBy"]!.ToString() == "auto", "back to automatic");

    var s5 = (await lan.GetFromJsonAsync<JsonArray>(lanBase + "/api/shows"))!.First(x => x!["key"]!.ToString() == "1005")!;
    var s5Expected = plexEps.Count(e => e!["grandparentRatingKey"]!.ToString() == "1005" && e["parentIndex"]!.GetValue<int>() > 0);
    var d5 = await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/shows/1005");
    var have5 = d5!["seasons"]!.AsArray().SelectMany(x => x!["episodes"]!.AsArray()).Count(x => x!["state"]!.ToString() == "have") + d5["extras"]!.AsArray().Count;
    Check(have5 == s5Expected, $"episode left out of Plex's batch is re-read ({have5} of {s5Expected})");
}
// ---------- 1.11.0: path mapping, show folders, movie file info
{
    var maps = new[] { new PathMap { Plex = "W:\\", Local = "S:\\" }, new PathMap { Plex = "W:\\TV\\Anime", Local = "Y:\\Anime" } };
    Check(PathMap.Apply(maps, "W:\\TV\\Silo (2023)") == "S:\\TV\\Silo (2023)", "path mapping: drive swapped");
    Check(PathMap.Apply(maps, "w:/TV/Anime/Frieren") == "Y:\\Anime\\Frieren", "path mapping: longest match wins, case and slashes ignored");
    Check(PathMap.Apply(maps, "Z:\\Movies\\Jaws") == "Z:\\Movies\\Jaws", "path mapping: no match leaves Plex's path");
    Check(PathMap.Apply(new[] { new PathMap { Plex = "W:", Local = "S:" } }, "W:\\TV") == "S:\\TV", "path mapping without trailing slashes");

    var f0 = (await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/shows/1002"))!["folders"]!.AsArray();
    Check(f0.Count == 1 && f0[0]!["path"]!.ToString() == "W:\\TV\\Silo (2023)", "show folder from Plex");
    Check((await lan.SendAsync(Post(lanBase + "/api/settings", new { pathMaps = new[] { new { plex = "W:\\", local = "S:\\" } } }))).StatusCode == HttpStatusCode.Forbidden, "path mapping can only be changed locally");
    Check((await local.SendAsync(Post(server.LocalBaseUrl + "/api/settings", new { pathMaps = new[] { new { plex = "W:\\", local = "" } } }))).StatusCode == HttpStatusCode.BadRequest, "half-filled mapping refused");
    Check((await local.SendAsync(Post(server.LocalBaseUrl + "/api/settings", new { pathMaps = new[] { new { plex = "W:\\", local = "S:\\" } } }))).IsSuccessStatusCode, "path mapping saved");
    var f1 = (await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/shows/1002"))!["folders"]!.AsArray();
    Check(f1[0]!["path"]!.ToString() == "S:\\TV\\Silo (2023)" && f1[0]!["plex"]!.ToString() == "W:\\TV\\Silo (2023)", "show folder shown with mapping");
    Check((await local.GetFromJsonAsync<JsonObject>(server.LocalBaseUrl + "/api/settings"))!["pathMaps"]!.AsArray().Count == 1, "mapping listed in settings");
    Check((await lan.SendAsync(Post(lanBase + "/api/shows/1002/open-folder", new { index = 0 }))).StatusCode == HttpStatusCode.Forbidden, "Open folder only from Mediarr's window");
    Check((await local.SendAsync(Post(server.LocalBaseUrl + "/api/shows/1002/open-folder", new { index = 3 }))).StatusCode == HttpStatusCode.BadRequest, "Open folder only for the show's own folders");
    var of = await local.SendAsync(Post(server.LocalBaseUrl + "/api/shows/1002/open-folder", new { index = 0 }));
    Check(of.StatusCode == HttpStatusCode.NotFound && (await of.Content.ReadAsStringAsync()).Contains("Path mapping"), "missing folder explained");
    await local.SendAsync(Post(server.LocalBaseUrl + "/api/settings", new { pathMaps = Array.Empty<object>() }));

    var mv11 = await lan.GetFromJsonAsync<JsonArray>(lanBase + "/api/movies");
    JsonNode M(int n) => mv11!.First(x => x!["key"]!.ToString() == (5000 + n).ToString())!;
    Check(M(0)["res"]?.ToString() == "4K" && M(0)["hdr"]?.ToString() == "DV · HDR10" && M(0)["codec"]?.ToString() == "HEVC", "Dolby Vision + HDR10 movie");
    Check(M(1)["res"]?.ToString() == "1080p" && M(1)["hdr"] == null && M(1)["codec"]?.ToString() == "H.264", "plain 1080p movie, no HDR");
    Check(M(2)["hdr"]?.ToString() == "HDR10" && M(0)["files"]!.GetValue<int>() == 1, "HDR10 movie, file count");
    Check(PlexClient.HdrLabel(JsonNode.Parse("{\"Media\":[{\"Part\":[{\"Stream\":[{\"streamType\":1,\"colorTrc\":\"arib-std-b67\"}]}]}]}")!) == "HLG"
        && PlexClient.HdrLabel(JsonNode.Parse("{\"Media\":[{\"Part\":[{\"Stream\":[{\"streamType\":1,\"colorTrc\":\"smpte2084\",\"displayTitle\":\"4K HDR10+ (HEVC Main 10)\"}]}]}]}")!) == "HDR10+"
        && PlexClient.HdrLabel(JsonNode.Parse("{\"Media\":[{\"Part\":[{\"Stream\":[{\"streamType\":1,\"DOVIPresent\":\"1\"}]}]}]}")!) == "DV", "HLG, HDR10+ and DV-only labels");
    var calls = movieMetaCalls;
    await lan.SendAsync(Post(lanBase + "/api/refresh", new { }));
    for (int i = 0; i < 100 && (await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/status"))!["refresh"]!["running"]!.GetValue<bool>(); i++) await Task.Delay(100);
    Check(movieMetaCalls == calls, $"HDR not asked again for unchanged files ({movieMetaCalls - calls} extra)");
    var col = (await lan.GetFromJsonAsync<JsonArray>(lanBase + "/api/collections"))!.SelectMany(c => c!["parts"]!.AsArray()).FirstOrDefault(p => p!["state"]!.ToString() == "have" && p["res"] != null);
    Check(col != null && col["size"] != null, "collection movies in the library carry size and resolution");
}
// ---------- 1.12.0: movie links, choosing libraries
{
    var calJson = await lan.GetStringAsync(lanBase + "/api/calendar?from=1985-01-01&to=1985-12-31&all=true");
    Check(calJson.Contains("#/movie/"), "calendar: a movie in the library links to its own page");
    var cols12 = (await lan.GetFromJsonAsync<JsonArray>(lanBase + "/api/collections"))!.SelectMany(c => c!["parts"]!.AsArray()).ToList();
    Check(cols12.Where(p => p!["state"]!.ToString() == "have").All(p => p!["movieKey"] != null) && cols12.Where(p => p!["state"]!.ToString() == "missing").All(p => p!["movieKey"] == null),
        "collection movies you have carry their movie page; missing ones don't");

    Check((await lan.GetAsync(lanBase + "/api/libraries")).StatusCode == HttpStatusCode.Forbidden, "library list only in Mediarr's window");
    var libs = (await local.GetFromJsonAsync<JsonObject>(server.LocalBaseUrl + "/api/libraries"))!["libraries"]!.AsArray();
    Check(libs.Count == 2 && libs.All(l => l!["included"]!.GetValue<bool>()), "both libraries listed, ticked by default");
    var moviesBefore = (await lan.GetFromJsonAsync<JsonArray>(lanBase + "/api/movies"))!.Count;
    async Task WaitIdle() { await Task.Delay(300); for (int i = 0; i < 200 && (await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/status"))!["refresh"]!["running"]!.GetValue<bool>(); i++) await Task.Delay(100); }
    await WaitIdle();
    var sv = await (await local.SendAsync(Post(server.LocalBaseUrl + "/api/settings", new { excludedLibraries = new[] { "2" } }))).Content.ReadFromJsonAsync<JsonObject>();
    Check(sv!["refreshing"]!.GetValue<bool>(), "unticking a library refreshes right away");
    await WaitIdle();
    Check((await lan.GetFromJsonAsync<JsonArray>(lanBase + "/api/movies"))!.Count == 0, "unticked movie library left out of Movies");
    Check((await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/status"))!["stats"]!["missingMovies"]!.GetValue<int>() == 0, "unticked movie library doesn't count toward Missing Movies");
    Check((await lan.GetFromJsonAsync<JsonArray>(lanBase + "/api/shows"))!.Count > 0, "TV library still there");
    var libs2 = (await local.GetFromJsonAsync<JsonObject>(server.LocalBaseUrl + "/api/libraries"))!["libraries"]!.AsArray();
    Check(!libs2.First(l => l!["id"]!.ToString() == "2")!["included"]!.GetValue<bool>(), "unticked library remembered");
    await local.SendAsync(Post(server.LocalBaseUrl + "/api/settings", new { excludedLibraries = Array.Empty<string>() }));
    await WaitIdle();
    Check((await lan.GetFromJsonAsync<JsonArray>(lanBase + "/api/movies"))!.Count == moviesBefore, "ticking it again brings the movies back");
}
// ---------- 1.13.0: file names, covered episodes, IMDb numbering
{
    var d2 = await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/shows/1002");
    var e11 = d2!["seasons"]!.AsArray().First(x => x!["season"]!.GetValue<int>() == 1)!["episodes"]!.AsArray().First(x => x!["e"]!.GetValue<int>() == 3)!;
    Check(e11["paths"]!.AsArray()[0]!["name"]!.ToString() == "Show 2 - S01E03.mkv", "episode file name shown");
    var d4 = await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/shows/1004");
    Check(d4!["loose"]!.AsArray().Any(f => f!["name"]!.ToString() == "HARDCORE TV 165 1996-06-18.mkv"), "file not attached to an episode is listed");

    // Covered by another episode
    var d3 = await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/shows/1003");
    var miss = d3!["seasons"]!.AsArray().SelectMany(x => x!["episodes"]!.AsArray()).First(x => x!["state"]!.ToString() == "missing")!;
    int cvS = miss["s"]!.GetValue<int>(), cvE = miss["e"]!.GetValue<int>();
    var missingBefore = (await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/status"))!["stats"]!["missingEpisodes"]!.GetValue<int>();
    Check((await lan.SendAsync(Post(lanBase + "/api/shows/1003/covered", new { s = cvS, e = cvE, show = "1003", coverS = 1, coverE = 1 }))).StatusCode == HttpStatusCode.BadRequest, "covered: must be another show");
    Check((await lan.SendAsync(Post(lanBase + "/api/shows/1003/covered", new { s = cvS, e = cvE, show = "1002", coverS = 99, coverE = 99 }))).StatusCode == HttpStatusCode.BadRequest, "covered: the other episode must exist");
    var cr = await (await lan.SendAsync(Post(lanBase + "/api/shows/1003/covered", new { s = cvS, e = cvE, show = "1002", coverS = 1, coverE = 1 }))).Content.ReadFromJsonAsync<JsonObject>();
    Check(cr!["label"]!.ToString().EndsWith("S01E01"), "covered label");
    var cvAfter = (await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/shows/1003"))!["seasons"]!.AsArray().SelectMany(x => x!["episodes"]!.AsArray()).First(x => x!["s"]!.GetValue<int>() == cvS && x["e"]!.GetValue<int>() == cvE)!;
    Check(cvAfter["state"]!.ToString() == "have" && cvAfter["covered"]!.ToString() == cr["label"]!.ToString(), "covered episode counts as had and says where it is");
    Check((await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/status"))!["stats"]!["missingEpisodes"]!.GetValue<int>() == missingBefore - 1, "covered episode no longer missing");
    await lan.SendAsync(Post(lanBase + "/api/refresh", new { }));
    for (int i = 0; i < 200 && (await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/status"))!["refresh"]!["running"]!.GetValue<bool>(); i++) await Task.Delay(100);
    Check((await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/shows/1003"))!["seasons"]!.AsArray().SelectMany(x => x!["episodes"]!.AsArray()).Any(x => x!["covered"] != null), "covered kept across a refresh");
    await lan.SendAsync(Post(lanBase + "/api/shows/1003/covered", new { s = cvS, e = cvE, remove = true }));
    Check((await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/status"))!["stats"]!["missingEpisodes"]!.GetValue<int>() == missingBefore, "undo covered");

    // IMDb numbering for show 1002: IMDb renumbers the source's first three episodes as S07E01–03 (same titles, so dates are
    // borrowed), adds one dated only by a past year, and one with no number at all.
    var src = d2["seasons"]!.AsArray().SelectMany(x => x!["episodes"]!.AsArray()).Take(3).ToList();
    var epTsv = new System.Text.StringBuilder("tconst\tparentTconst\tseasonNumber\tepisodeNumber\n");
    var basTsv = new System.Text.StringBuilder("tconst\ttitleType\tprimaryTitle\toriginalTitle\tisAdult\tstartYear\tendYear\truntimeMinutes\tgenres\n");
    basTsv.Append("tt7770000\ttvSeries\tSilo IMDb\tSilo\t0\t2023\t\\N\t50\tDrama\n");
    for (int k = 0; k < 3; k++) { epTsv.Append($"tt777000{k + 1}\ttt7770000\t7\t{k + 1}\n"); basTsv.Append($"tt777000{k + 1}\ttvEpisode\t{src[k]!["title"]}\t-\t0\t2023\t\\N\t50\tDrama\n"); }
    epTsv.Append("tt7770008\ttt7770000\t8\t1\n"); basTsv.Append("tt7770008\ttvEpisode\tA Year-Only Episode\t-\t0\t2001\t\\N\t50\tDrama\n");
    epTsv.Append("tt7770009\ttt7770000\t\\N\t\\N\n"); basTsv.Append("tt7770009\ttvEpisode\tUnnumbered Special\t-\t0\t2024\t\\N\t50\tDrama\n");
    epTsv.Append("tt9990001\ttt9990000\t1\t1\n");   // another series, ignored
    imdbEpisodes = Gz(epTsv.ToString()); imdbBasics = Gz(basTsv.ToString());
    Check((await lan.SendAsync(Post(lanBase + "/api/shows/1002/match", new { source = "IMDb", id = "12345" }))).StatusCode == HttpStatusCode.BadRequest, "IMDb id must look like tt…");
    var im = await (await lan.SendAsync(Post(lanBase + "/api/shows/1002/match", new { source = "IMDb", id = "tt7770000" }))).Content.ReadFromJsonAsync<JsonObject>();
    Check(im!["ok"]!.GetValue<bool>(), "IMDb match saved");
    var di = await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/shows/1002");
    var iEps = di!["seasons"]!.AsArray().SelectMany(x => x!["episodes"]!.AsArray()).ToList();
    var s7 = iEps.Where(x => x!["s"]!.GetValue<int>() == 7).ToList();
    Check(s7.Count == 3 && s7[0]!["title"]!.ToString() == src[0]!["title"]!.ToString() && s7[0]!["air"]?.ToString() == src[0]!["air"]?.ToString(), "IMDb numbering, dates borrowed by title");
    var y1 = iEps.First(x => x!["s"]!.GetValue<int>() == 8)!;
    Check(y1["state"]!.ToString() == "missing", "year-only episode from a past year counts as aired");
    Check(di["unnumbered"]!.AsArray().Any(t => t!.ToString() == "Unnumbered Special") && !iEps.Any(x => x!["title"]?.ToString() == "Unnumbered Special"), "unnumbered IMDb episode listed, not counted");
    var calY = await lan.GetStringAsync(lanBase + "/api/calendar?from=2001-12-01&to=2001-12-31&all=true");
    Check(!calY.Contains("Year-Only"), "year-only dates stay off the calendar");
    var downloads = imdbDownloads;
    await lan.SendAsync(Post(lanBase + "/api/shows/1002/refresh", new { }));
    Check(imdbDownloads == downloads, "IMDb files not downloaded again within the week");
    await lan.SendAsync(Post(lanBase + "/api/shows/1002/match", new { clear = true }));
    Check((await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/shows/1002"))!["unnumbered"]!.AsArray().Count == 0, "back off IMDb: unnumbered list cleared");
}
// ---------- 1.14.0: summaries, your Plex ratings, Coming Soon
{
    var r3 = await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/shows/1003");
    Check(r3!["overview"]!.ToString() == "Plex's own summary for Reacher." && r3["rating"]!.GetValue<double>() == 7, "show summary and rating from Plex");
    var r2 = await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/shows/1002");
    Check(r2!["overview"]?.ToString().StartsWith("Silo depicts") == true, "no Plex summary: TVMaze's, without HTML: " + r2["overview"]);
    var m0 = await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/movies/5000");
    Check(m0!["overview"]!.ToString() == "Plex's own summary for this movie." && m0["rating"]!.GetValue<double>() == 8, "movie summary and rating from Plex");
    Check((await lan.SendAsync(Post(lanBase + "/api/shows/1003/rating", new { rating = 9 }))).StatusCode == HttpStatusCode.Forbidden, "rating can't be changed from the network");
    Check((await local.SendAsync(Post(server.LocalBaseUrl + "/api/shows/1003/rating", new { rating = 11 }))).StatusCode == HttpStatusCode.BadRequest, "rating out of range refused");
    r = await local.SendAsync(Post(server.LocalBaseUrl + "/api/shows/1003/rating", new { rating = 9 }));
    Check(r.IsSuccessStatusCode && rateCalls.Contains("1003=9"), "rating sent to Plex");
    Check((await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/shows/1003"))!["rating"]!.GetValue<double>() == 9, "new rating shown");
    r = await local.SendAsync(Post(server.LocalBaseUrl + "/api/movies/5000/rating", new { rating = (int?)null }));
    Check(r.IsSuccessStatusCode && rateCalls.Contains("5000=-1") && (await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/movies/5000"))!["rating"] == null, "rating cleared in Plex");

    // Coming Soon
    async Task<JsonObject> Up() { JsonObject u; int i = 0; do { u = (await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/upcoming"))!; if (!u["fetching"]!.GetValue<bool>() && u["fetched"] != null) break; await Task.Delay(200); } while (++i < 150); return u; }
    var up = await Up();
    var items = up["items"]!.AsArray();
    JsonNode? It(string kind, int id) => items.FirstOrDefault(x => x!["kind"]!.ToString() == kind && x["id"]!.GetValue<int>() == id);
    var fb = It("movie", 900001);
    Check(fb != null && fb["dateKind"]!.ToString() == "In theaters" && fb["date"]!.ToString() == Ahead(20) && fb["digital"]!.ToString() == Ahead(60), "upcoming movie with theater and digital dates");
    Check(fb!["services"]!.AsArray().Select(x => x!.ToString()).SequenceEqual(new[] { "Netflix" }) && It("movie", 900002)!["services"]!.AsArray().Count == 0, "streaming service known / not announced");
    var ns = It("tv", 910001);
    Check(ns != null && ns["dateKind"]!.ToString() == "Series premiere" && ns["services"]!.AsArray()[0]!.ToString() == "Max" && ns["genres"]!.AsArray().Any(g => g!.ToString() == "Science Fiction"), "new series: premiere, HBO counts as Max, genres split");
    Check(It("tv", 910002)?["dateKind"]?.ToString() == "Season 3 premiere" && It("tv", 910003) == null, "returning season listed, mid-season show left out");
    Check(It("movie", 900003) == null, "only the chosen languages (English to start)");
    await lan.SendAsync(Post(lanBase + "/api/upcoming/prefs", new { langs = new[] { "en", "ja", "xx" }, months = 9, pop = 3 }));
    var pf = lib.Data.UpcomingPrefs;
    Check(pf.Langs.SequenceEqual(new[] { "en", "ja" }) && pf.Months == 6 && pf.Pop == 3, "prefs saved and checked");
    up = await Up(); items = up["items"]!.AsArray();
    Check(It("movie", 900003)?["original"]?.ToString() == "日本の映画", "ticking Japanese fetches Japanese titles");
    await lan.SendAsync(Post(lanBase + "/api/upcoming/hide", new { kind = "movie", id = 900002, hidden = true }));
    lib.Publish(LibraryStore.Clone(lib.Data));
    items = (await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/upcoming"))!["items"]!.AsArray();
    Check(It("movie", 900002)!["hidden"]!.GetValue<bool>(), "Not interested kept across a refresh");
    Check((await lan.SendAsync(Post(lanBase + "/api/upcoming/watch", new { kind = "movie", id = 123456789, on = true }))).StatusCode == HttpStatusCode.NotFound, "can't watch an unknown title");
    var mm0 = MissingMoviesNow(); var me0 = MissingEpsNow();
    await lan.SendAsync(Post(lanBase + "/api/upcoming/watch", new { kind = "movie", id = 900001, on = true }));
    lib.Publish(LibraryStore.Clone(lib.Data));
    var cal = await lan.GetStringAsync(lanBase + $"/api/calendar?from={Ahead(0)}&to={Ahead(90)}");
    Check(cal.Contains("Future Blockbuster") && cal.Contains("Watching · In theaters") && cal.Contains("Watching · Digital"), "watched movie on the calendar (theaters and digital)");
    Check(MissingMoviesNow() == mm0, "not out on digital yet, so not missing");
    var w = (await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/upcoming"))!["watching"]!.AsArray();
    Check(w.Count == 1 && w[0]!["title"]!.ToString() == "Future Blockbuster", "watch list kept across a refresh");
    lib.SetWatch(new WatchItem { Kind = "tv", Id = 910001, Title = "New Series", Date = Ahead(-1), DateKind = "Series premiere" }, true);
    var miss14 = await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/missing");
    Check(MissingEpsNow() == me0 + 1 && miss14!["watching"]!.AsArray().Any(x => x!["title"]!.ToString() == "New Series"), "premiered watched show shows on Missing TV");
    await lan.SendAsync(Post(lanBase + "/api/upcoming/watch", new { kind = "tv", id = 910001, on = false }));
    await lan.SendAsync(Post(lanBase + "/api/upcoming/watch", new { kind = "movie", id = 900001, on = false }));
    Check(MissingEpsNow() == me0 && lib.Data.Watching.Count == 0, "stop watching");
    await lan.SendAsync(Post(lanBase + "/api/upcoming/hide", new { kind = "movie", id = 900002, hidden = false }));
    await lan.SendAsync(Post(lanBase + "/api/upcoming/prefs", new { langs = new[] { "en" }, months = 3, pop = 2 }));
}
// ---------- 2.1.0: shows that leave Plex, Watch and delete, Add a show
{
    async Task Idle() { await Task.Delay(300); for (int i = 0; i < 300 && (await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/status"))!["refresh"]!["running"]!.GetValue<bool>(); i++) await Task.Delay(100); }
    async Task FullRefresh() { await Idle(); await lan.SendAsync(Post(lanBase + "/api/refresh", new { })); await Idle(); }
    var tod21 = Analysis.Today();
    var rch = lib.Data.Shows.First(x => x.Key == "1003");
    Check(rch.HwAir != null && rch.HwAir == Analysis.NewestHad(rch), "Watch and delete marker = newest episode in Plex: " + rch.HwAir);
    var hw = rch.HwAir!;
    Check((await lan.SendAsync(Post(lanBase + "/api/shows/1003/remove", new { }))).StatusCode == HttpStatusCode.BadRequest, "can't remove a show that's in Plex");
    Check((await lan.SendAsync(Post(lanBase + "/api/shows/1003/tracking", new { mode = "watchdelete", from = "nope" }))).StatusCode == HttpStatusCode.BadRequest, "bad date refused");
    await lan.SendAsync(Post(lanBase + "/api/shows/1003/seasons", new { seasons = new[] { 99 }, monitored = false }));   // a choice to carry across

    // all its files deleted: Plex drops the show
    var rShow = plexShows.First(x => x!["ratingKey"]!.ToString() == "1003")!;
    var rEps = plexEps.Where(e => e!["grandparentRatingKey"]!.ToString() == "1003").ToList();
    plexShows.Remove(rShow); foreach (var e in rEps) plexEps.Remove(e);
    await FullRefresh();
    var kept = lib.Data.Shows.FirstOrDefault(x => x.Key == "1003");
    Check(kept != null && kept.NotInPlex && kept.Have.Count == 0, "show with no files kept, marked not in Plex");
    Check(lib.Data.ShowModes.TryGetValue("1003", out var km) && km.Mode == "watchdelete", "switched to Watch and delete");
    var det21 = (await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/shows/1003"))!;
    var expMissing = kept!.Episodes.Count(e => e.Air != null && string.CompareOrdinal(e.Air, hw) > 0 && string.CompareOrdinal(e.Air, tod21) < 0);
    Check(det21["summary"]!["notInPlex"]!.GetValue<bool>() && det21["summary"]!["missing"]!.GetValue<int>() == expMissing, $"only episodes after the last one you had are missing ({expMissing})");
    var states = det21["seasons"]!.AsArray().SelectMany(x => x!["episodes"]!.AsArray()).Select(x => x!["state"]!.ToString()).ToList();
    Check(states.Contains("watched") && !states.Contains("have"), "watched-and-deleted episodes show as Watched");
    Check(det21["summary"]!["watchedThrough"]!.ToString() == hw, "watched through date shown");
    Check(det21["summary"]!["poster"] == null || det21["summary"]!["poster"]!.ToString() != "/img/plex/1003", "no Plex poster for a show Plex dropped");
    var calR = await lan.GetStringAsync(lanBase + $"/api/calendar?from={hw}&to={tod21}");
    Check(kept.Episodes.Any(e => e.Air != null && string.CompareOrdinal(e.Air, hw) >= 0 && string.CompareOrdinal(e.Air, tod21) <= 0) ? calR.Contains("Reacher") : true, "still on the calendar");
    // a download brings it back under a new Plex key
    var nShow = rShow.DeepClone().AsObject(); nShow["ratingKey"] = "2003";
    plexShows.Add(nShow);
    foreach (var e in rEps) { var c2 = e!.DeepClone().AsObject(); c2["grandparentRatingKey"] = "2003"; plexEps.Add(c2); }
    await FullRefresh();
    Check(lib.Data.Shows.Any(x => x.Key == "2003" && !x.NotInPlex) && !lib.Data.Shows.Any(x => x.Key == "1003"), "back in Plex: picked up under its new key, old entry gone");
    Check(lib.Data.ShowModes.TryGetValue("2003", out var km2) && km2.Mode == "watchdelete" && lib.Data.UnmonitoredSeasons.TryGetValue("2003", out var off2) && off2.Contains(99), "its settings moved across");
    // 2.3.0: a kept show's own Refresh looks in Plex too (no full refresh needed)
    plexShows.Remove(nShow); foreach (var e in plexEps.Where(e => e!["grandparentRatingKey"]!.ToString() == "2003").ToList()) plexEps.Remove(e);
    await FullRefresh();
    Check(lib.Data.Shows.Any(x => x.Key == "2003" && x.NotInPlex), "gone again: kept");
    var rr0 = await lan.SendAsync(Post(lanBase + "/api/shows/2003/refresh", new { }));
    var rj0 = (await rr0.Content.ReadFromJsonAsync<JsonObject>())!;
    Check(rr0.IsSuccessStatusCode && rj0["key"] == null && lib.Data.Shows.Any(x => x.Key == "2003" && x.NotInPlex), "show Refresh with nothing in Plex: episode list only, still kept");
    var nShow3 = rShow.DeepClone().AsObject(); nShow3["ratingKey"] = "3003"; plexShows.Add(nShow3);
    foreach (var e in rEps) { var c3 = e!.DeepClone().AsObject(); c3["grandparentRatingKey"] = "3003"; plexEps.Add(c3); }
    var rr3 = await lan.SendAsync(Post(lanBase + "/api/shows/2003/refresh", new { }));
    var rj3 = (await rr3.Content.ReadFromJsonAsync<JsonObject>())!;
    var s3 = lib.Data.Shows.FirstOrDefault(x => x.Key == "3003");
    Check(rr3.IsSuccessStatusCode && rj3["key"]?.ToString() == "3003", "show Refresh finds it in Plex under its new key");
    Check(s3 != null && !s3.NotInPlex && s3.Have.Count > 0 && s3.Library != "" && !lib.Data.Shows.Any(x => x.Key == "2003"), $"files read, old entry gone ({s3?.Have.Count} episodes)");
    Check(lib.Data.ShowModes.TryGetValue("3003", out var km3) && km3.Mode == "watchdelete" && lib.Data.UnmonitoredSeasons.TryGetValue("3003", out var off3) && off3.Contains(99), "its settings moved across on a show Refresh");
    Check((await lan.GetAsync(lanBase + "/api/shows/3003")).IsSuccessStatusCode && (await lan.GetAsync(lanBase + "/api/shows/2003")).StatusCode == HttpStatusCode.NotFound, "show page under the new key");
    // put things back as they were for the tests after this
    await lan.SendAsync(Post(lanBase + "/api/shows/3003/tracking", new { mode = "all" }));
    await lan.SendAsync(Post(lanBase + "/api/shows/3003/seasons", new { seasons = new[] { 99 }, monitored = true }));
    plexShows.Remove(nShow3); foreach (var e in plexEps.Where(e => e!["grandparentRatingKey"]!.ToString() == "3003").ToList()) plexEps.Remove(e);
    plexShows.Add(rShow); foreach (var e in rEps) plexEps.Add(e);
    await FullRefresh();
    Check(lib.Data.Shows.Any(x => x.Key == "1003" && !x.NotInPlex) && !lib.Data.Shows.Any(x => x.Key is "2003" or "3003"), "and back again");
    lib.SetShowTracking("1003", "all", 7);

    // Add a show (one that's not in Plex)
    var src = shows.First(x => x["name"]!.ToString() == "Reacher");
    var hand = src.DeepClone().AsObject(); hand["id"] = 999001; hand["name"] = "Hand Show"; hand["externals"] = new JsonObject();
    var handFile = Path.Combine(fx, "shows", "999001.json"); File.WriteAllText(handFile, hand.ToJsonString());
    try
    {
        var dupR = await lan.SendAsync(Post(lanBase + "/api/shows/add", new { source = "TVMaze", id = src["id"]!.ToString(), title = "Reacher" }));
        Check(dupR.StatusCode == HttpStatusCode.Conflict, "adding a show already there is refused");
        Check((await lan.SendAsync(Post(lanBase + "/api/shows/add", new { source = "Netflix", id = "1" }))).StatusCode == HttpStatusCode.BadRequest, "unknown source refused");
        var fromD = hand["_embedded"]!["episodes"]!.AsArray().Select(x => x!["airdate"]?.ToString()).Where(x => !string.IsNullOrEmpty(x)).OrderBy(x => x).Skip(3).First()!;
        var addR = await lan.SendAsync(Post(lanBase + "/api/shows/add", new { source = "TVMaze", id = "999001", title = "Hand Show", poster = "/img/tvmaze/../../etc", watchDelete = true, from = fromD }));
        var addJ = await addR.Content.ReadFromJsonAsync<JsonObject>();
        var hk = addJ?["key"]?.ToString();
        var hs = lib.Data.Shows.FirstOrDefault(x => x.Key == hk);
        Check(addR.IsSuccessStatusCode && hk == "added-tvmaze-999001" && hs != null && hs.AddedByHand && hs.NotInPlex && hs.Episodes.Count > 0 && hs.PosterUrl == null, "show added by hand, episode list fetched, bad poster path dropped");
        var hd = (await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/shows/" + hk))!;
        var expH = hs!.Episodes.Count(e => e.Air != null && string.CompareOrdinal(e.Air, fromD) >= 0 && string.CompareOrdinal(e.Air, tod21) < 0);
        Check(hd["summary"]!["missing"]!.GetValue<int>() == expH && hd["summary"]!["byHand"]!.GetValue<bool>(), $"Watch and delete from the chosen date ({expH} missing)");
        Check(!hd["summary"]!["wdHistory"]!.GetValue<bool>(), "no Plex history yet, so the date can still be changed");
        Check((await lan.SendAsync(Post(lanBase + $"/api/shows/{hk}/tracking", new { mode = "watchdelete", from = tod21 }))).IsSuccessStatusCode && lib.Data.ShowModes[hk!].From == tod21, "changing the start date");
        await FullRefresh();
        Check(lib.Data.Shows.Any(x => x.Key == hk), "hand-added show survives a full refresh");
        Check((await lan.SendAsync(Post(lanBase + $"/api/shows/{hk}/remove", new { }))).IsSuccessStatusCode && !lib.Data.Shows.Any(x => x.Key == hk) && !lib.Data.ShowModes.ContainsKey(hk!), "Remove stops tracking it");
        await FullRefresh();
        Check(!lib.Data.Shows.Any(x => x.Key == hk), "removed show stays gone");
    }
    finally { File.Delete(handFile); }
    var st21 = (await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/status"))!;
    Check(st21["server"]?.ToString() == "Test Plex", "server name for the About page");
    Check((await lan.GetAsync(lanBase + "/banner.svg")).IsSuccessStatusCode && (await lan.GetAsync(lanBase + "/fonts/archivo-black.ttf")).IsSuccessStatusCode, "banner and font served");
    Check((await lan.GetAsync(lanBase + "/tmdb-logo.svg")).IsSuccessStatusCode && (await lan.GetStringAsync(lanBase + "/fonts/OFL.txt")).Contains("SIL Open Font License"), "TMDB logo and font license served");
}
// ---------- 2.2.0: pages for movies you don't have, and refreshing them
{
    async Task Idle22() { await Task.Delay(300); for (int i = 0; i < 300 && (await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/status"))!["refresh"]!["running"]!.GetValue<bool>(); i++) await Task.Delay(100); }
    await Idle22();
    var miss = (await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/missing"))!;
    var mpart = miss["collections"]!.AsArray().SelectMany(x => x!["parts"]!.AsArray()).First(p => p!["state"]!.ToString() == "missing")!;
    var mid = mpart["tmdbId"]!.GetValue<int>();
    var pg = await lan.GetAsync(lanBase + $"/api/tmdbmovie/{mid}");
    var pj = await pg.Content.ReadFromJsonAsync<JsonObject>();
    Check(pg.IsSuccessStatusCode && pj!["owned"] == null && pj["title"]!.ToString() == mpart["title"]!.ToString() && pj["collections"]!.AsArray().Any(x => x!["state"]!.ToString() == "missing"),
        "missing movie has its own page: " + pj?["title"]);
    var ownedM = lib.Data.Movies.First(m => m.TmdbId != null);
    Check((await lan.GetFromJsonAsync<JsonObject>(lanBase + $"/api/tmdbmovie/{ownedM.TmdbId}"))!["owned"]!.ToString() == ownedM.Key, "a movie you have points to its normal page");
    Check((await lan.GetAsync(lanBase + "/api/tmdbmovie/123456789")).StatusCode == HttpStatusCode.NotFound, "unknown movie = 404");
    var rf = await (await lan.SendAsync(Post(lanBase + $"/api/tmdbmovie/{mid}/refresh", new { }))).Content.ReadFromJsonAsync<JsonObject>();
    Check(rf!["ok"]!.GetValue<bool>() && rf["owned"] == null, "refresh: not in Plex yet");
    var mm0 = MissingMoviesNow();
    var added = new JsonObject { ["ratingKey"] = "5777", ["title"] = mpart["title"]!.ToString(), ["year"] = 2001, ["Guid"] = new JsonArray(new JsonObject { ["id"] = $"tmdb://{mid}" }),
        ["Media"] = new JsonArray(new JsonObject { ["videoResolution"] = "1080", ["videoCodec"] = "h264", ["Part"] = new JsonArray(new JsonObject { ["id"] = 95777, ["size"] = 3_000_000_000L }) }) };
    plexMovies.Add(added);
    rf = await (await lan.SendAsync(Post(lanBase + $"/api/tmdbmovie/{mid}/refresh", new { }))).Content.ReadFromJsonAsync<JsonObject>();
    Check(rf!["owned"]?.ToString() == "5777" && lib.Data.Movies.Any(m => m.Key == "5777" && m.TmdbId == mid), "refresh finds it once it's in Plex and adds it");
    Check(MissingMoviesNow() == mm0 - 1, "and it leaves Missing Movies");
    Check((await lan.GetFromJsonAsync<JsonObject>(lanBase + $"/api/tmdbmovie/{mid}"))!["owned"]!.ToString() == "5777", "its page now points to the normal movie page");
    plexMovies.Remove(added);
    await Idle22(); await lan.SendAsync(Post(lanBase + "/api/refresh", new { })); await Idle22();
    Check(MissingMoviesNow() == mm0 && !lib.Data.Movies.Any(m => m.Key == "5777"), "gone again after a full refresh without it");
    // Watch for this from a movie page (a movie that's in no collection)
    Check((await lan.GetAsync(lanBase + "/api/tmdbmovie/900001")).IsSuccessStatusCode, "page for a movie that's in no collection");
    var wr = await lan.SendAsync(Post(lanBase + "/api/upcoming/watch", new { kind = "movie", id = 900001, on = true }));
    var wi = lib.Data.Watching.FirstOrDefault(w => w.Id == 900001);
    Check(wr.IsSuccessStatusCode && wi != null && wi.Digital == Ahead(60) && wi.Theatrical == Ahead(20), "Watch for this from a movie page");
    await lan.SendAsync(Post(lanBase + "/api/upcoming/watch", new { kind = "movie", id = 900001, on = false }));
    Check(!lib.Data.Watching.Any(), "and stop watching");
}
// ---------- 2.3.0: "This match is right", backups, Advanced search
{
    // confirm a match
    var cs = LibraryStore.Clone(lib.Data).Shows.First(x => x.Key == "1002"); var origTitle = cs.SourceTitle; var origYear = cs.SourceYear;
    cs.SourceTitle = "Something Else Entirely"; cs.SourceYear = 1901; lib.UpdateShow(cs);
    async Task<JsonObject> Sum(string k) => (await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/shows/" + k))!["summary"]!.AsObject();
    Check((await Sum("1002"))["suspect"]!.GetValue<bool>(), "a doubtful match warns");
    Check((await lan.SendAsync(Post(lanBase + "/api/shows/1002/confirm", new { on = true }))).IsSuccessStatusCode, "This match is right");
    var cj = await Sum("1002");
    Check(!cj["suspect"]!.GetValue<bool>() && cj["confirmed"]!.GetValue<bool>() && lib.Data.ConfirmedMatches["show:1002"] == Analysis.MatchSig(cs), "warning gone, confirmation remembered");
    lib.Publish(LibraryStore.Clone(lib.Data));
    Check(!(await Sum("1002"))["suspect"]!.GetValue<bool>(), "kept across a refresh");
    var cs2 = LibraryStore.Clone(lib.Data).Shows.First(x => x.Key == "1002"); var origId = cs2.SourceId; cs2.SourceId = "999999"; lib.UpdateShow(cs2);
    Check((await Sum("1002"))["suspect"]!.GetValue<bool>(), "a different match can warn again");
    cs2.SourceId = origId; lib.UpdateShow(cs2);
    await lan.SendAsync(Post(lanBase + "/api/shows/1002/confirm", new { on = false }));
    Check((await Sum("1002"))["suspect"]!.GetValue<bool>() && !lib.Data.ConfirmedMatches.ContainsKey("show:1002"), "Undo");
    cs2.SourceTitle = origTitle; cs2.SourceYear = origYear; lib.UpdateShow(cs2);
    var mv23 = LibraryStore.Clone(lib.Data).Movies.First(x => x.TmdbId != null);
    Check((await lan.SendAsync(Post(lanBase + $"/api/movies/{mv23.Key}/confirm", new { on = true }))).IsSuccessStatusCode && lib.Data.ConfirmedMatches.ContainsKey("movie:" + mv23.Key), "movies too");
    await lan.SendAsync(Post(lanBase + $"/api/movies/{mv23.Key}/confirm", new { on = false }));

    // backups
    var bdir = Path.Combine(Path.GetTempPath(), "bb-backups-" + Guid.NewGuid().ToString("N")[..8]);
    var L = server.LocalBaseUrl;
    Check((await lan.GetAsync(lanBase + "/api/backup")).StatusCode == HttpStatusCode.Forbidden, "backups: Blockbustarr window only");
    Check((await local.SendAsync(Post(L + "/api/backup/settings", new { time = "25:00" }))).StatusCode == HttpStatusCode.BadRequest, "bad time refused");
    Check((await local.SendAsync(Post(L + "/api/backup/settings", new { folder = "relative\\path" }))).StatusCode == HttpStatusCode.BadRequest, "relative folder refused");
    var bs = await (await local.SendAsync(Post(L + "/api/backup/settings", new { on = true, freq = "daily", time = "03:00", folder = bdir, keep = 2 }))).Content.ReadFromJsonAsync<JsonObject>();
    Check(bs!["on"]!.GetValue<bool>() && bs["folder"]!.ToString() == bdir && bs["next"] != null, "backup settings saved");
    Check(!server.Backups.Due(DateTime.Now), "a new schedule doesn't fire straight away");
    var bn = await (await local.SendAsync(Post(L + "/api/backup/now", new { }))).Content.ReadFromJsonAsync<JsonObject>();
    var bfile = Path.Combine(bdir, bn!["name"]!.ToString());
    using (var z = System.IO.Compression.ZipFile.OpenRead(bfile))
        Check(z.GetEntry("library.json") != null && z.GetEntry("settings.json") != null, "Back up now: zip with your choices and settings");
    settings.Update(x => x.BackupLastUtc = DateTime.UtcNow.AddDays(-3));
    Check(server.Backups.Due(DateTime.Now), "missed backup is due");
    await server.Backups.CheckAsync(DateTime.Now);
    Check(!server.Backups.Due(DateTime.Now) && settings.Current.BackupLastError == null, "missed backup runs at the next check");
    await server.Backups.RunAsync("test");
    var blist = (await local.GetFromJsonAsync<JsonObject>(L + "/api/backup"))!["files"]!.AsArray();
    Check(blist.Count == 2, "keeps the newest 2: " + blist.Count);
    var wk = new MediarrSettings { BackupFreq = "weekly", BackupDay = 0, BackupTime = "03:00" };
    var slot = BackupService.LastSlot(wk, new DateTime(2026, 12, 16, 12, 0, 0));
    Check(slot == new DateTime(2026, 12, 13, 3, 0, 0) && BackupService.NextSlot(wk, new DateTime(2026, 12, 16, 12, 0, 0)) == new DateTime(2026, 12, 20, 3, 0, 0), "weekly schedule (Sundays 3 AM)");
    Check(BackupService.LastSlot(new MediarrSettings { BackupTime = "03:00" }, new DateTime(2026, 12, 16, 2, 0, 0)) == new DateTime(2026, 12, 15, 3, 0, 0), "daily schedule before today's time");
    // restore puts choices back
    var newest = blist[0]!["name"]!.ToString();
    lib.SetShowMonitored("1004", false);
    Check(lib.Data.UnmonitoredShows.Contains("1004"), "(changed a choice)");
    Check((await local.SendAsync(Post(L + "/api/backup/restore", new { name = "../../etc/passwd" }))).StatusCode == HttpStatusCode.BadRequest, "restore only takes backup names");
    var rr = await local.SendAsync(Post(L + "/api/backup/restore", new { name = newest }));
    Check(rr.IsSuccessStatusCode && !lib.Data.UnmonitoredShows.Contains("1004"), "Restore puts your choices back");
    async Task Idle23() { await Task.Delay(300); for (int i = 0; i < 300 && (await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/status"))!["refresh"]!["running"]!.GetValue<bool>(); i++) await Task.Delay(100); }
    await Idle23();
    await local.SendAsync(Post(L + "/api/backup/settings", new { on = false, folder = "" }));
    try { Directory.Delete(bdir, true); } catch { }

    // Advanced search
    await lan.SendAsync(Post(lanBase + "/api/refresh", new { })); await Idle23();
    var fa = (await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/files?per=200"))!;
    var ftotal = fa["total"]!.GetValue<int>();
    var tvN = (await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/files?kind=tv"))!["total"]!.GetValue<int>();
    var mvN = (await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/files?kind=movie"))!["total"]!.GetValue<int>();
    Check(ftotal > 0 && tvN > 0 && mvN > 0 && tvN + mvN == ftotal && !fa["needsRefresh"]!.GetValue<bool>(), $"one row per file: {tvN} TV + {mvN} movie files");
    var ext0 = fa["facets"]!["ext"]!.AsArray()[0]!;
    var byExt = (await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/files?ext=" + ext0["value"]))!;
    Check(byExt["total"]!.GetValue<int>() == ext0["count"]!.GetValue<int>() && byExt["rows"]!.AsArray().All(r => r!["ext"]!.ToString() == ext0["value"]!.ToString()), "file type filter (." + ext0["value"] + ")");
    var sizes = fa["rows"]!.AsArray().Select(r => r!["size"]!.GetValue<long>()).Where(x => x > 0).OrderBy(x => x).ToList();
    var mid = sizes[sizes.Count / 2];
    var small23 = (await lan.GetFromJsonAsync<JsonObject>(lanBase + $"/api/files?max={mid}"))!["rows"]!.AsArray();
    var big23 = (await lan.GetFromJsonAsync<JsonObject>(lanBase + $"/api/files?min={mid}"))!["rows"]!.AsArray();
    Check(small23.All(r => r!["size"]!.GetValue<long>() <= mid && r["size"]!.GetValue<long>() > 0) && big23.All(r => r!["size"]!.GetValue<long>() >= mid), "size filters");
    var sorted = (await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/files?sort=size&dir=desc&per=20"))!["rows"]!.AsArray().Select(r => r!["size"]!.GetValue<long>()).ToList();
    Check(sorted.SequenceEqual(sorted.OrderByDescending(x => x)), "sort by size");
    Check((await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/files?q=zzzz-no-such-file"))!["total"]!.GetValue<int>() == 0, "name filter");
    Check((await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/files?unusual=any"))!["total"] != null, "unusual filter runs");
    var ptxt = await lan.GetStringAsync(lanBase + "/api/files?kind=movie&format=paths");
    Check(ptxt.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length == mvN, "Copy paths gives every matching file");
    var csvR = await lan.GetAsync(lanBase + "/api/files?format=csv");
    var csvT = await csvR.Content.ReadAsStringAsync();
    Check(csvR.Content.Headers.ContentType!.MediaType == "text/csv" && csvT.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length == ftotal + 1, "CSV export");
    var aPath = fa["rows"]!.AsArray()[0]!["path"]!.ToString();
    Check((await lan.SendAsync(Post(lanBase + "/api/files/open", new { path = aPath }))).StatusCode == HttpStatusCode.Forbidden, "open folder: window only");
    Check((await local.SendAsync(Post(L + "/api/files/open", new { path = "C:\\Windows\\win.ini" }))).StatusCode == HttpStatusCode.NotFound, "open folder only for files in the library");
}

// ---------- 2.3.1: Refresh movie reads the description, your match wins, versioned posters, Forget this movie
{
    async Task Idle31() { await Task.Delay(300); for (int i = 0; i < 300 && (await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/status"))!["refresh"]!["running"]!.GetValue<bool>(); i++) await Task.Delay(100); }
    async Task Full31() { await Idle31(); await lan.SendAsync(Post(lanBase + "/api/refresh", new { })); await Idle31(); }
    async Task<JsonObject> Mv(string k) => (await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/movies/" + k))!;
    const string k31 = "5000";
    var pm = plexMovies.First(x => x!["ratingKey"]!.ToString() == k31)!.AsObject();
    var oldSum = pm["summary"]?.ToString(); var oldRating = pm["userRating"]?.GetValue<double>();
    // the movie's own Refresh takes the description and rating from Plex
    pm["summary"] = "Corrected summary from Plex."; pm["userRating"] = 6.0; pm["thumb"] = "/library/metadata/5000/thumb/111";
    var rr = await lan.SendAsync(Post(lanBase + $"/api/movies/{k31}/refresh", new { }));
    var md = await Mv(k31);
    Check(rr.IsSuccessStatusCode && md["overview"]!.ToString() == "Corrected summary from Plex." && md["rating"]!.GetValue<double>() == 6, "Refresh movie takes the new description and rating from Plex");
    // poster address changes when Plex's poster changes
    var showPoster0 = (await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/shows/1000"))!["summary"]!["poster"]?.ToString();
    var p1 = md["poster"]!.ToString();
    pm["thumb"] = "/library/metadata/5000/thumb/222";
    await lan.SendAsync(Post(lanBase + $"/api/movies/{k31}/refresh", new { }));
    var p2 = (await Mv(k31))["poster"]!.ToString();
    Check(p1.StartsWith("/img/plex/5000?v=") && p2.StartsWith("/img/plex/5000?v=") && p1 != p2, $"poster address changes with Plex's poster ({p1} → {p2})");
    var sv = showPoster0 is string sp0 ? (await lan.GetAsync(lanBase + sp0)).StatusCode : HttpStatusCode.OK; var su = (await lan.GetAsync(lanBase + "/img/plex/1000")).StatusCode;
    Check(sv == su, $"versioned poster address serves like the plain one ({sv} / {su})");
    var listPoster = (await lan.GetFromJsonAsync<JsonArray>(lanBase + "/api/movies"))!.First(x => x!["key"]!.ToString() == k31)!["poster"]!.ToString();
    Check(listPoster == p2, "movie list uses the same versioned address");
    var showPoster = (await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/shows/1000"))!["summary"]!["poster"]?.ToString();
    Check(showPoster == null || showPoster.StartsWith("/img/plex/1000?v="), "show posters are versioned too: " + showPoster);
    // your own Fix match: TMDB's description and poster for that match win over Plex's
    var tid = md["tmdbId"]!.GetValue<int>();
    var mr = await lan.SendAsync(Post(lanBase + $"/api/movies/{k31}/match", new { id = tid.ToString() }));
    await Idle31();
    var mm = await Mv(k31);
    Check(mr.IsSuccessStatusCode && mm["manual"]!.GetValue<bool>() && mm["overview"]!.ToString() == $"TMDB overview {tid}" && mm["poster"]!.ToString() == $"/img/tmdb/p{tid}.jpg",
        $"Fix match: TMDB's description and poster shown ({mm["overview"]} / {mm["poster"]})");
    await lan.SendAsync(Post(lanBase + $"/api/movies/{k31}/match", new { clear = true })); await Idle31();
    Check((await Mv(k31))["overview"]!.ToString() == "Corrected summary from Plex.", "Use Plex's match: back to Plex's description");
    // Forget this movie: only Blockbustarr's record goes; a full refresh brings it back
    await lan.SendAsync(Post(lanBase + $"/api/movies/{k31}/match", new { id = tid.ToString() })); await Idle31();
    await lan.SendAsync(Post(lanBase + $"/api/movies/{k31}/confirm", new { on = true }));
    var fr = await lan.SendAsync(Post(lanBase + $"/api/movies/{k31}/forget", new { }));
    Check(fr.IsSuccessStatusCode && (await lan.GetAsync(lanBase + $"/api/movies/{k31}")).StatusCode == HttpStatusCode.NotFound, "Forget this movie removes it from Blockbustarr");
    Check(!lib.Data.MovieMatches.ContainsKey(k31) && !lib.Data.ConfirmedMatches.ContainsKey("movie:" + k31), "its Fix match and confirmation are cleared");
    Check(plexMovies.Any(x => x!["ratingKey"]!.ToString() == k31), "Plex untouched");
    Check((await lan.SendAsync(Post(lanBase + "/api/movies/999999/forget", new { }))).StatusCode == HttpStatusCode.NotFound, "forget unknown movie: 404");
    Check((await lan.SendAsync(Post(lanBase + "/api/movies/5001/forget", new { }, header: false))).StatusCode == HttpStatusCode.Forbidden, "forget needs the app header");
    await Full31();
    var back31 = await Mv(k31);
    Check(back31["overview"]!.ToString() == "Corrected summary from Plex." && !back31["manual"]!.GetValue<bool>() && back31["tmdbId"]!.GetValue<int>() == tid, "full refresh adds it back fresh from Plex");
    // put things back
    if (oldSum == null) pm.Remove("summary"); else pm["summary"] = oldSum;
    if (oldRating == null) pm.Remove("userRating"); else pm["userRating"] = oldRating;
    pm.Remove("thumb");
    await Full31();
}

// ---------- 2.3.2: "No listing exists" for movies and shows; watch-list movies on Missing carry their TMDB id
{
    async Task Idle32() { await Task.Delay(300); for (int i = 0; i < 300 && (await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/status"))!["refresh"]!["running"]!.GetValue<bool>(); i++) await Task.Delay(100); }
    async Task Full32(bool all = false) { await Idle32(); await lan.SendAsync(Post(lanBase + "/api/refresh", new { everything = all })); await Idle32(); }
    // a fan edit: a Plex movie with no ids at all
    plexMovies.Add(new JsonObject { ["ratingKey"] = "5900", ["title"] = "My Fan Edit", ["year"] = 2020, ["addedAt"] = 1710000000L,
        ["Media"] = new JsonArray(new JsonObject { ["videoResolution"] = "1080", ["Part"] = new JsonArray(new JsonObject { ["size"] = 1000000L, ["file"] = @"W:\Movies\My Fan Edit\My Fan Edit.mkv" }) }) });
    await Full32();
    var fe = await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/movies/5900");
    Check(fe!["error"] != null && !fe["noListing"]!.GetValue<bool>(), "fan edit movie: warned before marking");
    var mvAll = (await lan.GetFromJsonAsync<JsonArray>(lanBase + "/api/movies"))!;
    var withMatch = mvAll.First(x => x!["tmdbId"] != null)!["key"]!.ToString();
    Check((await lan.SendAsync(Post(lanBase + $"/api/movies/{withMatch}/nolisting", new { on = true }))).StatusCode == HttpStatusCode.BadRequest, "can't mark a matched movie as having no listing");
    Check((await lan.SendAsync(Post(lanBase + "/api/movies/5900/nolisting", new { on = true }, header: false))).StatusCode == HttpStatusCode.Forbidden, "no-listing needs the app header");
    Check((await lan.SendAsync(Post(lanBase + "/api/movies/5900/nolisting", new { on = true }))).IsSuccessStatusCode, "mark movie: no listing");
    fe = await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/movies/5900");
    Check(fe!["error"] == null && fe["noListing"]!.GetValue<bool>(), "marked movie: no warning, marked");
    var fetched0 = lib.Data.Movies.First(x => x.Key == "5900").MetaFetchedUtc;
    await Full32(all: true);
    var mr32 = lib.Data.Movies.First(x => x.Key == "5900");
    Check(mr32.NoListing && mr32.MetaFetchedUtc == fetched0, "marked movie isn't looked up, even on a full 'everything' refresh");
    var files = (await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/files?q=Fan%20Edit"))!;
    Check(files["total"]!.GetValue<int>() == 1, "marked movie still in Advanced search");
    // Plex finds an id later: the mark goes by itself
    var fan = plexMovies.First(x => x!["ratingKey"]!.ToString() == "5900")!.AsObject();
    fan["Guid"] = new JsonArray(new JsonObject { ["id"] = $"tmdb://{owned[0]}" });
    await Full32();
    Check(!lib.Data.NoListing.ContainsKey("movie:5900") && !lib.Data.Movies.First(x => x.Key == "5900").NoListing, "mark clears itself when Plex gets an id");
    // Undo and Forget clear it
    fan.Remove("Guid"); await Full32();
    await lan.SendAsync(Post(lanBase + "/api/movies/5900/nolisting", new { on = true }));
    await lan.SendAsync(Post(lanBase + "/api/movies/5900/nolisting", new { on = false }));
    Check(!lib.Data.NoListing.ContainsKey("movie:5900") && (await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/movies/5900"))!["error"] != null, "Undo: warned again");
    await lan.SendAsync(Post(lanBase + "/api/movies/5900/nolisting", new { on = true }));
    await lan.SendAsync(Post(lanBase + "/api/movies/5900/forget", new { }));
    Check(!lib.Data.NoListing.ContainsKey("movie:5900"), "Forget this movie clears the mark");
    plexMovies.Remove(plexMovies.First(x => x!["ratingKey"]!.ToString() == "5900")); await Full32();

    // a show with no listing (Family Videos has no ids)
    var fv = lib.Data.Shows.First(x => x.Title == "Family Videos");
    var shList = (await lan.GetFromJsonAsync<JsonArray>(lanBase + "/api/shows"))!;
    var withEps = shList.First(x => x!["error"] == null && x["key"]!.ToString() != fv.Key)!["key"]!.ToString();
    Check((await lan.SendAsync(Post(lanBase + $"/api/shows/{withEps}/nolisting", new { on = true }))).StatusCode == HttpStatusCode.BadRequest, "can't mark a show that has an episode list");
    Check((await lan.SendAsync(Post(lanBase + $"/api/shows/{fv.Key}/nolisting", new { on = true }))).IsSuccessStatusCode, "mark show: no listing");
    var fvs = (await lan.GetFromJsonAsync<JsonArray>(lanBase + "/api/shows"))!.First(x => x!["key"]!.ToString() == fv.Key)!;
    Check(fvs["error"] == null && fvs["noListing"]!.GetValue<bool>(), "marked show: out of 'No episode list', marked");
    var sf0 = lib.Data.Shows.First(x => x.Key == fv.Key).MetaFetchedUtc;
    await Full32(all: true);
    Check(lib.Data.Shows.First(x => x.Key == fv.Key).MetaFetchedUtc == sf0 && lib.Data.Shows.First(x => x.Key == fv.Key).NoListing, "marked show isn't looked up, even on 'everything'");
    await lan.SendAsync(Post(lanBase + $"/api/shows/{fv.Key}/nolisting", new { on = false }));
    Check(!lib.Data.NoListing.ContainsKey("show:" + fv.Key), "show Undo clears the mark");
    await Full32(all: true);
    Check(lib.Data.Shows.First(x => x.Key == fv.Key).MetaFetchedUtc != sf0, "after Undo it's looked up again");
}

// ---------- 2.3.3: smarter title check, Plex-id movies only warn on year, first-showing year
{
    bool Same(string a, string b) => Analysis.Norm(a) == Analysis.Norm(b);
    Check(Same("The Fantastic Four: First Steps", "The Fantastic 4: First Steps"), "Four = 4");
    Check(Same("Rocky IV", "Rocky 4") && Same("The Godfather Part II", "The Godfather: Part 2"), "Roman numerals = digits");
    Check(Same("Amélie", "Amelie") && Same("Pokémon: Detective Pikachu", "Pokemon Detective Pikachu"), "accents folded");
    Check(Same("The Fifth Element", "5th Element") && Same("Ocean's Twelve", "Oceans 12"), "ordinals and number words");
    Check(Same("I, Robot", "I Robot") && !Same("I, Robot", "1 Robot"), "a lone I stays a word");
    Check(!Same("Civil War", "Civil 2ar") && Same("Mix", "mix") && !Same("Rocky", "Rocky 2"), "numerals only as whole words; different titles stay different");
    var plexId = new MovieRec { Key = "x1", Title = "Apocalypse Cult", Year = 2014, TmdbId = 260163, SourceTitle = "Apocalyptic", SourceYear = 2014 };
    Check(!Analysis.Suspect(plexId), "TMDB id from Plex: a differently worded title doesn't warn");
    var plexIdYear = new MovieRec { Key = "x2", Title = "Same", Year = 2014, TmdbId = 1, SourceTitle = "Other", SourceYear = 2019 };
    Check(Analysis.Suspect(plexIdYear), "TMDB id from Plex: a year 5 off still warns");
    var manualOdd = new MovieRec { Key = "x3", Title = "Apocalypse Cult", Year = 2014, TmdbId = 260163, SourceTitle = "Apocalyptic", SourceYear = 2014, ManualMatch = true };
    Check(Analysis.Suspect(manualOdd), "your own Fix match still gets the title check");
    var evil = JsonNode.Parse("""{"release_date":"1983-04-15","release_dates":{"results":[{"iso_3166_1":"US","release_dates":[{"type":2,"release_date":"1981-10-15T00:00:00.000Z"},{"type":3,"release_date":"1983-04-15T00:00:00.000Z"},{"type":5,"release_date":"1980-01-01T00:00:00.000Z"}]},{"iso_3166_1":"DK","release_dates":[{"type":3,"release_date":"1981-09-10T00:00:00.000Z"}]}]}}""");
    Check(UpcomingService.FirstYear(evil) == 1981, "year = first showing anywhere (The Evil Dead: 1981, not 1983; disc dates ignored)");
    Check(UpcomingService.FirstYear(JsonNode.Parse("""{"release_date":"2025-07-25"}""")) == 2025, "no release list: main release date");
    // the movie list reflects it: Plex-id movies with only a wording difference aren't flagged
    var flagged = (await lan.GetFromJsonAsync<JsonArray>(lanBase + "/api/movies"))!.Where(x => x!["suspect"]!.GetValue<bool>()).Select(x => x!["title"]!.ToString()).ToList();
    Check(flagged.All(ti => lib.Data.Movies.First(m => m.Title == ti) is var mm && (mm.Year == null || mm.SourceYear == null || Math.Abs(mm.Year.Value - mm.SourceYear.Value) > 1)), "only year differences flag Plex-id movies: " + string.Join(", ", flagged));
}

// ---------- 2.3.4: size on disk per show folder (and the show total)
{
    var one = lib.Data.Shows.First(x => x.Folders.Count == 1 && x.SizeBytes > 0);
    var dj = (await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/shows/" + one.Key))!;
    Check(dj["folders"]![0]!["size"]!.GetValue<long>() == one.SizeBytes && dj["summary"]!["size"]!.GetValue<long>() == one.SizeBytes, "one folder: its size is the show's total");
    var two = new ShowRec { Key = "t2", Title = "Two Drives", Folders = new() { @"S:\TV\Two Drives", @"Y:\TV\Two Drives" }, SizeBytes = 600,
        Have = new() {
            new HaveEp { S = 1, E = 1, Size = 100, Fl = new() { new FileRec { P = @"S:\TV\Two Drives\Season 01\e1.mkv", Sz = 100 } } },
            new HaveEp { S = 1, E = 2, Size = 200, Fl = new() { new FileRec { P = @"s:\tv\two drives\Season 01\e2-e3.mkv", Sz = 200 } } },
            new HaveEp { S = 1, E = 3, Size = 200, Fl = new() { new FileRec { P = @"S:\TV\Two Drives\Season 01\e2-e3.mkv", Sz = 200 } } },
            new HaveEp { S = 2, E = 1, Size = 300, Paths = new() { @"Y:\TV\Two Drives\Season 02\e1.mkv" } } } };
    var fs = Analysis.FolderSizes(two);
    Check(fs.Count == 2 && fs[0] == 300 && fs[1] == 300, $"two folders: split by folder, shared file counted once ({fs[0]} / {fs[1]})");
    two.Have.Add(new HaveEp { S = 2, E = 2, Size = 50, Paths = new() { "a", "b" } });
    Check(Analysis.FolderSizes(two).All(x => x == null), "file list unknown: no folder sizes rather than wrong ones");
    var similar = new ShowRec { Key = "t3", Title = "X", Folders = new() { @"S:\TV\Show", @"S:\TV\Show 2" },
        Have = new() { new HaveEp { S = 1, E = 1, Fl = new() { new FileRec { P = @"S:\TV\Show 2\e.mkv", Sz = 10 } } } } };
    var fs3 = Analysis.FolderSizes(similar);
    Check(fs3[0] == null && fs3[1] == 10, "a folder doesn't count a similarly named folder's files");
}

// ---------- 2.3.5: posters keep coming from Plex when its resizer fails; failures aren't remembered
{
    var pdir = Path.Combine(root, "local", "posters");
    var key235 = "1001";
    foreach (var f in Directory.EnumerateFiles(pdir, $"p{key235}_*.jpg")) File.Delete(f);
    poster235["transcode"] = "down";
    var r1 = await lan.GetAsync(lanBase + "/img/plex/" + key235 + "?v=1&r=235");
    var b1 = await r1.Content.ReadAsByteArrayAsync();
    Check(r1.IsSuccessStatusCode && r1.Content.Headers.ContentType?.MediaType == "image/png" && b1.Length == 12, $"resizer down: Plex's stored artwork is used ({(int)r1.StatusCode})");
    Check(r1.Headers.CacheControl?.MaxAge == TimeSpan.FromDays(1), "a good poster may be remembered for a day");
    Check(Directory.EnumerateFiles(pdir, $"p{key235}_*.jpg").Count() == 1, "and it's saved on this PC");
    // both down: the saved copy is still served even after Plex's art changes (new file name)
    poster235["original"] = "down";
    var sh = lib.Data.Shows.First(x => x.Key == key235); var oldThumb = sh.Thumb;
    var c1 = LibraryStore.Clone(lib.Data).Shows.First(x => x.Key == key235); c1.Thumb = "/library/metadata/1001/thumb/999"; lib.UpdateShow(c1);
    var r2 = await lan.GetAsync(lanBase + "/img/plex/" + key235);
    Check(r2.IsSuccessStatusCode && (await r2.Content.ReadAsByteArrayAsync()).Length == 12 && r2.Headers.CacheControl?.NoCache == true, "Plex unreachable: last saved poster shown, not remembered");
    // nothing saved and Plex fails: not found, and the window must not remember it
    foreach (var f in Directory.EnumerateFiles(pdir, $"p{key235}_*.jpg")) File.Delete(f);
    var r3 = await lan.GetAsync(lanBase + "/img/plex/" + key235);
    Check(r3.StatusCode == HttpStatusCode.NotFound && r3.Headers.CacheControl?.NoStore == true, "a failed poster is never remembered by the window");
    // Plex back: it loads straight away
    poster235.Clear();
    var r4 = await lan.GetAsync(lanBase + "/img/plex/" + key235);
    Check(r4.IsSuccessStatusCode, "Plex back: the poster loads on the next ask");
    // a slow resizer falls back to the stored artwork instead of timing out
    foreach (var f in Directory.EnumerateFiles(pdir, $"p{key235}_*.jpg")) File.Delete(f);
    poster235["transcode"] = "slow";
    var sw235 = System.Diagnostics.Stopwatch.StartNew();
    var r5 = await lan.GetAsync(lanBase + "/img/plex/" + key235);
    Check(r5.IsSuccessStatusCode && sw235.Elapsed < TimeSpan.FromSeconds(24) && r5.Content.Headers.ContentType?.MediaType == "image/png", $"slow resizer: stored artwork after 20 s ({sw235.Elapsed.TotalSeconds:0} s)");
    poster235.Clear();
    var c2 = LibraryStore.Clone(lib.Data).Shows.First(x => x.Key == key235); c2.Thumb = oldThumb; lib.UpdateShow(c2);
}

// ---------- 2.4.0: specials (season 0) and movie file paths
{
    async Task Idle40() { await Task.Delay(300); for (int i = 0; i < 300 && (await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/status"))!["refresh"]!["running"]!.GetValue<bool>(); i++) await Task.Delay(100); }
    // matching: specials only match specials (a special that aired the same day as an episode can't take it)
    var sh = new ShowRec { Key = "sp1", Title = "Sp", Episodes = new() {
            new SrcEp { S = 1, E = 1, Air = "2020-01-01" }, new SrcEp { S = 1, E = 2, Air = "2020-01-08" },
            new SrcEp { S = 0, E = 1, Air = "2020-01-08" }, new SrcEp { S = 0, E = 2, Air = "2020-06-01" }, new SrcEp { S = 0, E = 3, Air = "2019-01-01" } },
        Have = new() {
            new HaveEp { S = 1, E = 1, Air = "2020-01-01" }, new HaveEp { S = 1, E = 2, Air = "2020-01-08" },
            new HaveEp { S = 0, E = 7, Air = "2020-06-01" } } };   // Plex numbers the June special differently
    var mt = Analysis.MatchEps(sh);
    Check(mt.Have.Contains((1, 2)) && mt.Map[(1, 2)].S == 1, "a special airing the same day doesn't take the regular episode");
    Check(mt.Have.Contains((0, 2)) && !mt.Have.Contains((0, 1)) && !mt.Have.Contains((0, 7)), "a special Plex numbers differently is matched by air date");
    // counts: specials off by default don't change have/aired/missing; turned on, missing ones count
    var off0 = new HashSet<int> { 0 };
    var sum0 = JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(Analysis.ShowSummary(sh, true, "2026-01-01", off: off0)))!;
    Check(sum0["have"]!.GetValue<int>() == 2 && sum0["aired"]!.GetValue<int>() == 2 && sum0["missing"]!.GetValue<int>() == 0 && sum0["seasonsOff"]!.GetValue<int>() == 0 && !sum0["specialsOn"]!.GetValue<bool>(),
        "specials off: show counts as before (2/2, nothing missing, no seasons 'off')");
    var sum1 = JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(Analysis.ShowSummary(sh, true, "2026-01-01", off: new HashSet<int>())))!;
    Check(sum1["have"]!.GetValue<int>() == 3 && sum1["missing"]!.GetValue<int>() == 2 && sum1["specialsOn"]!.GetValue<bool>(), "specials on: owned special counts, 2 missing specials count");
    var det40 = JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(Analysis.ShowDetail(sh, true, "2026-01-01", off: off0)))!;
    var seas = det40["seasons"]!.AsArray();
    Check(seas.Last()!["season"]!.GetValue<int>() == 0 && !seas.Last()!["monitored"]!.GetValue<bool>(), "Specials listed last, not monitored by default");
    Check(seas.Last()!["episodes"]!.AsArray().Count(x => x!["state"]!.ToString() == "have") == 1 && seas.Last()!["episodes"]!.AsArray().All(x => x!["state"]!.ToString() is "have" or "skipped"), "owned special shown as owned, missing ones skipped");
    // the switch: Off() has 0 unless turned on; the seasons call with [0] flips it; "only seasons I have" leaves it
    var k40 = lib.Data.Shows.First(x => x.Episodes.Count > 0 && !x.NotInPlex).Key;
    Check(Analysis.Off(lib.Data, k40)!.Contains(0), "specials off by default for every show");
    await lan.SendAsync(Post(lanBase + $"/api/shows/{k40}/seasons", new { seasons = new[] { 0 }, monitored = true }));
    Check(lib.Data.SpecialsOn.Contains(k40) && !Analysis.Off(lib.Data, k40)!.Contains(0) && !(lib.Data.UnmonitoredSeasons.TryGetValue(k40, out var us0) && us0.Contains(0)), "turning specials on");
    await lan.SendAsync(Post(lanBase + $"/api/shows/{k40}/seasons", new { onlyWithFiles = true }));
    Check(lib.Data.SpecialsOn.Contains(k40), "'Only seasons I have' leaves specials as they are");
    await lan.SendAsync(Post(lanBase + $"/api/shows/{k40}/seasons", new { seasons = new[] { 0 }, monitored = false }));
    await lan.SendAsync(Post(lanBase + $"/api/shows/{k40}/seasons", new { seasons = lib.Data.Shows.First(x => x.Key == k40).Episodes.Select(e => e.S).Distinct().ToArray(), monitored = true }));
    Check(!lib.Data.SpecialsOn.Contains(k40) && Analysis.Off(lib.Data, k40)!.SetEquals(new[] { 0 }), "turned off again; other seasons back on");
    // reading Plex: a season 0 file is now an owned episode, in Advanced search and the show's files
    var before40 = (await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/shows/" + k40))!["summary"]!;
    int miss40 = before40["missing"]!.GetValue<int>(), have40 = before40["have"]!.GetValue<int>();
    plexEps.Add(new JsonObject { ["grandparentRatingKey"] = k40, ["parentIndex"] = 0, ["index"] = 1, ["originallyAvailableAt"] = "2015-05-05",
        ["Media"] = new JsonArray(new JsonObject { ["videoResolution"] = "1080", ["Part"] = new JsonArray(new JsonObject { ["size"] = 5000L, ["file"] = @"S:\TV\Special\Season 00\special.mkv" }) }) });
    await Idle40(); await lan.SendAsync(Post(lanBase + "/api/refresh", new { })); await Idle40();
    var srec = lib.Data.Shows.First(x => x.Key == k40);
    Check(srec.Have.Any(h => h.S == 0 && h.E == 1), "Plex's season 0 file is read");
    var fsrch = (await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/files?q=special.mkv"))!;
    Check(fsrch["total"]!.GetValue<int>() == 1, "and it shows in Advanced search");
    var sdet = (await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/shows/" + k40))!;
    Check(sdet["summary"]!["missing"]!.GetValue<int>() == miss40 && sdet["summary"]!["have"]!.GetValue<int>() == have40, "an owned special doesn't change the show's counts while specials are off");
    plexEps.Remove(plexEps.First(e => e!["grandparentRatingKey"]!.ToString() == k40 && e["parentIndex"]!.GetValue<int>() == 0));
    await Idle40(); await lan.SendAsync(Post(lanBase + "/api/refresh", new { })); await Idle40();

    // movie file paths: each file's path (mapped), Plex's path and size
    var mk = lib.Data.Movies.First(x => x.Fl is { Count: > 0 });
    var mj = (await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/movies/" + mk.Key))!;
    var fl = mj["fileList"]!.AsArray();
    Check(fl.Count == mk.Fl!.Select(f => f.P).Distinct(StringComparer.OrdinalIgnoreCase).Count() && fl[0]!["plex"]!.ToString() == mk.Fl[0].P && fl[0]!["size"]!.GetValue<long>() == mk.Fl[0].Sz,
        $"movie page gets each file's path and size ({fl[0]!["path"]})");
}

// ---------- 2.5.0: English TVDB titles, Missing as CSV, pages for shows you don't track
{
    // English titles: a Japanese TVDB show gets its English episode titles; no translation keeps the original
    tvdbJapanese = true;
    var rr = await lan.SendAsync(Post(lanBase + "/api/shows/1997/refresh", new { }));
    var gd25 = lib.Data.Shows.First(x => x.Key == "1997");
    var g0 = guidance[0]; var g1 = guidance[1]; var g2 = guidance[2];
    string? T((int S, int E) k) => gd25.Episodes.FirstOrDefault(e => e.S == k.S && e.E == k.E)?.Title;
    Check(rr.IsSuccessStatusCode && T((g2.S, g2.E)) == $"English {g2.S}.{g2.E}", "Japanese show: English episode titles used (" + T((g2.S, g2.E)) + ")");
    Check(T((g0.S, g0.E)) == $"第{g0.E}話" && T((g1.S, g1.E)) == $"第{g1.E}話", "no English title (or only the Japanese one): original kept");
    Check(gd25.MetaVer == 2, "show marked as read with English titles");
    tvdbJapanese = false;
    await lan.SendAsync(Post(lanBase + "/api/shows/1997/refresh", new { }));
    Check(lib.Data.Shows.First(x => x.Key == "1997").Episodes.Any(e => e.Title == $"Episode {g2.S}.{g2.E}"), "English-language show: titles as before, no extra lookup");
    // one-time re-read: a TVDB show read by an older version is due again
    var old = LibraryStore.Clone(lib.Data).Shows.First(x => x.Key == "1997"); old.MetaVer = 0; lib.UpdateShow(old);
    var st0 = lib.Data.Shows.First(x => x.Key == "1997").MetaFetchedUtc;
    await Task.Delay(300); await lan.SendAsync(Post(lanBase + "/api/refresh", new { }));
    for (int i = 0; i < 300 && (await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/status"))!["refresh"]!["running"]!.GetValue<bool>(); i++) await Task.Delay(100);
    Check(lib.Data.Shows.First(x => x.Key == "1997").MetaFetchedUtc != st0 && lib.Data.Shows.First(x => x.Key == "1997").MetaVer == 2, "TVDB shows from older versions are re-read once");

    // Missing as CSV
    var mj = (await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/missing"))!;
    var tvCsv = await lan.GetAsync(lanBase + "/api/missing.csv?kind=tv");
    var tvText = await tvCsv.Content.ReadAsStringAsync();
    var tvLines = tvText.TrimStart('\uFEFF').Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
    Check(tvCsv.IsSuccessStatusCode && tvCsv.Content.Headers.ContentType!.MediaType == "text/csv" && tvLines[0] == "Show,Year,Season,Episode,Code,Title,Air date", "Missing TV CSV: header");
    Check(tvLines.Length - 1 == mj["episodeCount"]!.GetValue<int>(), $"Missing TV CSV: one row per missing episode ({tvLines.Length - 1} / {mj["episodeCount"]})");
    var mvLines = (await lan.GetStringAsync(lanBase + "/api/missing.csv?kind=movies")).TrimStart('\uFEFF').Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
    Check(mvLines[0] == "Title,Release,Collection,TMDB id" && mvLines.Length - 1 == mj["movieCount"]!.GetValue<int>(), $"Missing Movies CSV: one row per missing movie ({mvLines.Length - 1} / {mj["movieCount"]})");
    Check(FileSearch.Csv("=HYPERLINK(1)") == "'=HYPERLINK(1)" && FileSearch.Csv("a,b") == "\"a,b\"", "CSV cells: formulas defused, commas quoted");
    Check((await local.GetAsync(server.LocalBaseUrl + "/api/missing.csv")).IsSuccessStatusCode && (await Client(out _).GetAsync(lanBase + "/api/missing.csv")).StatusCode != HttpStatusCode.OK, "CSV needs to be signed in");

    // page for a show you don't track
    var sj = (await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/tmdbshow/910002"))!;
    Check(sj["title"]!.ToString() == "Returning Show" && sj["network"]!.ToString() == "Netflix" && sj["owned"] == null && sj["imdb"]!.ToString() == "tt9100002", "show page: details from TMDB");
    var sseas = sj["seasons"]!.AsArray();
    Check(sseas.Count == 3 && sseas[0]!["season"]!.GetValue<int>() == 1 && sseas[2]!["season"]!.GetValue<int>() == 0 && sj["next"]!["s"]!.GetValue<int>() == 3, "seasons listed (specials last) and the next episode");
    await lan.SendAsync(Post(lanBase + "/api/upcoming/watch", new { kind = "tv", id = 910002, on = true }));
    Check((await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/tmdbshow/910002"))!["watching"]!.GetValue<bool>(), "shows whether it's on the watch list");
    await lan.SendAsync(Post(lanBase + "/api/upcoming/watch", new { kind = "tv", id = 910002, on = false }));
    Check((await lan.GetAsync(lanBase + "/api/tmdbshow/999999")).StatusCode == HttpStatusCode.NotFound, "unknown show: not found");
    var tracked = lib.Data.Shows.FirstOrDefault(x => x.TmdbId != null && int.TryParse(x.TmdbId, out _));
    if (tracked != null) Check((await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/tmdbshow/" + tracked.TmdbId))!["owned"]!.ToString() == tracked.Key, "a show you already track opens its own page");
    Check((await lan.SendAsync(Post(lanBase + "/api/tmdbshow/910002/refresh", new { }))).IsSuccessStatusCode, "show page Refresh");
}
int MissingMoviesNow() => lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/status").Result!["stats"]!["missingMovies"]!.GetValue<int>();
int MissingEpsNow() => lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/status").Result!["stats"]!["missingEpisodes"]!.GetValue<int>();
int MissingMovies() => lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/status").Result!["stats"]!["missingMovies"]!.GetValue<int>();
var mmBefore = MissingMovies();
Check((await lan.SendAsync(Post(lanBase + "/api/movies/5999/match", new { id = "abc" }))).StatusCode == HttpStatusCode.BadRequest, "movie match id validated");
r = await lan.SendAsync(Post(lanBase + "/api/movies/5999/match", new { id = "196" }));
Check(r.IsSuccessStatusCode, "manual movie match saved");
var mv2 = await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/movies/5999");
Check(mv2!["tmdbId"]!.GetValue<int>() == 196 && mv2["manual"]!.GetValue<bool>() && mv2["collection"]!["id"]!.GetValue<int>() == 264, "movie now matched to BTTF Part III");
Check(MissingMovies() == mmBefore - 1, "collection updated: BTTF complete");
lib.Publish(LibraryStore.Clone(lib.Data));
Check(lib.Data.MovieMatches.ContainsKey("5999"), "movie match survives a refresh publish");
await lan.SendAsync(Post(lanBase + "/api/movies/5999/match", new { clear = true }));
Check(MissingMovies() == mmBefore && (await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/movies/5999"))!["tmdbId"] == null, "clearing goes back to Plex's (none)");
r = await lan.SendAsync(Post(lanBase + "/api/movies/5000/refresh", new { }));
Check(r.IsSuccessStatusCode, "refresh one movie");

// 1.1: size, added, links
var s2 = showList!.First(s => s!["key"]!.ToString() == "1002")!;
Check(s2["size"]!.GetValue<long>() == expectedSize["1002"], $"double-episode file counted once in size ({s2["size"]} vs {expectedSize["1002"]})");
Check(s2["added"]!.GetValue<long>() == 1700000000L + 2 * 86400L, "date added from Plex");
Check(s2["imdb"]?.ToString().StartsWith("tt") == true, "IMDb id on show");
Check(s2["tmdb"] != null, "TMDB id looked up for show");
var mv = await lan.GetFromJsonAsync<JsonArray>(lanBase + "/api/movies");
Check(mv!.Any(m => m!["size"]!.GetValue<long>() > 0 && m["added"] != null && m["imdb"] != null), "movie size, added date and IMDb id");
var colParts = (await lan.GetFromJsonAsync<JsonArray>(lanBase + "/api/collections"))!.SelectMany(c => c!["parts"]!.AsArray()).ToList();
Check(colParts.Any(p => p!["imdb"]?.ToString() == "tt0000105"), "owned collection movie has IMDb id");

// 1.1: tracking modes
var tShow = showList!.First(s => s!["missing"]!.GetValue<int>() > 0)!; var tKey = tShow["key"]!.ToString(); var tMiss = tShow["missing"]!.GetValue<int>();
int MissingNow() => lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/status").Result!["stats"]!["missingEpisodes"]!.GetValue<int>();
Check((await lan.SendAsync(Post(lanBase + $"/api/shows/{tKey}/tracking", new { mode = "sideways", days = 7 }))).StatusCode == HttpStatusCode.BadRequest, "bad tracking mode refused");
Check((await lan.SendAsync(Post(lanBase + $"/api/shows/{tKey}/tracking", new { mode = "recent", days = 0 }))).StatusCode == HttpStatusCode.BadRequest, "bad tracking days refused");
await lan.SendAsync(Post(lanBase + $"/api/shows/{tKey}/tracking", new { mode = "upcoming", days = 7 }));
Check(MissingNow() == expectedMissing - tMiss, "upcoming-only show has no missing episodes");
var tDet = await lan.GetFromJsonAsync<JsonObject>(lanBase + $"/api/shows/{tKey}");
Check(tDet!["seasons"]!.AsArray().SelectMany(x => x!["episodes"]!.AsArray()).Any(e => e!["state"]!.ToString() == "skipped"), "older episodes shown as not tracked");
Check(tDet["summary"]!["tracking"]!["mode"]!.ToString() == "upcoming", "tracking mode returned");
await lan.SendAsync(Post(lanBase + $"/api/shows/{tKey}/tracking", new { mode = "recent", days = 365 * 1 }));
var recentMiss = MissingNow();
await lan.SendAsync(Post(lanBase + $"/api/shows/{tKey}/tracking", new { mode = "recent", days = 1 }));
Check(MissingNow() <= recentMiss && MissingNow() <= expectedMissing, "recent-only window limits missing");
await lan.SendAsync(Post(lanBase + $"/api/shows/{tKey}/tracking", new { mode = "all", days = 7 }));
Check(MissingNow() == expectedMissing, "back to all episodes");
await lan.SendAsync(Post(lanBase + $"/api/shows/{tKey}/tracking", new { mode = "upcoming", days = 7 }));
var d0 = LibraryStore.Clone(lib.Data); lib.Publish(d0);
Check(lib.Data.ShowModes.ContainsKey(tKey), "tracking mode survives a refresh publish");
await lan.SendAsync(Post(lanBase + $"/api/shows/{tKey}/tracking", new { mode = "all", days = 7 }));

// monitor toggle
var showWithMissing = showList!.First(s => s!["missing"]!.GetValue<int>() > 0)!;
await lan.SendAsync(Post(lanBase + $"/api/shows/{showWithMissing["key"]}/monitor", new { monitored = false }));
var stats2 = (await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/status"))!["stats"]!;
Check(stats2["missingEpisodes"]!.GetValue<int>() == expectedMissing - showWithMissing["missing"]!.GetValue<int>(), "unmonitored show drops out of missing");
await lan.SendAsync(Post(lanBase + $"/api/shows/{showWithMissing["key"]}/monitor", new { monitored = true }));

// second refresh only refetches what's due (should be quick)
sw.Restart();
await lan.SendAsync(Post(lanBase + "/api/refresh", new { }));
while ((await lan.GetFromJsonAsync<JsonObject>(lanBase + "/api/status"))!["refresh"]!["running"]!.GetValue<bool>()) await Task.Delay(300);
Check(sw.Elapsed < TimeSpan.FromSeconds(8), $"second refresh uses the cache ({sw.Elapsed.TotalSeconds:0.0}s)");

// password change signs out network sessions
var lan2 = Client(out _);
await lan2.SendAsync(Post(lanBase + "/api/login", new { password = Password }));
Check((await lan2.GetAsync(lanBase + "/api/shows")).IsSuccessStatusCode, "second device signed in");
var sec = await local.GetFromJsonAsync<JsonObject>(server.LocalBaseUrl + "/api/security");
Check(sec!["sessions"]!.AsArray().Count == 2, "window lists 2 signed-in devices");

// 1.3: keep cvE signed in (survives a restart; tokens stored only as hashes)
var keepC = Client(out var keepJar); var plainC = Client(out var plainJar);
r = await keepC.SendAsync(Post(lanBase + "/api/login", new { password = Password, remember = true }));
var keepCookieHdr = string.Join(";", r.Headers.GetValues("Set-Cookie")).ToLowerInvariant();
Check(keepCookieHdr.Contains("expires="), "kept sign-in has a 30-day cookie");
r = await plainC.SendAsync(Post(lanBase + "/api/login", new { password = Password }));
Check(!string.Join(";", r.Headers.GetValues("Set-Cookie")).ToLowerInvariant().Contains("expires="), "normal sign-in ends with the browser");
var keepTok = keepJar.GetCookies(new Uri(lanBase))["mediarr_session"]!.Value;
var sessFile = File.ReadAllText(Path.Combine(root, "local", "sessions.json"));
Check(!sessFile.Contains(keepTok) && sessFile.Contains("\"Remember\":true"), "sessions.json holds hashes, not tokens");
var secK = await local.GetFromJsonAsync<JsonObject>(server.LocalBaseUrl + "/api/security");
Check(secK!["sessions"]!.AsArray().Any(x => x!["remember"]!.GetValue<bool>() && x["expires"] != null), "device list shows kept sign-in");
await server.DisposeAsync();
server = new MediarrServer(settings, lib, refresher, new CertManager(settings, log), log, new NullBridge(), http, Path.Combine(root, "local"))
{ _tvmazeApiBase = "http://127.0.0.1:32497", _tmdbApiBase = "http://127.0.0.1:32498/3", _tvdbApiBase = "http://127.0.0.1:32496/v4" };
await server.StartAsync();
Check((await keepC.GetAsync(lanBase + "/api/shows")).IsSuccessStatusCode, "kept sign-in survives a Mediarr restart");
Check((await plainC.GetAsync(lanBase + "/api/shows")).StatusCode == HttpStatusCode.Unauthorized, "normal sign-in ends on restart");
local = Client(out localJar); await local.GetAsync(server.NewLaunchUrl());
lan2 = keepC;

if (!serve)
{
    await local.SendAsync(Post(server.LocalBaseUrl + "/api/security/signout-all", new { }));
    Check((await lan2.GetAsync(lanBase + "/api/shows")).StatusCode == HttpStatusCode.Unauthorized, "sign out all devices works");
    // brute force: last, since it locks this address
    var bad = Client(out _);
    HttpStatusCode last = 0;
    for (int i = 0; i < 6; i++) last = (await bad.SendAsync(Post(lanBase + "/api/login", new { password = "wrong" + i }))).StatusCode;
    Check(last == (HttpStatusCode)429, "6th wrong password is blocked (got " + last + ")");
    Check((await bad.SendAsync(Post(lanBase + "/api/login", new { password = Password }))).StatusCode == (HttpStatusCode)429, "locked address can't sign in even with the right password");
}

Console.WriteLine($"\n{passes} passed, {fails} failed");
if (serve)
{
    { var ds = LibraryStore.Clone(lib.Data).Shows.First(x => x.Key == "1002"); ds.SourceTitle = "Silo (Documentary)"; ds.SourceYear = 1998; lib.UpdateShow(ds); }   // a doubtful match to look at
    File.WriteAllText("/tmp/mediarr-launch.txt", server.NewLaunchUrl() + "\n" + server.NewLaunchUrl("/#/settings") + "\n");
    Console.WriteLine("Serving. Window: " + server.LocalBaseUrl + "  Network: " + lanBase);
    await Task.Delay(Timeout.Infinite);
}
await server.DisposeAsync();
foreach (var a in new[] { plex, tvmaze, tmdb }) await a.DisposeAsync();
try { Directory.Delete(root, true); } catch { }
return fails == 0 ? 0 : 1;
