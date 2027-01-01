# Mediarr — build notes

Version 1.6.0 (2026-11-29) — TheTVDB v4 as first episode source, per-show TVDB order, TVDB in Fix match. 1.5.0: per-season monitoring; order-preserving episode alignment (fixes ECW Hardcore TV). 1.4.0: Refresh one show/movie; movie page with Fix match (TMDB) and Check match. 1.3.0: "Keep me signed in" (30 days default, sliding, survives restarts). 1.2.0: Fix match (manual TVMaze/TMDB match per show, search, id entry, 'Check match' flag) and air-date episode matching for shows Plex splits into seasons differently (e.g. ECW on TNN). 1.1.1: installer fix: firewall actions call netsh directly (1.0.0/1.1.0 referenced Mediarr.exe on uninstall → error 2753; `installer/fix/` patches an installed 1.0.0). 1.1.0: sort by date added / size on disk, IMDb + TMDB links, per-show tracking mode. 1.0.0: first release. C# / .NET 10. WPF window hosting WebView2 + an ASP.NET Core (Kestrel) web server, self-contained single-file exe, MSI made with wixl (msitools).

## What it does
Reads the Plex library (read-only), gets each show's episode list from TVMaze (TMDB as fallback) and each movie's TMDB collection, then shows:
Series (poster grid/table, have/missing/upcoming per show), Movies, Collections (trilogies etc. with missing parts), Calendar (month/agenda), Missing (episodes + collection movies), Settings.
Same pages in the desktop window and in any browser on the network.

## Layout
- `src/Mediarr.Core` — everything except the window. Plain net10.0 (+ASP.NET Core), builds and tests on Linux.
  - `Clients.cs` Plex (GET only), TVMaze (paced under 20 calls/10 s), TMDB (v3 key or v4 token).
  - `Library.cs` LibraryStore (`%LOCALAPPDATA%\Mediarr\library.json`), Refresher (only refetches what's due: running shows every N hours, ended shows every 14 days, movies every 60 days, collections weekly or daily if a part is unreleased), Log.
  - `Analysis.cs` episode/movie states: have, missing, today, upcoming, tba, waiting.
  - `Security.cs` PBKDF2 password hash, sessions, login throttle, audit log, self-signed HTTPS cert (CurrentUser\My store, non-exportable key).
  - `Server.cs` Kestrel, middleware (auth, CSRF, headers), API, poster proxy.
  - `wwwroot/` the web UI (index.html, app.js, app.css, icon.svg) — embedded in the dll. Vanilla JS, no inline script/style (strict CSP).
- `src/Mediarr` — WPF app: WebView2 window, tray icon, firewall rule, autostart. Icon in `Assets/`.
- `tests/Mediarr.Tests` — console runner: fake Plex/TVMaze/TMDB from `fixtures/`, full refresh, 53 data + security checks. `serve` argument keeps it running for UI testing.
- `installer/Mediarr.wxs` — WiX v3 schema for wixl. `installer/firewall.sql` adds the netsh firewall actions afterwards with msibuild (wixl can't write Directory-based custom actions; never use FileKey actions that run on uninstall). **UpgradeCode in installer/.upgradecode must never change.**
- `build.sh <version>` — tests, publish win-x64, MSI in `out/`.

## Build (Linux container)
    export PATH=$HOME/.dotnet:$PATH DOTNET_ROOT=$HOME/.dotnet
    ./build.sh 1.0.1

## Security design
- Two listeners. Window: `127.0.0.1:<random>` plain HTTP, only reachable from this PC, signs in with a one-time launch token (2 min, single use), only answers Host 127.0.0.1/localhost (DNS rebinding).
  Network: `[::]:47823` (dual-stack, IPv4 fallback) **HTTPS only**, password required.
- Sessions: 256-bit random tokens, looked up by SHA-256 hash; cookie HttpOnly + SameSite=Strict (+Secure on HTTPS); sessions only valid on the listener they were made on.
  Normal: browser-session cookie, idle 12 h, max 14 days, lost on restart. "Keep me signed in": `RememberDays` (default 30, 1–365) after last use, saved to `%LOCALAPPDATA%\Mediarr\sessions.json` as hashes only (file can't be used to sign in). Password change / Sign out all clears them.
- Password: PBKDF2-SHA256 600k rounds + salt; min 10 chars; 5 failures/address → 15 min lock; 20 failures total → 15 min lock for everyone; recent attempts shown in Settings.
- Changes (POST) need header `X-Mediarr: 1` + same Origin. Body limit 64 KB.
- Settings, password, keys, firewall: window only. Secrets (Plex token, TMDB key) DPAPI-encrypted in `%APPDATA%\Mediarr\settings.json`, never sent to any browser. Posters are proxied (only for items in the library).
- Headers: strict CSP, X-Frame-Options DENY, nosniff, no-referrer, COOP/CORP, no Server header. No HSTS (self-signed cert would make warnings un-skippable).
- Read-only: Mediarr never writes to media folders or to Plex.
- Firewall: installer adds rule "Mediarr" (program-scoped, TCP, Private profile, LocalSubnet). Settings has a button to re-add it (UAC).

## 1.1.0
- Sizes: sum of unique Plex Part ids per show/movie (a double-episode file is counted once). Date added: Plex `addedAt`.
- Links: IMDb id from Plex or TVMaze externals; show TMDB id from Plex or a one-time TMDB /find lookup ("TMDB links" refresh phase, `TmdbTried`). Links are built in the page only for ids matching `tt\d+` / digits, and open in the normal browser from the window.
- Tracking modes (`LibraryData.ShowModes`, kept across refreshes like monitor flags): all | recent (missing only for N days after airing, 1–365) | upcoming (never missing). Older episodes get state `skipped` ("Not tracked"). API: POST /api/shows/{key}/tracking {mode, days}.

## 1.2.0
- `Analysis.MatchEps`: 1) same S/E where air dates agree (±1 day), 2) leftover Plex episodes by air date (same day, then ±1), 3) leftover same-S/E pairs. Plex numbering returned as `plex` where it differs; `byDate` count shown on the show page.
- Manual matches: `LibraryData.ShowMatches` (kept across refreshes). POST /api/shows/{key}/match {source:"TVMaze"|"TMDB", id} or {clear:true}; refetches that show at once (`Refresher.FetchOneAsync`), or after a running refresh.
- GET /api/search/shows?q= (TVMaze + TMDB). TVMaze result posters proxied via /img/tvmaze/uploads/images/... (pattern-checked).
- ShowRec.SourceTitle/SourceYear saved; `Analysis.Suspect` flags a likely wrong match (name or year differs) → "Check match" filter/tag.

## 1.4.0
- `Refresher.RefreshShowAsync(key)`: Plex /library/metadata/{key}?includeGuids=1 + /allLeaves, then the episode list. `RefreshMovieAsync(key, rereadPlex)`: Plex item, TMDB movie info, its collection. Both refuse (409) while a full refresh runs.
- Movies: `LibraryData.MovieMatches` (Plex key → TMDB id), `MovieRec.SourceTitle/SourceYear/SourcePoster/MetaMatchKey`. TMDB `MovieInfoAsync` replaces MovieCollectionAsync. First refresh after upgrade re-reads every movie once (to save TMDB titles).
- API: GET /api/movies/{key}, GET /api/search/movies?q=, POST /api/movies/{key}/match {id}|{clear}, POST /api/movies/{key}/refresh, POST /api/shows/{key}/refresh.

## 1.5.0
- `Analysis.MatchEps`: 1) same S/E with dates within a day; 2) leftovers aligned in order (edit-distance DP, `Align`): pair cost 0 for ≤1 day, the gap up to 10 days, 6 for an undated Plex episode in a year-named season (Season 1996); skip cost 12 (cap 6M cells); 3) leftover same-number pairs. Fixes sources whose dates are a few days off and data with irregular dates (TVMaze's 1998 ECW Hardcore TV).
- Seasons: `LibraryData.UnmonitoredSeasons` (show → seasons). Episodes there count as "skipped" unless in Plex. POST /api/shows/{key}/seasons {seasons:[..], monitored} or {onlyWithFiles:true}.

## 1.6.0
- `TvdbClient` (Clients.cs): POST /v4/login {apikey, pin?} → bearer token cached 25 days (re-login on 401); /series/{id}/extended?short=true; /series/{id}/episodes/{official|dvd|absolute|alternate|regional}?page=N; /search?type=series; /search/remoteid/{imdb|tmdb}.
- Settings: TvdbKeyProtected / TvdbPinProtected (DPAPI). EpisodeSource: Auto = TVDB (if key) → TVMaze → TMDB; TVMaze = TVMaze → TMDB; TMDB. Changing the key refetches every show once.
- Order per show: `LibraryData.ShowOrders` (user choice) else Plex's `showOrdering` (dvd/absolute) else aired. Part of the match key, so changing it refetches. POST /api/shows/{key}/order {order|null}.
- Fix match: TVDB results first; manual match source "TVDB". TVDB artwork proxied at /img/tvdb/banners/... (pattern-checked).

## Files on the PC
- `%APPDATA%\Mediarr\settings.json` — settings (first run imports Plex URL/token + TMDB key from NFOForge23x if present).
- `%LOCALAPPDATA%\Mediarr\` — library.json, posters\, WebView2\, mediarr.log, crash.log.
- Certificate: Current User › Personal › "Mediarr HTTPS".

## 1.7.0
- Fix match search is stricter (`TitleMatch.cs`). A result is listed only if one of the main words of the
  search (small words like the/a/of/and/on dropped) is a whole word in its title. Case, accents, apostrophes
  and punctuation are ignored. Searches that are just an id skip the filter.
- Titles are matched and shown in English: TVDB `translations.eng`, TMDB searched with `language=en-US`.
  Other-language names are ignored. Shows with no English title are still listed under their original
  title with a "No English title" tag, and the word rule applies to that title.
- When nothing passes, the panel offers "Show N looser matches" (the `looser` list from the API).
- Applies to show and movie Fix match.

## 1.8.0
- Show pages: Resolution and Size columns after the date (Plex Media `videoResolution` and Part `size`, read in
  the same episode request). Two files on one episode: best resolution, combined size, "2 files". One file
  covering two episodes (same Plex part id): both rows say "E05–E06 · 1 file". Season header shows the season
  total (each file once) and the resolutions present. Both columns and the resolution list hide on phones;
  the phone episode table was also tightened so titles no longer overlap the date.
- Collections: Ignore / Un-ignore per movie (`IgnoredMovies`: collection id → TMDB ids, kept across refreshes).
  Ignored movies have state "ignored": not counted on Missing, the totals or the calendar (shown only with
  "include unmonitored"). `POST /api/collections/{id}/ignore {tmdbId, ignored}`.
- Resolution/size appear after the next refresh (older saved data has none).

## 1.9.0
- Per-show "Match episodes by" (show page, under Episode order): Automatic (default), Episode numbers only, Air dates.
  Stored in `ShowMatchBy` (show key → "numbers" | "dates"; absent = automatic), mirrored onto `ShowRec.MatchBy`.
  `POST /api/shows/{key}/matchby {by}`.
- Automatic: seasons whose numbering lines up (every Plex episode number in the season exists in the source season)
  match by number, like Plex. Date alignment only for seasons that don't line up (e.g. Plex year-named seasons).
  Fixes The Good Place S03 in DVD order (Plex dates a week off → S03E12 "missing", Plex S03E03 "extra").
- Plex episode list: repeats dropped; any show returning fewer episodes than Plex's leafCount is re-read via
  allLeaves (guards against items shifting between 2,000-item batches).

## 1.10.0
- Installer moved to WiX v5 (same setup as My ThumbFixer / My File Renamer), built on Windows:
  `build.sh 1.10.0` (Linux: tests + Mediarr.exe, writes version.txt) → copy Mediarr.exe to the project folder →
  double-click `source\build-installer.cmd` (build files in C:\Temp\MediarrBuild; the .msi lands in the project folder).
  - `installer/wix/Package.wxs`: WixUI_InstallDir (Welcome → folder → Ready → Finish with "Run Mediarr" + Close, no licence),
    blue artwork in `installer/wix/art` (banner 493×58, dialog 493×312), Strings.wxl ("Close" wording).
  - Run Mediarr uses WixShellExec from the UI (runs as the user, not admin — DPAPI-protected settings).
  - CloseMediarr: taskkill /F /IM Mediarr.exe (WixQuietExec64, immediate, before InstallValidate) so the tray app
    doesn't cause a files-in-use prompt.
  - Firewall rule "Mediarr" via WixQuietExec64 (deferred, no impersonation): FwDelete + FwAdd after InstallFiles
    (NOT REMOVE); FwDeleteOnRemove before RemoveFiles (REMOVE~="ALL" AND NOT UPGRADINGPRODUCTCODE).
  - UpgradeCode unchanged (installer/.upgradecode) so it replaces the wixl-built 1.x versions.
  - The old wixl files (installer/Mediarr.wxs, installer/firewall.sql) are retired.
- Unmonitored shows/collections: full-color posters with a "Not monitored" pill (eye-off icon) top-left; no missing
  badge on them. Collection movies are no longer greyed (their corner badges say what they are).
- Missing page: Sonarr Wanted-style table. Episodes / Movies tabs; one row per item; sortable columns (default newest
  air/release date first); pager with first/prev/numbers/next/last; 20/40/80 per page (default 20, remembered in
  the browser as mediarr.missingSize). Phones hide Episode title / Collection columns.

## 1.11.0
- Sidebar: "Missing TV" and "Missing Movies" (routes #/missing/tv, #/missing/movies; #/missing = TV), each with its own
  count (stats.missingEpisodes / stats.missingMovies). The Episodes/Movies tabs on the page are gone.
- Lists remember where you were: route() saves the scroll position per list (Series, Movies, Collections, Missing) and
  restores it when you come back (Back button, "‹ Series" link or the sidebar). The position from just before a click is
  used (pointerdown), because clicking a half-visible card scrolls it into view first. The item you just opened flashes.
- Show folders: ShowRec.Folders from Plex's Location entries. Settings › Path mapping (MediarrSettings.PathMaps,
  Plex prefix → this PC; longest match wins, case-insensitive, / or \). Show page: "Folder" + Copy, and "Open folder"
  in Mediarr's own window only (POST /api/shows/{key}/open-folder, local-only, index into the show's folders,
  IHostBridge.OpenFolder → explorer.exe).
- Movie file info: MovieRec.Res / Codec / Files from the movie list; Hdr ("DV · HDR10", "HDR10", "HDR10+", "HLG", "DV")
  from /library/metadata/{key} video stream (DOVIPresent, colorTrc, display titles). Asked only for files that could be
  HDR (4K, 10-bit, AV1/VP9) and only when the files change (HdrSig = part ids + sizes); done after the movie list is
  published. Shown on the Movies grid (year · size + tags), collection pages (owned movies) and the movie page (File line).

## 1.12.0
- Movie links: collection-page movies you have link (poster and title) to #/movie/{key} (Collections() part.movieKey);
  calendar entries for movies you have link to the movie page; missing movies still link to their collection.
- Libraries: MediarrSettings.ExcludedLibraries (Plex library ids). GET /api/libraries (local only) lists movie and TV
  libraries with included flags; Settings › Libraries checkboxes save excludedLibraries, and a change starts a refresh.
  The refresh skips excluded sections, so their shows/movies drop out of every list, count and the calendar.
- Infinite scroll (lazyList): Series grid/table and Movies grid render 120 at a time, more as you scroll (IntersectionObserver
  on a sentinel, root = #content). route() calls lazyNow.toY(saved scroll) / toHref(last item) before restoring a position.
- A–Z bar (letterBar) on Series and Movies when sorted by title: letters from sortTitle (accents stripped, # for
  digits/symbols), empty letters dimmed, click loads up to that letter and scrolls to it; the bar lights the last letter
  in the top row while scrolling.

## 1.13.0
- Plex file names on show pages: HaveEp.Paths (Plex Part "file"); each episode row shows its file name(s) (amber when more
  than one), full path (after path mapping) on hover. ShowRec.PlexLoose = files on Plex episodes with no season/episode
  number, listed in "Files not attached to an episode".
- "Covered by another episode": LibraryData.CoveredEps (show key → "S:E" → CoverRef{Show,S,E,Label}), mirrored onto
  ShowRec.Covered; MatchEps adds covered episodes to the had set. POST /api/shows/{key}/covered {s,e,show,coverS,coverE}
  or {s,e,remove:true}. Show page: "Covered by another episode…" on missing rows (show + episode picker, same-day episodes
  first, guesses the show sharing the first word, e.g. AEW); covered rows say "In <show> SxxEyy" with Undo.
- IMDb numbering (ImdbData.cs): manual match Source "IMDb", Id tt…; Fix match has "Use IMDb numbering" (the show's IMDb id)
  and an IMDb id option. Downloads title.episode.tsv.gz + title.basics.tsv.gz from datasets.imdbws.com into
  <data>\imdb when older than 7 days, reads them once for all IMDb-matched shows, caches imdb-episodes.json.
  Dates borrowed from TVDB (official order) / TVMaze / TMDB by normalized title, then same S/E; year-only episodes from past
  years get <year>-12-31 with SrcEp.AirApprox (counted, kept off the calendar); unnumbered IMDb episodes → ShowRec.Unnumbered,
  listed but not counted. IMDb data is for personal, non-commercial use.

## 1.14.0
- Detail-page summary: ShowRec/MovieRec.Summary (Plex "summary"), SourceSummary (TVMaze summary without HTML / TMDB overview,
  saved on the next episode-list or movie fetch) used when Plex has none. Shown under the year line, 3 lines + More.
- Your Plex rating: ShowRec/MovieRec.Rating (Plex userRating 0–10). Row of 5 stars (halves) under the title.
  POST /api/shows|movies/{key}/rating {rating: 1–10 | null} → PlexClient.RateAsync = PUT /:/rate?key=…&identifier=com.plexapp.plugins.library&rating=N
  (-1 clears). Local window only (network users see the stars read-only). The only write Mediarr makes to Plex.
- Coming Soon (Upcoming.cs, UpcomingService): TMDB only. Per language (17 offered, LibraryData.UpcomingPrefs.Langs, English
  default), cached in <data>\upcoming.json, refetched when 20h old (checked when the page is opened) or on "Update".
  Movies: discover by primary_release_date + US digital/disc releases; detail with release_dates + watch/providers (US
  theatrical / digital / disc dates, flatrate services). TV: discover by first_air_date (series premieres) + air_date,
  kept only when next_episode_to_air is E01 of a later season (returning seasons). 186-day window; the page filters to 1–6
  months. Services/networks normalized by UpcomingService.Service. Popularity slider = top 100/75/50/25/10 % of the fetched
  titles. Titles in the library (TMDB id) are left out.
- LibraryData.Watching (WatchItem) via POST /api/upcoming/watch; on the calendar (theaters + digital dates for movies), and on
  Missing TV / Missing Movies once available (TV: air date; movies: digital date, else theaters + wait setting); dropped
  automatically once the TMDB id is in Plex. Dates refreshed after each Coming Soon fetch.
  LibraryData.UpcomingHidden via POST /api/upcoming/hide. Prefs via POST /api/upcoming/prefs.

## 2.0.0 — Mediarr is now Blockbustarr
- Exe Blockbustarr.exe (AssemblyName), icon Assets\Blockbustarr.ico (from design\blockbustarr-icon.svg), web icon.svg, page
  title and sidebar/sign-in wordmark "Blockbust" + gold "arr" (#FFC629). Installer art regenerated (art\dialog.bmp, banner.bmp).
- Code namespaces, project names and the project folder stay "Mediarr" (internal only). So do the X-Mediarr request header,
  the mediarr_session cookie (signed-in devices stay signed in) and mediarr.* browser storage keys.
- Data folders are now %APPDATA%\Blockbustarr and %LOCALAPPDATA%\Blockbustarr. On first start, App.MigrateFromMediarr moves
  the old Mediarr folders across (copy if the move fails) and swaps the Run key "Mediarr" for "Blockbustarr". Saved keys
  (DPAPI, per Windows account) and the HTTPS certificate (Windows store, by thumbprint) carry over unchanged.
- Installer: same UpgradeCode, so it upgrades Mediarr in place. Product/folder/shortcuts/firewall rule renamed;
  CloseOldApp kills Blockbustarr.exe and Mediarr.exe; FwDeleteOld removes the old "Mediarr" rule (the old product's own
  removal skips it during an upgrade). Output Blockbustarr-<ver>-x64.msi; build-installer.cmd uses Blockbustarr.exe.

## 2.1.0
- Shows that leave Plex (Refresher.KeepGoneShows, after reading Plex): a monitored show from a still-included TV library that
  had an episode list is kept with ShowRec.NotInPlex (no files, no Plex poster) and keeps getting episode-list refreshes.
  The first time, a show still on "All episodes" is switched to Watch and delete. When Plex adds it back under a new
  ratingKey, it's matched by tvdb/tmdb/imdb id and LibraryStore.Rekey moves every per-show choice (monitored, tracking,
  manual match, seasons, match-by, order, covered episodes and references to it). POST /api/shows/{key}/remove (not-in-Plex
  shows only). Single-show refresh skips Plex for these.
- Watch and delete = TrackMode "watchdelete" (+ From date). ShowRec.HwAir = air date of the newest episode ever had in
  Plex, bumped on every Publish/UpdateShow, never lowered. Cutoff = day after HwAir (or From, whichever is later; today if
  neither). Episodes before it show as "watched"; later aired ones not in Plex are missing.
- Add a show: POST /api/shows/add {source TVDB|TVMaze|TMDB|IMDb, id, title, year, poster (/img/... only), watchDelete, from}
  → ShowRec key "added-<source>-<id>", AddedByHand + NotInPlex, manual match set, episode list fetched. Refused (409) if
  the show is already there. Kept across refreshes (also if added during one).
- "Series" → "TV Shows". Logo links to #/about (banner.svg + Archivo Black TTF served locally, eyepatch placed from the
  first letter's baseline). /api/status includes the Plex server name.
- [hidden] now always hides (the tracking "for N days" row used to show on every mode).

## 2.1.1
- Watch and delete: the "count episodes from" date stays visible until Blockbustarr has seen an episode in Plex (summary.wdHistory = HwAir known). It used to hide whenever a watched-through date existed, which for hand-added shows came from the chosen date itself.

## 2.2.0
- Pages for movies you don't have: #/tmdbmovie/{tmdbId}. GET /api/tmdbmovie/{id} → {owned: key} if it's in the library
  (page redirects to #/movie/key), else TMDB details (cached 24h in the server: title, original, year, runtime, genres,
  overview, poster, imdb, US theater/digital/disc dates via UpcomingService.ReleaseDates) plus its collections and state
  (missing / upcoming / waiting / tba / ignored) and watch-list flag. Buttons: Refresh movie, Watch for this, Ignore.
- POST /api/tmdbmovie/{id}/refresh: fresh TMDB details, re-fetch the collections it's in, then Refresher.FindMovieInPlexAsync
  reads the included movie libraries' lists for tmdb://id (or a manual match), adds the movie and refreshes it (TMDB, HDR).
  Returns busy while a full refresh runs.
- Missing Movies: title opens the local page, small TMDB link beside it. Collection pages: every part opens a page.
- /api/upcoming/watch also accepts movies from these pages (not only Coming Soon).
- Owned movies already had "Refresh movie" (re-reads Plex + TMDB) on their page.

## 2.2.1
- About page credits for the data sources' terms: official TMDB logo (wwwroot/tmdb-logo.svg, TMDB "blue_short", unmodified)
  with "This product uses the TMDB API but is not endorsed or certified by TMDB."; linked "Metadata provided by TheTVDB";
  TVmaze + CC BY-SA 4.0 link; "Information courtesy of IMDb (https://www.imdb.com). Used with permission."; Archivo Black
  license shipped as wwwroot/OFL.txt (served at /fonts/OFL.txt) and linked. Published to github.com/stark23x/Blockbustarr (MIT).

## 2.3.0
- "This match is right": POST /api/shows|movies/{key}/confirm {on}. LibraryData.ConfirmedMatches ("show:key"/"movie:key" →
  match signature: source:id for shows, tmdb:id for movies). Analysis.Suspect() is false while the signature still matches,
  so a later match change can warn again. Match line shows "you confirmed this match · Undo". Rekey/remove carry it.
- Backups (Settings › Backups, local window only): BackupService, 1-minute timer. Daily/weekly + day, time, folder (WinForms
  folder picker via IHostBridge.PickFolderAsync), keep N (default 14). Zip = library.json + settings.json + backup-info.json,
  named Blockbustarr-backup-yyyy-MM-dd-HHmm.zip. Missed slot runs at next start. Restore (two-click) replaces choices and
  settings; DPAPI secrets that can't be decrypted (another PC/account) keep the current ones; this PC's backup settings,
  certificate and window size are kept. Endpoints /api/backup, /settings, /browse, /now, /restore (local only).
- Advanced search (#/files, "Advanced" link by the search box): one row per file (FileRec per Plex part: path, size, res,
  codec; HaveEp.Fl / MovieRec.Fl, filled by the next refresh). Filters: kind, libraries, file type, size range + Tiny/Huge,
  unusual for its show (<0.4× or >2.5× the show's median, 4+ files), resolution, codec, HDR, multiple files, recently added.
  Sortable, paged 20/50/100. Copy paths (path-mapped), Export CSV (formula-guarded), Open folder (local window, library paths
  only, Explorer /select). GET /api/files?…&format=json|paths|csv.
- A kept show's own "Refresh show" now looks in Plex too (by TVDB/TMDB/IMDb id in the included TV libraries). If Plex has it
  (maybe under a new key) its settings move across, its files are read and the page jumps to the new key. Before, only a
  full refresh noticed (reported with AEW Collision S04E57).
- Backups panel uses the same label/field grid as the other settings.

## 2.3.1
- Refresh movie now also takes the description (Summary) and your star rating from Plex (RefreshMovieAsync missed them).
- A movie with your own Fix match (MovieMatches) shows TMDB's description and poster for that match, not Plex's
  (Analysis.MoviePoster; overview = SourceSummary when manual). "Use Plex's match" goes back to Plex's.
- Plex poster addresses carry a version: /img/plex/{key}?v=<sha256(thumb)[..10]> (Analysis.PlexImg), so a changed
  Plex poster isn't hidden by the 24-hour image cache. Shows, movies, collections, missing lists.
- "Forget this movie" (movie page, two clicks): POST /api/movies/{key}/forget removes only Blockbustarr's record, its Fix
  match, its "match is right" and its cached poster files (p{key}_*.jpg in the app's posters folder). Never files or Plex.
  Refused (409) while a refresh runs. The next full refresh adds it back from Plex. Reported with Unwelcome (2023).

## 2.3.2
- Missing Movies: watch-list movies now open the local page (#/tmdbmovie/{w.id}) with a TMDB link; the "Coming Soon
  watch list" cell links to #/soon/watching. Missing-movie pages show a "Watch list" button when it's on the watch list.
- "No listing exists" (movies with no TMDB id, shows with no episode list): POST /api/movies|shows/{key}/nolisting {on}.
  LibraryData.NoListing ("movie:key"/"show:key" → MovieMatchKey/MatchKey at marking). Refresh skips lookups (episode
  lists, TMDB links, movie collections) while the ids/match key is unchanged, even on "everything". API sends
  error=null + noListing=true; pages show "You marked this as having no listing · Undo"; "No listing" filter chips.
  Cleared by Undo, Forget this movie, removing/rekeying a show, and automatically once a match exists (movie TmdbId /
  show episodes) in Publish/UpdateMovie/UpdateShow.

## 2.3.3
- Title check (Analysis.Norm): accents folded (FormD), number words zero..twenty, ordinals first..tenth and 1st/2nd..,
  Roman numerals II..XX as whole words → digits ("I" stays a word). Fixes "Four" vs "4", "Amélie" vs "Amelie".
- Movies whose TMDB id came from Plex (MovieRec.ManualMatch false) only warn on the year (more than 1 off); a worded
  differently / renamed release (Apocalypse Cult = Apocalyptic) no longer warns. Manual matches were already exempt.
- Movie years from TMDB: UpcomingService.FirstYear = earliest premiere/limited/theatrical date in any country
  (release_dates types 1-3), else release_date. Used for MovieInfo (SourceYear) and #/tmdbmovie pages. Owned movies
  already show Plex's year. The Evil Dead: 1981.
- Calendar opens at today: Month scrolls today's week to the top row, Agenda scrolls to today (or the next day with
  anything). On arriving at the page, Today and switching view; not on the month arrows. A spacer is added when the
  page is too short to scroll that far. route() keeps prevKey for this.
- Tests: Dune: Part Three fixture date is now 30 days ahead of the run date (was 2026-12-16 and went "today").

## 2.3.4
- Show page: size on disk on each Folder line and a "Size on disk" stat box (summary size = ShowRec.SizeBytes).
  Analysis.FolderSizes: one folder = show total; several = sum of each file once (FileRec list, or the single path of
  older records) under that folder's path (with a separator, so "Show" doesn't count "Show 2"); null when unknown.

## 2.3.5
- Posters: PlexClient.PosterAsync tries /photo/:/transcode for 20 s, then Plex's stored artwork (the thumb path itself,
  original size). CachedImage: Cache-Control only on success (max-age 1 day); a failure returns the last saved copy for
  that item (p{key}_*.jpg, newest, even after its art changed, "no-cache") or 404 with "no-store". Overall wait 60 s.
  Content type sniffed (jpeg/png/webp).
- Window: poster addresses carry &r=<round> (localStorage mediarr.posterRound, starts at 235 so 404s remembered by
  older versions are skipped). Settings › Posters › Reload posters bumps it.
- Tests: fake Plex serves stored artwork and can make the resizer down/slow (poster235 switches).

## 2.4.0
- Specials (season 0): read from Plex (parentIndex >= 0), TMDB (season 0) and TVDB (seasonNumber 0). TVMaze has no
  numbered specials (they sit inside regular seasons), so nothing changes there. Analysis.MatchEps now runs the same
  matcher twice (MatchCore): regular seasons against regular seasons, specials against specials, so a special can't
  take a regular episode that aired the same week; a special Plex numbers differently matches by air date.
- Specials are unmonitored by default: Analysis.Off adds season 0 unless LibraryData.SpecialsOn has the show. The
  seasons endpoint with [0] flips SpecialsOn; "Only seasons I have" leaves specials alone. While off, specials don't
  count in have/aired/missing (57/57 stays 57/57) and aren't on the calendar. seasonsOff ignores season 0;
  specialsOn is in the show summary. Show page: "Specials" last, own switch, not in the season counts/Monitor all.
  Owned special files are in Advanced search and folder sizes (the show total already counted them).
- Movie page: a Path line per file (MovieRec.Fl): mapped path (Plex's on hover), size, Copy, Open folder (local only,
  via /api/files/open with Plex's path). Movie JSON: fileList [{plex, path, size}].
- Tests: the poster test without fixture images now expects Plex's stored artwork (2.3.5 fallback), not 404.

## 2.5.0
- TVDB: for shows whose originalLanguage isn't eng, ShowAsync also reads the /eng episode list and uses its titles
  (skipping missing ones and ones that are mostly CJK script, which TVDB returns when there's no translation).
  ShowRec.MetaVer = 2 when read this way; Due() re-reads TVDB shows with MetaVer < 2 once.
- /api/missing.csv?kind=tv|movies: UTF-8 BOM, CRLF, FileSearch.Csv (formula guard, now public). TV: Show, Year,
  Season, Episode, Code, Title, Air date (+ watch-list shows). Movies: Title, Release, Collection, TMDB id.
  Export CSV button in the Missing pager.
- /api/tmdbshow/{id} (+ /refresh): TMDB /tv/{id}?append_to_response=external_ids, cached 24 h; owned → {owned:key}.
  Page pageTmdbShow: status pill, next/latest episode, seasons table (specials last), IMDb/TMDB, Watch for this,
  Track this show (/api/shows/add source TMDB; 409 with key opens the existing show). api() errors carry .data.
- Tests: fake TVDB has a translated-episodes route and a "Japanese" switch; fake TMDB TV 910002 has seasons/ids.
