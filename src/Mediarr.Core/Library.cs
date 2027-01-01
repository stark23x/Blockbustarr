using System.Text.Json;
using System.Text.Json.Nodes;

namespace Mediarr.Core;

/// <summary>Holds the library snapshot (library.json). Readers get an immutable-by-convention snapshot; the refresher publishes new ones.</summary>
public sealed class LibraryStore
{
    readonly string _file; readonly object _lock = new();
    static readonly JsonSerializerOptions Json = new() { WriteIndented = false };
    LibraryData _data;
    public LibraryData Data { get { lock (_lock) return _data; } }
    public event Action? Changed;
    public string Folder { get; }

    public LibraryStore(string folder)
    {
        Directory.CreateDirectory(folder);
        Folder = folder;
        _file = Path.Combine(folder, "library.json");
        _data = Load();
    }

    LibraryData Load()
    {
        try { if (File.Exists(_file)) return JsonSerializer.Deserialize<LibraryData>(File.ReadAllText(_file)) ?? new(); }
        catch { try { File.Copy(_file, _file + ".bad", true); } catch { } }
        return new LibraryData();
    }

    public static LibraryData Clone(LibraryData d) => JsonSerializer.Deserialize<LibraryData>(JsonSerializer.SerializeToUtf8Bytes(d, Json))!;

    /// <summary>Swap in new data. Monitor choices always come from the current copy so a toggle made during a refresh isn't lost.</summary>
    public void Publish(LibraryData next)
    {
        lock (_lock)
        {
            next.UnmonitoredShows = new(_data.UnmonitoredShows);
            next.UnmonitoredCollections = new(_data.UnmonitoredCollections);
            next.ShowModes = new(_data.ShowModes);
            next.ShowMatches = new(_data.ShowMatches);
            next.MovieMatches = new(_data.MovieMatches);
            next.ShowOrders = new(_data.ShowOrders);
            next.ShowMatchBy = new(_data.ShowMatchBy);
            next.CoveredEps = _data.CoveredEps.ToDictionary(k => k.Key, v => new Dictionary<string, CoverRef>(v.Value));
            next.ConfirmedMatches = new(_data.ConfirmedMatches);
            next.NoListing = new(_data.NoListing);
            // 2.3.2: a "no listing" mark goes away by itself once a match turns up
            foreach (var sh in next.Shows) if (sh.Episodes.Count > 0) next.NoListing.Remove("show:" + sh.Key);
            foreach (var mv in next.Movies) if (mv.TmdbId != null) next.NoListing.Remove("movie:" + mv.Key);
            foreach (var sh in next.Shows) sh.NoListing = next.NoListing.ContainsKey("show:" + sh.Key);
            foreach (var mv in next.Movies) { mv.NoListing = next.NoListing.ContainsKey("movie:" + mv.Key); mv.ManualMatch = next.MovieMatches.ContainsKey(mv.Key); }
            foreach (var sh in next.Shows) { sh.MatchBy = next.ShowMatchBy.GetValueOrDefault(sh.Key); sh.Covered = CoveredLabels(next, sh.Key); sh.ConfirmedSig = next.ConfirmedMatches.GetValueOrDefault("show:" + sh.Key); }
            foreach (var mv in next.Movies) mv.ConfirmedSig = next.ConfirmedMatches.GetValueOrDefault("movie:" + mv.Key);
            next.UnmonitoredSeasons = _data.UnmonitoredSeasons.ToDictionary(k => k.Key, v => new HashSet<int>(v.Value));
            next.SpecialsOn = new(_data.SpecialsOn);
            next.IgnoredMovies = _data.IgnoredMovies.ToDictionary(k => k.Key, v => new HashSet<int>(v.Value));
            next.Watching = _data.Watching.ToList();
            next.UpcomingHidden = new(_data.UpcomingHidden);
            next.UpcomingPrefs = _data.UpcomingPrefs;
            // Shows added by hand while a refresh was running
            foreach (var hand in _data.Shows.Where(x => x.AddedByHand && !next.Shows.Any(n => n.Key == x.Key))) next.Shows.Add(hand);
            foreach (var sh in next.Shows) BumpHw(sh);
            _data = next;
            Save(next);
        }
        Changed?.Invoke();
    }

    public void SetShowMonitored(string key, bool on) => Mutate(d => { if (on) d.UnmonitoredShows.Remove(key); else d.UnmonitoredShows.Add(key); });
    public void SetShowTracking(string key, string mode, int days, string? from = null) => Mutate(d =>
    {
        if (mode == "all") d.ShowModes.Remove(key); else d.ShowModes[key] = new TrackMode { Mode = mode, Days = days, From = mode == "watchdelete" ? from : null };
    });
    static Dictionary<string, string>? CoveredLabels(LibraryData d, string key) =>
        d.CoveredEps.TryGetValue(key, out var m) && m.Count > 0 ? m.ToDictionary(k => k.Key, v => v.Value.Label) : null;

    /// <summary>Mark (or unmark, when cover is null) episode s/e of a show as being inside another show's episode file.</summary>
    public void SetCovered(string key, int s, int e, CoverRef? cover) => Mutate(d =>
    {
        if (!d.CoveredEps.TryGetValue(key, out var m)) d.CoveredEps[key] = m = new();
        if (cover == null) m.Remove($"{s}:{e}"); else m[$"{s}:{e}"] = cover;
        if (m.Count == 0) d.CoveredEps.Remove(key);
        foreach (var sh in d.Shows.Where(x => x.Key == key)) sh.Covered = CoveredLabels(d, key);
    });

    public void SetShowMatchBy(string key, string? by) => Mutate(d =>
    {
        if (by is "numbers" or "dates") d.ShowMatchBy[key] = by; else { d.ShowMatchBy.Remove(key); by = null; }
        foreach (var sh in d.Shows.Where(x => x.Key == key)) sh.MatchBy = by;
    });

    public void SetShowOrder(string key, string? order) => Mutate(d => { if (order == null) d.ShowOrders.Remove(key); else d.ShowOrders[key] = order; });

    public void SetSeasonsMonitored(string key, IEnumerable<int> seasons, bool on) => Mutate(d =>
    {
        if (!d.UnmonitoredSeasons.TryGetValue(key, out var set)) d.UnmonitoredSeasons[key] = set = new();
        foreach (var n in seasons)
            if (n == 0) { if (on) d.SpecialsOn.Add(key); else d.SpecialsOn.Remove(key); }   // 2.4.0: specials are off unless turned on
            else if (on) set.Remove(n); else set.Add(n);
        if (set.Count == 0) d.UnmonitoredSeasons.Remove(key);
    });

    public void AddMovie(MovieRec rec) => Mutate(d => { d.Movies.RemoveAll(x => x.Key == rec.Key); d.Movies.Add(rec); });
    public void SetCollection(CollectionRec col) => Mutate(d => d.Collections[col.Id] = col);
    public void SetMovieMatch(string key, int? id) => Mutate(d => { if (id == null) d.MovieMatches.Remove(key); else d.MovieMatches[key] = id.Value; foreach (var m in d.Movies.Where(x => x.Key == key)) m.ManualMatch = id != null; });

    public void UpdateMovie(MovieRec rec, CollectionRec? col) => Mutate(d =>
    {
        var i = d.Movies.FindIndex(x => x.Key == rec.Key);
        rec.ConfirmedSig = d.ConfirmedMatches.GetValueOrDefault("movie:" + rec.Key);
        if (rec.TmdbId != null) d.NoListing.Remove("movie:" + rec.Key);
        rec.NoListing = d.NoListing.ContainsKey("movie:" + rec.Key);
        rec.ManualMatch = d.MovieMatches.ContainsKey(rec.Key);
        if (i >= 0) d.Movies[i] = rec;
        if (col != null) d.Collections[col.Id] = col;
    });

    public void SetShowMatch(string key, MatchRef? m) => Mutate(d => { if (m == null) d.ShowMatches.Remove(key); else d.ShowMatches[key] = m; });

    /// <summary>Replace one show's record (after fetching just that show) without touching the rest.</summary>
    public void UpdateShow(ShowRec rec) => Mutate(d =>
    {
        var i = d.Shows.FindIndex(x => x.Key == rec.Key);
        rec.MatchBy = d.ShowMatchBy.GetValueOrDefault(rec.Key);
        rec.Covered = CoveredLabels(d, rec.Key);
        rec.ConfirmedSig = d.ConfirmedMatches.GetValueOrDefault("show:" + rec.Key);
        if (rec.Episodes.Count > 0) d.NoListing.Remove("show:" + rec.Key);
        rec.NoListing = d.NoListing.ContainsKey("show:" + rec.Key);
        BumpHw(rec);
        if (i >= 0) d.Shows[i] = rec;
    });

    /// <summary>Move the Watch and delete marker up to the newest episode the show has in Plex (it never moves back).</summary>
    static void BumpHw(ShowRec s)
    {
        var n = Analysis.NewestHad(s);
        if (n != null && (s.HwAir == null || string.CompareOrdinal(n, s.HwAir) > 0)) s.HwAir = n;
    }

    /// <summary>Plex gave a show a new key (it left and came back): move every per-show choice across.</summary>
    public static void Rekey(LibraryData d, string from, string to)
    {
        static void Move<T>(Dictionary<string, T> m, string a, string b) { if (m.Remove(a, out var v)) m[b] = v; }
        if (d.UnmonitoredShows.Remove(from)) d.UnmonitoredShows.Add(to);
        Move(d.ShowModes, from, to); Move(d.ShowMatches, from, to); Move(d.UnmonitoredSeasons, from, to);
        if (d.SpecialsOn.Remove(from)) d.SpecialsOn.Add(to);
        Move(d.ShowMatchBy, from, to); Move(d.ShowOrders, from, to); Move(d.CoveredEps, from, to);
        Move(d.ConfirmedMatches, "show:" + from, "show:" + to);
        Move(d.NoListing, "show:" + from, "show:" + to);
        foreach (var m in d.CoveredEps.Values) foreach (var c in m.Values) if (c.Show == from) c.Show = to;
    }
    public void RekeyShow(string from, string to) => Mutate(d => { Rekey(d, from, to); d.Shows.RemoveAll(x => x.Key == from); });

    /// <summary>Stop tracking a show that isn't in Plex (and forget its choices).</summary>
    public void RemoveShow(string key) => Mutate(d =>
    {
        d.Shows.RemoveAll(x => x.Key == key);
        d.UnmonitoredShows.Remove(key); d.ShowModes.Remove(key); d.ShowMatches.Remove(key); d.UnmonitoredSeasons.Remove(key); d.SpecialsOn.Remove(key);
        d.ShowMatchBy.Remove(key); d.ShowOrders.Remove(key); d.CoveredEps.Remove(key); d.ConfirmedMatches.Remove("show:" + key);
        d.NoListing.Remove("show:" + key);
    });

    /// <summary>2.3.1 "Forget this movie": drop only Blockbustarr's own record of it (never files or Plex). The next full refresh adds it back from Plex.</summary>
    public bool ForgetMovie(string key)
    {
        var found = false;
        Mutate(d =>
        {
            found = d.Movies.RemoveAll(x => x.Key == key) > 0;
            d.MovieMatches.Remove(key); d.ConfirmedMatches.Remove("movie:" + key); d.NoListing.Remove("movie:" + key);
        });
        return found;
    }

    /// <summary>2.3.2 "No listing exists": stop looking this up (sig = its ids/match key then); null clears the mark.</summary>
    public void SetNoListing(bool movie, string key, string? sig) => Mutate(d =>
    {
        var k = (movie ? "movie:" : "show:") + key;
        if (sig == null) d.NoListing.Remove(k); else d.NoListing[k] = sig;
        if (movie) foreach (var m in d.Movies.Where(x => x.Key == key)) m.NoListing = sig != null;
        else foreach (var s in d.Shows.Where(x => x.Key == key)) s.NoListing = sig != null;
    });

    /// <summary>"This match is right": remember the current match (sig) so its warning stays hidden; null forgets it.</summary>
    public void SetConfirmed(bool movie, string key, string? sig) => Mutate(d =>
    {
        var k = (movie ? "movie:" : "show:") + key;
        if (sig == null) d.ConfirmedMatches.Remove(k); else d.ConfirmedMatches[k] = sig;
        if (movie) foreach (var m in d.Movies.Where(x => x.Key == key)) m.ConfirmedSig = sig;
        else foreach (var s in d.Shows.Where(x => x.Key == key)) s.ConfirmedSig = sig;
    });

    public void AddShow(ShowRec rec, MatchRef match, TrackMode? mode) => Mutate(d =>
    {
        d.Shows.Add(rec); d.ShowMatches[rec.Key] = match;
        if (mode != null) d.ShowModes[rec.Key] = mode;
    });

    /// <summary>Put a show record back in (after RekeyShow moved its settings to Plex's new key).</summary>
    public void AddShowRec(ShowRec rec) => Mutate(d => { d.Shows.RemoveAll(x => x.Key == rec.Key); d.Shows.Add(rec); });

    public void SetMovieIgnored(int collection, int tmdbId, bool ignored) => Mutate(d =>
    {
        if (!d.IgnoredMovies.TryGetValue(collection, out var set)) d.IgnoredMovies[collection] = set = new();
        if (ignored) set.Add(tmdbId); else set.Remove(tmdbId);
        if (set.Count == 0) d.IgnoredMovies.Remove(collection);
    });

    public void SetRating(bool movie, string key, double? rating) => Mutate(d =>
    {
        if (movie) foreach (var m in d.Movies.Where(x => x.Key == key)) m.Rating = rating;
        else foreach (var sh in d.Shows.Where(x => x.Key == key)) sh.Rating = rating;
    });

    public void SetWatch(WatchItem item, bool on) => Mutate(d =>
    {
        d.Watching.RemoveAll(w => w.Kind == item.Kind && w.Id == item.Id);
        if (on) d.Watching.Add(item);
    });

    /// <summary>Keep watch-list dates current with the latest Coming Soon data.</summary>
    public void UpdateWatchDates(Func<WatchItem, WatchItem?> fresh) => Mutate(d =>
    {
        for (int i = 0; i < d.Watching.Count; i++) if (fresh(d.Watching[i]) is WatchItem f) { f.AddedUtc = d.Watching[i].AddedUtc; d.Watching[i] = f; }
    });

    public void SetHidden(string id, bool hidden) => Mutate(d => { if (hidden) d.UpcomingHidden.Add(id); else d.UpcomingHidden.Remove(id); });
    public void SetUpcomingPrefs(UpcomingPrefs p) => Mutate(d => d.UpcomingPrefs = p);

    public void SetCollectionMonitored(int id, bool on) => Mutate(d => { if (on) d.UnmonitoredCollections.Remove(id); else d.UnmonitoredCollections.Add(id); });

    /// <summary>Replace everything with a backup's library (choices included). A refresh afterwards brings it up to date with Plex.</summary>
    public void Restore(LibraryData d)
    {
        lock (_lock) { _data = d; Save(d); }
        Changed?.Invoke();
    }

    void Mutate(Action<LibraryData> a)
    {
        lock (_lock)
        {
            var next = Clone(_data); a(next); _data = next; Save(next);
        }
        Changed?.Invoke();
    }

    void Save(LibraryData d)
    {
        try
        {
            var tmp = _file + ".tmp";
            File.WriteAllBytes(tmp, JsonSerializer.SerializeToUtf8Bytes(d, Json));
            File.Move(tmp, _file, true);
        }
        catch { }
    }
}

public sealed class RefreshStatus
{
    public bool Running { get; set; }
    public string Phase { get; set; } = "";
    public int Done { get; set; }
    public int Total { get; set; }
    public DateTime? StartedUtc { get; set; }
    public DateTime? FinishedUtc { get; set; }
    public string? Error { get; set; }
    public List<string> Warnings { get; set; } = new();
}

/// <summary>Reads Plex, then fills in episode lists (TVMaze/TMDB) and movie collections (TMDB). Only fetches what's due.</summary>
public sealed class Refresher
{
    readonly SettingsStore _settings; readonly LibraryStore _store; readonly HttpClient _http; readonly Log _log;
    readonly string? _tvmazeBase, _tmdbBase, _tvdbBase;
    readonly SemaphoreSlim _one = new(1, 1);
    CancellationTokenSource? _cts;
    public RefreshStatus Status { get; private set; } = new();

    public Refresher(SettingsStore s, LibraryStore store, HttpClient http, Log log, string? tvmazeBase = null, string? tmdbBase = null, string? tvdbBase = null, string? imdbBase = null)
    { _settings = s; _store = store; _http = http; _log = log; _tvmazeBase = tvmazeBase; _tmdbBase = tmdbBase; _tvdbBase = tvdbBase; _imdbBase = imdbBase; }
    readonly string? _imdbBase;

    public bool Start(bool everything)
    {
        if (!_one.Wait(0)) return false;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        Status = new RefreshStatus { Running = true, Phase = "Starting", StartedUtc = DateTime.UtcNow };
        _ = Task.Run(async () =>
        {
            try { await RunAsync(everything, ct); }
            catch (OperationCanceledException) { Status.Error = "Stopped."; }
            catch (Exception e) { Status.Error = e.Message; _log.Write("Refresh failed: " + e); }
            finally
            {
                Status.Running = false; Status.FinishedUtc = DateTime.UtcNow; Status.Phase = Status.Error == null ? "Done" : "Failed";
                var d = LibraryStore.Clone(_store.Data); d.LastRefreshError = Status.Error;
                if (Status.Error == null) d.LastRefreshUtc = DateTime.UtcNow;
                _store.Publish(d);
                _one.Release();
                if (_rerun) { _rerun = false; Start(false); }
            }
        });
        return true;
    }

    public void Stop() => _cts?.Cancel();

    async Task RunAsync(bool everything, CancellationToken ct)
    {
        var cfg = _settings.Current;
        var token = _settings.PlexToken;
        if (string.IsNullOrWhiteSpace(token)) throw new InvalidOperationException("Add your Plex token in Settings first.");
        var plex = new PlexClient(_http, cfg.PlexUrl, token);
        var tvmaze = _tvmazeBase == null ? new TvMazeClient(_http) : new TvMazeClient(_http, _tvmazeBase);
        var tmdb = _tmdbBase == null ? new TmdbClient(_http, _settings.TmdbKey) : new TmdbClient(_http, _settings.TmdbKey, _tmdbBase);
        var old = _store.Data;
        var next = LibraryStore.Clone(old);

        // 1. Plex
        Status.Phase = "Reading Plex";
        next.ServerName = await plex.ServerNameAsync(ct);
        var allSections = await plex.SectionsAsync(ct);
        var excluded = cfg.ExcludedLibraries.ToHashSet();
        var sections = allSections.Where(x => !excluded.Contains(x.Key)).ToList();
        var skipped = allSections.Where(x => excluded.Contains(x.Key) && x.Type is "show" or "movie").Select(x => x.Title).ToList();
        if (skipped.Count > 0) _log.Write($"Left out (unticked in Settings): {string.Join(", ", skipped)}");
        var oldShows = next.Shows.GroupBy(s => s.Key).ToDictionary(g => g.Key, g => g.First());   // from the clone, never the live snapshot
        var oldMovies = next.Movies.GroupBy(m => m.Key).ToDictionary(g => g.Key, g => g.First());
        var shows = new List<ShowRec>(); var movies = new List<MovieRec>();
        foreach (var sec in sections.Where(s => s.Type == "show"))
        {
            var items = await plex.PagedAsync($"/library/sections/{sec.Key}/all?type=2&includeGuids=1", ct);
            var eps = await plex.PagedAsync($"/library/sections/{sec.Key}/all?type=4&includeGuids=0", ct);
            // The episode list comes in batches. Plex can shift items between batches, so drop repeats and,
            // below, re-read any show that came back with fewer episodes than Plex says it has.
            eps = eps.GroupBy(e => J.Str(e, "ratingKey") ?? Guid.NewGuid().ToString()).Select(g => g.First()).ToList();
            var byShow = eps.GroupBy(e => J.Str(e, "grandparentRatingKey") ?? "").ToDictionary(g => g.Key, g => g.ToList());
            int reread = 0;
            foreach (var m in items)
            {
                var key = J.Str(m, "ratingKey") ?? "";
                if (key == "" || J.Int(m, "leafCount") is not int leaves) continue;
                var got = byShow.TryGetValue(key, out var l) ? l.Count : 0;
                if (got >= leaves) continue;
                try { byShow[key] = await plex.PagedAsync($"/library/metadata/{Uri.EscapeDataString(key)}/allLeaves", ct); reread++; }
                catch (Exception x) when (x is not OperationCanceledException) { _log.Write($"Couldn't re-read {J.Str(m, "title")} from Plex: {x.Message}"); }
            }
            if (reread > 0) _log.Write($"{sec.Title}: re-read {reread} show(s) that came back short from Plex's episode list");
            var sizes = byShow.ToDictionary(g => g.Key, g => g.Value.SelectMany(PlexClient.Parts).DistinctBy(p => p.Key).Sum(p => p.Size));
            var have = byShow.ToDictionary(g => g.Key, g => HaveFrom(g.Value));
            foreach (var m in items)
            {
                var key = J.Str(m, "ratingKey") ?? ""; if (key == "") continue;
                var rec = oldShows.TryGetValue(key, out var o) ? o : new ShowRec { Key = key };
                rec.Library = sec.Title;
                ApplyPlexShow(rec, m, have.TryGetValue(key, out var h) ? h : new(), sizes.GetValueOrDefault(key));
                rec.PlexLoose = byShow.TryGetValue(key, out var bl) ? LooseFrom(bl) : null;
                shows.Add(rec);
            }
            Status.Phase = $"Reading Plex ({shows.Count} shows)";
        }
        foreach (var sec in sections.Where(s => s.Type == "movie"))
        {
            foreach (var m in await plex.PagedAsync($"/library/sections/{sec.Key}/all?type=1&includeGuids=1", ct))
            {
                var key = J.Str(m, "ratingKey") ?? ""; if (key == "") continue;
                var rec = oldMovies.TryGetValue(key, out var o) ? o : new MovieRec { Key = key };
                ApplyPlexMovie(rec, m, sec.Title);
                movies.Add(rec);
            }
            Status.Phase = $"Reading Plex ({movies.Count} movies)";
        }
        KeepGoneShows(next, oldShows, shows, sections.Where(x => x.Type == "show").Select(x => x.Title).ToHashSet());
        next.Shows = shows; next.Movies = movies;
        _store.Publish(LibraryStore.Clone(next));
        _log.Write($"Plex: {shows.Count} shows, {movies.Count} movies in {sections.Count} libraries");
        // HDR isn't in Plex's movie list, so ask about each movie that could be HDR, once per file (only new or changed files after that).
        var hdrTodo = movies.Where(r => r.HdrSig == null).ToList();
        for (int i = 0; i < hdrTodo.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var r = hdrTodo[i];
            Status.Phase = $"Checking HDR ({i + 1}/{hdrTodo.Count})";
            try
            {
                var meta = await plex.GetAsync($"/library/metadata/{Uri.EscapeDataString(r.Key)}", ct);
                var item = J.Arr(meta, "Metadata").FirstOrDefault();
                if (item != null) { r.Hdr = PlexClient.HdrLabel(item); r.HdrSig = MovieFileSig(item); }
            }
            catch (Exception x) when (x is not OperationCanceledException) { _log.Write($"HDR check failed for {r.Title}: {x.Message}"); }
        }
        if (hdrTodo.Count > 0) { _store.Publish(LibraryStore.Clone(next)); _log.Write($"HDR checked for {hdrTodo.Count} movie(s)"); }

        // 2. Episode lists
        var now = DateTime.UtcNow;
        bool Due(ShowRec s)
        {
            if (next.NoListing.TryGetValue("show:" + s.Key, out var nl) && nl == MatchKey(s, next)) return false;   // 2.3.2: you said no listing exists
            if (everything || s.MetaFetchedUtc == null || s.MetaIdsKey != MatchKey(s, next)) return true;
            if (s.MetaError == null && s.SourceTitle == null) return true;   // one-time: older versions didn't save the matched title
            if (s.MetaError == null && s.Source == "TVDB" && s.MetaVer < 2) return true;   // 2.5.0 one-time: re-read for English episode titles
            var age = now - s.MetaFetchedUtc.Value;
            if (s.MetaError != null) return age > TimeSpan.FromHours(24);
            if (string.Equals(s.Status, "Ended", StringComparison.OrdinalIgnoreCase) || string.Equals(s.Status, "Canceled", StringComparison.OrdinalIgnoreCase))
                return age > TimeSpan.FromDays(14);
            return age > TimeSpan.FromHours(Math.Max(1, cfg.RefreshHours) - 0.25);
        }
        var due = shows.Where(Due).ToList();
        Status.Phase = "Episode lists"; Status.Done = 0; Status.Total = due.Count;
        foreach (var s in due)
        {
            ct.ThrowIfCancellationRequested();
            await FetchShowAsync(s, next, cfg, tvmaze, tmdb, ct);
            Status.Done++;
            if (Status.Done % 40 == 0) _store.Publish(LibraryStore.Clone(next));
        }
        if (due.Count > 0) _store.Publish(LibraryStore.Clone(next));

        // TMDB ids for the TMDB links, when Plex doesn't have them (looked up once per show).
        if (tmdb.Enabled)
        {
            var need = shows.Where(s => s.TmdbId == null && !s.TmdbTried && !next.NoListing.ContainsKey("show:" + s.Key)).ToList();
            Status.Phase = "TMDB links"; Status.Done = 0; Status.Total = need.Count;
            await Parallel.ForEachAsync(need, new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = ct }, async (s, c) =>
            {
                try
                {
                    var ids = new Dictionary<string, string>(s.Ids, StringComparer.OrdinalIgnoreCase);
                    if (s.ImdbId != null) ids.TryAdd("imdb", s.ImdbId);
                    s.TmdbId = await tmdb.FindTvAsync(ids, c);
                    s.TmdbTried = true;
                }
                catch (UnauthorizedAccessException) { throw; }
                catch (OperationCanceledException) { throw; }
                catch { }
                lock (Status) Status.Done++;
            });
        }

        // 3. Movie collections
        if (!tmdb.Enabled) { Status.Warnings.Add("No TMDB key, so movie collections were skipped."); return; }
        var mdue = movies.Where(m => !(next.NoListing.TryGetValue("movie:" + m.Key, out var nl) && nl == MovieMatchKey(m, next))).Where(m => everything || m.MetaFetchedUtc == null || now - m.MetaFetchedUtc > TimeSpan.FromDays(60)
                                     || m.MetaMatchKey != MovieMatchKey(m, next) || (m.MetaError == null && m.TmdbId != null && m.SourceTitle == null)).ToList();
        Status.Phase = "Movie collections"; Status.Done = 0; Status.Total = mdue.Count;
        var cols = next.Collections;
        await Parallel.ForEachAsync(mdue, new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = ct }, async (m, c) =>
        {
            var info = await FetchMovieAsync(m, next, tmdb, c);
            if (info?.ColId is int cid)
                lock (cols) if (!cols.ContainsKey(cid)) cols[cid] = new CollectionRec { Id = cid, Name = info.ColName ?? "Collection", Poster = info.ColPoster };
            lock (Status) Status.Done++;
        });

        var wanted = movies.Where(m => m.CollectionId != null).Select(m => m.CollectionId!.Value).ToHashSet();
        foreach (var k in cols.Keys.Where(k => !wanted.Contains(k)).ToList()) cols.Remove(k);
        var today = DateTime.Today.ToString("yyyy-MM-dd");
        var cdue = cols.Values.Where(c => everything || c.FetchedUtc == null
                    || now - c.FetchedUtc > TimeSpan.FromDays(7)
                    || (c.Parts.Any(p => p.Release == null || string.CompareOrdinal(p.Release, today) > 0) && now - c.FetchedUtc > TimeSpan.FromHours(24))).ToList();
        Status.Phase = "Collection details"; Status.Done = 0; Status.Total = cdue.Count;
        await Parallel.ForEachAsync(cdue, new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = ct }, async (c, t) =>
        {
            try
            {
                var full = await tmdb.CollectionAsync(c.Id, t);
                if (full != null) { c.Name = full.Name; c.Poster = full.Poster ?? c.Poster; c.Parts = full.Parts; }
            }
            catch (UnauthorizedAccessException) { throw; }
            catch (OperationCanceledException) { throw; }
            catch (Exception e) { _log.Write($"Collection {c.Id}: {e.Message}"); }
            c.FetchedUtc = DateTime.UtcNow;
            lock (Status) Status.Done++;
        });
        _store.Publish(LibraryStore.Clone(next));
        _log.Write($"Refresh done: {due.Count} episode lists, {mdue.Count} movies, {cdue.Count} collections updated");
    }

    static List<HaveEp> HaveFrom(IEnumerable<JsonNode> eps) =>
        eps.Where(e => J.Int(e, "parentIndex") is >= 0 && J.Int(e, "index") != null)   // 2.4.0: season 0 = specials
           .Select(e =>
           {
               var parts = PlexClient.Parts(e).DistinctBy(p => p.Key).ToList();
               return new HaveEp
               {
                   S = J.Int(e, "parentIndex")!.Value, E = J.Int(e, "index")!.Value, Air = J.Date(J.Str(e, "originallyAvailableAt")),
                   Res = PlexClient.BestResolution(e), Size = parts.Sum(p => p.Size), Files = J.Arr(e, "Media").Count(),
                   Parts = parts.Count > 0 ? parts.Select(p => p.Key).ToList() : null,
                   Paths = FilesOf(e) is { Count: > 0 } f ? f : null,
                   Fl = PlexClient.FileList(e) is { Count: > 0 } fl ? fl : null,
                   AddedAt = e["addedAt"] is JsonValue av && av.TryGetValue<long>(out var at) ? at : null
               };
           }).ToList();

    static void ApplyPlexMovie(MovieRec rec, JsonNode m, string library)
    {
        var ids = PlexClient.Guids(m);
        if (IdsKey(ids) != IdsKey(rec.Ids)) rec.MetaFetchedUtc = null;
        rec.Library = library; rec.Title = J.Str(m, "title") ?? "?"; rec.SortTitle = J.Str(m, "titleSort");
        rec.Year = J.Int(m, "year"); rec.Thumb = J.Str(m, "thumb"); rec.Ids = ids;
        rec.AddedAt = PlexClient.AddedAt(m); rec.SizeBytes = PlexClient.Parts(m).DistinctBy(p => p.Key).Sum(p => p.Size);
        rec.Summary = J.Str(m, "summary"); rec.Rating = PlexClient.UserRating(m);
        ApplyPlexMovieFile(rec, m);
    }

    /// <summary>2.2.0: look through the included movie libraries for a TMDB movie that isn't in Blockbustarr yet; add it if found.
    /// Returns the movie's key, null if Plex doesn't have it, or "busy" while a refresh is running.</summary>
    public async Task<string?> FindMovieInPlexAsync(int tmdbId, CancellationToken ct)
    {
        string? key = null;
        if (!_one.Wait(0)) return "busy";
        try
        {
            var token = _settings.PlexToken;
            if (string.IsNullOrWhiteSpace(token)) throw new InvalidOperationException("Add your Plex token in Settings first.");
            var cfg = _settings.Current;
            var plex = new PlexClient(_http, cfg.PlexUrl, token);
            var excluded = cfg.ExcludedLibraries.ToHashSet();
            var have = _store.Data.Movies.Select(m => m.Key).ToHashSet();
            var matches = _store.Data.MovieMatches;
            foreach (var sec in (await plex.SectionsAsync(ct)).Where(x => x.Type == "movie" && !excluded.Contains(x.Key)))
            {
                foreach (var m in await plex.PagedAsync($"/library/sections/{sec.Key}/all?type=1&includeGuids=1", ct))
                {
                    var k = J.Str(m, "ratingKey"); if (k == null) continue;
                    var ids = PlexClient.Guids(m);
                    var hit = (ids.TryGetValue("tmdb", out var t) && t == tmdbId.ToString()) || (matches.TryGetValue(k, out var mm) && mm == tmdbId);
                    if (!hit) continue;
                    if (have.Contains(k)) return k;
                    var rec = new MovieRec { Key = k };
                    ApplyPlexMovie(rec, m, sec.Title);
                    rec.TmdbId = tmdbId;
                    _store.AddMovie(rec);
                    _log.Write($"Found {rec.Title} in Plex ({sec.Title})");
                    key = k; break;
                }
                if (key != null) break;
            }
        }
        finally { _one.Release(); }
        if (key != null) await RefreshMovieAsync(key, true, ct);   // TMDB match, collection, HDR
        return key;
    }

    static string MovieFileSig(JsonNode m) => string.Join(",", PlexClient.Parts(m).OrderBy(p => p.Key).Select(p => $"{p.Key}:{p.Size}"));

    /// <summary>Resolution, codec and file count from Plex's movie list. HDR is kept while the files are unchanged;
    /// when they change (or for the first time) it is cleared so the refresh asks Plex again — unless the file can't be HDR.</summary>
    static void ApplyPlexMovieFile(MovieRec rec, JsonNode m)
    {
        var best = PlexClient.BestMedia(m);
        rec.Res = PlexClient.BestResolution(m);
        rec.Codec = PlexClient.CodecLabel(J.Str(best, "videoCodec"));
        rec.Files = J.Arr(m, "Media").Count();
        rec.Fl = PlexClient.FileList(m) is { Count: > 0 } fl ? fl : null;
        var sig = MovieFileSig(m);
        if (rec.HdrSig == sig) return;
        rec.Hdr = null;
        rec.HdrSig = PlexClient.MaybeHdr(best) ? null : sig;     // null = ask Plex for the streams
    }

    static List<string> FilesOf(JsonNode e) =>
        J.Arr(e, "Media").SelectMany(md => J.Arr(md, "Part")).Select(p => J.Str(p, "file")).Where(f => !string.IsNullOrEmpty(f)).Cast<string>().Distinct().ToList();

    /// <summary>Files Plex has for a show that aren't attached to a numbered episode (no season or episode number).</summary>
    static List<string>? LooseFrom(IEnumerable<JsonNode> eps)
    {
        var l = eps.Where(e => J.Int(e, "parentIndex") == null || J.Int(e, "index") == null).SelectMany(FilesOf).Distinct().ToList();
        return l.Count > 0 ? l : null;
    }

    /// <summary>2.1.0: a show whose files are all gone drops out of Plex. Keep tracking it (calendar, Watch and delete), and when
    /// Plex adds it back under a new key, move its choices across.</summary>
    void KeepGoneShows(LibraryData next, Dictionary<string, ShowRec> oldShows, List<ShowRec> shows, HashSet<string> showLibraries)
    {
        var inPlex = shows.Select(s => s.Key).ToHashSet();
        foreach (var o in oldShows.Values.Where(o => !inPlex.Contains(o.Key)))
        {
            var back = shows.FirstOrDefault(n => !oldShows.ContainsKey(n.Key) && SameShow(n, o, next));
            if (back != null)
            {
                LibraryStore.Rekey(next, o.Key, back.Key); _store.RekeyShow(o.Key, back.Key);
                if (o.HwAir != null && (back.HwAir == null || string.CompareOrdinal(o.HwAir, back.HwAir) > 0)) back.HwAir = o.HwAir;
                _log.Write($"{back.Title} is back in Plex; kept its settings.");
                continue;
            }
            var keep = o.AddedByHand || (!next.UnmonitoredShows.Contains(o.Key) && showLibraries.Contains(o.Library) && o.Episodes.Count > 0);
            if (!keep) continue;
            if (!o.NotInPlex)
            {
                _log.Write($"{o.Title} has no files in Plex any more; still tracking it.");
                // Shows left set to "All episodes" would suddenly be missing everything you watched and deleted.
                if (!next.ShowModes.ContainsKey(o.Key))
                {
                    var m = new TrackMode { Mode = "watchdelete", From = o.HwAir == null ? Analysis.Today() : null };
                    next.ShowModes[o.Key] = m; _store.SetShowTracking(o.Key, m.Mode, 7, m.From);
                }
            }
            o.NotInPlex = true; o.Have = new(); o.SizeBytes = 0; o.PlexLoose = null;
            shows.Add(o);
        }
    }

    static bool SameShow(ShowRec n, ShowRec o, LibraryData d)
    {
        foreach (var k in new[] { "tvdb", "tmdb", "imdb" })
            if (n.Ids.TryGetValue(k, out var a) && o.Ids.TryGetValue(k, out var b) && a == b) return true;
        if (o.TmdbId != null && n.Ids.TryGetValue("tmdb", out var t) && t == o.TmdbId) return true;
        if (o.ImdbId != null && n.Ids.TryGetValue("imdb", out var i) && i == o.ImdbId) return true;
        return false;
    }

    static void ApplyPlexShow(ShowRec rec, JsonNode m, List<HaveEp> have, long size)
    {
        rec.NotInPlex = false; rec.AddedByHand = false;
        rec.Title = J.Str(m, "title") ?? "?"; rec.SortTitle = J.Str(m, "titleSort");
        var sids = PlexClient.Guids(m);
        if (IdsKey(sids) != IdsKey(rec.Ids)) { rec.TmdbTried = false; rec.TmdbId = null; rec.ImdbId = null; }
        rec.Year = J.Int(m, "year"); rec.Thumb = J.Str(m, "thumb"); rec.Ids = sids;
        rec.PlexOrdering = J.Str(m, "showOrdering");
        rec.Summary = J.Str(m, "summary"); rec.Rating = PlexClient.UserRating(m);
        rec.AddedAt = PlexClient.AddedAt(m); rec.SizeBytes = size;
        if (rec.Ids.TryGetValue("imdb", out var im)) rec.ImdbId = im;
        if (rec.Ids.TryGetValue("tmdb", out var tm)) rec.TmdbId = tm;
        rec.Have = have;
        var folders = PlexClient.Folders(m);
        if (folders.Count > 0) rec.Folders = folders;
    }

    /// <summary>Refresh one show now: re-read it from Plex (episodes on disk, ids, poster) and fetch its episode list again.</summary>
    public async Task<string> RefreshShowAsync(string key, CancellationToken ct = default)
    {
        if (!_one.Wait(0)) return "busy";
        try
        {
            var token = _settings.PlexToken;
            if (string.IsNullOrWhiteSpace(token)) return "Add your Plex token in Settings first.";
            var cfg = _settings.Current;
            var d = LibraryStore.Clone(_store.Data);
            var s = d.Shows.FirstOrDefault(x => x.Key == key);
            if (s == null) return "not found";
            var startKey = key;
            var plex = new PlexClient(_http, cfg.PlexUrl, token);
            if (s.NotInPlex)
            {
                // 2.3.0: a kept show (files watched and deleted, or added by hand) may be back in Plex, maybe under a new key.
                var (back, secTitle) = await FindShowInPlexAsync(plex, s, cfg, ct);
                if (back == null)
                {
                    var (tv0, tm0) = Clients();
                    await FetchShowAsync(s, d, cfg, tv0, tm0, ct);
                    _store.UpdateShow(s);
                    return "ok";
                }
                var newKey = J.Str(back, "ratingKey")!;
                if (newKey != key)
                {
                    if (d.Shows.Any(x => x.Key == newKey))
                        return $"Plex has this show as {d.Shows.First(x => x.Key == newKey).Title}, which is already in Blockbustarr. Open that one instead.";
                    _store.RekeyShow(key, newKey);
                    LibraryStore.Rekey(d, key, newKey);
                    s.Key = newKey; key = newKey;
                    _store.AddShowRec(s);
                }
                s.Library = secTitle!;
                _log.Write($"{s.Title} is back in Plex; kept its settings.");
            }
            var meta = J.Arr(await plex.GetAsync($"/library/metadata/{Uri.EscapeDataString(key)}?includeGuids=1", ct), "Metadata").FirstOrDefault();
            if (meta == null) return "Plex no longer has this show. Run a full refresh to remove it.";
            var leaves = await plex.PagedAsync($"/library/metadata/{Uri.EscapeDataString(key)}/allLeaves", ct);
            ApplyPlexShow(s, meta, HaveFrom(leaves), leaves.SelectMany(PlexClient.Parts).DistinctBy(p => p.Key).Sum(p => p.Size));
            s.PlexLoose = LooseFrom(leaves);
            var (tvmaze, tmdb) = Clients();
            await FetchShowAsync(s, d, cfg, tvmaze, tmdb, ct);
            if (tmdb.Enabled && s.TmdbId == null) try { s.TmdbId = await tmdb.FindTvAsync(s.Ids, ct); s.TmdbTried = true; } catch { }
            _store.UpdateShow(s);
            _log.Write($"Refreshed show {s.Title}: {s.Have.Count} episodes in Plex, {s.Episodes.Count} on {s.Source}");
            return key == startKey ? "ok" : "moved:" + key;
        }
        catch (UnauthorizedAccessException e) { return e.Message; }
        catch (OperationCanceledException) { return "Stopped."; }
        catch (Exception e) { _log.Write("Show refresh failed: " + e); return e.GetBaseException().Message; }
        finally { _one.Release(); }
    }

    /// <summary>2.3.0: look through the included TV libraries for a kept show (by its TVDB/TMDB/IMDb ids).</summary>
    async Task<(JsonNode? item, string? section)> FindShowInPlexAsync(PlexClient plex, ShowRec s, MediarrSettings cfg, CancellationToken ct)
    {
        var excluded = cfg.ExcludedLibraries.ToHashSet();
        foreach (var sec in (await plex.SectionsAsync(ct)).Where(x => x.Type == "show" && !excluded.Contains(x.Key)))
            foreach (var m in await plex.PagedAsync($"/library/sections/{sec.Key}/all?type=2&includeGuids=1", ct))
            {
                if (J.Str(m, "ratingKey") is not { Length: > 0 }) continue;
                if (SameShow(new ShowRec { Ids = PlexClient.Guids(m) }, s, null!)) return (m, sec.Title);
            }
        return (null, null);
    }

    internal static string MovieMatchKey(MovieRec m, LibraryData d) =>
        IdsKey(m.Ids) + (d.MovieMatches.TryGetValue(m.Key, out var id) ? $"|match={id}" : "");

    /// <summary>Gets a movie's TMDB match (manual if set, else from Plex's ids), its TMDB title/year and collection.</summary>
    static async Task<TmdbClient.MovieInfo?> FetchMovieAsync(MovieRec m, LibraryData d, TmdbClient tmdb, CancellationToken ct)
    {
        TmdbClient.MovieInfo? info = null;
        try
        {
            m.TmdbId = d.MovieMatches.TryGetValue(m.Key, out var manual) ? manual : await tmdb.FindMovieAsync(m.Ids, ct);
            if (m.TmdbId is int id)
            {
                info = await tmdb.MovieInfoAsync(id, ct);
                m.CollectionId = info.ColId; m.SourceTitle = info.Title; m.SourceYear = info.Year; m.SourcePoster = info.Poster; m.SourceSummary = info.Overview;
                m.MetaError = null;
            }
            else { m.MetaError = "No TMDB id in Plex. Use Fix match to pick it."; m.CollectionId = null; m.SourceTitle = null; m.SourceYear = null; }
        }
        catch (UnauthorizedAccessException) { throw; }
        catch (OperationCanceledException) { throw; }
        catch (KeyNotFoundException e) { m.MetaError = e.Message; m.CollectionId = null; }
        catch (Exception e) { m.MetaError = e.Message; }
        m.MetaFetchedUtc = DateTime.UtcNow; m.MetaMatchKey = MovieMatchKey(m, d);
        return info;
    }

    /// <summary>Refresh one movie now: re-read it from Plex, then its TMDB match and collection.</summary>
    public async Task<string> RefreshMovieAsync(string key, bool rereadPlex, CancellationToken ct = default)
    {
        if (!_one.Wait(0)) return "busy";
        try
        {
            var cfg = _settings.Current;
            var d = LibraryStore.Clone(_store.Data);
            var m = d.Movies.FirstOrDefault(x => x.Key == key);
            if (m == null) return "not found";
            var (_, tmdb) = Clients();
            if (!tmdb.Enabled) return "Add a TMDB key in Settings first.";
            if (rereadPlex)
            {
                var token = _settings.PlexToken;
                if (string.IsNullOrWhiteSpace(token)) return "Add your Plex token in Settings first.";
                var meta = J.Arr(await new PlexClient(_http, cfg.PlexUrl, token).GetAsync($"/library/metadata/{Uri.EscapeDataString(key)}?includeGuids=1", ct), "Metadata").FirstOrDefault();
                if (meta == null) return "Plex no longer has this movie. Run a full refresh to remove it.";
                m.Title = J.Str(meta, "title") ?? m.Title; m.SortTitle = J.Str(meta, "titleSort"); m.Year = J.Int(meta, "year");
                m.Thumb = J.Str(meta, "thumb"); m.Ids = PlexClient.Guids(meta); m.AddedAt = PlexClient.AddedAt(meta);
                m.SizeBytes = PlexClient.Parts(meta).DistinctBy(p => p.Key).Sum(p => p.Size);
                ApplyPlexMovieFile(m, meta);
                m.Hdr = PlexClient.HdrLabel(meta); m.HdrSig = MovieFileSig(meta);   // this answer already has the streams
                m.Summary = J.Str(meta, "summary"); m.Rating = PlexClient.UserRating(meta);   // 2.3.1: was missed here
            }
            var info = await FetchMovieAsync(m, d, tmdb, ct);
            CollectionRec? col = null;
            if (info?.ColId is int cid)
            {
                col = await tmdb.CollectionAsync(cid, ct) ?? new CollectionRec { Id = cid, Name = info.ColName ?? "Collection", Poster = info.ColPoster };
                col.FetchedUtc = DateTime.UtcNow;
            }
            _store.UpdateMovie(m, col);
            _log.Write($"Refreshed movie {m.Title} → TMDB {m.TmdbId} ({m.SourceTitle})");
            return "ok";
        }
        catch (UnauthorizedAccessException e) { return e.Message; }
        catch (OperationCanceledException) { return "Stopped."; }
        catch (Exception e) { _log.Write("Movie refresh failed: " + e); return e.GetBaseException().Message; }
        finally { _one.Release(); }
    }

    (TvMazeClient, TmdbClient) Clients() => (
        _tvmazeBase == null ? new TvMazeClient(_http) : new TvMazeClient(_http, _tvmazeBase),
        _tmdbBase == null ? new TmdbClient(_http, _settings.TmdbKey) : new TmdbClient(_http, _settings.TmdbKey, _tmdbBase));

    internal static string MatchKey(ShowRec s, LibraryData d) =>
        IdsKey(s.Ids) + (d.ShowMatches.TryGetValue(s.Key, out var m) ? $"|match={m.Source}:{m.Id}" : "") +
        (OrderFor(s, d) is var o && o != "official" ? "|order=" + o : "");

    /// <summary>TVDB episode order for a show: the user's choice, else what Plex uses for it (DVD / absolute), else aired.</summary>
    public static string OrderFor(ShowRec s, LibraryData d)
    {
        if (d.ShowOrders.TryGetValue(s.Key, out var o) && TvdbClient.Orders.Contains(o)) return o;
        var p = (s.PlexOrdering ?? "").ToLowerInvariant();
        return p.Contains("dvd") ? "dvd" : p.Contains("absolute") ? "absolute" : "official";
    }

    TvdbClient Tvdb() => _tvdbBase == null ? new TvdbClient(_http, _settings.TvdbKey, _settings.TvdbPin) : new TvdbClient(_http, _settings.TvdbKey, _settings.TvdbPin, _tvdbBase);

    /// <summary>Gets one show's episode list: the manual match if there is one, otherwise TVMaze by TVDB/IMDb id, then TMDB.</summary>
    async Task FetchShowAsync(ShowRec s, LibraryData d, MediarrSettings cfg, TvMazeClient tvmaze, TmdbClient tmdb, CancellationToken ct)
    {
        try
        {
            SourceShow? src = null;
            var reuse = s.MetaIdsKey == MatchKey(s, d);
            var tvdb = Tvdb(); var order = OrderFor(s, d);
            if (d.ShowMatches.TryGetValue(s.Key, out var m))
            {
                src = m.Source switch
                {
                    "IMDb" => await ImdbShowAsync(s, d, m.Id, cfg, tvmaze, tmdb, ct),
                    "TMDB" => tmdb.Enabled ? await tmdb.ShowAsync(m.Id, ct) : null,
                    "TVDB" => tvdb.Enabled ? await tvdb.ShowAsync(m.Id, order, ct) : null,
                    _ => await tvmaze.ShowAsync(m.Id, ct)
                };
                if (src == null && m.Source == "IMDb") s.MetaError = $"IMDb has no episode list for {m.Id}.";
                else if (src == null) s.MetaError = $"Your chosen match ({m.Source} {m.Id}) couldn't be loaded." +
                    (m.Source == "TMDB" && !tmdb.Enabled ? " TMDB key needed." : m.Source == "TVDB" && !tvdb.Enabled ? " TVDB key needed." : "");
            }
            else
            {
                if (tvdb.Enabled && cfg.EpisodeSource == "Auto")
                {
                    var id = s.Source == "TVDB" && reuse ? s.SourceId : await tvdb.FindAsync(s.Ids, ct);
                    if (id != null) src = await tvdb.ShowAsync(id, order, ct);
                }
                if (src == null && cfg.EpisodeSource != "TMDB")
                {
                    var id = s.Source == "TVMaze" && reuse ? s.SourceId : await tvmaze.LookupAsync(s.Ids, ct);
                    if (id != null) src = await tvmaze.ShowAsync(id, ct);
                }
                if (src == null && tmdb.Enabled)
                {
                    var id = s.Source == "TMDB" && reuse ? s.SourceId : await tmdb.FindTvAsync(s.Ids, ct);
                    if (id != null) src = await tmdb.ShowAsync(id, ct);
                }
                if (src == null) s.MetaError = (tvdb.Enabled ? "Not found on TVDB, TVMaze or TMDB." : "Not found on TVMaze or TMDB.") + " Use Fix match to pick it.";
            }
            if (src != null)
            {
                s.Source = src.Source; s.SourceId = src.Id; s.Status = src.Status; s.Network = src.Network; s.Episodes = src.Episodes; s.MetaError = null;
                if (src.Source != "IMDb") s.Unnumbered = null;
                s.SourceTitle = src.Name; s.SourceYear = src.Year; if (src.Summary != null) s.SourceSummary = src.Summary;
                if (s.AddedByHand)
                {
                    if (src.Imdb != null) s.Ids.TryAdd("imdb", src.Imdb);
                    if (src.Tmdb != null) s.Ids.TryAdd("tmdb", src.Tmdb);
                    if (src.Name != null) s.Title = src.Name;
                    s.Year ??= src.Year; s.Status = src.Status; s.Network = src.Network;
                }
                if (src.Imdb != null) s.ImdbId = s.Ids.TryGetValue("imdb", out var pi) ? pi : src.Imdb;
                if (src.Tmdb != null) s.TmdbId = src.Tmdb;
            }
        }
        catch (UnauthorizedAccessException) { throw; }
        catch (OperationCanceledException) { throw; }
        catch (Exception e) { s.MetaError = e.Message; }
        s.MetaFetchedUtc = DateTime.UtcNow; s.MetaIdsKey = MatchKey(s, d); s.MetaVer = 2;
    }

    ImdbData? _imdb;
    ImdbData Imdb() => _imdb ??= new ImdbData(_http, _store.Folder, _log, _imdbBase) { Progress = p => Status.Phase = p };

    /// <summary>
    /// IMDb numbering for a show: season/episode numbers and titles from IMDb's datasets. IMDb has no exact air dates, so they're
    /// borrowed from TVDB / TVMaze / TMDB (same title first, then the same season and episode number). Episodes with only a year
    /// count as aired once that year is over; episodes IMDb doesn't number are kept aside, not counted.
    /// </summary>
    async Task<SourceShow?> ImdbShowAsync(ShowRec s, LibraryData d, string tt, MediarrSettings cfg, TvMazeClient tvmaze, TmdbClient tmdb, CancellationToken ct)
    {
        var others = d.ShowMatches.Values.Where(x => x.Source == "IMDb").Select(x => x.Id);
        var series = await Imdb().SeriesAsync(tt, ct, others);
        if (series == null || series.Episodes.Count == 0) return null;
        SourceShow? dated = null;
        try
        {
            var tvdb = Tvdb();
            if (tvdb.Enabled) { var id = await tvdb.FindAsync(s.Ids, ct); if (id != null) dated = await tvdb.ShowAsync(id, "official", ct); }
            if (dated == null) { var id = await tvmaze.LookupAsync(s.Ids, ct); if (id != null) dated = await tvmaze.ShowAsync(id, ct); }
            if (dated == null && tmdb.Enabled) { var id = await tmdb.FindTvAsync(s.Ids, ct); if (id != null) dated = await tmdb.ShowAsync(id, ct); }
        }
        catch (Exception e) when (e is not OperationCanceledException) { _log.Write($"{s.Title}: no air dates to borrow for IMDb numbering ({e.Message})"); }
        var byTitle = (dated?.Episodes ?? new()).Where(e => e.Air != null && Analysis.Norm(e.Title).Length > 0)
            .GroupBy(e => Analysis.Norm(e.Title)).ToDictionary(g => g.Key, g => g.First());
        var bySE = (dated?.Episodes ?? new()).Where(e => e.Air != null).GroupBy(e => (e.S, e.E)).ToDictionary(g => g.Key, g => g.First());
        var thisYear = DateTime.Today.Year;
        var eps = new List<SrcEp>(); var unnumbered = new List<string>();
        foreach (var e in series.Episodes)
        {
            if (e.S is not int sn || e.E is not int en || sn < 0) { unnumbered.Add(e.Title ?? e.Id); continue; }
            var ep = new SrcEp { S = sn, E = en, Title = e.Title };
            if (byTitle.TryGetValue(Analysis.Norm(e.Title), out var t)) { ep.Air = t.Air; ep.Stamp = t.Stamp; }
            else if (bySE.TryGetValue((sn, en), out var n)) { ep.Air = n.Air; ep.Stamp = n.Stamp; }
            else if (e.Year is int y && y < thisYear) { ep.Air = $"{y}-12-31"; ep.AirApprox = true; }
            eps.Add(ep);
        }
        s.Unnumbered = unnumbered;
        return new SourceShow("IMDb", tt, dated?.Status, dated?.Network,
            eps.GroupBy(x => (x.S, x.E)).Select(g => g.First()).OrderBy(x => x.S).ThenBy(x => x.E).ToList(),
            tt, dated?.Tmdb, series.Title ?? dated?.Name, series.Year ?? dated?.Year, dated?.Summary);
    }

    /// <summary>Re-fetch one show right away (after a manual match). If a full refresh is running, it's picked up when that finishes.</summary>
    public async Task<bool> FetchOneAsync(string key, CancellationToken ct = default)
    {
        if (!_one.Wait(0)) { _rerun = true; return false; }
        try
        {
            var cfg = _settings.Current;
            var d = LibraryStore.Clone(_store.Data);
            var s = d.Shows.FirstOrDefault(x => x.Key == key);
            if (s == null) return true;
            var tvmaze = _tvmazeBase == null ? new TvMazeClient(_http) : new TvMazeClient(_http, _tvmazeBase);
            var tmdb = _tmdbBase == null ? new TmdbClient(_http, _settings.TmdbKey) : new TmdbClient(_http, _settings.TmdbKey, _tmdbBase);
            if (!d.ShowMatches.ContainsKey(key)) { s.SourceId = null; s.MetaIdsKey = null; }   // cleared: look it up again
            await FetchShowAsync(s, d, cfg, tvmaze, tmdb, ct);
            if (!d.ShowMatches.ContainsKey(key) && tmdb.Enabled && s.TmdbId == null) try { s.TmdbId = await tmdb.FindTvAsync(s.Ids, ct); } catch { }
            _store.UpdateShow(s);
            _log.Write($"Re-matched show {s.Title} → {s.Source} {s.SourceId} ({s.SourceTitle})");
            return true;
        }
        finally { _one.Release(); }
    }

    bool _rerun;

    static string IdsKey(Dictionary<string, string> ids) => string.Join(",", ids.OrderBy(k => k.Key).Select(k => k.Key + "=" + k.Value));
}

/// <summary>Small rolling text log in the data folder.</summary>
public sealed class Log
{
    readonly string _file; readonly object _lock = new();
    public Log(string folder) { Directory.CreateDirectory(folder); _file = Path.Combine(folder, "mediarr.log"); }
    public void Write(string line)
    {
        lock (_lock)
        {
            try
            {
                if (File.Exists(_file) && new FileInfo(_file).Length > 2_000_000) File.Move(_file, _file + ".1", true);
                File.AppendAllText(_file, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {line}{Environment.NewLine}");
            }
            catch { }
        }
    }
}
