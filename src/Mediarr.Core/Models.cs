namespace Mediarr.Core;

/// <summary>A TV show in Plex, plus the episode list from TVMaze or TMDB.</summary>
public sealed class ShowRec
{
    public string Key { get; set; } = "";              // Plex ratingKey
    public string Library { get; set; } = "";
    public string Title { get; set; } = "";
    public string? SortTitle { get; set; }
    public int? Year { get; set; }
    public string? Thumb { get; set; }                  // Plex thumb path
    public Dictionary<string, string> Ids { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public DateTime AddedUtc { get; set; } = DateTime.UtcNow;
    public long? AddedAt { get; set; }                  // Plex addedAt (unix seconds)
    public long SizeBytes { get; set; }                 // unique files only (a double-episode file counts once)
    public string? TmdbId { get; set; }                 // from Plex, or looked up on TMDB
    public string? ImdbId { get; set; }                 // from Plex, or TVMaze
    public bool TmdbTried { get; set; }

    public string? Source { get; set; }                 // "TVMaze" | "TMDB"
    public string? SourceId { get; set; }
    public string? SourceTitle { get; set; }            // the show's name at the source — shown so a wrong match is easy to spot
    public string? PlexOrdering { get; set; }           // Plex's per-show episode ordering (e.g. tvdbDvd, tvdbAbsolute), if set
    public int? SourceYear { get; set; }
    public string? Status { get; set; }                 // Running, Ended, ...
    public string? Network { get; set; }
    public DateTime? MetaFetchedUtc { get; set; }
    public int MetaVer { get; set; }                     // 2.5.0: 2 = episode list read with English TVDB titles
    public string? MetaError { get; set; }
    public string? MetaIdsKey { get; set; }             // ids used for the last fetch; refetch when Plex ids change
    public List<SrcEp> Episodes { get; set; } = new();  // from the source (no specials)
    public List<HaveEp> Have { get; set; } = new();     // from Plex
    public string? MatchBy { get; set; }
    public List<string> Folders { get; set; } = new();
    public List<string>? Unnumbered { get; set; }
    public List<string>? PlexLoose { get; set; }        // files Plex has for the show that aren't attached to a numbered episode
    public string? Summary { get; set; }                // Plex's summary
    public string? SourceSummary { get; set; }          // TVMaze/TMDB overview, used when Plex has none
    public double? Rating { get; set; }                 // your Plex star rating, 0–10 (stars × 2)
    public bool NotInPlex { get; set; }                 // 2.1.0: kept after its files left Plex, or added by hand
    public bool AddedByHand { get; set; }               // 2.1.0: added with "Add a show" (key starts with "added-")
    public string? PosterUrl { get; set; }              // poster for shows added by hand (/img/tvmaze|tmdb|tvdb/…)
    public string? HwAir { get; set; }
    public bool NoListing { get; set; }                  // 2.3.2: mirror of LibraryData.NoListing["show:key"]
    public string? ConfirmedSig { get; set; }           // 2.3.0: mirror of LibraryData.ConfirmedMatches["show:key"]                  // air date of the newest episode ever seen in Plex (Watch and delete)
    public Dictionary<string, string>? Covered { get; set; }  // copy of LibraryData.CoveredEps for this show ("S:E" → label)       // IMDb episodes with no season/episode number (shown, not counted)  // the show's folders as Plex sees them (Plex Location)                // copy of LibraryData.ShowMatchBy for this show, kept in sync by LibraryStore
}

public sealed class SrcEp
{
    public int S { get; set; }
    public int E { get; set; }
    public string? Title { get; set; }
    public string? Air { get; set; }                    // yyyy-MM-dd (local air date)
    public DateTimeOffset? Stamp { get; set; }
    public bool AirApprox { get; set; }                 // date is only a year (IMDb): counts for aired/missing, not shown on the calendar
}

public sealed class HaveEp
{
    public int S { get; set; }
    public int E { get; set; }
    public string? Air { get; set; }                    // Plex originallyAvailableAt — used to match when numbering differs
    public string? Res { get; set; }                    // best resolution label: 4K, 1080p, 720p, 480p, SD
    public long Size { get; set; }                      // bytes, all files attached to this episode
    public int Files { get; set; }                      // number of files (Plex "versions")
    public List<string>? Parts { get; set; }            // Plex part ids, to spot one file covering several episodes
    public List<string>? Paths { get; set; }            // the files, as Plex sees them
    public List<FileRec>? Fl { get; set; }              // 2.3.0: each file with its size, resolution and codec (Advanced search)
    public long? AddedAt { get; set; }                  // Plex addedAt (unix seconds)
}

/// <summary>One video file as Plex sees it (2.3.0, for Advanced search).</summary>
public sealed class FileRec
{
    public string P { get; set; } = "";                 // path
    public long Sz { get; set; }                        // bytes
    public string? R { get; set; }                      // resolution label
    public string? C { get; set; }                      // video codec label
}

/// <summary>A match the user picked by hand. Overrides the automatic lookup.</summary>
public sealed class MatchRef
{
    public string Source { get; set; } = "TVMaze";      // TVMaze | TMDB
    public string Id { get; set; } = "";
}

public sealed class MovieRec
{
    public string Key { get; set; } = "";
    public string Library { get; set; } = "";
    public string Title { get; set; } = "";
    public string? SortTitle { get; set; }
    public int? Year { get; set; }
    public string? Thumb { get; set; }
    public Dictionary<string, string> Ids { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public int? TmdbId { get; set; }
    public long? AddedAt { get; set; }
    public long SizeBytes { get; set; }
    public string? Res { get; set; }                    // best resolution label: 4K, 1080p, …
    public string? Codec { get; set; }                  // video codec of that version: HEVC, H.264, AV1, …
    public int Files { get; set; }                      // number of versions/files Plex has for the movie
    public string? Hdr { get; set; }                    // "DV · HDR10", "HDR10", "HDR10+", "HLG", "DV" or null
    public List<FileRec>? Fl { get; set; }              // 2.3.0: each file (Advanced search)
    public bool NoListing { get; set; }                  // 2.3.2: mirror of LibraryData.NoListing["movie:key"]
    public bool ManualMatch { get; set; }                // 2.3.3: mirror of LibraryData.MovieMatches.ContainsKey(key)
    public string? ConfirmedSig { get; set; }           // 2.3.0: mirror of LibraryData.ConfirmedMatches["movie:key"]
    public string? HdrSig { get; set; }                 // part ids + sizes when Hdr was last worked out
    public int? CollectionId { get; set; }
    public DateTime? MetaFetchedUtc { get; set; }
    public string? MetaError { get; set; }
    public string? SourceTitle { get; set; }            // TMDB's title for the matched movie
    public int? SourceYear { get; set; }
    public string? SourcePoster { get; set; }
    public string? MetaMatchKey { get; set; }           // ids + manual match used for the last fetch
    public string? Summary { get; set; }                // Plex's summary
    public string? SourceSummary { get; set; }          // TMDB overview, used when Plex has none
    public double? Rating { get; set; }                 // your Plex star rating, 0–10 (stars × 2)
}

public sealed class CollectionRec
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string? Poster { get; set; }                 // TMDB poster file, e.g. /abc.jpg
    public DateTime? FetchedUtc { get; set; }
    public List<PartRec> Parts { get; set; } = new();
}

public sealed class PartRec
{
    public int TmdbId { get; set; }
    public string Title { get; set; } = "";
    public string? Release { get; set; }                // yyyy-MM-dd
    public string? Poster { get; set; }
}

public sealed class LibraryData
{
    public int Version { get; set; } = 1;
    public string? ServerName { get; set; }
    public DateTime? LastRefreshUtc { get; set; }
    public string? LastRefreshError { get; set; }
    public List<ShowRec> Shows { get; set; } = new();
    public List<MovieRec> Movies { get; set; } = new();
    public Dictionary<int, CollectionRec> Collections { get; set; } = new();
    public HashSet<string> UnmonitoredShows { get; set; } = new();
    public HashSet<int> UnmonitoredCollections { get; set; } = new();
    public Dictionary<string, TrackMode> ShowModes { get; set; } = new();   // shows not tracked as "all"
    public Dictionary<string, MatchRef> ShowMatches { get; set; } = new();  // manual matches
    public Dictionary<string, int> MovieMatches { get; set; } = new();      // manual TMDB matches for movies
    public Dictionary<string, HashSet<int>> UnmonitoredSeasons { get; set; } = new();  // show key → seasons not tracked
    public HashSet<string> SpecialsOn { get; set; } = new();   // 2.4.0: shows whose specials (season 0) are monitored; off by default
    public Dictionary<int, HashSet<int>> IgnoredMovies { get; set; } = new();  // collection id → TMDB ids of movies the user doesn't want
    public Dictionary<string, string> ShowMatchBy { get; set; } = new();
    public Dictionary<string, Dictionary<string, CoverRef>> CoveredEps { get; set; } = new();   // show key → "S:E" → the other show's episode that has it     // show key → "numbers" | "dates" (absent = automatic)
    public Dictionary<string, string> ShowOrders { get; set; } = new();
    public List<WatchItem> Watching { get; set; } = new();          // "Watch for this" from Coming Soon
    public HashSet<string> UpcomingHidden { get; set; } = new();    // "movie:123" / "tv:456" marked Not interested
    public UpcomingPrefs UpcomingPrefs { get; set; } = new();
    public Dictionary<string, string> NoListing { get; set; } = new();   // 2.3.2: "show:key"/"movie:key" → ids/match key when you said no listing exists
    public Dictionary<string, string> ConfirmedMatches { get; set; } = new();   // "show:key" / "movie:key" → match you said is right     // show key → TVDB order chosen by the user (official, dvd, absolute, alternate, regional)
}

/// <summary>How a show counts missing episodes. all: every aired episode. recent: only episodes that aired in the last Days days.
/// upcoming: never missing (for shows you delete after watching).</summary>
public sealed class TrackMode
{
    public string Mode { get; set; } = "all";          // all | recent | upcoming | watchdelete
    public int Days { get; set; } = 7;
    public string? From { get; set; }                   // watchdelete: count episodes from this date when there's no history yet
}

/// <summary>An episode that's inside another show's file (e.g. Collision aired inside that night's Dynamite).</summary>
public sealed class CoverRef
{
    public string Show { get; set; } = "";     // the other show's key
    public int S { get; set; }
    public int E { get; set; }
    public string Label { get; set; } = "";    // "AEW Dynamite S2025E50", kept so it still reads right if that show goes away
}

/// <summary>A title from Coming Soon the user wants on the calendar before it's in Plex.</summary>
public sealed class WatchItem
{
    public string Kind { get; set; } = "movie";     // movie | tv
    public int Id { get; set; }                     // TMDB id
    public string Title { get; set; } = "";
    public int? Year { get; set; }
    public string? Poster { get; set; }             // TMDB poster file
    public string? Date { get; set; }               // the release date shown (yyyy-MM-dd)
    public string? DateKind { get; set; }           // "In theaters", "Digital", "Series premiere", "Season 2 premiere", …
    public string? Theatrical { get; set; }
    public string? Digital { get; set; }
    public string? Network { get; set; }
    public DateTime AddedUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>Coming Soon filters (kept for everyone who signs in, so they're the same on every computer).</summary>
public sealed class UpcomingPrefs
{
    public List<string> Langs { get; set; } = new() { "en" };
    public int Pop { get; set; } = 2;               // 0 = include smaller ones … 4 = only big releases
    public int Months { get; set; } = 3;            // 1–6
    public List<string> Services { get; set; } = new();   // empty = all
    public List<string> Genres { get; set; } = new();     // empty = all
    public bool Unannounced { get; set; } = true;   // show movies whose streaming service isn't known yet
}
