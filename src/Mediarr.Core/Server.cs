using System.Collections.Concurrent;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Mediarr.Core;

/// <summary>What the Windows app provides to the server (firewall, autostart, opening a browser).</summary>
public interface IHostBridge
{
    string FirewallStatus();            // allowed | missing | unknown
    Task<bool> AllowFirewallAsync();
    void SetStartWithWindows(bool on);
    void OpenInBrowser(string url);
    bool OpenFolder(string path);       // open a folder in File Explorer
    bool ShowFile(string path);         // 2.3.0: open File Explorer with the file selected
    Task<string?> PickFolderAsync(string? start);   // 2.3.0: folder picker (Blockbustarr window only); null = cancelled
}

public sealed class NullBridge : IHostBridge
{
    public string FirewallStatus() => "unknown";
    public Task<bool> AllowFirewallAsync() => Task.FromResult(false);
    public void SetStartWithWindows(bool on) { }
    public void OpenInBrowser(string url) { }
    public string? LastOpened;          // tests read this
    public bool OpenFolder(string path) { LastOpened = path; return true; }
    public bool ShowFile(string path) { LastOpened = path; return true; }
    public string? PickResult;          // tests set this
    public Task<string?> PickFolderAsync(string? start) => Task.FromResult(PickResult);
}

/// <summary>
/// Two listeners:
///  • 127.0.0.1 on a random port, plain HTTP, used only by the Mediarr window. It signs in with a one-time launch token.
///  • 0.0.0.0:Port (default 47823), HTTPS only, for other computers. Needs the password.
/// Settings, password, firewall and keys can only be changed from the Mediarr window.
/// </summary>
public sealed class MediarrServer : IAsyncDisposable
{
    string MapPath(string p) => PathMap.Apply(_settings.Current.PathMaps, p);
    public const string Version = "2.5.0";
    const string CookieName = "mediarr_session";

    readonly SettingsStore _settings; readonly LibraryStore _store; readonly Refresher _refresher; readonly CertManager _certs;
    readonly Log _log; readonly IHostBridge _bridge; readonly HttpClient _http; readonly string _posterDir;
    readonly SessionStore _sessions; readonly LoginThrottle _throttle = new(); readonly AuditLog _audit;
    readonly ConcurrentDictionary<string, (DateTime Expires, string Path)> _launch = new();
    readonly SemaphoreSlim _imgGate = new(6, 6);
    readonly string? _tmdbImageBase;
    public string? _tvmazeImageBase, _tvmazeApiBase, _tmdbApiBase, _tvdbApiBase, _tvdbImageBase;   // tests point these at fakes
    WebApplication? _app; Timer? _timer; Timer? _backupTimer; int _loopPort;
    public BackupService Backups { get; }

    public string LocalBaseUrl => $"http://127.0.0.1:{_loopPort}";
    public bool LanRunning { get; private set; }
    public string? LanError { get; private set; }

    public MediarrServer(SettingsStore settings, LibraryStore store, Refresher refresher, CertManager certs, Log log,
                         IHostBridge bridge, HttpClient http, string dataFolder, string? tmdbImageBase = null)
    {
        _settings = settings; _store = store; _refresher = refresher; _certs = certs; _log = log; _bridge = bridge; _http = http;
        _posterDir = Path.Combine(dataFolder, "posters"); Directory.CreateDirectory(_posterDir);
        _audit = new AuditLog(log); _tmdbImageBase = tmdbImageBase;
        _sessions = new SessionStore(dataFolder) { RememberDays = () => _settings.Current.RememberDays };
        Backups = new BackupService(settings, store, log);
    }

    /// <summary>One-time URL that signs the Mediarr window in. Valid for 2 minutes, single use.</summary>
    public string NewLaunchUrl(string path = "/")
    {
        foreach (var k in _launch.Where(x => x.Value.Expires < DateTime.UtcNow).Select(x => x.Key).ToList()) _launch.TryRemove(k, out _);
        var t = SessionStore.Base64Url(RandomNumberGenerator.GetBytes(32));
        _launch[t] = (DateTime.UtcNow.AddMinutes(2), path.StartsWith('/') ? path : "/");
        return $"{LocalBaseUrl}/auth/local?t={t}";
    }

    public List<string> LanUrls()
    {
        var p = _settings.Current.Port;
        return new[] { $"https://{CertManager.HostName}:{p}" }.Concat(CertManager.LanAddresses().Select(a => $"https://{a}:{p}")).ToList();
    }

    public async Task StartAsync()
    {
        var lan = _settings.Current.LanEnabled;
        Exception? err = null;
        foreach (var (wantLan, v6) in lan ? new[] { (true, true), (true, false), (false, false) } : new[] { (false, false) })
        {
            try { await StartCoreAsync(wantLan, v6); err = null; break; }
            catch (Exception e)
            {
                err = e;
                if (_app != null) { try { await _app.DisposeAsync(); } catch { } _app = null; }
                _log.Write($"Listener start failed (network={wantLan}, ipv6={v6}): {e.GetBaseException().Message}");
                if (wantLan && !v6) LanError = $"Couldn't start the network server on port {_settings.Current.Port}: {e.GetBaseException().Message}";
            }
        }
        if (err != null) throw err;
        _timer ??= new Timer(_ => AutoRefresh(), null, TimeSpan.FromSeconds(8), TimeSpan.FromMinutes(10));
        _backupTimer ??= new Timer(_ => { _ = Task.Run(async () => { try { await Backups.CheckAsync(DateTime.Now); } catch { } }); }, null, TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(1));
    }

    public async Task RestartAsync()
    {
        if (_app != null) { await _app.StopAsync(); await _app.DisposeAsync(); _app = null; }
        LanError = null;
        await StartAsync();
    }

    void AutoRefresh()
    {
        var s = _settings.Current; var d = _store.Data;
        if (_refresher.Status.Running || string.IsNullOrEmpty(s.PlexTokenProtected)) return;
        if (d.LastRefreshUtc == null || DateTime.UtcNow - d.LastRefreshUtc > TimeSpan.FromHours(Math.Max(1, s.RefreshHours)))
        {
            if (d.LastRefreshError != null && _refresher.Status.FinishedUtc > DateTime.UtcNow.AddMinutes(-30)) return;
            _refresher.Start(false);
        }
    }

    async Task StartCoreAsync(bool lan, bool ipv6)
    {
        var b = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory, EnvironmentName = "Production" });
        b.Logging.ClearProviders();
        var cfg = _settings.Current;
        System.Security.Cryptography.X509Certificates.X509Certificate2? cert = null;
        if (lan)
        {
            try { cert = _certs.GetOrCreate(); }
            catch (Exception e) { LanError = "Couldn't create the HTTPS certificate: " + e.Message; _log.Write(LanError); lan = false; }
        }
        b.WebHost.ConfigureKestrel(k =>
        {
            k.AddServerHeader = false;
            k.Limits.MaxRequestBodySize = 64 * 1024;
            k.Limits.MaxRequestHeadersTotalSize = 32 * 1024;
            k.Listen(IPAddress.Loopback, _loopPort);
            if (lan && cert != null) k.Listen(ipv6 ? IPAddress.IPv6Any : IPAddress.Any, cfg.Port, l => l.UseHttps(cert));   // IPv6Any is dual-stack (IPv4 + IPv6)
        });
        var app = b.Build();
        Configure(app);
        await app.StartAsync();
        _app = app;
        if (_loopPort == 0)
        {
            var u = app.Urls.First(x => x.Contains("127.0.0.1"));
            _loopPort = new Uri(u).Port;
        }
        LanRunning = lan && cert != null;
        _log.Write($"Server started. Window: {LocalBaseUrl}" + (LanRunning ? $"  Network: https://*:{cfg.Port}" : "  (network access off)"));
    }

    // ---------------------------------------------------------------- pipeline

    bool ViaLoop(HttpContext c) => c.Connection.LocalPort == _loopPort && c.Connection.RemoteIpAddress is IPAddress ip && IPAddress.IsLoopback(ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip);
    static string Ip(HttpContext c) => c.Connection.RemoteIpAddress is IPAddress a ? (a.IsIPv4MappedToIPv6 ? a.MapToIPv4() : a).ToString() : "?";
    static Session? Sess(HttpContext c) => c.Items["s"] as Session;

    static readonly HashSet<string> PublicGet = new(StringComparer.Ordinal)
    { "/", "/index.html", "/app.js", "/app.css", "/icon.svg", "/api/session", "/auth/local", "/cert/mediarr.cer" };

    void Configure(WebApplication app)
    {
        app.Use(async (c, next) =>
        {
            var h = c.Response.Headers;
            h["Content-Security-Policy"] = "default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self' data:; connect-src 'self'; " +
                                           "font-src 'self'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'";
            h["X-Content-Type-Options"] = "nosniff";
            h["X-Frame-Options"] = "DENY";
            h["Referrer-Policy"] = "no-referrer";
            h["Cross-Origin-Opener-Policy"] = "same-origin";
            h["Cross-Origin-Resource-Policy"] = "same-origin";
            h["Permissions-Policy"] = "camera=(), microphone=(), geolocation=(), payment=(), usb=()";
            var path = c.Request.Path.Value ?? "/";
            if (path.StartsWith("/api/")) h["Cache-Control"] = "no-store";

            var loop = ViaLoop(c);
            if (c.Connection.LocalPort == _loopPort && !loop) { c.Response.StatusCode = 403; return; }
            // The window's listener only answers to 127.0.0.1/localhost (blocks DNS-rebinding tricks).
            if (loop && c.Request.Host.Host is not ("127.0.0.1" or "localhost")) { c.Response.StatusCode = 400; return; }

            // Sessions are tied to the listener they were made on.
            var s = _sessions.Get(c.Request.Cookies[CookieName]);
            if (s != null && s.IsLocal != loop) s = null;
            c.Items["s"] = s;

            if (c.Request.ContentLength > 64 * 1024) { c.Response.StatusCode = 413; return; }
            var method = c.Request.Method;
            bool safe = HttpMethods.IsGet(method) || HttpMethods.IsHead(method);
            if (!safe)
            {
                // Only our own page can send changes: custom header (needs CORS, which we never allow) + same-origin check.
                if (c.Request.Headers["X-Mediarr"] != "1") { c.Response.StatusCode = 403; return; }
                var origin = c.Request.Headers.Origin.ToString();
                if (origin.Length > 0 && !string.Equals(origin, $"{c.Request.Scheme}://{c.Request.Host}", StringComparison.OrdinalIgnoreCase))
                { c.Response.StatusCode = 403; return; }
            }

            bool isPublic = (safe && PublicGet.Contains(path)) || (path == "/api/login" && HttpMethods.IsPost(method));
            if (!isPublic && s == null)
            {
                if (path.StartsWith("/api/") || path.StartsWith("/img/")) { c.Response.StatusCode = 401; return; }
                c.Response.Redirect("/"); return;
            }
            await next();
        });

        // ---------- static files (embedded)
        foreach (var (route, file, type) in new[] {
            ("/", "index.html", "text/html; charset=utf-8"), ("/index.html", "index.html", "text/html; charset=utf-8"),
            ("/app.js", "app.js", "text/javascript; charset=utf-8"), ("/app.css", "app.css", "text/css; charset=utf-8"),
            ("/icon.svg", "icon.svg", "image/svg+xml"), ("/banner.svg", "banner.svg", "image/svg+xml"), ("/fonts/archivo-black.ttf", "archivo-black.ttf", "font/ttf"), ("/tmdb-logo.svg", "tmdb-logo.svg", "image/svg+xml"), ("/fonts/OFL.txt", "OFL.txt", "text/plain; charset=utf-8") })
        {
            var bytes = Resource(file);
            app.MapGet(route, (HttpContext c) => { c.Response.Headers.CacheControl = "no-cache"; return Results.Bytes(bytes, type); });
        }

        // ---------- sign-in
        app.MapGet("/auth/local", (HttpContext c, string? t) =>
        {
            if (!ViaLoop(c) || t == null || !_launch.TryRemove(t, out var l) || l.Expires < DateTime.UtcNow)
                return Results.Text("This link has expired. Open Blockbustarr from its window or tray icon.", "text/plain", statusCode: 403);
            var s = _sessions.Create(true, "this PC", "Blockbustarr window");
            SetCookie(c, s, secure: false);
            return Results.Redirect(l.Path);
        });

        app.MapGet("/api/session", (HttpContext c) =>
        {
            var s = Sess(c); var cfg = _settings.Current;
            return Results.Json(new
            {
                authenticated = s != null, local = s?.IsLocal ?? false, passwordSet = cfg.PasswordHash != null, rememberDays = cfg.RememberDays,
                version = Version, host = CertManager.HostName, desktopTheme = cfg.DesktopTheme
            });
        });

        app.MapPost("/api/login", async (HttpContext c) =>
        {
            var ip = Ip(c);
            if (ViaLoop(c)) return Results.Json(new { error = "Use the Blockbustarr window on this PC." }, statusCode: 403);
            var hash = _settings.Current.PasswordHash;
            if (hash == null) return Results.Json(new { error = "No password has been set yet. Set one in the Blockbustarr window on the server PC." }, statusCode: 403);
            if (_throttle.Blocked(ip) is TimeSpan wait)
            {
                _audit.Add(ip, false, "blocked (too many attempts)");
                return Results.Json(new { error = $"Too many wrong passwords. Try again in {Math.Ceiling(wait.TotalMinutes)} min." }, statusCode: 429);
            }
            var body = await Body(c);
            var pw = body?["password"] is JsonValue pv && pv.TryGetValue<string>(out var pws) ? pws : "";
            var remember = body?["remember"] is JsonValue rv && rv.TryGetValue<bool>(out var rb) && rb;
            var ok = pw.Length is > 0 and <= 256 && await Task.Run(() => PasswordHasher.Verify(pw, hash));
            if (!ok)
            {
                _throttle.Fail(ip); _audit.Add(ip, false, "wrong password");
                await Task.Delay(Random.Shared.Next(300, 700));
                return Results.Json(new { error = "Wrong password." }, statusCode: 401);
            }
            _throttle.Success(ip);
            var s = _sessions.Create(false, ip, c.Request.Headers.UserAgent.ToString(), remember);
            _audit.Add(ip, true, remember ? $"signed in (kept signed in for {_settings.Current.RememberDays} days)" : "signed in");
            SetCookie(c, s, secure: true);
            return Results.Json(new { ok = true });
        });

        app.MapPost("/api/logout", (HttpContext c) =>
        {
            _sessions.Remove(c.Request.Cookies[CookieName]);
            c.Response.Cookies.Delete(CookieName, new CookieOptions { Path = "/", Secure = c.Request.IsHttps, HttpOnly = true, SameSite = SameSiteMode.Strict });
            return Results.Json(new { ok = true });
        });

        app.MapGet("/cert/mediarr.cer", () =>
        {
            var cert = _certs.Current();
            return cert == null ? Results.NotFound()
                : Results.File(cert.Export(System.Security.Cryptography.X509Certificates.X509ContentType.Cert), "application/pkix-cert", "Blockbustarr.cer");
        });

        // ---------- data (any signed-in user)
        int Wait() => Math.Clamp(_settings.Current.MovieMissingAfterDays, 0, 3650);
        app.MapGet("/api/status", () => Results.Json(new { server = _store.Data.ServerName, refresh = _refresher.Status, stats = Analysis.Stats(_store.Data, Analysis.Today(), Wait()) }));
        app.MapPost("/api/refresh", async (HttpContext c) =>
        {
            if (string.IsNullOrEmpty(_settings.Current.PlexTokenProtected)) return Results.Json(new { error = "Add your Plex token in Settings first (in the Blockbustarr window)." }, statusCode: 400);
            var everything = (await Body(c))?["everything"]?.GetValue<bool>() ?? false;
            return Results.Json(new { started = _refresher.Start(everything) });
        });
        app.MapPost("/api/refresh/stop", () => { _refresher.Stop(); return Results.Json(new { ok = true }); });

        app.MapGet("/api/shows", () =>
        {
            var d = _store.Data; var today = Analysis.Today();
            return Results.Json(d.Shows.Select(s => Analysis.ShowSummary(s, !d.UnmonitoredShows.Contains(s.Key), today, Analysis.Mode(d, s.Key), d.ShowMatches.ContainsKey(s.Key), Analysis.Off(d, s.Key))));
        });
        app.MapGet("/api/shows/{key}", (string key) =>
        {
            var d = _store.Data; var s = d.Shows.FirstOrDefault(x => x.Key == key);
            return s == null ? Results.NotFound() : Results.Json(Analysis.ShowDetail(s, !d.UnmonitoredShows.Contains(s.Key), Analysis.Today(), Analysis.Mode(d, s.Key), d.ShowMatches.ContainsKey(s.Key), Analysis.Off(d, s.Key), Refresher.OrderFor(s, d), d.ShowOrders.ContainsKey(s.Key), MapPath));
        });
        app.MapPost("/api/shows/{key}/monitor", async (string key, HttpContext c) =>
        {
            if (!_store.Data.Shows.Any(s => s.Key == key)) return Results.NotFound();
            _store.SetShowMonitored(key, (await Body(c))?["monitored"]?.GetValue<bool>() ?? true);
            return Results.Json(new { ok = true });
        });
        // seasons: {seasons:[1,2,3], monitored:false} or {onlyWithFiles:true}
        app.MapPost("/api/shows/{key}/seasons", async (string key, HttpContext c) =>
        {
            var show = _store.Data.Shows.FirstOrDefault(s => s.Key == key);
            if (show == null) return Results.NotFound();
            var b = await Body(c);
            var all = show.Episodes.Select(e => e.S).Where(n => n != 0).Distinct().ToList();   // 2.4.0: "only seasons with files" leaves specials as they are
            if (b?["onlyWithFiles"] is JsonValue ov && ov.TryGetValue<bool>(out var only) && only)
            {
                var have = Analysis.MatchEps(show).Have.Select(h => h.Item1).ToHashSet();
                _store.SetSeasonsMonitored(key, all.Where(n => !have.Contains(n)), false);
                _store.SetSeasonsMonitored(key, all.Where(have.Contains), true);
                return Results.Json(new { ok = true });
            }
            var on = b?["monitored"] is JsonValue mv && mv.TryGetValue<bool>(out var m) ? m : true;
            var list = (b?["seasons"] as JsonArray)?.Select(x => x is JsonValue v && v.TryGetValue<int>(out var n) ? n : -1).Where(n => n >= 0 && n < 10000).ToList() ?? new();
            if (list.Count == 0 || list.Count > 500) return Results.Json(new { error = "No seasons given." }, statusCode: 400);
            _store.SetSeasonsMonitored(key, list, on);
            return Results.Json(new { ok = true });
        });
        app.MapPost("/api/shows/{key}/tracking", async (string key, HttpContext c) =>
        {
            if (!_store.Data.Shows.Any(s => s.Key == key)) return Results.NotFound();
            var b = await Body(c);
            var mode = b?["mode"] is JsonValue mv && mv.TryGetValue<string>(out var m) ? m : null;
            var days = b?["days"] is JsonValue dv && dv.TryGetValue<int>(out var dd) ? dd : 7;
            if (mode is not ("all" or "recent" or "upcoming" or "watchdelete")) return Results.Json(new { error = "Unknown tracking mode." }, statusCode: 400);
            if (days is < 1 or > 365) return Results.Json(new { error = "Days must be between 1 and 365." }, statusCode: 400);
            var from = J.Str(b, "from");
            if (from != null && !DateOnly.TryParseExact(from, "yyyy-MM-dd", out _)) return Results.Json(new { error = "Pick a date." }, statusCode: 400);
            _store.SetShowTracking(key, mode, days, from);
            return Results.Json(new { ok = true });
        });
        // 2.1.0: add a show that isn't in Plex: {source, id, title, year, poster, watchDelete, from}
        app.MapPost("/api/shows/add", async (HttpContext c) =>
        {
            var b = await Body(c);
            var src = J.Str(b, "source");
            var id = b?["id"] is JsonValue iv ? (iv.TryGetValue<string>(out var y) ? y : iv.TryGetValue<long>(out var z) ? z.ToString() : null) : null;
            if (src == "IMDb") { if (!ImdbData.IsId(id)) return Results.Json(new { error = "An IMDb id looks like tt0386676." }, statusCode: 400); }
            else if (src is not ("TVMaze" or "TMDB" or "TVDB") || id == null || !Regex.IsMatch(id, "^[0-9]{1,10}$"))
                return Results.Json(new { error = "Pick a show from the search results." }, statusCode: 400);
            if (src == "TMDB" && _settings.TmdbKey.Length == 0) return Results.Json(new { error = "Add a TMDB key in Settings first." }, statusCode: 400);
            if (src == "TVDB" && _settings.TvdbKey.Length == 0) return Results.Json(new { error = "Add a TVDB key in Settings first." }, statusCode: 400);
            var from = J.Str(b, "from");
            if (from != null && !DateOnly.TryParseExact(from, "yyyy-MM-dd", out _)) return Results.Json(new { error = "Pick a date." }, statusCode: 400);
            var idKey = src switch { "TVDB" => "tvdb", "TMDB" => "tmdb", "IMDb" => "imdb", _ => null };
            var key = $"added-{src!.ToLowerInvariant()}-{id}";
            var d = _store.Data;
            var dup = d.Shows.FirstOrDefault(x => x.Key == key || (idKey != null && x.Ids.TryGetValue(idKey, out var v) && v == id)
                || (src == "TMDB" && x.TmdbId == id) || (src == "IMDb" && x.ImdbId == id) || (d.ShowMatches.TryGetValue(x.Key, out var mm) && mm.Source == src && mm.Id == id)
                || (x.Source == src && x.SourceId == id));
            if (dup != null) return Results.Json(new { error = $"{dup.Title} is already in Blockbustarr.", key = dup.Key }, statusCode: 409);
            var title = J.Str(b, "title") is { Length: > 0 and < 200 } t ? t : "New show";
            var poster = J.Str(b, "poster") is string pp && Regex.IsMatch(pp, "^/img/(tvmaze|tmdb|tvdb)/[A-Za-z0-9_./-]{1,200}$") && !pp.Contains("..") ? pp : null;
            var rec = new ShowRec { Key = key, Title = title, Year = J.Int(b, "year"), Library = "Added by hand", AddedByHand = true, NotInPlex = true, PosterUrl = poster };
            if (idKey != null) rec.Ids[idKey] = id!;
            if (src == "TMDB") rec.TmdbId = id;
            var wd = b?["watchDelete"] is JsonValue wv && wv.TryGetValue<bool>(out var w) && w;
            _store.AddShow(rec, new MatchRef { Source = src, Id = id! }, wd ? new TrackMode { Mode = "watchdelete", From = from } : null);
            _log.Write($"Added show by hand: {title} ({src} {id})");
            await _refresher.FetchOneAsync(key, c.RequestAborted);
            return Results.Json(new { ok = true, key });
        });
        app.MapPost("/api/shows/{key}/remove", (string key) =>
        {
            var s = _store.Data.Shows.FirstOrDefault(x => x.Key == key);
            if (s == null) return Results.NotFound();
            if (!s.NotInPlex) return Results.Json(new { error = "This show is in Plex. Remove it in Plex instead." }, statusCode: 400);
            _store.RemoveShow(key);
            _log.Write($"Stopped tracking {s.Title}");
            return Results.Json(new { ok = true });
        });

        // ---------- manual matching
        app.MapGet("/api/search/shows", async (string? q, HttpContext c) =>
        {
            q = (q ?? "").Trim();
            if (q.Length is < 1 or > 100) return Results.BadRequest();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(c.RequestAborted); cts.CancelAfter(TimeSpan.FromSeconds(20));
            var tv = _refresherTvMaze(); var tm = _refresherTmdb(); var td = _refresherTvdb();
            var z = Task.Run(async () => { try { return td.Enabled ? await td.SearchAsync(q, cts.Token) : new List<ShowHit>(); } catch { return new List<ShowHit>(); } });
            var a = Task.Run(async () => { try { return await tv.SearchAsync(q, cts.Token); } catch { return new List<ShowHit>(); } });
            var b = Task.Run(async () => { try { return tm.Enabled ? await tm.SearchAsync(q, cts.Token) : new List<ShowHit>(); } catch { return new List<ShowHit>(); } });
            var hits = (await z).Concat(await a).Concat(await b).Select(h => h with { Poster = ProxyPoster(h.Poster) }).ToList();
            var (strict, looser) = TitleMatch.Filter(q, hits);
            return Results.Json(new { results = strict, looser, tmdb = tm.Enabled, tvdb = td.Enabled });
        });
        app.MapPost("/api/shows/{key}/match", async (string key, HttpContext c) =>
        {
            if (!_store.Data.Shows.Any(s => s.Key == key)) return Results.NotFound();
            var b = await Body(c);
            var clear = b?["clear"] is JsonValue cv && cv.TryGetValue<bool>(out var cl) && cl;
            MatchRef? m = null;
            if (!clear)
            {
                var src = b?["source"] is JsonValue sv && sv.TryGetValue<string>(out var x) ? x : null;
                var id = b?["id"] is JsonValue iv ? (iv.TryGetValue<string>(out var y) ? y : iv.TryGetValue<long>(out var z) ? z.ToString() : null) : null;
                if (src == "IMDb")
                {
                    if (!ImdbData.IsId(id)) return Results.Json(new { error = "An IMDb id looks like tt0386676." }, statusCode: 400);
                }
                else if (src is not ("TVMaze" or "TMDB" or "TVDB") || id == null || !Regex.IsMatch(id, "^[0-9]{1,10}$"))
                    return Results.Json(new { error = "Pick a TVDB, TVMaze or TMDB show (numeric id), or an IMDb id (tt…)." }, statusCode: 400);
                if (src == "TMDB" && _settings.TmdbKey.Length == 0) return Results.Json(new { error = "Add a TMDB key in Settings to use TMDB matches." }, statusCode: 400);
                if (src == "TVDB" && _settings.TvdbKey.Length == 0) return Results.Json(new { error = "Add a TVDB key in Settings to use TVDB matches." }, statusCode: 400);
                m = new MatchRef { Source = src, Id = id };
            }
            _store.SetShowMatch(key, m);
            _log.Write($"Manual match for show {key}: {(m == null ? "cleared" : m.Source + " " + m.Id)}");
            var done = await _refresher.FetchOneAsync(key, c.RequestAborted);
            return Results.Json(new { ok = true, updated = done });
        });
        app.MapPost("/api/shows/{key}/order", async (string key, HttpContext c) =>
        {
            if (!_store.Data.Shows.Any(s => s.Key == key)) return Results.NotFound();
            var b = await Body(c);
            var order = b?["order"] is JsonValue ov && ov.TryGetValue<string>(out var o) ? o : null;
            if (order != null && !TvdbClient.Orders.Contains(order)) return Results.Json(new { error = "Unknown order." }, statusCode: 400);
            _store.SetShowOrder(key, order);
            var done = await _refresher.FetchOneAsync(key, c.RequestAborted);
            return Results.Json(new { ok = true, updated = done });
        });
        // Open one of the show's folders in File Explorer — only from Mediarr's own window on this PC,
        // and only a folder Plex lists for this show (after path mapping).
        app.MapPost("/api/shows/{key}/open-folder", async (string key, HttpContext c) =>
        {
            if (!Sess(c)!.IsLocal) return LocalOnly();
            var show = _store.Data.Shows.FirstOrDefault(s => s.Key == key);
            if (show == null) return Results.NotFound();
            var b = await Body(c);
            var i = b?["index"] is JsonValue iv && iv.TryGetValue<int>(out var ix) ? ix : 0;
            if (i < 0 || i >= show.Folders.Count) return Results.BadRequest();
            var path = MapPath(show.Folders[i]);
            if (!Directory.Exists(path)) return Results.Json(new { error = $"Can't find {path} on this PC. Check Path mapping in Settings." }, statusCode: 404);
            if (!_bridge.OpenFolder(path)) return Results.Json(new { error = "Couldn't open File Explorer." }, statusCode: 500);
            return Results.Json(new { ok = true });
        });

        // "Covered by another episode": this show's episode s/e is inside another show's file (e.g. Collision inside Dynamite).
        app.MapPost("/api/shows/{key}/covered", async (string key, HttpContext c) =>
        {
            var d = _store.Data;
            var show = d.Shows.FirstOrDefault(x => x.Key == key);
            if (show == null) return Results.NotFound();
            var b = await Body(c);
            int I(string k) => b?[k] is JsonValue v && v.TryGetValue<int>(out var n) ? n : -1;
            var (sn, en) = (I("s"), I("e"));
            if (sn < 0 || en < 0 || !show.Episodes.Any(x => x.S == sn && x.E == en)) return Results.Json(new { error = "That episode isn't in this show's list." }, statusCode: 400);
            if (b?["remove"] is JsonValue rv && rv.TryGetValue<bool>(out var rm) && rm)
            {
                _store.SetCovered(key, sn, en, null);
                _log.Write($"{show.Title} S{sn:00}E{en:00}: no longer marked as covered");
                return Results.Json(new { ok = true });
            }
            var otherKey = b?["show"] is JsonValue ov && ov.TryGetValue<string>(out var ok) ? ok : null;
            var other = d.Shows.FirstOrDefault(x => x.Key == otherKey);
            var (cs, ce) = (I("coverS"), I("coverE"));
            if (other == null || other.Key == key) return Results.Json(new { error = "Pick the other show whose file has this episode." }, statusCode: 400);
            if (!other.Episodes.Any(x => x.S == cs && x.E == ce) && !other.Have.Any(x => x.S == cs && x.E == ce))
                return Results.Json(new { error = $"{other.Title} has no S{cs:00}E{ce:00}." }, statusCode: 400);
            var cover = new CoverRef { Show = other.Key, S = cs, E = ce, Label = $"{other.Title} S{cs:00}E{ce:00}" };
            _store.SetCovered(key, sn, en, cover);
            _log.Write($"{show.Title} S{sn:00}E{en:00}: covered by {cover.Label}");
            return Results.Json(new { ok = true, label = cover.Label });
        });

        app.MapPost("/api/shows/{key}/matchby", async (string key, HttpContext c) =>
        {
            var show = _store.Data.Shows.FirstOrDefault(s => s.Key == key);
            if (show == null) return Results.NotFound();
            var b = await Body(c);
            var by = b?["by"] is JsonValue bv && bv.TryGetValue<string>(out var v) ? v : null;
            if (by is not (null or "auto" or "numbers" or "dates")) return Results.Json(new { error = "Unknown setting." }, statusCode: 400);
            _store.SetShowMatchBy(key, by == "auto" ? null : by);
            _log.Write($"{show.Title}: match episodes by {by ?? "auto"}");
            return Results.Json(new { ok = true });
        });
        app.MapGet("/img/tvdb/{*path}", async (string path, HttpContext c) =>
        {
            if (path.Contains("..") || !Regex.IsMatch(path, "^banners/[A-Za-z0-9/_.-]{1,200}\\.(jpg|jpeg|png|webp)$")) return Results.NotFound();
            var local = Path.Combine(_posterDir, "d_" + Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(path)))[..20] + ".jpg");
            return await CachedImage(c, local, async ct =>
            {
                using var r = await _http.GetAsync($"{_tvdbImageBase ?? "https://artworks.thetvdb.com"}/{path}", ct);
                return r.IsSuccessStatusCode ? await r.Content.ReadAsByteArrayAsync(ct) : null;
            });
        });
        app.MapGet("/img/tvmaze/{*path}", async (string path, HttpContext c) =>
        {
            if (!Regex.IsMatch(path, "^uploads/images/(medium|original)_(portrait|untouched)/[0-9]{1,6}/[0-9]{1,10}\\.(jpg|png)$")) return Results.NotFound();
            var local = Path.Combine(_posterDir, "m_" + path.Replace('/', '_'));
            return await CachedImage(c, local, async ct =>
            {
                using var r = await _http.GetAsync($"{_tvmazeImageBase ?? "https://static.tvmaze.com"}/{path}", ct);
                return r.IsSuccessStatusCode ? await r.Content.ReadAsByteArrayAsync(ct) : null;
            });
        });

        // Your Plex star rating: {rating: 1–10 (stars × 2)} or {rating: null} to clear. Sent to Plex, so only from the Mediarr window.
        foreach (var kind in new[] { "shows", "movies" })
        {
            var isMovie = kind == "movies";
            app.MapPost($"/api/{kind}/{{key}}/rating", async (string key, HttpContext c) =>
            {
                if (!Sess(c)!.IsLocal) return LocalOnly();
                var d = _store.Data;
                if (isMovie ? !d.Movies.Any(m => m.Key == key) : !d.Shows.Any(x => x.Key == key)) return Results.NotFound();
                var b = await Body(c);
                double? r = b?["rating"] is JsonValue v && v.TryGetValue<double>(out var x) ? x : null;
                if (r is double rv && (rv < 1 || rv > 10)) return Results.BadRequest();
                if (string.IsNullOrWhiteSpace(_settings.PlexToken)) return Results.Json(new { error = "Add your Plex token in Settings first." }, statusCode: 400);
                try
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                    await new PlexClient(_http, _settings.Current.PlexUrl, _settings.PlexToken).RateAsync(key, r is double q ? Math.Round(q) : null, cts.Token);
                }
                catch (Exception e) { return Results.Json(new { error = "Plex didn't take the rating: " + e.Message }, statusCode: 502); }
                _store.SetRating(isMovie, key, r is double q2 ? Math.Round(q2) : null);
                return Results.Json(new { ok = true });
            });
        }

        // Coming Soon: upcoming releases you don't have, from TMDB, filtered in the page.
        app.MapGet("/api/upcoming", () =>
        {
            var d = _store.Data; var up = Up; var prefs = d.UpcomingPrefs;
            up.EnsureFresh(prefs.Langs);
            var items = up.Items(prefs.Langs).Where(i => !Analysis.InLibrary(d, i.Kind, i.Id)).Select(i => UpJson(i, d)).ToList();
            var today = Analysis.Today(); var wait = Wait();
            var watching = Analysis.Watching(d).OrderBy(w => w.Date ?? "9999").Select(w => new
            {
                kind = w.Kind, id = w.Id, title = w.Title, year = w.Year, poster = Analysis.TmdbImg(w.Poster), date = w.Date, dateKind = w.DateKind,
                theatrical = w.Theatrical, digital = w.Digital, network = w.Network, available = UpcomingService.AvailableOn(w, wait) is string a && string.CompareOrdinal(a, today) <= 0
            }).ToList();
            return Results.Json(new
            {
                hasKey = _refresherTmdb().Enabled, fetching = up.Fetching, phase = up.Phase, error = up.Error, fetched = up.FetchedUtc(prefs.Langs),
                prefs, languages = UpcomingService.Languages, streaming = UpcomingService.Streaming, networks = UpcomingService.Networks,
                items, watching
            });
        });
        app.MapPost("/api/upcoming/prefs", async (HttpContext c) =>
        {
            var b = await Body(c); if (b == null) return Results.BadRequest();
            List<string> Strs(string k, IEnumerable<string> allowed) =>
                (b[k] as JsonArray)?.Select(x => J.Val(x)).Where(x => x != null && allowed.Contains(x)).Cast<string>().Distinct().ToList() ?? new();
            var cur = _store.Data.UpcomingPrefs;
            var p = new UpcomingPrefs
            {
                Langs = b["langs"] is JsonArray ? Strs("langs", UpcomingService.Languages) : cur.Langs,
                Pop = b["pop"] is JsonValue pv && pv.TryGetValue<int>(out var pi) ? Math.Clamp(pi, 0, 4) : cur.Pop,
                Months = b["months"] is JsonValue mv && mv.TryGetValue<int>(out var mi) ? Math.Clamp(mi, 1, 6) : cur.Months,
                Services = b["services"] is JsonArray ? Strs("services", UpcomingService.Streaming.Concat(UpcomingService.Networks).Append("Other")) : cur.Services,
                Genres = b["genres"] is JsonArray ga ? ga.Select(x => J.Val(x)).Where(x => x is { Length: > 0 and < 40 }).Cast<string>().Distinct().Take(40).ToList() : cur.Genres,
                Unannounced = b["unannounced"] is JsonValue uv && uv.TryGetValue<bool>(out var ub) ? ub : cur.Unannounced
            };
            if (p.Langs.Count == 0) p.Langs = new() { "en" };
            _store.SetUpcomingPrefs(p);
            return Results.Json(new { ok = true, fetching = Up.EnsureFresh(p.Langs) || Up.Fetching });
        });
        app.MapPost("/api/upcoming/refresh", () => Results.Json(new { ok = true, fetching = Up.EnsureFresh(_store.Data.UpcomingPrefs.Langs, force: true) || Up.Fetching }));
        app.MapPost("/api/upcoming/watch", async (HttpContext c) =>
        {
            var b = await Body(c);
            var kind = J.Str(b, "kind"); var id = J.Int(b, "id"); var on = b?["on"] is JsonValue ov && ov.TryGetValue<bool>(out var o) ? o : true;
            if (kind is not ("movie" or "tv") || id is not int tid) return Results.BadRequest();
            if (!on) { _store.SetWatch(new WatchItem { Kind = kind, Id = tid }, false); return Results.Json(new { ok = true }); }
            if (Up.Find(kind, tid) is UpItem it) { _store.SetWatch(UpcomingService.ToWatch(it), true); return Results.Json(new { ok = true }); }
            // a missing movie's own page
            if (kind != "movie" || !_tmdbMovies.TryGetValue(tid, out var tc)) return Results.NotFound();
            var md = tc.D; var td = Analysis.Today();
            string? Dt(string k) => md[k]?.ToString();
            var next = new[] { (Dt("theatrical"), "In theaters"), (Dt("digital"), "Digital"), (Dt("disc"), "Disc") }.Where(x => x.Item1 != null && string.CompareOrdinal(x.Item1, td) >= 0).OrderBy(x => x.Item1).FirstOrDefault();
            _store.SetWatch(new WatchItem
            {
                Kind = "movie", Id = tid, Title = Dt("title") ?? "?", Year = md["year"]?.GetValue<int>(), Date = next.Item1 ?? Dt("digital") ?? Dt("theatrical"),
                DateKind = next.Item2 ?? (Dt("digital") != null ? "Digital" : "In theaters"), Theatrical = Dt("theatrical"), Digital = Dt("digital")
            }, true);
            return Results.Json(new { ok = true });
        });
        app.MapPost("/api/upcoming/hide", async (HttpContext c) =>
        {
            var b = await Body(c);
            var kind = J.Str(b, "kind"); var id = J.Int(b, "id"); var hide = b?["hidden"] is JsonValue hv && hv.TryGetValue<bool>(out var hb) ? hb : true;
            if (kind is not ("movie" or "tv") || id is not int tid) return Results.BadRequest();
            _store.SetHidden($"{kind}:{tid}", hide);
            return Results.Json(new { ok = true });
        });

        // 2.2.0: a movie you don't have (from a collection, Missing, or anywhere with a TMDB id)
        app.MapGet("/api/tmdbmovie/{id:int}", async (int id, HttpContext c) =>
        {
            if (id <= 0) return Results.NotFound();
            if (_store.Data.Movies.FirstOrDefault(m => m.TmdbId == id) is MovieRec own) return Results.Json(new { id, owned = own.Key });
            JsonObject? det = null; string? err = null;
            try { using var cts = CancellationTokenSource.CreateLinkedTokenSource(c.RequestAborted); cts.CancelAfter(TimeSpan.FromSeconds(20)); det = await TmdbMovieAsync(id, false, cts.Token); }
            catch (Exception e) { err = "Couldn't reach TMDB: " + e.GetBaseException().Message; }
            if (det == null && err == null && !_refresherTmdb().Enabled) err = "Add a TMDB key in Settings to see the details.";
            if (det == null && !_store.Data.Collections.Values.Any(x => x.Parts.Any(p => p.TmdbId == id))) return Results.Json(new { error = err ?? "TMDB has no movie with that id." }, statusCode: 404);
            return Results.Json(TmdbMovieJson(id, det, err));
        });
        // ---------- 2.5.0: a page for a TV show you don't track yet (watch list, Coming Soon), from TMDB
        app.MapGet("/api/tmdbshow/{id:int}", async (int id, HttpContext c) =>
        {
            if (id <= 0) return Results.NotFound();
            if (_store.Data.Shows.FirstOrDefault(s => s.TmdbId == id.ToString()) is ShowRec own) return Results.Json(new { id, owned = own.Key });
            JsonObject? det = null; string? err = null;
            try { using var cts = CancellationTokenSource.CreateLinkedTokenSource(c.RequestAborted); cts.CancelAfter(TimeSpan.FromSeconds(20)); det = await TmdbShowAsync(id, false, cts.Token); }
            catch (Exception e) { err = "Couldn't reach TMDB: " + e.GetBaseException().Message; }
            if (det == null && err == null) err = _refresherTmdb().Enabled ? null : "Add a TMDB key in Settings to see the details.";
            var w = _store.Data.Watching.FirstOrDefault(x => x.Kind == "tv" && x.Id == id);
            if (det == null && w == null) return Results.Json(new { error = err ?? "TMDB has no show with that id." }, statusCode: 404);
            det ??= new JsonObject { ["title"] = w!.Title, ["year"] = w.Year, ["network"] = w.Network, ["poster"] = Analysis.TmdbImg(w.Poster), ["genres"] = new JsonArray(), ["seasons"] = new JsonArray() };
            det["id"] = id; det["owned"] = null; det["error"] = err; det["watching"] = w != null;
            return Results.Json(det);
        });
        app.MapPost("/api/tmdbshow/{id:int}/refresh", async (int id, HttpContext c) =>
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(c.RequestAborted); cts.CancelAfter(TimeSpan.FromSeconds(30));
            try { await TmdbShowAsync(id, true, cts.Token); return Results.Json(new { ok = true }); }
            catch (Exception e) { return Results.Json(new { error = e.GetBaseException().Message }, statusCode: 502); }
        });

        // Refresh: TMDB details and its collections again, then look for it in Plex.
        app.MapPost("/api/tmdbmovie/{id:int}/refresh", async (int id, HttpContext c) =>
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(c.RequestAborted); cts.CancelAfter(TimeSpan.FromMinutes(3));
            try
            {
                await TmdbMovieAsync(id, true, cts.Token);
                var tm = _refresherTmdb();
                if (tm.Enabled)
                    foreach (var colId in _store.Data.Collections.Values.Where(x => x.Parts.Any(p => p.TmdbId == id)).Select(x => x.Id).ToList())
                        if (await tm.CollectionAsync(colId, cts.Token) is CollectionRec col) { col.FetchedUtc = DateTime.UtcNow; _store.SetCollection(col); }
                var key = await _refresher.FindMovieInPlexAsync(id, cts.Token);
                if (key == "busy") return Results.Json(new { ok = true, owned = (string?)null, busy = true });
                return Results.Json(new { ok = true, owned = key });
            }
            catch (Exception e) { return Results.Json(new { error = e.GetBaseException().Message }, statusCode: 502); }
        });

        app.MapGet("/api/movies", () => Results.Json(Analysis.Movies(_store.Data)));
        app.MapGet("/api/movies/{key}", (string key) =>
            Analysis.Movie(_store.Data, key, Analysis.Today(), Wait(), MapPath) is object o ? Results.Json(o) : Results.NotFound());
        app.MapGet("/api/search/movies", async (string? q, HttpContext c) =>
        {
            q = (q ?? "").Trim();
            if (q.Length is < 1 or > 100) return Results.BadRequest();
            var tm = _refresherTmdb();
            if (!tm.Enabled) return Results.Json(new { results = Array.Empty<ShowHit>(), looser = Array.Empty<ShowHit>(), tmdb = false });
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(c.RequestAborted); cts.CancelAfter(TimeSpan.FromSeconds(20));
            try
            {
                var (strict, looser) = TitleMatch.Filter(q, await tm.SearchMoviesAsync(q, cts.Token));
                return Results.Json(new { results = strict, looser, tmdb = true });
            }
            catch (Exception e) { return Results.Json(new { error = e.GetBaseException().Message }, statusCode: 502); }
        });
        app.MapPost("/api/movies/{key}/match", async (string key, HttpContext c) =>
        {
            if (!_store.Data.Movies.Any(m => m.Key == key)) return Results.NotFound();
            if (_settings.TmdbKey.Length == 0) return Results.Json(new { error = "Add a TMDB key in Settings first." }, statusCode: 400);
            var b = await Body(c);
            var clear = b?["clear"] is JsonValue cv && cv.TryGetValue<bool>(out var cl) && cl;
            int? id = null;
            if (!clear)
            {
                var raw = b?["id"] is JsonValue iv ? (iv.TryGetValue<string>(out var y) ? y : iv.TryGetValue<long>(out var z) ? z.ToString() : null) : null;
                if (raw == null || !Regex.IsMatch(raw, "^[0-9]{1,10}$") || !int.TryParse(raw, out var n)) return Results.Json(new { error = "Pick a TMDB movie (numeric id)." }, statusCode: 400);
                id = n;
            }
            _store.SetMovieMatch(key, id);
            _log.Write($"Manual match for movie {key}: {(id == null ? "cleared" : "TMDB " + id)}");
            var r = await _refresher.RefreshMovieAsync(key, false, c.RequestAborted);
            return r == "ok" ? Results.Json(new { ok = true, updated = true })
                 : r == "busy" ? Results.Json(new { ok = true, updated = false })
                 : Results.Json(new { error = r }, statusCode: 502);
        });
        // 2.3.1 "Forget this movie": removes only Blockbustarr's record and cached poster. Never touches files or Plex.
        app.MapPost("/api/movies/{key}/forget", (string key) =>
        {
            if (!Regex.IsMatch(key, "^[0-9]{1,12}$") || !_store.Data.Movies.Any(m => m.Key == key)) return Results.NotFound();
            if (_refresher.Status.Running) return Results.Json(new { error = "A refresh is running. Try again when it finishes." }, statusCode: 409);
            var title = _store.Data.Movies.First(m => m.Key == key).Title;
            if (!_store.ForgetMovie(key)) return Results.NotFound();
            try { foreach (var f in Directory.EnumerateFiles(_posterDir, $"p{key}_*.jpg")) File.Delete(f); } catch (Exception e) { _log.Write("Forget: poster cache not cleared: " + e.Message); }
            _log.Write($"Forgot movie {title} ({key}); a full refresh adds it back from Plex.");
            return Results.Json(new { ok = true });
        });
        app.MapPost("/api/movies/{key}/refresh", async (string key, HttpContext c) =>
        {
            if (!_store.Data.Movies.Any(m => m.Key == key)) return Results.NotFound();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(c.RequestAborted); cts.CancelAfter(TimeSpan.FromMinutes(2));
            return RefreshResult(await _refresher.RefreshMovieAsync(key, true, cts.Token));
        });
        app.MapPost("/api/shows/{key}/refresh", async (string key, HttpContext c) =>
        {
            if (!_store.Data.Shows.Any(s => s.Key == key)) return Results.NotFound();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(c.RequestAborted); cts.CancelAfter(TimeSpan.FromMinutes(2));
            return RefreshResult(await _refresher.RefreshShowAsync(key, cts.Token));
        });
        app.MapGet("/api/collections", () => Results.Json(Analysis.Collections(_store.Data, Analysis.Today(), Wait())));
        app.MapPost("/api/collections/{id:int}/monitor", async (int id, HttpContext c) =>
        {
            if (!_store.Data.Collections.ContainsKey(id)) return Results.NotFound();
            _store.SetCollectionMonitored(id, (await Body(c))?["monitored"]?.GetValue<bool>() ?? true);
            return Results.Json(new { ok = true });
        });
        app.MapPost("/api/collections/{id:int}/ignore", async (int id, HttpContext c) =>
        {
            if (!_store.Data.Collections.TryGetValue(id, out var col)) return Results.NotFound();
            var b = await Body(c);
            var tmdb = b?["tmdbId"] is JsonValue tv && tv.TryGetValue<int>(out var t) ? t : (int?)null;
            var ignored = b?["ignored"] is JsonValue iv && iv.TryGetValue<bool>(out var ig) ? ig : true;
            if (tmdb == null || !col.Parts.Any(p => p.TmdbId == tmdb)) return Results.Json(new { error = "That movie isn't in this collection." }, statusCode: 400);
            _store.SetMovieIgnored(id, tmdb.Value, ignored);
            _log.Write($"Collection {col.Name}: movie {tmdb} {(ignored ? "ignored" : "un-ignored")}");
            return Results.Json(new { ok = true });
        });
        app.MapGet("/api/calendar", (string? from, string? to, bool? all) =>
        {
            if (J.Date(from) is not string f || J.Date(to) is not string t) return Results.BadRequest();
            return Results.Json(Analysis.Calendar(_store.Data, f, t, Analysis.Today(), Wait(), all ?? false));
        });
        app.MapGet("/api/missing", () => Results.Json(Analysis.Missing(_store.Data, Analysis.Today(), Wait())));
        // 2.5.0: the Missing lists as CSV (what the Missing TV / Missing Movies pages show)
        app.MapGet("/api/missing.csv", (string? kind) =>
        {
            var m = System.Text.Json.JsonSerializer.SerializeToNode(Analysis.Missing(_store.Data, Analysis.Today(), Wait()))!;
            var sb = new System.Text.StringBuilder("\uFEFF");
            string Row(params string?[] cells) => string.Join(",", cells.Select(FileSearch.Csv)) + "\r\n";
            if (kind == "movies")
            {
                sb.Append(Row("Title", "Release", "Collection", "TMDB id"));
                foreach (var c in J.Arr(m, "collections"))
                    foreach (var p in J.Arr(c, "parts").Where(p => J.Str(p, "state") == "missing"))
                        sb.Append(Row(J.Str(p, "title"), J.Str(p, "release"), J.Str(c, "name"), J.Str(p, "tmdbId")));
                foreach (var w in J.Arr(m, "watching").Where(w => J.Str(w, "kind") == "movie"))
                    sb.Append(Row(J.Str(w, "title"), J.Str(w, "date"), "Coming Soon watch list", J.Str(w, "id")));
                return Results.File(System.Text.Encoding.UTF8.GetBytes(sb.ToString()), "text/csv; charset=utf-8", "blockbustarr-missing-movies.csv");
            }
            sb.Append(Row("Show", "Year", "Season", "Episode", "Code", "Title", "Air date"));
            foreach (var s in J.Arr(m, "shows"))
                foreach (var e in J.Arr(s, "episodes"))
                {
                    int sn = J.Int(e, "s") ?? 0, en = J.Int(e, "e") ?? 0;
                    sb.Append(Row(J.Str(s, "title"), J.Str(s, "year"), sn.ToString(), en.ToString(), $"S{sn:00}E{en:00}", J.Str(e, "title"), J.Str(e, "air")));
                }
            foreach (var w in J.Arr(m, "watching").Where(w => J.Str(w, "kind") == "tv"))
                sb.Append(Row(J.Str(w, "title"), J.Str(w, "year"), "", "", J.Str(w, "dateKind") ?? "Premiere", "From your Coming Soon watch list", J.Str(w, "date")));
            return Results.File(System.Text.Encoding.UTF8.GetBytes(sb.ToString()), "text/csv; charset=utf-8", "blockbustarr-missing-tv.csv");
        });

        // ---------- images (signed-in only; only posters for items in the library)
        app.MapGet("/img/plex/{key}", async (string key, HttpContext c) =>
        {
            if (!Regex.IsMatch(key, "^[0-9]{1,12}$")) return Results.NotFound();
            var d = _store.Data;
            var thumb = d.Shows.FirstOrDefault(s => s.Key == key)?.Thumb ?? d.Movies.FirstOrDefault(m => m.Key == key)?.Thumb;
            if (thumb == null) return Results.NotFound();
            var file = Path.Combine(_posterDir, $"p{key}_{Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(thumb)))[..12]}.jpg");
            return await CachedImage(c, file, async ct =>
                await new PlexClient(_http, _settings.Current.PlexUrl, _settings.PlexToken).PosterAsync(thumb, 342, ct), $"p{key}_*.jpg");
        });
        app.MapGet("/img/tmdb/{file}", async (string file, HttpContext c) =>
        {
            if (!Regex.IsMatch(file, "^[A-Za-z0-9_-]{4,64}\\.(jpg|png)$")) return Results.NotFound();
            var local = Path.Combine(_posterDir, "t_" + file);
            return await CachedImage(c, local, async ct =>
            {
                using var r = await _http.GetAsync($"{_tmdbImageBase ?? "https://image.tmdb.org/t/p"}/w342/{file}", ct);
                return r.IsSuccessStatusCode ? await r.Content.ReadAsByteArrayAsync(ct) : null;
            });
        });

        // ---------- settings
        // ---------- 2.3.0: backups (Blockbustarr window only)
        object BackupJson()
        {
            var cfg = _settings.Current; var now = DateTime.Now;
            return new
            {
                on = cfg.BackupOn, freq = cfg.BackupFreq, day = cfg.BackupDay, time = cfg.BackupTime, folder = cfg.BackupFolder, keep = cfg.BackupKeep,
                lastUtc = cfg.BackupLastUtc, lastError = cfg.BackupLastError, lastFile = cfg.BackupLastFile, running = Backups.Running,
                next = cfg.BackupOn && cfg.BackupFolder.Length > 0 ? (Backups.Due(now) ? now : BackupService.NextSlot(cfg, now)).ToString("yyyy-MM-ddTHH:mm") : null,
                folderOk = cfg.BackupFolder.Length > 0 && Directory.Exists(cfg.BackupFolder),
                files = BackupService.List(cfg.BackupFolder).Select(f => new { name = f.Name, size = f.Size, modified = f.ModifiedUtc })
            };
        }
        app.MapGet("/api/backup", (HttpContext c) => Sess(c)!.IsLocal ? Results.Json(BackupJson()) : LocalOnly());
        app.MapPost("/api/backup/settings", async (HttpContext c) =>
        {
            if (!Sess(c)!.IsLocal) return LocalOnly();
            var b = await Body(c); if (b == null) return Results.BadRequest();
            var freq = J.Str(b, "freq"); var time = J.Str(b, "time"); var folder = J.Str(b, "folder");
            if (freq != null && freq is not ("daily" or "weekly")) return Results.Json(new { error = "Pick daily or weekly." }, statusCode: 400);
            if (time != null && !BackupService.ValidTime(time)) return Results.Json(new { error = "Pick a time like 03:00." }, statusCode: 400);
            if (folder != null)
            {
                folder = folder.Trim();
                if (folder.Length > 0 && (!Path.IsPathFullyQualified(folder) || folder.Contains('\0'))) return Results.Json(new { error = "Pick a full folder path, like D:\\Backups\\Blockbustarr." }, statusCode: 400);
            }
            int? day = b["day"] is JsonValue dv && dv.TryGetValue<int>(out var di) ? Math.Clamp(di, 0, 6) : null;
            int? keep = b["keep"] is JsonValue kv && kv.TryGetValue<int>(out var ki) ? Math.Clamp(ki, 1, 365) : null;
            bool? on = b["on"] is JsonValue ov && ov.TryGetValue<bool>(out var ob) ? ob : null;
            _settings.Update(x =>
            {
                if (on != null) x.BackupOn = on.Value; if (freq != null) x.BackupFreq = freq; if (time != null) x.BackupTime = time;
                if (day != null) x.BackupDay = day.Value; if (keep != null) x.BackupKeep = keep.Value; if (folder != null) x.BackupFolder = folder;
                // a new schedule counts from now, so changing it doesn't fire a backup straight away
                if ((on == true || time != null || freq != null || day != null) && x.BackupLastUtc == null) x.BackupLastUtc = DateTime.UtcNow;
            });
            return Results.Json(BackupJson());
        });
        app.MapPost("/api/backup/browse", async (HttpContext c) =>
        {
            if (!Sess(c)!.IsLocal) return LocalOnly();
            var picked = await _bridge.PickFolderAsync(_settings.Current.BackupFolder);
            if (picked != null) _settings.Update(x => x.BackupFolder = picked);
            return Results.Json(new { folder = picked });
        });
        app.MapPost("/api/backup/now", async (HttpContext c) =>
        {
            if (!Sess(c)!.IsLocal) return LocalOnly();
            try { var name = await Backups.RunAsync("by hand"); return Results.Json(new { ok = true, name, backup = BackupJson() }); }
            catch (InvalidOperationException e) { return Results.Json(new { error = e.Message }, statusCode: 400); }
        });
        app.MapPost("/api/backup/restore", async (HttpContext c) =>
        {
            if (!Sess(c)!.IsLocal) return LocalOnly();
            var name = J.Str(await Body(c), "name") ?? "";
            try
            {
                _refresher.Stop();
                await Backups.RestoreAsync(name);
                var started = !string.IsNullOrEmpty(_settings.Current.PlexTokenProtected) && _refresher.Start(false);
                return Results.Json(new { ok = true, refreshing = started });
            }
            catch (InvalidOperationException e) { return Results.Json(new { error = e.Message }, statusCode: 400); }
        });

        // ---------- 2.3.0: "This match is right" {on: true|false}
        foreach (var kind in new[] { "shows", "movies" })
        {
            var isMovie = kind == "movies";
            app.MapPost($"/api/{kind}/{{key}}/confirm", async (string key, HttpContext c) =>
            {
                var d = _store.Data; var on = (await Body(c))?["on"] is JsonValue v && v.TryGetValue<bool>(out var o) ? o : true;
                string? sig;
                if (isMovie) { var m = d.Movies.FirstOrDefault(x => x.Key == key); if (m == null) return Results.NotFound(); sig = Analysis.MatchSig(m); }
                else { var sh = d.Shows.FirstOrDefault(x => x.Key == key); if (sh == null) return Results.NotFound(); sig = Analysis.MatchSig(sh); }
                if (on && sig == null) return Results.Json(new { error = "There's no match to confirm yet." }, statusCode: 400);
                _store.SetConfirmed(isMovie, key, on ? sig : null);
                return Results.Json(new { ok = true });
            });
        }

        // ---------- 2.3.2: "No listing exists" (movies and shows with no match anywhere)
        foreach (var kind in new[] { "movies", "shows" })
        {
            var isMovie = kind == "movies";
            app.MapPost($"/api/{kind}/{{key}}/nolisting", async (string key, HttpContext c) =>
            {
                var d = _store.Data; var on = (await Body(c))?["on"] is JsonValue v && v.TryGetValue<bool>(out var o) ? o : true;
                string sig;
                if (isMovie)
                {
                    var m = d.Movies.FirstOrDefault(x => x.Key == key); if (m == null) return Results.NotFound();
                    if (on && m.TmdbId != null) return Results.Json(new { error = "This movie has a TMDB match, so it has a listing." }, statusCode: 400);
                    sig = Refresher.MovieMatchKey(m, d);
                }
                else
                {
                    var s = d.Shows.FirstOrDefault(x => x.Key == key); if (s == null) return Results.NotFound();
                    if (on && s.Episodes.Count > 0) return Results.Json(new { error = "This show has an episode list, so it has a listing." }, statusCode: 400);
                    sig = Refresher.MatchKey(s, d);
                }
                _store.SetNoListing(isMovie, key, on ? sig : null);
                return Results.Json(new { ok = true });
            });
        }

        // ---------- 2.3.0: Advanced search: one row per file
        app.MapGet("/api/files", (HttpContext c) => FileSearch.Run(_store.Data, c.Request.Query, MapPath));
        app.MapPost("/api/files/open", async (HttpContext c) =>
        {
            if (!Sess(c)!.IsLocal) return LocalOnly();
            var p = J.Str(await Body(c), "path");
            if (p == null || !FileSearch.Known(_store.Data, p)) return Results.NotFound();
            var local = MapPath(p);
            if (!File.Exists(local)) return Results.Json(new { error = $"Can't find {local} on this PC. Check Path mapping in Settings." }, statusCode: 404);
            return _bridge.ShowFile(local) ? Results.Json(new { ok = true }) : Results.Json(new { error = "Couldn't open File Explorer." }, statusCode: 500);
        });

        app.MapGet("/api/settings", (HttpContext c) =>
        {
            var s = Sess(c)!; var cfg = _settings.Current; var cert = _certs.Current();
            return Results.Json(new
            {
                canEdit = s.IsLocal,
                plexUrl = cfg.PlexUrl, hasPlexToken = cfg.PlexTokenProtected.Length > 0, hasTmdbKey = cfg.TmdbKeyProtected.Length > 0,
                hasTvdbKey = cfg.TvdbKeyProtected.Length > 0, hasTvdbPin = cfg.TvdbPinProtected.Length > 0,
                port = cfg.Port, lanEnabled = cfg.LanEnabled, lanRunning = LanRunning, lanError = LanError, lanUrls = LanUrls(),
                passwordSet = cfg.PasswordHash != null, rememberDays = cfg.RememberDays, refreshHours = cfg.RefreshHours, episodeSource = cfg.EpisodeSource,
                movieMissingAfterDays = cfg.MovieMissingAfterDays, keepInTray = cfg.KeepInTray, startWithWindows = cfg.StartWithWindows,
                desktopTheme = cfg.DesktopTheme, pathMaps = cfg.PathMaps.Select(m => new { plex = m.Plex, local = m.Local }),
                firewall = s.IsLocal ? _bridge.FirewallStatus() : null,
                cert = cert == null ? null : new { thumbprint = cert.Thumbprint, expires = cert.NotAfter.ToString("yyyy-MM-dd"), subject = cert.Subject }
            });
        });

        app.MapPost("/api/settings", async (HttpContext c) =>
        {
            if (!Sess(c)!.IsLocal) return LocalOnly();
            var b = await Body(c) ?? new JsonObject();
            string? Str(string k) => b[k] is JsonValue v && v.TryGetValue<string>(out var x) ? x : null;
            int? Int(string k) => b[k] is JsonValue v && v.TryGetValue<int>(out var x) ? x : null;
            bool? Bool(string k) => b[k] is JsonValue v && v.TryGetValue<bool>(out var x) ? x : null;

            var url = Str("plexUrl")?.Trim();
            if (url != null && !(Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == "http" || u.Scheme == "https")))
                return Results.Json(new { error = "Plex address must look like http://192.168.1.201:32400" }, statusCode: 400);
            var port = Int("port");
            if (port is < 1024 or > 65535) return Results.Json(new { error = "Port must be between 1024 and 65535." }, statusCode: 400);
            var src = Str("episodeSource");
            if (src != null && src is not ("Auto" or "TVMaze" or "TMDB")) return Results.Json(new { error = "Unknown episode source." }, statusCode: 400);
            var theme = Str("desktopTheme");
            if (theme != null && theme is not ("System" or "Light" or "Dark")) return Results.BadRequest();

            List<string>? excludedLibs = null;
            if (b["excludedLibraries"] is JsonArray ea)
            {
                excludedLibs = ea.Select(e => e is JsonValue v && v.TryGetValue<string>(out var id) ? id : null)
                    .Where(id => id is { Length: > 0 and <= 20 } && id.All(char.IsLetterOrDigit)).Cast<string>().Distinct().ToList();
                if (excludedLibs.Count > 200) return Results.Json(new { error = "Too many libraries." }, statusCode: 400);
            }
            List<PathMap>? maps = null;
            if (b["pathMaps"] is JsonArray pa)
            {
                maps = new();
                foreach (var e in pa)
                {
                    var pl = (e?["plex"] is JsonValue a && a.TryGetValue<string>(out var x) ? x : "").Trim();
                    var lo = (e?["local"] is JsonValue d && d.TryGetValue<string>(out var y) ? y : "").Trim();
                    if (pl.Length == 0 && lo.Length == 0) continue;
                    if (pl.Length == 0 || lo.Length == 0 || pl.Length > 400 || lo.Length > 400)
                        return Results.Json(new { error = "Each path mapping needs both a Plex path and a path on this PC." }, statusCode: 400);
                    maps.Add(new PathMap { Plex = pl, Local = lo });
                }
                if (maps.Count > 50) return Results.Json(new { error = "Too many path mappings." }, statusCode: 400);
            }
            var before = _settings.Current;
            _settings.Update(s =>
            {
                if (maps != null) s.PathMaps = maps;
                if (excludedLibs != null) s.ExcludedLibraries = excludedLibs;
                if (url != null) s.PlexUrl = url.TrimEnd('/');
                if (Str("plexToken") is { Length: > 0 } tok) _settings.SetPlexToken(s, tok);
                if (Str("tmdbKey") is { Length: > 0 } key) _settings.SetTmdbKey(s, key);
                if (Str("tvdbKey") is { Length: > 0 } tk) _settings.SetTvdbKey(s, tk);
                if (Str("tvdbPin") is { Length: > 0 } tp) _settings.SetTvdbPin(s, tp);
                if (Bool("clearTvdb") == true) { s.TvdbKeyProtected = ""; s.TvdbPinProtected = ""; }
                if (port != null) s.Port = port.Value;
                if (Bool("lanEnabled") is bool lan) s.LanEnabled = lan;
                if (Int("refreshHours") is int rh) s.RefreshHours = Math.Clamp(rh, 1, 168);
                if (Int("rememberDays") is int rd) s.RememberDays = Math.Clamp(rd, 1, 365);
                if (src != null) s.EpisodeSource = src;
                if (Int("movieMissingAfterDays") is int md) s.MovieMissingAfterDays = Math.Clamp(md, 0, 3650);
                if (Bool("keepInTray") is bool kt) s.KeepInTray = kt;
                if (Bool("startWithWindows") is bool sw) s.StartWithWindows = sw;
                if (theme != null) s.DesktopTheme = theme;
            });
            var now = _settings.Current;
            if (now.StartWithWindows != before.StartWithWindows) try { _bridge.SetStartWithWindows(now.StartWithWindows); } catch { }
            if (now.TvdbKeyProtected != before.TvdbKeyProtected || now.TvdbPinProtected != before.TvdbPinProtected) TvdbClient.ForgetToken();
            if (now.EpisodeSource != before.EpisodeSource || now.TvdbKeyProtected != before.TvdbKeyProtected) { var d = LibraryStore.Clone(_store.Data); foreach (var s in d.Shows) s.MetaFetchedUtc = null; _store.Publish(d); }
            // Library choices changed: refresh now so unticked libraries drop out (and ticked ones come back) right away.
            bool libsChanged = !now.ExcludedLibraries.OrderBy(x => x).SequenceEqual(before.ExcludedLibraries.OrderBy(x => x));
            if (libsChanged && !_refresher.Status.Running) _refresher.Start(false);
            bool restart = now.Port != before.Port || now.LanEnabled != before.LanEnabled;
            if (restart) _ = Task.Run(async () => { await Task.Delay(700); try { await RestartAsync(); } catch (Exception e) { _log.Write("Restart failed: " + e); } });
            _log.Write("Settings changed in the Blockbustarr window.");
            return Results.Json(new { ok = true, restart, refreshing = libsChanged });
        });

        app.MapPost("/api/password", async (HttpContext c) =>
        {
            var s = Sess(c)!;
            if (!s.IsLocal) return LocalOnly();
            var pw = (await Body(c))?["password"]?.GetValue<string>();
            if (PasswordHasher.Problem(pw) is string p) return Results.Json(new { error = p }, statusCode: 400);
            var hash = await Task.Run(() => PasswordHasher.Hash(pw!));
            _settings.Update(x => x.PasswordHash = hash);
            var n = _sessions.RemoveRemote(null);
            _audit.Add("this PC", true, $"password changed; {n} other session(s) signed out");
            return Results.Json(new { ok = true, signedOut = n });
        });

        app.MapGet("/api/security", (HttpContext c) =>
        {
            if (!Sess(c)!.IsLocal) return LocalOnly();
            return Results.Json(new
            {
                sessions = _sessions.Remote().Select(s => new { ip = s.Ip, agent = s.Agent, created = s.CreatedUtc, lastSeen = s.LastSeenUtc, remember = s.Remember, expires = s.ExpiresUtc }),
                events = _audit.Recent().Select(e => new { time = e.Utc, ip = e.Ip, ok = e.Ok, note = e.Note })
            });
        });
        app.MapPost("/api/security/signout-all", (HttpContext c) =>
        {
            if (!Sess(c)!.IsLocal) return LocalOnly();
            var n = _sessions.RemoveRemote(null);
            _audit.Add("this PC", true, $"signed out {n} session(s)");
            return Results.Json(new { ok = true, signedOut = n });
        });

        app.MapPost("/api/firewall", async (HttpContext c) =>
        {
            if (!Sess(c)!.IsLocal) return LocalOnly();
            var ok = await _bridge.AllowFirewallAsync();
            return Results.Json(new { ok, firewall = _bridge.FirewallStatus() });
        });
        app.MapPost("/api/open-browser", (HttpContext c) =>
        {
            if (!Sess(c)!.IsLocal) return LocalOnly();
            _bridge.OpenInBrowser($"https://localhost:{_settings.Current.Port}/");
            return Results.Json(new { ok = true });
        });

        app.MapPost("/api/test/plex", async (HttpContext c) =>
        {
            if (!Sess(c)!.IsLocal) return LocalOnly();
            var b = await Body(c);
            var url = b?["plexUrl"]?.GetValue<string>() is { Length: > 0 } x ? x : _settings.Current.PlexUrl;
            var tok = b?["plexToken"]?.GetValue<string>() is { Length: > 0 } y ? y : _settings.PlexToken;
            if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || (u.Scheme != "http" && u.Scheme != "https")) return Results.Json(new { error = "Bad address." }, statusCode: 400);
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                var p = new PlexClient(_http, url, tok);
                var name = await p.ServerNameAsync(cts.Token);
                var secs = await p.SectionsAsync(cts.Token);
                return Results.Json(new { ok = true, message = $"Connected to {name}: {secs.Count(s => s.Type == "show")} TV and {secs.Count(s => s.Type == "movie")} movie libraries." });
            }
            catch (Exception e) { return Results.Json(new { ok = false, message = e.GetBaseException().Message }); }
        });
        // Plex movie and TV libraries, for the "which libraries count" checkboxes in Settings (local only).
        app.MapGet("/api/libraries", async (HttpContext c) =>
        {
            if (!Sess(c)!.IsLocal) return LocalOnly();
            if (string.IsNullOrEmpty(_settings.PlexToken)) return Results.Json(new { error = "Connect to Plex first." }, statusCode: 400);
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                var secs = await new PlexClient(_http, _settings.Current.PlexUrl, _settings.PlexToken).SectionsAsync(cts.Token);
                var ex = _settings.Current.ExcludedLibraries.ToHashSet();
                return Results.Json(new
                {
                    libraries = secs.Where(x => x.Type is "show" or "movie").OrderBy(x => x.Type).ThenBy(x => x.Title, StringComparer.OrdinalIgnoreCase)
                        .Select(x => new { id = x.Key, title = x.Title, type = x.Type, included = !ex.Contains(x.Key) })
                });
            }
            catch (Exception e) { return Results.Json(new { error = "Couldn't reach Plex: " + e.GetBaseException().Message }, statusCode: 502); }
        });
        app.MapPost("/api/test/tvdb", async (HttpContext c) =>
        {
            if (!Sess(c)!.IsLocal) return LocalOnly();
            var b = await Body(c);
            var key = b?["tvdbKey"]?.GetValue<string>() is { Length: > 0 } k ? k : _settings.TvdbKey;
            var pin = b?["tvdbPin"]?.GetValue<string>() is { Length: > 0 } p ? p : _settings.TvdbPin;
            if (key.Length == 0) return Results.Json(new { ok = false, message = "Enter the TVDB API key first." });
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                var tv = _tvdbApiBase == null ? new TvdbClient(_http, key, pin) : new TvdbClient(_http, key, pin, _tvdbApiBase);
                await tv.TestAsync(cts.Token);
                return Results.Json(new { ok = true, message = "TVDB sign-in works." });
            }
            catch (Exception e) { return Results.Json(new { ok = false, message = e.GetBaseException().Message }); }
        });
        app.MapPost("/api/test/tmdb", async (HttpContext c) =>
        {
            if (!Sess(c)!.IsLocal) return LocalOnly();
            var key = (await Body(c))?["tmdbKey"]?.GetValue<string>() is { Length: > 0 } k ? k : _settings.TmdbKey;
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                var ok = await new TmdbClient(_http, key).TestAsync(cts.Token);
                return Results.Json(new { ok, message = ok ? "TMDB key works." : "TMDB didn't accept that key." });
            }
            catch (Exception e) { return Results.Json(new { ok = false, message = e.GetBaseException().Message }); }
        });
    }

    TvMazeClient _refresherTvMaze() => _tvmazeApiBase == null ? new TvMazeClient(_http) : new TvMazeClient(_http, _tvmazeApiBase);
    TvdbClient _refresherTvdb() => _tvdbApiBase == null ? new TvdbClient(_http, _settings.TvdbKey, _settings.TvdbPin) : new TvdbClient(_http, _settings.TvdbKey, _settings.TvdbPin, _tvdbApiBase);
    UpcomingService? _up; readonly object _upLock = new();
    UpcomingService Up
    {
        get
        {
            lock (_upLock)
            {
                if (_up != null) return _up;
                _up = new UpcomingService(_store.Folder, _refresherTmdb, _log);
                _up.Fetched += () => _store.UpdateWatchDates(w => _up.Find(w.Kind, w.Id) is UpItem i ? UpcomingService.ToWatch(i) : null);
                return _up;
            }
        }
    }

    // 2.2.0: TMDB details for movies you don't have (missing-movie pages), kept for a day unless refreshed.
    readonly System.Collections.Concurrent.ConcurrentDictionary<int, (DateTime At, JsonObject D)> _tmdbMovies = new();
    async Task<JsonObject?> TmdbMovieAsync(int id, bool fresh, CancellationToken ct)
    {
        if (!fresh && _tmdbMovies.TryGetValue(id, out var c) && DateTime.UtcNow - c.At < TimeSpan.FromHours(24)) return c.D;
        var tm = _refresherTmdb();
        if (!tm.Enabled) return null;
        var n = await tm.RawAsync($"/movie/{id}?language=en-US&append_to_response=release_dates", ct);
        if (n == null) return null;
        var (th, dg, dc) = UpcomingService.ReleaseDates(n);
        var col = n["belongs_to_collection"] as JsonObject;
        var title = J.Str(n, "title") ?? J.Str(n, "original_title") ?? "?";
        var orig = J.Str(n, "original_title");
        var rd = J.Str(n, "release_date");
        var d = new JsonObject
        {
            ["title"] = title, ["original"] = orig != null && !string.Equals(orig, title, StringComparison.OrdinalIgnoreCase) ? orig : null,
            ["year"] = UpcomingService.FirstYear(n), ["runtime"] = J.Int(n, "runtime") is int rt && rt > 0 ? rt : null,
            ["overview"] = J.Str(n, "overview"), ["poster"] = Analysis.TmdbImg(J.Str(n, "poster_path")), ["imdb"] = J.Str(n, "imdb_id"),
            ["status"] = J.Str(n, "status"), ["theatrical"] = th, ["digital"] = dg, ["disc"] = dc,
            ["genres"] = new JsonArray(J.Arr(n, "genres").Select(g => J.Str(g, "name")).Where(g => g != null).Select(g => (JsonNode)JsonValue.Create(g)!).ToArray()),
            ["colId"] = J.Int(col, "id"), ["colName"] = col == null ? null : J.Str(col, "name")
        };
        _tmdbMovies[id] = (DateTime.UtcNow, d);
        return d;
    }

    readonly System.Collections.Concurrent.ConcurrentDictionary<int, (DateTime At, JsonObject D)> _tmdbShows = new();
    /// <summary>2.5.0: TMDB TV details for the show page of a show you don't track (cached a day).</summary>
    async Task<JsonObject?> TmdbShowAsync(int id, bool fresh, CancellationToken ct)
    {
        if (!fresh && _tmdbShows.TryGetValue(id, out var c) && DateTime.UtcNow - c.At < TimeSpan.FromHours(24)) return (JsonObject)c.D.DeepClone();
        var tm = _refresherTmdb();
        if (!tm.Enabled) return null;
        var n = await tm.RawAsync($"/tv/{id}?language=en-US&append_to_response=external_ids", ct);
        if (n == null) return null;
        var title = J.Str(n, "name") ?? J.Str(n, "original_name") ?? "?";
        var orig = J.Str(n, "original_name");
        var first = J.Date(J.Str(n, "first_air_date"));
        JsonObject? Ep(JsonNode? e) => e == null ? null : new JsonObject
        {
            ["s"] = J.Int(e, "season_number"), ["e"] = J.Int(e, "episode_number"), ["air"] = J.Date(J.Str(e, "air_date")), ["title"] = J.Str(e, "name")
        };
        var d = new JsonObject
        {
            ["title"] = title, ["original"] = orig != null && !string.Equals(orig, title, StringComparison.OrdinalIgnoreCase) ? orig : null,
            ["year"] = first is { Length: >= 4 } ? int.Parse(first[..4]) : null, ["firstAir"] = first, ["lastAir"] = J.Date(J.Str(n, "last_air_date")),
            ["overview"] = J.Str(n, "overview"), ["poster"] = Analysis.TmdbImg(J.Str(n, "poster_path")), ["status"] = J.Str(n, "status"),
            ["network"] = J.Arr(n, "networks").Select(x => J.Str(x, "name")).FirstOrDefault(x => x != null),
            ["genres"] = new JsonArray(J.Arr(n, "genres").Select(g => J.Str(g, "name")).Where(g => g != null).Select(g => (JsonNode)JsonValue.Create(g)!).ToArray()),
            ["seasonsCount"] = J.Int(n, "number_of_seasons"), ["episodesCount"] = J.Int(n, "number_of_episodes"),
            ["next"] = Ep(n["next_episode_to_air"]), ["last"] = Ep(n["last_episode_to_air"]),
            ["seasons"] = new JsonArray(J.Arr(n, "seasons").Where(s => J.Int(s, "season_number") is >= 0)
                .OrderBy(s => J.Int(s, "season_number") == 0 ? int.MaxValue : J.Int(s, "season_number"))
                .Select(s => (JsonNode)new JsonObject { ["season"] = J.Int(s, "season_number"), ["name"] = J.Str(s, "name"), ["episodes"] = J.Int(s, "episode_count"), ["air"] = J.Date(J.Str(s, "air_date")) }).ToArray()),
            ["imdb"] = J.Str(n["external_ids"], "imdb_id"), ["tvdb"] = J.Str(n["external_ids"], "tvdb_id")
        };
        _tmdbShows[id] = (DateTime.UtcNow, d);
        return (JsonObject)d.DeepClone();
    }

    object TmdbMovieJson(int id, JsonObject? det, string? error)
    {
        var d = _store.Data; var today = Analysis.Today(); var wait = Math.Clamp(_settings.Current.MovieMissingAfterDays, 0, 3650);
        var owned = d.Movies.Where(m => m.TmdbId != null).Select(m => m.TmdbId!.Value).ToHashSet();
        var cols = d.Collections.Values.Where(c => c.Parts.Any(p => p.TmdbId == id)).Select(c =>
        {
            var p = c.Parts.First(x => x.TmdbId == id);
            return new { id = c.Id, name = c.Name, monitored = !d.UnmonitoredCollections.Contains(c.Id), state = Analysis.PartState(p, owned, today, wait, Analysis.Ignored(d, c.Id)), part = p };
        }).ToList();
        var part = cols.FirstOrDefault()?.part;
        return new
        {
            id, owned = (string?)null, error,
            title = det?["title"]?.ToString() ?? part?.Title ?? $"TMDB {id}", original = det?["original"]?.ToString(),
            year = det?["year"]?.GetValue<int>() ?? (part?.Release is { Length: >= 4 } r ? int.Parse(r[..4]) : null),
            runtime = det?["runtime"]?.GetValue<int>(), overview = det?["overview"]?.ToString(),
            poster = det?["poster"]?.ToString() ?? Analysis.TmdbImg(part?.Poster), imdb = det?["imdb"]?.ToString(), status = det?["status"]?.ToString(),
            theatrical = det?["theatrical"]?.ToString() ?? part?.Release, digital = det?["digital"]?.ToString(), disc = det?["disc"]?.ToString(),
            genres = det?["genres"]?.AsArray().Select(g => g!.ToString()).ToList() ?? new List<string>(),
            collections = cols.Select(c => new { c.id, c.name, c.monitored, c.state }).ToList(),
            watching = d.Watching.Any(w => w.Kind == "movie" && w.Id == id)
        };
    }

    static object UpJson(UpItem i, LibraryData d) => new
    {
        kind = i.Kind, id = i.Id, title = i.Title, original = i.Original, lang = i.Lang, year = i.Year, poster = Analysis.TmdbImg(i.Poster),
        overview = i.Overview, genres = i.Genres, pop = i.Pop, services = i.Services, network = i.Network, date = i.Date, dateKind = i.DateKind,
        theatrical = i.Theatrical, digital = i.Digital, disc = i.Disc,
        watching = d.Watching.Any(w => w.Kind == i.Kind && w.Id == i.Id), hidden = d.UpcomingHidden.Contains($"{i.Kind}:{i.Id}")
    };

    TmdbClient _refresherTmdb() => _tmdbApiBase == null ? new TmdbClient(_http, _settings.TmdbKey) : new TmdbClient(_http, _settings.TmdbKey, _tmdbApiBase);

    static string? ProxyPoster(string? url)
    {
        if (url == null) return null;
        if (url.StartsWith("/img/")) return url;
        const string tvm = "https://static.tvmaze.com/";
        const string tvdbArt = "https://artworks.thetvdb.com/";
        return url.StartsWith(tvm) ? "/img/tvmaze/" + url[tvm.Length..] : url.StartsWith(tvdbArt) ? "/img/tvdb/" + url[tvdbArt.Length..] : null;
    }

    static IResult RefreshResult(string r) => r switch
    {
        "ok" => Results.Json(new { ok = true }),
        _ when r.StartsWith("moved:") => Results.Json(new { ok = true, key = r[6..] }),
        "busy" => Results.Json(new { error = "A full refresh is running. Try again when it finishes." }, statusCode: 409),
        _ => Results.Json(new { error = r }, statusCode: 502)
    };

    static IResult LocalOnly() => Results.Json(new { error = "This can only be changed in the Blockbustarr window on the server PC." }, statusCode: 403);

    static void SetCookie(HttpContext c, Session s, bool secure) =>
        c.Response.Cookies.Append(CookieName, s.Id, new CookieOptions
        {
            HttpOnly = true, Secure = secure, SameSite = SameSiteMode.Strict, Path = "/", IsEssential = true,
            Expires = s.Remember && s.ExpiresUtc is DateTime e ? new DateTimeOffset(e) : null   // otherwise ends with the browser
        });

    static async Task<JsonObject?> Body(HttpContext c)
    {
        try
        {
            if (c.Request.ContentType?.StartsWith("application/json") != true) return null;
            return JsonNode.Parse(await new StreamReader(c.Request.Body).ReadToEndAsync()) as JsonObject;
        }
        catch { return null; }
    }

    // 2.3.5: a failed poster is never remembered by the window (no-store), so it's asked for again next time; when a
    // fetch fails, the last poster saved for that item is shown (even past 14 days, even from before its art changed).
    async Task<IResult> CachedImage(HttpContext c, string file, Func<CancellationToken, Task<byte[]?>> fetch, string? olderCopies = null)
    {
        if (File.Exists(file) && File.GetLastWriteTimeUtc(file) > DateTime.UtcNow.AddDays(-14))
            return Good(Results.File(file, ImageType(file)));
        IResult Good(IResult r) { c.Response.Headers.CacheControl = "private, max-age=86400"; return r; }
        IResult Fallback()
        {
            var old = File.Exists(file) ? file : olderCopies == null ? null
                : Directory.EnumerateFiles(_posterDir, olderCopies).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
            if (old != null) { c.Response.Headers.CacheControl = "no-cache"; return Results.File(old, ImageType(old)); }
            c.Response.Headers.CacheControl = "no-store";
            return Results.NotFound();
        }
        try { await _imgGate.WaitAsync(c.RequestAborted); } catch { return Fallback(); }
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(c.RequestAborted); cts.CancelAfter(TimeSpan.FromSeconds(60));
            var bytes = await fetch(cts.Token);
            if (bytes == null || bytes.Length == 0) return Fallback();
            await File.WriteAllBytesAsync(file, bytes);
            return Good(Results.Bytes(bytes, ImageType(bytes)));
        }
        catch { return Fallback(); }
        finally { _imgGate.Release(); }
    }

    static string ImageType(byte[] b) => b.Length > 3 && b[0] == 0x89 && b[1] == 0x50 ? "image/png" : b.Length > 11 && b[8] == 'W' && b[9] == 'E' && b[10] == 'B' ? "image/webp" : "image/jpeg";
    static string ImageType(string file)
    {
        try { using var f = File.OpenRead(file); var b = new byte[12]; var n = f.Read(b, 0, 12); return ImageType(b[..n]); }
        catch { return "image/jpeg"; }
    }

    static byte[] Resource(string name)
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("www/" + name) ?? throw new FileNotFoundException(name);
        using var m = new MemoryStream(); s.CopyTo(m); return m.ToArray();
    }

    public async ValueTask DisposeAsync()
    {
        _timer?.Dispose();
        _sessions.Flush();
        _refresher.Stop();
        if (_app != null) { try { await _app.StopAsync(); await _app.DisposeAsync(); } catch { } }
    }
}
