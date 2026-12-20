using System.Text;
using rna.Authorization.Application.Management.Data;
using rna.Core.Base.Infrastructure.AuditEntries;

namespace rna.Authorization.Application.Management.Audit;

public class ActivityFilter
{
    public DateTime? From { get; set; }
    public DateTime? To { get; set; }
    /// <summary>Who did it.</summary>
    public string? UserId { get; set; }
    /// <summary>Entries about this user: their account, access lines, tellers and sign-ins.</summary>
    public string? SubjectUserId { get; set; }
    /// <summary>Record type, e.g. ScopeClaim, User, Role, SignIn.</summary>
    public string? Entity { get; set; }
    /// <summary>changes (default), signins, created, updated, deleted, failed.</summary>
    public string? Kind { get; set; }
    /// <summary>hidden (default), request (one row per request), all (one row per query).</summary>
    public string? Reads { get; set; }
}

public class ActivityRowModel
{
    public string Id { get; set; } = "";
    public DateTime When { get; set; }
    public string? UserId { get; set; }
    public string By { get; set; } = "";
    public string Action { get; set; } = "";
    public string Record { get; set; } = "";
    public string? Entity { get; set; }
    public string? Reference { get; set; }
    public string? Details { get; set; }
    public string Result { get; set; } = "";
    public bool Succeeded { get; set; }
    public string? IpAddress { get; set; }
    public string? Device { get; set; }
    public string? TraceId { get; set; }
}

public class ActivityTile
{
    public string Label { get; set; } = "";
    public string Value { get; set; } = "";
    public string Icon { get; set; } = "";
    public string? Caption { get; set; }
    /// <summary>normal, good, bad.</summary>
    public string Tone { get; set; } = "normal";
}

public class ActivityPage
{
    public List<ActivityRowModel> Data { get; set; } = [];
    public int Total { get; set; }
    public int Page { get; set; }
    public int PageSize { get; set; }
    public List<ActivityTile> Tiles { get; set; } = [];
    public string? Note { get; set; }
    public List<string> Entities { get; set; } = [];
}

public class ActivityDetailModel : ActivityRowModel
{
    public string? RequestPath { get; set; }
    public string? AttemptedUserCredential { get; set; }
    public double? Seconds { get; set; }
    public string? ErrorMessage { get; set; }
    public string? MetaData { get; set; }
    public List<ActivityFieldModel> Fields { get; set; } = [];
    /// <summary>Other entries saved by the same request.</summary>
    public List<ActivityRowModel> SameRequest { get; set; } = [];
}

public class ActivityFieldModel
{
    public string Name { get; set; } = "";
    public string Value { get; set; } = "";
    public string? Old { get; set; }
    public bool Changed { get; set; }
}

/// <summary>
/// The activity log: the Inventory's activity report (changes, reads per request or per query, tiles) on the identity
/// database, plus sign-ins, plain-language descriptions with names instead of ids, per-person timelines, entry details
/// and CSV export.
/// </summary>
public sealed class ActivityService(AdminScope scope, AuthorizationAdminContext admin)
{
    private const string ReadState = "Read";
    private const int MaxExport = 20_000;

    public ActivityPage Page(ActivityFilter filter, UrlQueryParams? param)
    {
        ManagementTables.Ensure(admin);
        var mode = filter.Reads?.Trim().ToLowerInvariant() switch { "request" => "request", "all" => "all", _ => "hidden" };
        var entries = Filtered(filter, param.Search());
        var changes = entries.Where(e => e.State != ReadState);
        var reads = entries.Where(e => e.State == ReadState);

        var summary = changes.GroupBy(e => new { e.EntityName, e.State, e.Succeeded })
            .Select(g => new { g.Key.EntityName, g.Key.State, g.Key.Succeeded, Count = g.Count() }).ToList();
        var readCount = mode == "hidden" ? reads.Count() : 0;

        var page = new ActivityPage { Page = Math.Max(1, param?.Page ?? 1), PageSize = PageExtensions.PageSize(param) };
        var rows = new List<ActivityRowModel>();

        if (mode == "request")
        {
            var grouped = ReadRequests(reads, changes, param, out var total);
            rows = grouped;
            page.Total = total;
        }
        else
        {
            var source = mode == "all" ? entries : changes;
            page.Total = source.Count();
            var list = source.OrderByDescending(e => e.StartTime)
                .Skip(PageExtensions.Skip(param)).Take(page.PageSize)
                .AsNoTracking().ToList();
            rows = Rows(list);
        }
        page.Data = rows;

        // Tiles: as the Inventory's activity report, plus sign-ins.
        var signIns = summary.Where(s => s.EntityName == SignInAudit.EntityName).ToList();
        var saves = summary.Where(s => s.EntityName != SignInAudit.EntityName).ToList();
        var people = changes.Where(e => e.UserId != "").Select(e => e.UserId).Distinct().Count();
        var busiest = saves.GroupBy(s => s.EntityName ?? "").OrderByDescending(g => g.Sum(s => s.Count)).FirstOrDefault();
        page.Tiles.Add(new ActivityTile { Label = "Changes", Value = saves.Sum(s => s.Count).ToString("N0"), Icon = "history" });
        page.Tiles.Add(new ActivityTile { Label = "People", Value = people.ToString("N0"), Icon = "group" });
        page.Tiles.Add(new ActivityTile { Label = "Deletions", Value = saves.Where(s => s.State == "Deleted").Sum(s => s.Count).ToString("N0"), Icon = "delete" });
        var failedSaves = saves.Where(s => !s.Succeeded).Sum(s => s.Count);
        page.Tiles.Add(new ActivityTile { Label = "Failed saves", Value = failedSaves.ToString("N0"), Icon = "error", Tone = failedSaves > 0 ? "bad" : "normal" });
        var failedSignIns = signIns.Where(s => !s.Succeeded).Sum(s => s.Count);
        page.Tiles.Add(new ActivityTile
        {
            Label = "Sign-ins", Value = signIns.Where(s => s.Succeeded).Sum(s => s.Count).ToString("N0"), Icon = "login",
            Caption = failedSignIns > 0 ? $"{failedSignIns:N0} failed or blocked" : null, Tone = failedSignIns > 0 ? "bad" : "normal",
        });
        if (mode != "hidden")
            page.Tiles.Add(new ActivityTile { Label = mode == "request" ? "Requests that read" : "Reads", Value = reads.Count().ToString("N0"), Icon = "visibility", Caption = mode == "request" ? "queries" : null });
        if (busiest is not null)
            page.Tiles.Add(new ActivityTile { Label = "Most changed", Value = AuditChange.Words(busiest.Key), Icon = "edit_note", Caption = $"{busiest.Sum(s => s.Count):N0} entries" });

        page.Entities = summary.Select(s => s.EntityName ?? "").Where(e => e != "").Distinct().OrderBy(e => e).ToList();
        page.Note = mode == "hidden" && readCount > 0
            ? $"{readCount:N0} reads are hidden; use Reads to show them."
            : mode == "request" ? "One row per request that read; set Reads to Hidden to see changes."
            : !scope.IsPowerUser ? "Covers what the people you manage did." : null;
        return page;
    }

    public ActivityDetailModel? Detail(Guid id)
    {
        var entry = Visible().AsNoTracking().FirstOrDefault(e => e.Id == id);
        if (entry is null) return null;
        var row = Rows([entry]).First();
        var change = AuditChange.Parse(entry.MetaData);
        var names = AuditNames.Load(scope.Db, [(entry.EntityName, change, entry.UserId)]);
        var detail = new ActivityDetailModel
        {
            Id = row.Id, When = row.When, UserId = row.UserId, By = row.By, Action = row.Action, Record = row.Record, Entity = row.Entity,
            Reference = row.Reference, Details = row.Details, Result = row.Result, Succeeded = row.Succeeded, IpAddress = row.IpAddress,
            Device = row.Device, TraceId = row.TraceId,
            RequestPath = AuditChange.RequestPathShort(entry.RequestPath),
            AttemptedUserCredential = entry.AttemptedUserCredential,
            Seconds = entry.TimeElapseInSeconds,
            ErrorMessage = entry.ErrorMessage,
            MetaData = entry.MetaData,
            Fields = change.Properties
                .Where(p => !p.Name.EndsWith("Claims") && !p.Value.StartsWith('{') && !p.Value.StartsWith('['))
                .Select(p => new ActivityFieldModel { Name = AuditChange.Words(p.Name), Value = names.Value(p.Name, p.Value), Old = p.Old is null ? null : names.Value(p.Name, p.Old), Changed = p.Changed })
                .ToList(),
        };
        if (!string.IsNullOrEmpty(entry.TraceId))
            detail.SameRequest = Rows(admin.AuditEntries.AsNoTracking()
                .Where(e => e.TraceId == entry.TraceId && e.Id != entry.Id && e.State != ReadState && e.StartTime >= entry.StartTime.AddMinutes(-5) && e.StartTime <= entry.StartTime.AddMinutes(5))
                .OrderBy(e => e.StartTime).Take(50).ToList());
        return detail;
    }

    public string Csv(ActivityFilter filter, string? search)
    {
        ManagementTables.Ensure(admin);
        var entries = Filtered(filter, search);
        if (filter.Reads is not ("all" or "request")) entries = entries.Where(e => e.State != ReadState);
        var list = entries.OrderByDescending(e => e.StartTime).Take(MaxExport).AsNoTracking().ToList();
        var rows = Rows(list);
        var sb = new StringBuilder();
        sb.AppendLine("When (UTC),By,Action,Record,Reference,What changed,Result,IP address,Device,Trace");
        foreach (var r in rows)
            sb.AppendLine(string.Join(',', new[] { r.When.ToString("yyyy-MM-dd HH:mm:ss"), r.By, r.Action, r.Record, r.Reference, r.Details, r.Result, r.IpAddress, r.Device, r.TraceId }.Select(CsvCell)));
        return sb.ToString();
    }

    public static string CsvCell(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        // A leading =, +, - or @ would run as a formula in a spreadsheet.
        if ("=+-@".Contains(value[0])) value = "'" + value;
        return value.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? $"\"{value.Replace("\"", "\"\"")}\"" : value;
    }

    // Query ---------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Entries the administrator may see. Power users see everything; others see what the people they manage did,
    /// and entries about those people.
    /// </summary>
    private IQueryable<AuditEntry> Visible()
    {
        var entries = admin.AuditEntries.AsQueryable();
        if (scope.IsPowerUser) return entries;
        var people = scope.Users().Select(u => u.Id).ToList();
        return entries.Where(e => people.Contains(e.UserId));
    }

    private IQueryable<AuditEntry> Filtered(ActivityFilter filter, string? search)
    {
        var to = (filter.To ?? DateTime.UtcNow.AddMinutes(1)).ToUniversalTime();
        var from = (filter.From ?? to.AddDays(-7)).ToUniversalTime();
        var entries = Visible().Where(e => e.StartTime >= from && e.StartTime < to);

        if (!string.IsNullOrWhiteSpace(filter.UserId)) entries = entries.Where(e => e.UserId == filter.UserId);
        if (!string.IsNullOrWhiteSpace(filter.SubjectUserId))
        {
            var id = filter.SubjectUserId;
            var key = $"'{id}'";
            entries = entries.Where(e => e.UserId == id || e.MetaData.Contains(key));
        }
        if (!string.IsNullOrWhiteSpace(filter.Entity)) entries = entries.Where(e => e.EntityName == filter.Entity);

        entries = filter.Kind?.Trim().ToLowerInvariant() switch
        {
            "signins" => entries.Where(e => e.EntityName == SignInAudit.EntityName),
            "created" => entries.Where(e => e.State == "Added"),
            "updated" => entries.Where(e => e.State == "Updated"),
            "deleted" => entries.Where(e => e.State == "Deleted"),
            "failed" => entries.Where(e => !e.Succeeded),
            _ => entries,
        };

        if (search is string text)
            entries = entries.Where(e => e.UserName.Contains(text) || e.EntityName!.Contains(text) || e.RequestAction.Contains(text)
                || e.MetaData.Contains(text) || e.ErrorMessage!.Contains(text) || e.IpAddress.Contains(text) || e.AttemptedUserCredential!.Contains(text));
        return entries;
    }

    private List<ActivityRowModel> Rows(List<AuditEntry> list)
    {
        var parsed = list.Select(e => (Entry: e, Change: e.State == ReadState || e.EntityName == SignInAudit.EntityName ? AuditChange.Parse(null) : AuditChange.Parse(e.MetaData))).ToList();
        var names = AuditNames.Load(scope.Db, parsed.Select(p => (p.Entry.EntityName, p.Change, (string?)p.Entry.UserId)));
        return parsed.Select(p =>
        {
            var e = p.Entry;
            var signIn = e.EntityName == SignInAudit.EntityName;
            var read = e.State == ReadState;
            string? details = signIn
                ? (e.Succeeded ? Method(e) : e.ErrorMessage ?? "The sign-in failed.")
                : read ? (e.Succeeded ? AuditChange.LoadedSummary(e.MetaData) : e.ErrorMessage)
                : e.Succeeded ? AuditDescriber.Describe(e.EntityName, e.State, p.Change, names)
                : string.IsNullOrWhiteSpace(e.ErrorMessage) ? "The save failed." : e.ErrorMessage;
            var by = !string.IsNullOrEmpty(e.UserId) && names.Users.TryGetValue(e.UserId, out var n) ? n
                : !string.IsNullOrWhiteSpace(e.UserName) ? e.UserName : e.AttemptedUserCredential ?? "System";
            return new ActivityRowModel
            {
                Id = e.Id.ToString(),
                When = e.StartTime,
                UserId = string.IsNullOrEmpty(e.UserId) ? null : e.UserId,
                By = by,
                Action = signIn ? e.RequestAction : AuditDescriber.Action(e.State, e.RequestAction),
                Record = signIn ? "Sign-in" : AuditChange.Words(e.EntityName),
                Entity = e.EntityName,
                Reference = signIn ? e.AttemptedUserCredential : read ? null : AuditDescriber.Reference(e.EntityName, p.Change, names),
                Details = details,
                Result = signIn ? (e.Succeeded ? "Signed in" : e.RequestAction == SignInAudit.Blocked ? "Blocked" : e.RequestAction == SignInAudit.PasswordRequired ? "New password" : "Failed") : read ? (e.Succeeded ? "Done" : "Failed") : e.Succeeded ? "Saved" : "Failed",
                Succeeded = e.Succeeded,
                IpAddress = e.IpAddress,
                Device = DeviceName(e.OtherAddressDetails),
                TraceId = e.TraceId,
            };
        }).ToList();
    }

    private static string? Method(AuditEntry e)
    {
        // Password changes and resets are recorded with the sign-ins; their method says what happened (e.g. "Sent by email").
        if (e.RequestAction is { } action && action != SignInAudit.SignedIn)
        {
            var method = AuditChange.Parse(e.MetaData).Value("Method");
            return method is null or AuditChange.Blank ? action : $"{action} · {method}";
        }
        var app = AuditChange.Parse(e.MetaData).Value("App");
        return app is null or AuditChange.Blank ? "Signed in" : $"Signed in to {app}";
    }

    /// <summary>"Mozilla/5.0 (Windows NT 10.0; Win64; x64) ... Chrome/120 ..." becomes "Chrome on Windows".</summary>
    public static string? DeviceName(string? agent)
    {
        if (string.IsNullOrWhiteSpace(agent)) return null;
        string browser = agent.Contains("Edg/") ? "Edge" : agent.Contains("OPR/") ? "Opera" : agent.Contains("Firefox/") ? "Firefox"
            : agent.Contains("Chrome/") ? "Chrome" : agent.Contains("Safari/") ? "Safari" : agent.Contains("PostmanRuntime") ? "Postman" : "Browser";
        string os = agent.Contains("Windows") ? "Windows" : agent.Contains("Android") ? "Android" : agent.Contains("iPhone") || agent.Contains("iPad") ? "iOS"
            : agent.Contains("Mac OS") ? "macOS" : agent.Contains("Linux") ? "Linux" : "";
        return os == "" ? browser : $"{browser} on {os}";
    }

    /// <summary>
    /// One row per request that read, with its changes and sign-ins among them (as the Inventory's "per request"
    /// reads): every query of a request (same trace id) together, with the records it read.
    /// </summary>
    private List<ActivityRowModel> ReadRequests(IQueryable<AuditEntry> reads, IQueryable<AuditEntry> changes, UrlQueryParams? param, out int total)
    {
        var requests = reads.GroupBy(e => new { e.TraceId, e.UserId, e.UserName, e.RequestPath })
            .Select(g => new { g.Key.TraceId, g.Key.UserId, g.Key.UserName, g.Key.RequestPath, First = g.Min(e => e.StartTime), Queries = g.Count(), Failed = g.Count(e => !e.Succeeded) });
        total = requests.Count();
        var pageRows = requests.OrderByDescending(x => x.First).Skip(PageExtensions.Skip(param)).Take(PageExtensions.PageSize(param)).ToList();
        if (pageRows.Count == 0) return [];

        var since = pageRows.Min(x => x.First);
        var until = pageRows.Max(x => x.First).AddMinutes(5);
        var byEntity = reads.Where(e => e.StartTime >= since && e.StartTime <= until)
            .GroupBy(e => new { e.TraceId, e.EntityName })
            .Select(g => new { g.Key.TraceId, g.Key.EntityName, Count = g.Count() })
            .ToList()
            .GroupBy(x => x.TraceId ?? "")
            .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.Count).ThenBy(x => x.EntityName).ToList());
        var ids = pageRows.Select(r => r.UserId).Where(id => !string.IsNullOrEmpty(id)).Distinct().ToList();
        var users = scope.Db.Set<User>().AsNoTracking().Where(u => ids.Contains(u.Id)).ToDictionary(u => u.Id, u => u.FullName);

        return pageRows.Select(x =>
        {
            var entities = byEntity.TryGetValue(x.TraceId ?? "", out var list) ? list : [];
            var record = entities.Count == 0 ? "(Unknown)" : string.Join(", ", entities.Take(3).Select(e => AuditChange.Words(e.EntityName))) + (entities.Count > 3 ? $" +{entities.Count - 3}" : "");
            var breakdown = string.Join(", ", entities.Select(e => $"{AuditChange.Words(e.EntityName)} ({e.Count} {(e.Count == 1 ? "query" : "queries")})"));
            var path = AuditChange.RequestPathShort(x.RequestPath);
            var details = string.IsNullOrEmpty(path) ? breakdown : $"{path} · {breakdown}";
            return new ActivityRowModel
            {
                Id = "trace:" + x.TraceId,
                When = x.First,
                UserId = x.UserId,
                By = x.UserId is not null && users.TryGetValue(x.UserId, out var n) && !string.IsNullOrWhiteSpace(n) ? n : x.UserName,
                Action = "Read",
                Record = record,
                Reference = $"{x.Queries:N0} {(x.Queries == 1 ? "query" : "queries")}",
                Details = x.Failed > 0 ? $"{x.Failed} failed · {details}" : details,
                Result = x.Failed > 0 ? "Failed" : "Done",
                Succeeded = x.Failed == 0,
                TraceId = x.TraceId,
            };
        }).ToList();
    }
}
