namespace Mediarr.Core;

/// <summary>Turns the library snapshot into what the pages show. States: have, missing, today, upcoming, tba, waiting.</summary>
public static class Analysis
{
    public static string Today(DateTime? now = null) => (now ?? DateTime.Now).ToString("yyyy-MM-dd");

    /// <summary>Aired episodes before this date aren't tracked ("skipped") — from the show's tracking mode. Null = track all.</summary>
    public static string? Cutoff(TrackMode? m, string today, ShowRec? s = null) => m?.Mode switch
    {
        "upcoming" => today,
        "watchdelete" => WatchDeleteFrom(m, s) ?? today,
        "recent" => DateOnly.Parse(today).AddDays(-Math.Clamp(m.Days, 1, 365)).ToString("yyyy-MM-dd"),
        _ => null
    };

    /// <summary>Watch and delete: episodes up to the newest one you've had count as watched; later ones can be missing.</summary>
    static string? WatchDeleteFrom(TrackMode m, ShowRec? s)
    {
        string? hw = s?.HwAir is string h && DateOnly.TryParse(h, out var d) ? d.AddDays(1).ToString("yyyy-MM-dd") : null;
        var from = m.From;
        return hw == null ? from : from == null ? hw : string.CompareOrdinal(hw, from) > 0 ? hw : from;
    }

    /// <summary>The air date of the newest episode this show has in Plex right now (for the Watch and delete marker).</summary>
    public static string? NewestHad(ShowRec s)
    {
        if (s.NotInPlex || s.Have.Count == 0) return null;
        var have = MatchEps(s).Have;
        return s.Episodes.Where(e => e.Air != null && have.Contains((e.S, e.E)) && !(s.Covered?.ContainsKey($"{e.S}:{e.E}") ?? false))
            .Select(e => e.Air).Max(StringComparer.Ordinal);
    }

    public static string EpState(SrcEp e, HashSet<(int, int)> have, string today, string? cutoff = null, HashSet<int>? offSeasons = null)
    {
        if (have.Contains((e.S, e.E))) return "have";
        if (offSeasons != null && offSeasons.Contains(e.S)) return "skipped";
        if (e.Air == null) return "tba";
        var c = string.CompareOrdinal(e.Air, today);
        if (c < 0) return cutoff != null && string.CompareOrdinal(e.Air, cutoff) < 0 ? "skipped" : "missing";
        return c == 0 ? "today" : "upcoming";
    }

    static HashSet<(int, int)> HaveSet(ShowRec s) => MatchEps(s).Have;

    public sealed record EpMatch(HashSet<(int, int)> Have, List<HaveEp> Extras, int ByDate, Dictionary<(int, int), HaveEp> Map);

    static bool Near(string? a, string? b) =>
        a == null || b == null || Math.Abs(DateOnly.Parse(a).DayNumber - DateOnly.Parse(b).DayNumber) <= 1;

    /// <summary>Which source episodes are in Plex.
    /// 1. Same season/episode number and the air dates agree (or one has no date).
    /// 2. Remaining Plex episodes by air date (same day, then a day either side) — for shows Plex splits into seasons
    ///    differently (e.g. by year) than TVMaze/TMDB.
    /// 3. Anything still unpaired with the same number counts too (dates disagree, but it's the best guess).</summary>
    public static EpMatch MatchEps(ShowRec s)
    {
        // 2.4.0: specials (season 0) are matched only against specials, so a special can't take a regular episode that
        // aired the same week (or the other way round). Each part uses the same rules.
        var reg = MatchCore(s, s.Episodes.Where(e => e.S != 0).ToList(), s.Have.Where(h => h.S != 0).ToList());
        var sp = MatchCore(s, s.Episodes.Where(e => e.S == 0).ToList(), s.Have.Where(h => h.S == 0).ToList());
        var map = new Dictionary<(int, int), HaveEp>(reg.Map);
        foreach (var kv in sp.Map) map[kv.Key] = kv.Value;
        return new EpMatch(WithCovered(s, map.Keys.ToHashSet()), reg.Extras.Concat(sp.Extras).ToList(), reg.ByDate + sp.ByDate, map);
    }

    static (Dictionary<(int, int), HaveEp> Map, List<HaveEp> Extras, int ByDate) MatchCore(ShowRec s, List<SrcEp> eps, List<HaveEp> haves)
    {
        var map = new Dictionary<(int, int), HaveEp>();
        var used = new HashSet<HaveEp>(ReferenceEqualityComparer.Instance);
        var bySE = new Dictionary<(int, int), HaveEp>();
        foreach (var h in haves) bySE.TryAdd((h.S, h.E), h);
        void Take((int, int) k, HaveEp h) { map[k] = h; used.Add(h); }

        var by = s.MatchBy ?? "auto";
        if (by == "numbers")
        {
            // Episode numbers only: Plex's S03E12 is the source's S03E12, whatever the air dates say.
            foreach (var e in eps)
                if (bySE.TryGetValue((e.S, e.E), out var h)) Take((e.S, e.E), h);
            return (map, haves.Where(h => !used.Contains(h)).ToList(), 0);
        }
        if (by == "auto")
        {
            // 0. Seasons whose numbering lines up (every Plex episode number in the season exists in the source season)
            //    match by number, like Plex does. Dates only come into it for seasons that don't line up.
            var srcNums = eps.GroupBy(e => e.S).ToDictionary(g => g.Key, g => g.Select(e => e.E).ToHashSet());
            var lined = haves.GroupBy(h => h.S)
                .Where(g => srcNums.TryGetValue(g.Key, out var nums) && g.All(h => nums.Contains(h.E)))
                .Select(g => g.Key).ToHashSet();
            foreach (var e in eps)
                if (lined.Contains(e.S) && bySE.TryGetValue((e.S, e.E), out var h) && !used.Contains(h)) Take((e.S, e.E), h);
        }

        foreach (var e in eps)
            if (!map.ContainsKey((e.S, e.E)) && bySE.TryGetValue((e.S, e.E), out var h) && !used.Contains(h) && Near(e.Air, h.Air)) Take((e.S, e.E), h);

        int byDate = 0;
        // 2. Everything left over is lined up in order (both lists sorted by season/episode), pairing episodes whose air dates
        //    are close. Keeping the order means one odd date in the source can't pull in the wrong episode.
        var srcLeft = eps.Where(e => !map.ContainsKey((e.S, e.E))).OrderBy(e => e.S).ThenBy(e => e.E).ToList();
        var plexLeft = haves.Where(h => !used.Contains(h)).OrderBy(h => h.S).ThenBy(h => h.E).ToList();
        if (srcLeft.Count > 0 && plexLeft.Count > 0 && (long)srcLeft.Count * plexLeft.Count <= 6_000_000)
            foreach (var (e, h) in Align(srcLeft, plexLeft)) { Take((e.S, e.E), h); byDate++; }

        // 5. Same number, even though the dates disagree.
        foreach (var e in eps)
            if (!map.ContainsKey((e.S, e.E)) && bySE.TryGetValue((e.S, e.E), out var h) && !used.Contains(h)) Take((e.S, e.E), h);

        return (map, haves.Where(h => !used.Contains(h)).ToList(), byDate);
    }

    /// <summary>Order-preserving alignment (edit-distance style) of leftover source and Plex episodes.
    /// Pair cost: dates within 1 day = 0, up to 10 days = the gap; no Plex date = 6 inside a year-named season.
    /// Skipping an episode costs 12, so pairs further apart than that are never made.</summary>
    static List<(SrcEp, HaveEp)> Align(List<SrcEp> a, List<HaveEp> b)
    {
        const int Skip = 12, No = 1_000_000;
        int n = a.Count, m = b.Count;
        var ad = a.Select(e => e.Air == null ? (int?)null : DateOnly.Parse(e.Air).DayNumber).ToArray();
        var bd = b.Select(h => h.Air == null ? (int?)null : DateOnly.Parse(h.Air).DayNumber).ToArray();
        int Cost(int i, int j)
        {
            if (ad[i] is int x && bd[j] is int y) { var g = Math.Abs(x - y); return g <= 1 ? 0 : g <= 10 ? g : No; }
            var e = a[i]; var h = b[j];
            // No dates: only pair by order inside Plex seasons named by year (Season 1996 ↔ episodes that aired in 1996).
            // Same-number pairs without dates are handled afterwards; anything else is too much of a guess.
            bool yearOk = h.S >= 1900 && h.S <= 2100 && e.Air != null && e.Air.StartsWith(h.S.ToString());
            return yearOk ? 6 : No;
        }
        var dir = new byte[(n + 1) * (m + 1)];           // 1 = pair, 2 = skip source, 3 = skip Plex
        var prev = new int[m + 1]; var cur = new int[m + 1];
        for (int j = 0; j <= m; j++) { prev[j] = j * Skip; dir[j] = 3; }
        for (int i = 1; i <= n; i++)
        {
            cur[0] = i * Skip; dir[i * (m + 1)] = 2;
            for (int j = 1; j <= m; j++)
            {
                int c = Cost(i - 1, j - 1);
                int pair = c >= No ? int.MaxValue : prev[j - 1] + c, skipA = prev[j] + Skip, skipB = cur[j - 1] + Skip;
                if (pair <= skipA && pair <= skipB) { cur[j] = pair; dir[i * (m + 1) + j] = 1; }
                else if (skipA <= skipB) { cur[j] = skipA; dir[i * (m + 1) + j] = 2; }
                else { cur[j] = skipB; dir[i * (m + 1) + j] = 3; }
            }
            (prev, cur) = (cur, prev);
        }
        var pairs = new List<(SrcEp, HaveEp)>();
        for (int i = n, j = m; i > 0 || j > 0;)
        {
            var d = i == 0 ? 3 : j == 0 ? 2 : dir[i * (m + 1) + j];
            if (d == 1) { pairs.Add((a[i - 1], b[j - 1])); i--; j--; }
            else if (d == 2) i--; else j--;
        }
        return pairs;
    }

    /// <summary>Episodes marked as being inside another show's file count as had (they aren't in Plex under this show).</summary>
    static HashSet<(int, int)> WithCovered(ShowRec s, HashSet<(int, int)> have)
    {
        if (s.Covered == null) return have;
        foreach (var k in s.Covered.Keys)
        {
            var p = k.Split(':');
            if (p.Length == 2 && int.TryParse(p[0], out var a) && int.TryParse(p[1], out var b)) have.Add((a, b));
        }
        return have;
    }

    static string FileName(string p) { var i = Math.Max(p.LastIndexOf('\\'), p.LastIndexOf('/')); return i >= 0 ? p[(i + 1)..] : p; }

    static readonly string[] NumWords = { "zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve",
        "thirteen", "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen", "twenty" };
    static readonly string[] Ordinals = { "", "first", "second", "third", "fourth", "fifth", "sixth", "seventh", "eighth", "ninth", "tenth" };
    static readonly string[] Romans = { "", "i", "ii", "iii", "iv", "v", "vi", "vii", "viii", "ix", "x", "xi", "xii", "xiii", "xiv", "xv", "xvi", "xvii", "xviii", "xix", "xx" };

    /// <summary>Title key for "may be wrong" checks: lower case, accents folded, brackets/punctuation/leading "the" dropped,
    /// & = and, and (2.3.3) number words, ordinals and Roman numerals (II..XX, whole words) turned into digits.</summary>
    public static string Norm(string? t)
    {
        if (string.IsNullOrEmpty(t)) return "";
        var folded = new System.Text.StringBuilder();
        foreach (var ch in t.Normalize(System.Text.NormalizationForm.FormD))
            if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(ch) != System.Globalization.UnicodeCategory.NonSpacingMark) folded.Append(ch);
        t = folded.ToString().ToLowerInvariant().Replace("ß", "ss").Replace("æ", "ae").Replace("œ", "oe").Replace("ø", "o");
        t = System.Text.RegularExpressions.Regex.Replace(t, @"\([^)]*\)", " ");
        t = System.Text.RegularExpressions.Regex.Replace(t, "&", " and ");
        t = System.Text.RegularExpressions.Regex.Replace(t, "[^a-z0-9]+", " ").Trim();
        var words = t.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w =>
        {
            var n = Array.IndexOf(NumWords, w); if (n >= 0) return n.ToString();
            n = Array.IndexOf(Ordinals, w); if (n > 0) return n.ToString();
            var o = System.Text.RegularExpressions.Regex.Match(w, "^([0-9]+)(st|nd|rd|th)$"); if (o.Success) return o.Groups[1].Value;
            n = Array.IndexOf(Romans, w); if (n >= 2) return n.ToString();   // "i" stays a word ("I, Robot")
            return w;
        }).ToList();
        if (words.Count > 0 && words[0] == "the") words.RemoveAt(0);
        return string.Concat(words);
    }

    /// <summary>True when the matched show's name or year doesn't look like Plex's — worth a second look.</summary>
    public static bool Suspect(ShowRec s) => Suspect(s.Title, s.Year, s.SourceTitle, s.SourceYear) && !Confirmed(s);
    /// <summary>2.3.3: a movie whose TMDB id came straight from Plex is the same TMDB entry Plex uses, so a title that's
    /// worded differently isn't a sign of a wrong match. Those only warn on the year; your own Fix matches get the full check.</summary>
    public static bool Suspect(MovieRec m) => !Confirmed(m) && (m.ManualMatch
        ? Suspect(m.Title, m.Year, m.SourceTitle, m.SourceYear)
        : Suspect(m.Title, m.Year, m.SourceTitle == null ? null : m.Title, m.SourceYear));
    /// <summary>What the current match is, so "This match is right" only covers this match (a new match can warn again).</summary>
    public static string? MatchSig(ShowRec s) => s.SourceId == null ? null : $"{s.Source}:{s.SourceId}";
    public static string? MatchSig(MovieRec m) => m.TmdbId == null ? null : $"tmdb:{m.TmdbId}";
    public static bool Confirmed(ShowRec s) => s.ConfirmedSig != null && s.ConfirmedSig == MatchSig(s);
    public static bool Confirmed(MovieRec m) => m.ConfirmedSig != null && m.ConfirmedSig == MatchSig(m);

    static bool Suspect(string title, int? year, string? srcTitle, int? srcYear)
    {
        if (srcTitle == null) return false;
        string a = Norm(title), b = Norm(srcTitle);
        bool nameOk = a.Length > 0 && b.Length > 0 && (a == b || a.Contains(b) || b.Contains(a));
        bool yearOk = year == null || srcYear == null || Math.Abs(year.Value - srcYear.Value) <= 1;
        return !(nameOk && yearOk);
    }
    /// <summary>Seasons not monitored for a show. 2.4.0: specials (season 0) are in it unless turned on for the show.</summary>
    public static HashSet<int>? Off(LibraryData d, string key)
    {
        var o = d.UnmonitoredSeasons.TryGetValue(key, out var x) ? new HashSet<int>(x) : new HashSet<int>();
        if (!d.SpecialsOn.Contains(key)) o.Add(0);
        return o;
    }
    static TrackMode? ModeOf(LibraryData d, string key) => d.ShowModes.TryGetValue(key, out var m) ? m : null;
    static object ModeJson(TrackMode? m) => new { mode = m?.Mode ?? "all", days = m?.Days ?? 7, from = m?.From };

    public static TrackMode? Mode(LibraryData d, string key) => ModeOf(d, key);

    public static object ShowSummary(ShowRec s, bool monitored, string today, TrackMode? mode = null, bool manual = false, HashSet<int>? off = null)
    {
        var have = HaveSet(s); var cutoff = Cutoff(mode, today, s);
        int haveN = 0, missing = 0, upcoming = 0, aired = 0;
        SrcEp? next = null;
        foreach (var e in s.Episodes)
        {
            if (e.S == 0 && off?.Contains(0) == true) continue;   // 2.4.0: specials only count when turned on
            var st = EpState(e, have, today, cutoff, off);
            if (st == "have") haveN++;
            if (st == "missing") missing++;
            if (st is "have" or "missing") aired++;
            if (st is "upcoming" or "today")
            {
                upcoming++;
                if (next == null || string.CompareOrdinal(e.Air, next.Air) < 0) next = e;
            }
        }
        return new
        {
            key = s.Key, title = s.Title, sortTitle = s.SortTitle ?? s.Title, year = s.Year, library = s.Library,
            status = s.Status, network = s.Network, monitored, source = s.Source, notInPlex = s.NotInPlex, byHand = s.AddedByHand,
            wdHistory = s.HwAir != null,
            watchedThrough = mode?.Mode == "watchdelete" ? (s.HwAir ?? (mode.From is string f && DateOnly.TryParse(f, out var fd) ? fd.AddDays(-1).ToString("yyyy-MM-dd") : null)) : null, error = s.NoListing ? null : s.MetaError, noListing = s.NoListing, tracking = ModeJson(mode),
            added = s.AddedAt, size = s.SizeBytes, imdb = s.ImdbId, tmdb = s.TmdbId,
            seasonsOff = off?.Count(n => n != 0) ?? 0, specialsOn = off?.Contains(0) != true, sourceId = s.SourceId, plexOrdering = s.PlexOrdering, sourceTitle = s.SourceTitle, sourceYear = s.SourceYear, manual, suspect = !manual && Suspect(s), confirmed = Confirmed(s),
            have = haveN, aired, missing, upcoming, plexEpisodes = s.Have.Count,
            next = next == null ? null : new { s = next.S, e = next.E, title = next.Title, air = next.Air },
            poster = s.Thumb != null && !s.NotInPlex ? PlexImg(s.Key, s.Thumb) : s.PosterUrl
        };
    }

    public static object ShowDetail(ShowRec s, bool monitored, string today, TrackMode? mode = null, bool manual = false, HashSet<int>? off = null, string? order = null, bool orderChosen = false, Func<string, string>? mapPath = null)
    {
        var match = MatchEps(s); var have = match.Have; var cutoff = Cutoff(mode, today, s); var wd = mode?.Mode == "watchdelete";
        // One file covering several Plex episodes (S01E05-E06): Plex attaches the same part to each.
        var byPart = new Dictionary<string, List<HaveEp>>();
        foreach (var h in s.Have) foreach (var pk in h.Parts ?? new()) (byPart.TryGetValue(pk, out var l) ? l : byPart[pk] = new()).Add(h);
        string? SharedWith(HaveEp h)
        {
            var group = (h.Parts ?? new()).SelectMany(pk => byPart.GetValueOrDefault(pk) ?? new()).Distinct().OrderBy(x => x.S).ThenBy(x => x.E).ToList();
            if (group.Count < 2) return null;
            var a = group[0]; var b = group[^1];
            return group.All(x => x.S == a.S) ? $"E{a.E:00}–E{b.E:00}" : $"S{a.S:00}E{a.E:00}–S{b.S:00}E{b.E:00}";
        }
        var seasons = s.Episodes.GroupBy(e => e.S).OrderBy(g => g.Key == 0 ? int.MaxValue : g.Key).Select(g =>   // 2.4.0: specials last
        {
            var files = new List<HaveEp>();
            var eps = g.OrderBy(e => e.E).Select(e =>
            {
                var hp = have.Contains((e.S, e.E)) && match.Map.TryGetValue((e.S, e.E), out var mh) ? mh : null;
                var p = hp != null && (hp.S != e.S || hp.E != e.E) ? $"S{hp.S:00}E{hp.E:00}" : null;
                if (hp != null) files.Add(hp);
                return new
                {
                    s = e.S, e = e.E, title = e.Title, air = e.Air, state = EpState(e, have, today, cutoff, off) is var st && st == "skipped" && wd && (off == null || !off.Contains(e.S)) ? "watched" : st, plex = p,
                    res = hp?.Res, size = hp is { Size: > 0 } ? hp.Size : (long?)null, files = hp is { Files: > 1 } ? hp.Files : (int?)null,
                    shared = hp == null ? null : SharedWith(hp),
                    paths = hp?.Paths?.Select(p => new { name = FileName(p), full = mapPath == null ? p : mapPath(p) }).ToList(),
                    covered = hp == null && s.Covered != null && s.Covered.TryGetValue($"{e.S}:{e.E}", out var cv) ? cv : null
                };
            }).ToList();
            // Season total: each file once, even when it covers two episodes.
            var seen = new HashSet<string>(); long total = 0;
            foreach (var h in files.Distinct())
            {
                var sig = h.Parts is { Count: > 0 } ? string.Join(",", h.Parts.OrderBy(x => x)) : $"{h.S}:{h.E}";
                if (seen.Add(sig)) total += h.Size;
            }
            var resMix = files.Select(h => h.Res).Where(r => r != null).Distinct().OrderByDescending(ResRank).Cast<string>().ToList();
            return new
            {
                season = g.Key, episodes = eps, monitored = off == null || !off.Contains(g.Key),
                have = eps.Count(x => x.state == "have"), missing = eps.Count(x => x.state == "missing"), total = eps.Count,
                size = total > 0 ? total : (long?)null, resolutions = resMix
            };
        }).ToList();
        var extras = match.Extras.OrderBy(h => h.S).ThenBy(h => h.E).Select(h => new { s = h.S, e = h.E }).ToList();
        return new { summary = ShowSummary(s, monitored, today, mode, manual, off), overview = s.Summary ?? s.SourceSummary, rating = s.Rating, order = order ?? "official", orderChosen = orderChosen, matchBy = s.MatchBy ?? "auto", folders = s.Folders.Select((f, i) => new { plex = f, path = mapPath == null ? f : mapPath(f), size = FolderSizes(s)[i] }).ToList(), loose = (s.PlexLoose ?? new()).Select(p => new { name = FileName(p), full = mapPath == null ? p : mapPath(p) }).ToList(), unnumbered = s.Unnumbered ?? new(), seasons, extras, byDate = match.ByDate, ids = s.Ids, fetched = s.MetaFetchedUtc };
    }

    static int ResRank(string? r) => r switch { "8K" => 4320, "4K" => 2160, "SD" => 1, null => 0, _ => int.TryParse(r.TrimEnd('p'), out var v) ? v : 0 };

    public static HashSet<int>? Ignored(LibraryData d, int collection) => d.IgnoredMovies.TryGetValue(collection, out var i) && i.Count > 0 ? i : null;

    public static string PartState(PartRec p, HashSet<int> owned, string today, int waitDays, HashSet<int>? ignored = null)
    {
        if (owned.Contains(p.TmdbId)) return "have";
        if (ignored != null && ignored.Contains(p.TmdbId)) return "ignored";
        if (p.Release == null) return "tba";
        if (string.CompareOrdinal(p.Release, today) > 0) return "upcoming";
        var avail = DateOnly.Parse(p.Release).AddDays(waitDays).ToString("yyyy-MM-dd");
        return string.CompareOrdinal(avail, today) <= 0 ? "missing" : "waiting";
    }

    public static List<object> Collections(LibraryData d, string today, int waitDays)
    {
        var owned = d.Movies.Where(m => m.TmdbId != null).Select(m => m.TmdbId!.Value).ToHashSet();
        var byTmdb = d.Movies.Where(m => m.TmdbId != null).GroupBy(m => m.TmdbId!.Value).ToDictionary(g => g.Key, g => g.First());
        return d.Collections.Values
            .Where(c => c.Parts.Any(p => owned.Contains(p.TmdbId)))
            .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .Select(c =>
            {
                var ign = Ignored(d, c.Id);
                var parts = c.Parts.Select(p => new
                {
                    tmdbId = p.TmdbId, title = p.Title, release = p.Release, state = PartState(p, owned, today, waitDays, ign),
                    imdb = byTmdb.TryGetValue(p.TmdbId, out var om) && om.Ids.TryGetValue("imdb", out var oi) ? oi : null,
                    poster = byTmdb.TryGetValue(p.TmdbId, out var m) ? MoviePoster(d, m) ?? TmdbImg(p.Poster) : TmdbImg(p.Poster),
                    movieKey = byTmdb.TryGetValue(p.TmdbId, out var fm) ? fm.Key : null,
                    size = byTmdb.TryGetValue(p.TmdbId, out var sm) && sm.SizeBytes > 0 ? sm.SizeBytes : (long?)null,
                    res = byTmdb.TryGetValue(p.TmdbId, out var rm) ? rm.Res : null,
                    hdr = byTmdb.TryGetValue(p.TmdbId, out var hm) ? hm.Hdr : null
                }).ToList();
                return (object)new
                {
                    id = c.Id, name = c.Name, poster = TmdbImg(c.Poster), monitored = !d.UnmonitoredCollections.Contains(c.Id),
                    have = parts.Count(p => p.state == "have"), missing = parts.Count(p => p.state == "missing"),
                    upcoming = parts.Count(p => p.state is "upcoming" or "waiting" or "tba"), ignored = parts.Count(p => p.state == "ignored"), total = parts.Count, parts
                };
            }).ToList();
    }

    public static string? TmdbImg(string? file) => file is { Length: > 1 } && file[0] == '/' ? "/img/tmdb" + file : null;

    /// <summary>2.3.4: size on disk of each of a show's folders (same order as Folders). One folder = the show's total.
    /// Several folders: add up each file once (episodes sharing a file count it once); null when the file list isn't
    /// known yet (data from before 2.3.0, until the next refresh).</summary>
    public static List<long?> FolderSizes(ShowRec s)
    {
        if (s.Folders.Count == 0) return new();
        if (s.Folders.Count == 1) return new() { s.SizeBytes > 0 ? s.SizeBytes : null };
        var files = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var ep in s.Have)
        {
            if (ep.Fl is { Count: > 0 }) foreach (var f in ep.Fl) files[f.P] = f.Sz;
            else if (ep.Paths is { Count: 1 }) files[ep.Paths[0]] = ep.Size;
            else return s.Folders.Select(_ => (long?)null).ToList();
        }
        return s.Folders.Select(fo =>
        {
            var pre = fo.TrimEnd('\\', '/');
            var sum = files.Where(kv => kv.Key.StartsWith(pre + "\\", StringComparison.OrdinalIgnoreCase) || kv.Key.StartsWith(pre + "/", StringComparison.OrdinalIgnoreCase)).Sum(kv => kv.Value);
            return sum > 0 ? sum : (long?)null;
        }).ToList();
    }

    /// <summary>2.3.1: Plex poster address with a version, so a new Plex poster isn't hidden by the 24-hour image cache.</summary>
    public static string PlexImg(string key, string thumb) =>
        $"/img/plex/{key}?v={Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(thumb)))[..10].ToLowerInvariant()}";

    /// <summary>2.3.1: a movie you matched yourself (Fix match) shows TMDB's poster for that match; otherwise Plex's.</summary>
    public static string? MoviePoster(LibraryData d, MovieRec m) =>
        d.MovieMatches.ContainsKey(m.Key) && m.SourcePoster != null ? TmdbImg(m.SourcePoster)
        : m.Thumb != null ? PlexImg(m.Key, m.Thumb) : TmdbImg(m.SourcePoster);

    public static object Movies(LibraryData d)
    {
        var colNames = d.Collections.ToDictionary(c => c.Key, c => c.Value.Name);
        return d.Movies.OrderBy(m => m.SortTitle ?? m.Title, StringComparer.OrdinalIgnoreCase).Select(m => new
        {
            key = m.Key, title = m.Title, sortTitle = m.SortTitle ?? m.Title, year = m.Year, library = m.Library, tmdbId = m.TmdbId,
            added = m.AddedAt, size = m.SizeBytes, imdb = m.Ids.TryGetValue("imdb", out var mi) ? mi : null,
            sourceTitle = m.SourceTitle, sourceYear = m.SourceYear, manual = d.MovieMatches.ContainsKey(m.Key), suspect = !d.MovieMatches.ContainsKey(m.Key) && Suspect(m),
            collectionId = m.CollectionId, collection = m.CollectionId is int c && colNames.TryGetValue(c, out var n) ? n : null,
            error = m.NoListing ? null : m.MetaError, noListing = m.NoListing, poster = MoviePoster(d, m),
            res = m.Res, hdr = m.Hdr, codec = m.Codec, files = m.Files
        }).ToList();
    }

    public static object? Movie(LibraryData d, string key, string today, int waitDays, Func<string, string>? mapPath = null)
    {
        var m = d.Movies.FirstOrDefault(x => x.Key == key);
        if (m == null) return null;
        object? col = null;
        if (m.CollectionId is int cid && d.Collections.TryGetValue(cid, out var c))
        {
            var owned = d.Movies.Where(x => x.TmdbId != null).Select(x => x.TmdbId!.Value).ToHashSet();
            col = new { id = c.Id, name = c.Name, have = c.Parts.Count(p => owned.Contains(p.TmdbId)), total = c.Parts.Count,
                        missing = c.Parts.Count(p => PartState(p, owned, today, waitDays, Ignored(d, c.Id)) == "missing") };
        }
        var manual = d.MovieMatches.ContainsKey(m.Key);
        return new
        {
            key = m.Key, title = m.Title, year = m.Year, library = m.Library, tmdbId = m.TmdbId, added = m.AddedAt, size = m.SizeBytes,
            imdb = m.Ids.TryGetValue("imdb", out var im) ? im : null, error = m.NoListing ? null : m.MetaError, noListing = m.NoListing, fetched = m.MetaFetchedUtc,
            sourceTitle = m.SourceTitle, sourceYear = m.SourceYear, manual, suspect = !manual && Suspect(m), confirmed = Confirmed(m),
            poster = MoviePoster(d, m), collection = col,
            res = m.Res, hdr = m.Hdr, codec = m.Codec, files = m.Files, overview = manual && m.SourceSummary != null ? m.SourceSummary : m.Summary ?? m.SourceSummary, rating = m.Rating,
            // 2.4.0: each file's path (mapped to this PC's drive letters) and size, for the File lines on the movie page
            fileList = (m.Fl ?? new()).DistinctBy(f => f.P, StringComparer.OrdinalIgnoreCase).Select(f => new { plex = f.P, path = mapPath == null ? f.P : mapPath(f.P), size = f.Sz }).ToList()
        };
    }

    /// <summary>Is this TMDB title already in the library? (Then it's tracked the normal way.)</summary>
    public static bool InLibrary(LibraryData d, string kind, int id) =>
        kind == "movie" ? d.Movies.Any(m => m.TmdbId == id) : d.Shows.Any(s => s.TmdbId == id.ToString());

    /// <summary>Watch-list titles that aren't in Plex yet.</summary>
    public static List<WatchItem> Watching(LibraryData d)
    {
        var movies = d.Movies.Where(m => m.TmdbId != null).Select(m => m.TmdbId!.Value).ToHashSet();
        var shows = d.Shows.Where(s => s.TmdbId != null).Select(s => s.TmdbId!).ToHashSet();
        return d.Watching.Where(w => w.Kind == "movie" ? !movies.Contains(w.Id) : !shows.Contains(w.Id.ToString())).ToList();
    }

    /// <summary>Watched titles you can get now but don't have.</summary>
    public static List<WatchItem> WatchMissing(LibraryData d, string today, int waitDays) =>
        Watching(d).Where(w => UpcomingService.AvailableOn(w, waitDays) is string a && string.CompareOrdinal(a, today) <= 0).ToList();

    public sealed record CalItem(string date, string kind, string title, string sub, string state, string link, string? stamp);

    public static List<CalItem> Calendar(LibraryData d, string from, string to, string today, int waitDays, bool includeUnmonitored)
    {
        var list = new List<CalItem>();
        foreach (var s in d.Shows)
        {
            if (!includeUnmonitored && d.UnmonitoredShows.Contains(s.Key)) continue;
            var have = HaveSet(s); var cutoff = Cutoff(ModeOf(d, s.Key), today, s); var off = Off(d, s.Key);
            foreach (var e in s.Episodes)
            {
                if (e.Air == null || e.AirApprox || string.CompareOrdinal(e.Air, from) < 0 || string.CompareOrdinal(e.Air, to) > 0) continue;
                list.Add(new CalItem(e.Air, "episode", s.Title, $"S{e.S:00}E{e.E:00}" + (e.Title is { Length: > 0 } t ? " · " + t : ""),
                    EpState(e, have, today, cutoff, off), $"#/show/{s.Key}", e.Stamp?.ToString("o")));
            }
        }
        var owned = d.Movies.Where(m => m.TmdbId != null).Select(m => m.TmdbId!.Value).ToHashSet();
        foreach (var c in d.Collections.Values)
        {
            if (!includeUnmonitored && d.UnmonitoredCollections.Contains(c.Id)) continue;
            if (!c.Parts.Any(p => owned.Contains(p.TmdbId))) continue;
            var ign = Ignored(d, c.Id);
            foreach (var p in c.Parts)
            {
                if (p.Release == null || string.CompareOrdinal(p.Release, from) < 0 || string.CompareOrdinal(p.Release, to) > 0) continue;
                var st = PartState(p, owned, today, waitDays, ign);
                if (st == "ignored" && !includeUnmonitored) continue;
                // Movies you have open their own page; the rest open their collection.
                var mk = st == "have" ? d.Movies.FirstOrDefault(m => m.TmdbId == p.TmdbId)?.Key : null;
                list.Add(new CalItem(p.Release, "movie", p.Title, c.Name, st, mk != null ? $"#/movie/{mk}" : $"#/collection/{c.Id}", null));
            }
        }
        foreach (var w in Watching(d))
        {
            var avail = UpcomingService.AvailableOn(w, waitDays);
            var state = avail != null && string.CompareOrdinal(avail, today) <= 0 ? "missing" : "upcoming";
            var dates = w.Kind == "movie"
                ? new[] { (w.Theatrical, "In theaters"), (w.Digital, "Digital") }.Where(x => x.Item1 != null).ToList()
                : new List<(string?, string)> { (w.Date, w.DateKind ?? "Premiere") };
            foreach (var (date, label) in dates)
            {
                if (date == null || string.CompareOrdinal(date, from) < 0 || string.CompareOrdinal(date, to) > 0) continue;
                list.Add(new CalItem(date, w.Kind == "movie" ? "movie" : "episode", w.Title,
                    "Watching · " + label + (w.Network is { Length: > 0 } n && w.Kind == "tv" ? " · " + n : ""), state, "#/soon/watching", null));
            }
        }
        return list.OrderBy(i => i.date).ThenBy(i => i.stamp ?? "").ThenBy(i => i.title, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static object Missing(LibraryData d, string today, int waitDays)
    {
        var shows = d.Shows.Where(s => !d.UnmonitoredShows.Contains(s.Key)).Select(s =>
        {
            var have = HaveSet(s); var cutoff = Cutoff(ModeOf(d, s.Key), today, s); var off = Off(d, s.Key);
            var eps = s.Episodes.Where(e => EpState(e, have, today, cutoff, off) == "missing").OrderBy(e => e.S).ThenBy(e => e.E)
                .Select(e => new { s = e.S, e = e.E, title = e.Title, air = e.Air }).ToList();
            return new { key = s.Key, title = s.Title, year = s.Year, poster = s.Thumb != null && !s.NotInPlex ? PlexImg(s.Key, s.Thumb) : s.PosterUrl, episodes = eps };
        }).Where(x => x.episodes.Count > 0).OrderBy(x => x.title, StringComparer.OrdinalIgnoreCase).ToList();
        var cols = Collections(d, today, waitDays).Cast<dynamic>()
            .Where(c => (bool)c.monitored && (int)c.missing > 0).ToList();
        var watch = WatchMissing(d, today, waitDays).Select(w => new { kind = w.Kind, id = w.Id, title = w.Title, year = w.Year, date = UpcomingService.AvailableOn(w, waitDays), dateKind = w.DateKind, network = w.Network }).ToList();
        return new { shows, collections = cols, watching = watch, episodeCount = shows.Sum(s => s.episodes.Count) + watch.Count(w => w.kind == "tv"), movieCount = cols.Sum(c => (int)c.missing) + watch.Count(w => w.kind == "movie") };
    }

    public static object Stats(LibraryData d, string today, int waitDays)
    {
        int missingEps = 0, upcomingEps = 0;
        foreach (var s in d.Shows)
        {
            if (d.UnmonitoredShows.Contains(s.Key)) continue;
            var have = HaveSet(s); var cutoff = Cutoff(ModeOf(d, s.Key), today, s); var off = Off(d, s.Key);
            foreach (var e in s.Episodes)
            {
                var st = EpState(e, have, today, cutoff, off);
                if (st == "missing") missingEps++; else if (st is "upcoming" or "today") upcomingEps++;
            }
        }
        var owned = d.Movies.Where(m => m.TmdbId != null).Select(m => m.TmdbId!.Value).ToHashSet();
        int missingMovies = d.Collections.Values
            .Where(c => !d.UnmonitoredCollections.Contains(c.Id) && c.Parts.Any(p => owned.Contains(p.TmdbId)))
            .Sum(c => c.Parts.Count(p => PartState(p, owned, today, waitDays, Ignored(d, c.Id)) == "missing"));
        var wm = WatchMissing(d, today, waitDays);
        missingEps += wm.Count(w => w.Kind == "tv"); missingMovies += wm.Count(w => w.Kind == "movie");
        return new
        {
            shows = d.Shows.Count, movies = d.Movies.Count, collections = d.Collections.Values.Count(c => c.Parts.Any(p => owned.Contains(p.TmdbId))),
            missingEpisodes = missingEps, upcomingEpisodes = upcomingEps, missingMovies, server = d.ServerName,
            lastRefresh = d.LastRefreshUtc, lastError = d.LastRefreshError
        };
    }
}
