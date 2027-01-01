using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Http;

namespace Mediarr.Core;

/// <summary>2.3.0: Advanced search. One row per video file, filtered and sorted on the server, paged for the page,
/// or returned whole as a list of paths or a CSV.</summary>
public static class FileSearch
{
    public sealed record Row(string Kind, string Key, string Title, int? S, int? E, string? EpTitle, string Library, string Path,
        string Name, string Ext, long Size, string? Res, string? Codec, string? Hdr, bool Multi, long? Added, string? Unusual);

    static readonly string[] ResOrder = { "SD", "480p", "576p", "720p", "1080p", "4K", "8K" };

    public static List<Row> Rows(LibraryData d, out bool needsRefresh)
    {
        var rows = new List<Row>();
        needsRefresh = false;
        foreach (var s in d.Shows)
        {
            if (s.Have.Count == 0) continue;
            var titles = s.Episodes.GroupBy(e => (e.S, e.E)).ToDictionary(g => g.Key, g => g.First().Title);
            var showRows = new List<Row>();
            foreach (var h in s.Have)
            {
                var files = h.Fl;
                if (files == null)
                {
                    if (h.Paths == null) continue;
                    needsRefresh = true;
                    files = h.Paths.Select(p => new FileRec { P = p, Sz = h.Paths.Count == 1 ? h.Size : 0, R = h.Res }).ToList();
                }
                foreach (var f in files)
                    showRows.Add(new Row("tv", s.Key, s.Title, h.S, h.E, titles.GetValueOrDefault((h.S, h.E)), s.Library, f.P, FileName(f.P), Ext(f.P),
                        f.Sz, f.R, f.C, null, files.Count > 1, h.AddedAt, null));
            }
            // "unusual for its show": much smaller or bigger than the show's typical file
            var sized = showRows.Where(r => r.Size > 0).Select(r => r.Size).OrderBy(x => x).ToList();
            if (sized.Count >= 4)
            {
                var median = sized[sized.Count / 2];
                showRows = showRows.Select(r => r.Size <= 0 ? r : r.Size < median * 0.4 ? r with { Unusual = "small" } : r.Size > median * 2.5 ? r with { Unusual = "big" } : r).ToList();
            }
            rows.AddRange(showRows);
        }
        foreach (var m in d.Movies)
        {
            if (m.Fl == null) { if (m.SizeBytes > 0) needsRefresh = true; continue; }
            foreach (var f in m.Fl)
                rows.Add(new Row("movie", m.Key, m.Title, null, null, null, m.Library, f.P, FileName(f.P), Ext(f.P), f.Sz, f.R, f.C, m.Hdr, m.Fl.Count > 1, m.AddedAt, null));
        }
        return rows;
    }

    public static string FileName(string p) { var i = p.LastIndexOfAny(new[] { '/', '\\' }); return i >= 0 ? p[(i + 1)..] : p; }
    public static string Ext(string p) { var n = FileName(p); var i = n.LastIndexOf('.'); return i > 0 && n.Length - i <= 6 ? n[(i + 1)..].ToLowerInvariant() : ""; }

    public static bool Known(LibraryData d, string path) =>
        d.Shows.Any(s => s.Have.Any(h => (h.Fl?.Any(f => f.P == path) ?? false) || (h.Paths?.Contains(path) ?? false)))
        || d.Movies.Any(m => m.Fl?.Any(f => f.P == path) ?? false);

    static HashSet<string> Set(IQueryCollection q, string k) =>
        (q[k].ToString() ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(x => x.ToLowerInvariant()).ToHashSet();
    static long? Num(IQueryCollection q, string k) => long.TryParse(q[k].ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) && v >= 0 ? v : null;

    public static IEnumerable<Row> Filter(IEnumerable<Row> rows, IQueryCollection q)
    {
        var kind = q["kind"].ToString(); var libs = Set(q, "lib"); var exts = Set(q, "ext"); var res = Set(q, "res"); var codecs = Set(q, "codec");
        var text = q["q"].ToString().Trim(); var min = Num(q, "min"); var max = Num(q, "max"); var unusual = q["unusual"].ToString();
        var hdr = q["hdr"] == "1"; var multi = q["multi"] == "1"; var addedDays = Num(q, "added");
        var since = addedDays is long ad ? DateTimeOffset.UtcNow.AddDays(-ad).ToUnixTimeSeconds() : (long?)null;
        return rows.Where(r =>
            (kind is not ("tv" or "movie") || r.Kind == kind)
            && (libs.Count == 0 || libs.Contains(r.Library.ToLowerInvariant()))
            && (exts.Count == 0 || exts.Contains(r.Ext))
            && (res.Count == 0 || res.Contains((r.Res ?? "unknown").ToLowerInvariant()))
            && (codecs.Count == 0 || codecs.Contains((r.Codec ?? "unknown").ToLowerInvariant()))
            && (min == null || r.Size >= min) && (max == null || (r.Size > 0 && r.Size <= max))
            && (unusual is not ("small" or "big" or "any") || (unusual == "any" ? r.Unusual != null : r.Unusual == unusual))
            && (!hdr || r.Hdr != null) && (!multi || r.Multi)
            && (since == null || (r.Added ?? 0) >= since)
            && (text.Length == 0 || r.Title.Contains(text, StringComparison.OrdinalIgnoreCase) || r.Name.Contains(text, StringComparison.OrdinalIgnoreCase)
                || (r.EpTitle?.Contains(text, StringComparison.OrdinalIgnoreCase) ?? false)));
    }

    static IEnumerable<Row> Sort(IEnumerable<Row> rows, string by, bool desc)
    {
        IOrderedEnumerable<Row> o = by switch
        {
            "size" => desc ? rows.OrderByDescending(r => r.Size) : rows.OrderBy(r => r.Size),
            "ext" => desc ? rows.OrderByDescending(r => r.Ext) : rows.OrderBy(r => r.Ext),
            "res" => desc ? rows.OrderByDescending(r => Array.IndexOf(ResOrder, r.Res ?? "")) : rows.OrderBy(r => Array.IndexOf(ResOrder, r.Res ?? "")),
            "codec" => desc ? rows.OrderByDescending(r => r.Codec ?? "") : rows.OrderBy(r => r.Codec ?? ""),
            "added" => desc ? rows.OrderByDescending(r => r.Added ?? 0) : rows.OrderBy(r => r.Added ?? 0),
            "library" => desc ? rows.OrderByDescending(r => r.Library) : rows.OrderBy(r => r.Library),
            "file" => desc ? rows.OrderByDescending(r => r.Name, StringComparer.OrdinalIgnoreCase) : rows.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase),
            _ => desc ? rows.OrderByDescending(r => r.Title, StringComparer.OrdinalIgnoreCase) : rows.OrderBy(r => r.Title, StringComparer.OrdinalIgnoreCase),
        };
        return o.ThenBy(r => r.Title, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.S ?? 0).ThenBy(r => r.E ?? 0).ThenBy(r => r.Name);
    }

    public static IResult Run(LibraryData d, IQueryCollection q, Func<string, string> map)
    {
        var all = Rows(d, out var needsRefresh);
        var hits = Sort(Filter(all, q), q["sort"].ToString(), q["dir"] == "desc").ToList();
        var format = q["format"].ToString();
        if (format == "paths")
            return Results.Text(string.Join("\r\n", hits.Select(r => map(r.Path))), "text/plain; charset=utf-8");
        if (format == "csv")
        {
            var sb = new StringBuilder("Type,Title,Season,Episode,Episode title,Library,File,Path,Size (bytes),Size,Resolution,Codec,HDR,Unusual\r\n");
            foreach (var r in hits)
                sb.AppendJoin(',', new[] { r.Kind == "tv" ? "TV" : "Movie", r.Title, r.S?.ToString(), r.E?.ToString(), r.EpTitle, r.Library, r.Name, map(r.Path),
                    r.Size.ToString(CultureInfo.InvariantCulture), Human(r.Size), r.Res, r.Codec, r.Hdr, r.Unusual }.Select(Csv)).Append("\r\n");
            return Results.File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray(), "text/csv", "blockbustarr-files.csv");
        }
        var per = Math.Clamp((int)(Num(q, "per") ?? 50), 10, 200);
        var page = Math.Max(1, (int)(Num(q, "page") ?? 1));
        object Facet(Func<Row, string> f) => all.GroupBy(f).OrderByDescending(g => g.Count()).Select(g => new { value = g.Key, count = g.Count() }).ToList();
        return Results.Json(new
        {
            total = hits.Count, totalSize = hits.Sum(r => r.Size), page, per, needsRefresh, files = all.Count,
            rows = hits.Skip((page - 1) * per).Take(per).Select(r => new
            {
                kind = r.Kind, key = r.Key, title = r.Title, s = r.S, e = r.E, epTitle = r.EpTitle, library = r.Library, path = r.Path, shown = map(r.Path),
                name = r.Name, ext = r.Ext, size = r.Size, res = r.Res, codec = r.Codec, hdr = r.Hdr, multi = r.Multi, added = r.Added, unusual = r.Unusual
            }),
            facets = new
            {
                ext = Facet(r => r.Ext.Length > 0 ? r.Ext : "none"), res = Facet(r => r.Res ?? "unknown"), codec = Facet(r => r.Codec ?? "unknown"),
                library = Facet(r => r.Library)
            }
        });
    }

    static string Human(long b) => b <= 0 ? "" : b >= 1L << 30 ? (b / (double)(1L << 30)).ToString("0.00", CultureInfo.InvariantCulture) + " GB" : (b / (double)(1L << 20)).ToString("0", CultureInfo.InvariantCulture) + " MB";

    /// <summary>CSV field, quoted when needed; a leading = + - @ is defused so spreadsheets don't treat it as a formula.</summary>
    public static string Csv(string? v)
    {
        v ??= "";
        if (v.Length > 0 && "=+-@\t\r".Contains(v[0])) v = "'" + v;
        return v.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0 ? "\"" + v.Replace("\"", "\"\"") + "\"" : v;
    }
}
