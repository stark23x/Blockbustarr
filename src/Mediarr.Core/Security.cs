using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Mediarr.Core;

/// <summary>PBKDF2-SHA256, 600,000 rounds, random 16-byte salt. Only the hash is stored.</summary>
public static class PasswordHasher
{
    const int Rounds = 600_000;
    public const int MinLength = 10;

    public static string Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var h = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, Rounds, HashAlgorithmName.SHA256, 32);
        return $"pbkdf2-sha256${Rounds}${Convert.ToBase64String(salt)}${Convert.ToBase64String(h)}";
    }

    public static bool Verify(string password, string? stored)
    {
        if (string.IsNullOrEmpty(stored)) return false;
        var p = stored.Split('$');
        if (p.Length != 4 || p[0] != "pbkdf2-sha256" || !int.TryParse(p[1], out var rounds)) return false;
        try
        {
            var salt = Convert.FromBase64String(p[2]); var want = Convert.FromBase64String(p[3]);
            var got = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password ?? ""), salt, rounds, HashAlgorithmName.SHA256, want.Length);
            return CryptographicOperations.FixedTimeEquals(got, want);
        }
        catch { return false; }
    }

    public static string? Problem(string? pw) =>
        string.IsNullOrEmpty(pw) || pw.Length < MinLength ? $"Use at least {MinLength} characters."
        : pw.Length > 256 ? "That's too long." : null;
}

public sealed class Session
{
    public string Id { get; set; } = "";              // the cookie token — only known right after sign-in, never saved
    public string Hash { get; set; } = "";            // SHA-256 of the token; this is what's stored and looked up
    public bool IsLocal { get; set; }                 // the Mediarr window on this PC
    public bool Remember { get; set; }                // "Keep me signed in": survives restarts and idle time
    public string Ip { get; set; } = "";
    public string? Agent { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime LastSeenUtc { get; set; } = DateTime.UtcNow;
    public DateTime? ExpiresUtc { get; set; }         // remembered sessions only (sliding)
}

/// <summary>Sessions with random 256-bit tokens, looked up by their SHA-256 hash.
/// Normal: idle 12 h, max 14 days, gone when Mediarr restarts.
/// Remembered ("Keep me signed in"): last N days since last use and survive restarts; saved to sessions.json as hashes only,
/// so the file can't be used to sign in.</summary>
public sealed class SessionStore
{
    readonly ConcurrentDictionary<string, Session> _s = new();
    readonly string? _file; readonly object _io = new();
    DateTime _lastSave = DateTime.MinValue;
    public static readonly TimeSpan Idle = TimeSpan.FromHours(12), Max = TimeSpan.FromDays(14);
    public Func<int> RememberDays { get; set; } = () => 30;

    public SessionStore(string? folder = null)
    {
        if (folder == null) return;
        _file = Path.Combine(folder, "sessions.json");
        try
        {
            if (File.Exists(_file))
                foreach (var x in System.Text.Json.JsonSerializer.Deserialize<List<Session>>(File.ReadAllText(_file)) ?? new())
                    if (x.Remember && !x.IsLocal && x.ExpiresUtc > DateTime.UtcNow && x.Hash.Length == 64) _s[x.Hash] = x;
        }
        catch { }
    }

    static string H(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    public Session Create(bool local, string ip, string? agent, bool remember = false)
    {
        var id = Base64Url(RandomNumberGenerator.GetBytes(32));
        var s = new Session
        {
            Id = id, Hash = H(id), IsLocal = local, Remember = remember && !local, Ip = ip, Agent = agent?.Length > 200 ? agent[..200] : agent
        };
        if (s.Remember) s.ExpiresUtc = DateTime.UtcNow.AddDays(Math.Clamp(RememberDays(), 1, 365));
        _s[s.Hash] = s;
        if (s.Remember) Save(true);
        return s;
    }

    public Session? Get(string? id)
    {
        if (string.IsNullOrEmpty(id) || id.Length > 100) return null;
        var key = H(id);
        if (!_s.TryGetValue(key, out var s)) return null;
        var now = DateTime.UtcNow;
        if (s.Remember)
        {
            if (s.ExpiresUtc <= now) { Remove(key, true); return null; }
            s.ExpiresUtc = now.AddDays(Math.Clamp(RememberDays(), 1, 365));   // sliding: stays signed in while used
        }
        else if (now - s.LastSeenUtc > Idle || now - s.CreatedUtc > Max) { _s.TryRemove(key, out _); return null; }
        s.LastSeenUtc = now;
        if (s.Remember) Save(false);
        return s;
    }

    public void Remove(string? token) { if (token != null) Remove(H(token), true); }
    void Remove(string hash, bool save) { if (_s.TryRemove(hash, out var s) && s.Remember && save) Save(true); }

    public int RemoveRemote(string? keepHash)
    {
        int n = 0;
        foreach (var k in _s.Where(x => !x.Value.IsLocal && x.Key != keepHash).Select(x => x.Key).ToList()) if (_s.TryRemove(k, out _)) n++;
        Save(true);
        return n;
    }

    public List<Session> Remote() => _s.Values
        .Where(s => !s.IsLocal && (s.Remember ? s.ExpiresUtc > DateTime.UtcNow : DateTime.UtcNow - s.LastSeenUtc <= Idle))
        .OrderByDescending(s => s.LastSeenUtc).ToList();

    /// <summary>Writes remembered sessions (hashes only). Routine "last seen" updates are written at most every 10 minutes.</summary>
    void Save(bool now)
    {
        if (_file == null) return;
        lock (_io)
        {
            if (!now && DateTime.UtcNow - _lastSave < TimeSpan.FromMinutes(10)) return;
            _lastSave = DateTime.UtcNow;
            try
            {
                var list = _s.Values.Where(x => x.Remember && !x.IsLocal && x.ExpiresUtc > DateTime.UtcNow)
                    .Select(x => new Session { Hash = x.Hash, Remember = true, Ip = x.Ip, Agent = x.Agent, CreatedUtc = x.CreatedUtc, LastSeenUtc = x.LastSeenUtc, ExpiresUtc = x.ExpiresUtc })
                    .ToList();
                var tmp = _file + ".tmp";
                File.WriteAllText(tmp, System.Text.Json.JsonSerializer.Serialize(list));
                File.Move(tmp, _file, true);
            }
            catch { }
        }
    }

    public void Flush() => Save(true);

    public static string Base64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

/// <summary>5 wrong passwords from one address locks that address for 15 minutes; 20 wrong passwords from anywhere locks all sign-ins for 15 minutes.</summary>
public sealed class LoginThrottle
{
    readonly object _lock = new();
    readonly Dictionary<string, (int Fails, DateTime First, DateTime? Until)> _ip = new();
    readonly Queue<DateTime> _all = new();
    DateTime? _globalUntil;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(15);
    public const int PerIp = 5, Global = 20;

    public TimeSpan? Blocked(string ip)
    {
        lock (_lock)
        {
            var now = DateTime.UtcNow;
            if (_globalUntil > now) return _globalUntil - now;
            if (_ip.TryGetValue(ip, out var e) && e.Until > now) return e.Until - now;
            return null;
        }
    }

    public void Fail(string ip)
    {
        lock (_lock)
        {
            var now = DateTime.UtcNow;
            var e = _ip.TryGetValue(ip, out var x) && now - x.First < Window ? x : (0, now, null);
            e.Fails++;
            if (e.Fails >= PerIp) e.Until = now + Window;
            _ip[ip] = e;
            _all.Enqueue(now);
            while (_all.Count > 0 && now - _all.Peek() > Window) _all.Dequeue();
            if (_all.Count >= Global) _globalUntil = now + Window;
        }
    }

    public void Success(string ip) { lock (_lock) _ip.Remove(ip); }
}

public sealed record SignInEvent(DateTime Utc, string Ip, bool Ok, string Note);

public sealed class AuditLog
{
    readonly LinkedList<SignInEvent> _e = new(); readonly object _lock = new(); readonly Log _log;
    public AuditLog(Log log) => _log = log;
    public void Add(string ip, bool ok, string note)
    {
        lock (_lock) { _e.AddFirst(new SignInEvent(DateTime.UtcNow, ip, ok, note)); while (_e.Count > 50) _e.RemoveLast(); }
        _log.Write($"Sign-in {(ok ? "OK" : "FAILED")} from {ip}: {note}");
    }
    public List<SignInEvent> Recent() { lock (_lock) return _e.ToList(); }
}

/// <summary>Self-signed HTTPS certificate for this PC's name and LAN addresses. On Windows it lives in the current user's
/// certificate store with a non-exportable private key. It's replaced when the PC's name or addresses change.</summary>
public sealed class CertManager
{
    readonly SettingsStore _settings; readonly Log _log;
    public CertManager(SettingsStore s, Log log) { _settings = s; _log = log; }

    public static string HostName => Dns.GetHostName();

    public static List<IPAddress> LanAddresses() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses.Select(a => a.Address))
            .Where(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a) && !a.ToString().StartsWith("169.254."))
            .Distinct().ToList();

    public X509Certificate2 GetOrCreate()
    {
        var hosts = new[] { HostName, "localhost" };
        var ips = LanAddresses().Append(IPAddress.Loopback).ToList();
        var existing = Load(_settings.Current.CertThumbprint);
        if (existing != null && Covers(existing, hosts, ips) && existing.NotAfter > DateTime.Now.AddDays(30)) return existing;
        if (existing != null) _log.Write("HTTPS certificate no longer matches this PC's name/addresses; making a new one.");
        var cert = Create(hosts, ips);
        var stored = Store(cert, existing);
        _settings.Update(s => s.CertThumbprint = stored.Thumbprint);
        return stored;
    }

    public X509Certificate2? Current() => Load(_settings.Current.CertThumbprint);

    static bool Covers(X509Certificate2 c, string[] hosts, List<IPAddress> ips)
    {
        var san = c.Extensions.OfType<X509SubjectAlternativeNameExtension>().FirstOrDefault();
        if (san == null) return false;
        var dns = san.EnumerateDnsNames().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var have = san.EnumerateIPAddresses().ToHashSet();
        return hosts.All(dns.Contains) && ips.All(have.Contains);
    }

    static X509Certificate2 Create(string[] hosts, List<IPAddress> ips)
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest($"CN=Blockbustarr on {hosts[0]}, O=Blockbustarr", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        foreach (var h in hosts) san.AddDnsName(h);
        foreach (var ip in ips) san.AddIpAddress(ip);
        req.CertificateExtensions.Add(san.Build());
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));
        req.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(req.PublicKey, false));
        return req.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddYears(5));
    }

    static readonly Dictionary<string, X509Certificate2> Memory = new();   // non-Windows (tests)

    static X509Certificate2 Store(X509Certificate2 cert, X509Certificate2? old)
    {
        if (!OperatingSystem.IsWindows()) { Memory[cert.Thumbprint] = cert; return cert; }
        var pfx = cert.Export(X509ContentType.Pkcs12);
        // Imported without the Exportable flag: Windows keeps the private key and won't hand it out again.
        var imported = X509CertificateLoader.LoadPkcs12(pfx, null, X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.PersistKeySet);
        imported.FriendlyName = "Blockbustarr HTTPS";
        using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadWrite);
        if (old != null) try { store.Remove(old); } catch { }
        store.Add(imported);
        return imported;
    }

    static X509Certificate2? Load(string? thumb)
    {
        if (string.IsNullOrEmpty(thumb)) return null;
        if (!OperatingSystem.IsWindows()) return Memory.GetValueOrDefault(thumb);
        using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadOnly);
        var c = store.Certificates.Find(X509FindType.FindByThumbprint, thumb, false).OfType<X509Certificate2>().FirstOrDefault();
        return c != null && c.HasPrivateKey ? c : null;
    }
}
