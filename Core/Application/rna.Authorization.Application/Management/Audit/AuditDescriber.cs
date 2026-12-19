namespace rna.Authorization.Application.Management.Audit;

/// <summary>
/// Names behind the ids found in a page of audit entries (users, roles, apps, groups, departments, documents,
/// categories and access lines), loaded once for the page.
/// </summary>
public sealed class AuditNames
{
    public Dictionary<string, string> Users { get; } = [];
    public Dictionary<int, string> Roles { get; } = [];
    public Dictionary<int, string> Apps { get; } = [];
    public Dictionary<int, string> Groups { get; } = [];
    public Dictionary<int, string> Departments { get; } = [];
    public Dictionary<int, string> Documents { get; } = [];
    public Dictionary<int, string> Categories { get; } = [];
    /// <summary>Access line id → "Ama Mensah · Inventory · Accra · Sales".</summary>
    public Dictionary<int, string> Lines { get; } = [];
    /// <summary>Role claim id → access line id.</summary>
    public Dictionary<int, int> RoleClaimLines { get; } = [];
    /// <summary>Document claim id → document id.</summary>
    public Dictionary<int, int> DocumentClaimDocuments { get; } = [];
    /// <summary>Category claim id → (document claim id, category name).</summary>
    public Dictionary<int, (int DocumentClaimId, string Category)> CategoryClaims { get; } = [];

    private static readonly string[] UserFields = ["UserId", "RegistererId", "CloserId", "SetByUserId", "DisabledByUserId", "OffboardedByUserId"];

    public static AuditNames Load(DbContext db, IEnumerable<(string? EntityName, AuditChange Change, string? ActorId)> entries)
    {
        var names = new AuditNames();
        var users = new HashSet<string>();
        var ints = new Dictionary<string, HashSet<int>>();
        void Add(string field, string? value)
        {
            if (value is null || !int.TryParse(value, out var id) || id <= 0) return;
            if (!ints.TryGetValue(field, out var set)) ints[field] = set = [];
            set.Add(id);
        }
        HashSet<int> Ids(string field) => ints.TryGetValue(field, out var set) ? set : [];

        foreach (var (entity, change, actor) in entries)
        {
            if (!string.IsNullOrEmpty(actor)) users.Add(actor);
            foreach (var p in change.Properties)
            {
                if (UserFields.Contains(p.Name))
                {
                    if (p.Value != AuditChange.Blank) users.Add(p.Value);
                    if (p.Old is not null && p.Old != AuditChange.Blank) users.Add(p.Old);
                    continue;
                }
                Add(p.Name, p.Value);
                Add(p.Name, p.Old);
            }
            if (entity == "User" && change.Key?.StartsWith("Id: ") == true) users.Add(change.Key[4..].Trim('\''));
            if (entity is "ScopeClaim" && change.Key?.StartsWith("Id: ") == true) Add("ScopeClaimId", change.Key[4..]);
            if (entity is "RoleClaim" && change.Key?.StartsWith("Id: ") == true) Add("RoleClaimId", change.Key[4..]);
            if (entity is "CategoryClaim" && change.Key?.StartsWith("Id: ") == true) Add("CategoryClaimId", change.Key[4..]);
        }

        // Role claims and category claims lead to access lines and documents.
        var roleClaimIds = Ids("RoleClaimId").ToList();
        if (roleClaimIds.Count > 0)
            foreach (var rc in db.Set<RoleClaim>().AsNoTracking().Where(r => roleClaimIds.Contains(r.Id)).Select(r => new { r.Id, r.ScopeClaimId }).ToList())
            {
                names.RoleClaimLines[rc.Id] = rc.ScopeClaimId;
                Add("ScopeClaimId", rc.ScopeClaimId.ToString());
            }
        var categoryClaimIds = Ids("CategoryClaimId").ToList();
        if (categoryClaimIds.Count > 0)
            foreach (var cc in db.Set<CategoryClaim>().AsNoTracking().Where(c => categoryClaimIds.Contains(c.Id))
                         .Select(c => new { c.Id, c.DocumentClaimId, Category = c.DocumentCategory.Name }).ToList())
            {
                names.CategoryClaims[cc.Id] = (cc.DocumentClaimId, cc.Category);
                Add("DocumentClaimId", cc.DocumentClaimId.ToString());
            }
        var documentClaimIds = Ids("DocumentClaimId").ToList();
        if (documentClaimIds.Count > 0)
            foreach (var dc in db.Set<DocumentClaim>().AsNoTracking().Where(d => documentClaimIds.Contains(d.Id) && d.DocumentId != null)
                         .Select(d => new { d.Id, DocumentId = d.DocumentId!.Value }).ToList())
            {
                names.DocumentClaimDocuments[dc.Id] = dc.DocumentId;
                Add("DocumentId", dc.DocumentId.ToString());
            }

        var lineIds = Ids("ScopeClaimId").ToList();
        if (lineIds.Count > 0)
            foreach (var l in db.Set<ScopeClaim>().AsNoTracking().Where(c => lineIds.Contains(c.Id))
                         .Select(c => new { c.Id, User = c.User.FullName, App = c.App.Name, Group = c.Group.Name, Department = c.Department.Name }).ToList())
                names.Lines[l.Id] = $"{l.User} · {l.App} · {l.Group} · {l.Department}";

        var userIds = users.ToList();
        if (userIds.Count > 0)
            foreach (var u in db.Set<User>().AsNoTracking().Where(u => userIds.Contains(u.Id)).Select(u => new { u.Id, u.FullName, u.UserName }).ToList())
                names.Users[u.Id] = string.IsNullOrWhiteSpace(u.FullName) ? u.UserName ?? u.Id : u.FullName;

        Fill(names.Roles, Ids("RoleId"), ids => db.Set<Role>().AsNoTracking().Where(r => ids.Contains(r.Id)).Select(r => new KeyValuePair<int, string>(r.Id, r.Name)));
        Fill(names.Apps, Ids("AppId"), ids => db.Set<App>().AsNoTracking().Where(r => ids.Contains(r.Id)).Select(r => new KeyValuePair<int, string>(r.Id, r.Name)));
        Fill(names.Groups, Ids("GroupId").Concat(Ids("RegisteredGroupId")).ToHashSet(), ids => db.Set<Group>().AsNoTracking().Where(r => ids.Contains(r.Id)).Select(r => new KeyValuePair<int, string>(r.Id, r.Name)));
        Fill(names.Departments, Ids("DepartmentId"), ids => db.Set<Department>().AsNoTracking().Where(r => ids.Contains(r.Id)).Select(r => new KeyValuePair<int, string>(r.Id, r.Name)));
        Fill(names.Documents, Ids("DocumentId"), ids => db.Set<Document>().AsNoTracking().Where(r => ids.Contains(r.Id)).Select(r => new KeyValuePair<int, string>(r.Id, r.Name)));
        Fill(names.Categories, Ids("DocumentCategoryId"), ids => db.Set<DocumentCategory>().AsNoTracking().Where(r => ids.Contains(r.Id)).Select(r => new KeyValuePair<int, string>(r.Id, r.Name)));
        return names;
    }

    private static void Fill(Dictionary<int, string> target, HashSet<int> ids, Func<List<int>, IQueryable<KeyValuePair<int, string>>> load)
    {
        if (ids.Count == 0) return;
        foreach (var pair in load(ids.ToList()).ToList()) target[pair.Key] = pair.Value;
    }

    public string User(string? id) => id is not null && Users.TryGetValue(id, out var n) ? n : id ?? "(unknown)";

    /// <summary>The value with the name behind it when it is an id ("RoleId 3" → "Cashier").</summary>
    public string Value(string field, string? value)
    {
        if (value is null || value == AuditChange.Blank) return AuditChange.Blank;
        if (UserFields.Contains(field)) return User(value);
        if (!int.TryParse(value, out var id)) return value;
        var map = field switch
        {
            "RoleId" => Roles,
            "AppId" => Apps,
            "GroupId" or "RegisteredGroupId" => Groups,
            "DepartmentId" => Departments,
            "DocumentId" => Documents,
            "DocumentCategoryId" => Categories,
            "ScopeClaimId" => Lines,
            _ => null,
        };
        return map is not null && map.TryGetValue(id, out var name) ? name : value;
    }
}

/// <summary>Plain-language descriptions of audit entries.</summary>
public static class AuditDescriber
{
    private static readonly HashSet<string> Hidden = ["Id", "ConcurrencyStamp", "SecurityStamp", "NormalizedEmail", "NormalizedUserName", "PasswordHash"];
    private const int MaxChanges = 5;

    public static string Action(string? state, string? requestAction) => state switch
    {
        "Added" => "Created",
        "Updated" or "Modified" => "Updated",
        "Deleted" => "Deleted",
        "Read" => "Read",
        SignInAudit.EntityName => requestAction ?? "Sign-in",
        _ => string.IsNullOrWhiteSpace(requestAction) ? "Saved" : requestAction.Split(' ')[0],
    };

    /// <summary>The record's name: the access line's person and place, the document's name, the user's name.</summary>
    public static string? Reference(string? entity, AuditChange c, AuditNames n)
    {
        int? KeyId() => c.Key?.StartsWith("Id: ") == true && int.TryParse(c.Key[4..], out var id) ? id : null;
        switch (entity)
        {
            case "ScopeClaim":
                if (KeyId() is int line && n.Lines.TryGetValue(line, out var l)) return l;
                return string.Join(" · ", new[] { n.Value("UserId", c.Value("UserId")), n.Value("AppId", c.Value("AppId")), n.Value("GroupId", c.Value("GroupId")), n.Value("DepartmentId", c.Value("DepartmentId")) }.Where(v => v != AuditChange.Blank));
            case "RoleClaim":
                var sc = c.Value("ScopeClaimId");
                if (int.TryParse(sc, out var scId) && n.Lines.TryGetValue(scId, out var rl)) return rl;
                if (KeyId() is int rcId && n.RoleClaimLines.TryGetValue(rcId, out var lineId) && n.Lines.TryGetValue(lineId, out var rl2)) return rl2;
                return null;
            case "ScopeClaimTerm":
                return n.Value("ScopeClaimId", c.Value("ScopeClaimId") ?? c.Key?.Replace("ScopeClaimId: ", ""));
            case "UserAccountStatus":
                return n.User(c.Value("UserId") ?? c.Key?.Replace("UserId: ", "").Trim('\''));
            case "User":
                return c.Value("FullName") is { } full && full != AuditChange.Blank ? full : n.User(c.Key?.Replace("Id: ", "").Trim('\''));
            case "DocumentClaim":
                return $"{n.Value("DocumentId", c.Value("DocumentId"))} for {n.Value("RoleId", c.Value("RoleId"))}";
            case "CategoryClaim":
                return $"{n.Value("DocumentCategoryId", c.Value("DocumentCategoryId"))} on {DocumentOf(c.Value("DocumentClaimId"), n)}";
            case "CategoryTypeClaim":
                return int.TryParse(c.Value("CategoryClaimId"), out var cc) && n.CategoryClaims.TryGetValue(cc, out var cat)
                    ? $"{cat.Category} on {DocumentOf(cat.DocumentClaimId.ToString(), n)}" : null;
            case "Teller":
                return $"{n.Value("UserId", c.Value("UserId"))} in {n.Value("AppId", c.Value("AppId"))}";
            case "TellerRegister":
                return $"{n.Value("GroupId", c.Value("GroupId"))}";
        }
        return c.Reference;
    }

    private static string DocumentOf(string? documentClaimId, AuditNames n) =>
        int.TryParse(documentClaimId, out var dc) && n.DocumentClaimDocuments.TryGetValue(dc, out var doc) && n.Documents.TryGetValue(doc, out var name) ? name : "a document";

    /// <summary>What happened, in words.</summary>
    public static string? Describe(string? entity, string? state, AuditChange c, AuditNames n)
    {
        var changed = c.Changes.ToDictionary(p => p.Name);
        bool Turned(string field, out bool on)
        {
            on = false;
            if (!changed.TryGetValue(field, out var p)) return false;
            on = p.Value.Equals("True", StringComparison.OrdinalIgnoreCase);
            return true;
        }

        switch (entity, state)
        {
            case ("ScopeClaim", "Added"):
                return $"Gave access to {n.Value("AppId", c.Value("AppId"))} · {n.Value("GroupId", c.Value("GroupId"))} · {n.Value("DepartmentId", c.Value("DepartmentId"))}";
            case ("ScopeClaim", "Deleted"):
                return "Removed the access line";
            case ("ScopeClaim", "Updated") when Turned("IsAtive", out var on):
                return on ? "Resumed access" : "Paused access";
            case ("RoleClaim", "Added"):
                return $"Role set to {n.Value("RoleId", c.Value("RoleId"))}";
            case ("RoleClaim", "Updated") when changed.TryGetValue("RoleId", out var role):
                return $"Changed role: {n.Value("RoleId", role.Old)} → {n.Value("RoleId", role.Value)}";
            case ("RoleClaim", "Updated") when Turned("IsActive", out var on):
                return on ? "Turned the role on" : "Turned the role off";
            case ("RoleClaim", "Updated") when Turned("ApplyCustomClaims", out var on):
                return on ? "Gave the line its own (custom) permissions" : "Back to the role's permissions";
            case ("ScopeClaimTerm", _):
                var expires = c.Find("ExpiresAt");
                if (c.Find("ExpiredAt") is { Changed: true, Value: not AuditChange.Blank }) return "Access ended: its end date passed";
                if (state == "Deleted") return "Removed the end date";
                return expires is null || expires.Value == AuditChange.Blank ? "Removed the end date" : $"Access ends {Date(expires.Value)}";
            case ("UserAccountStatus", _) when Turned("IsDisabled", out var on) || (state == "Added" && c.Value("IsDisabled") is "True"):
                var reason = c.Value("Reason");
                if (c.Find("OffboardedAt") is { Value: not AuditChange.Blank } off && (off.Changed || state == "Added")) return "Offboarded" + (reason is null or AuditChange.Blank ? "" : $": {reason}");
                return (state == "Added" || on ? "Turned sign-in off" : "Turned sign-in on") + (on && reason is not null and not AuditChange.Blank ? $": {reason}" : "");
            case ("User", "Added"):
                return $"Created the user {c.Value("UserName")}";
            case ("User", "Updated") when Turned("IsDeleted", out var on) && on:
                return "Deleted the user";
            case ("User", "Updated") when changed.ContainsKey("PasswordHash"):
                return "Changed the password";
            case ("User", "Updated") when changed.TryGetValue("LockoutEnd", out var lockout):
                return lockout.Value == AuditChange.Blank ? "Unlocked the account" : $"Locked until {Date(lockout.Value)}";
            case ("User", "Updated") when Turned("NextLoginChangePassword", out var on):
                return on ? "Must change password at next sign-in" : "No longer needs to change password";
            case ("User", "Updated") when Turned("IsTellerable", out var on):
                return on ? "Can be a teller" : "Can no longer be a teller";
            case ("DocumentClaim", "Added"):
                return $"Added {n.Value("DocumentId", c.Value("DocumentId"))} to the role";
            case ("DocumentClaim", "Updated") when Turned("IsActive", out var on):
                return on ? "Turned the document on" : "Turned the document off";
            case ("CategoryTypeClaim", _):
                var crud = new[] { "Create", "Read", "Update", "Delete" }
                    .Where(changed.ContainsKey)
                    .Select(f => $"{f} {(changed[f].Value == "True" ? "on" : "off")}").ToList();
                if (crud.Count > 0) return "Permissions: " + string.Join(", ", crud);
                if (state == "Added")
                    return "Permissions: " + Letters(c);
                break;
            case ("Teller", "Added"):
                return "Made a teller";
            case ("Teller", "Updated") when Turned("IsDeleted", out var on):
                return on ? "Removed as a teller" : "Teller again";
            case ("TellerRegister", "Added"):
                return $"Opened a register in {n.Value("GroupId", c.Value("GroupId"))}";
            case ("TellerRegister", "Updated") when changed.ContainsKey("CloseDate"):
                return "Closed the register";
            case ("Role", "Added"):
                return $"Created the role {c.Value("Name")}";
            case ("Role", "Deleted"):
                return $"Deleted the role {c.Value("Name")}";
            case ("Document", "Added"):
                return $"Added the document {c.Value("Name")}";
            case ("DocumentCategory", "Added"):
                return $"Added the category {c.Value("Name")}";
        }

        var list = c.Changes.Where(p => !Hidden.Contains(p.Name)).ToList();
        if (list.Count == 0) return state == "Deleted" ? "Deleted" : null;
        return string.Join("; ", list.Take(MaxChanges).Select(p => $"{AuditChange.Words(p.Name)}: {n.Value(p.Name, p.Old)} → {n.Value(p.Name, p.Value)}"))
            + (list.Count > MaxChanges ? $" (+{list.Count - MaxChanges} more)" : "");
    }

    private static string Letters(AuditChange c)
    {
        var on = new[] { "Create", "Read", "Update", "Delete" }.Where(f => c.Value(f) == "True").ToList();
        return on.Count == 0 ? "none" : string.Join(", ", on);
    }

    private static string Date(string value) =>
        DateTime.TryParse(value, out var d) ? d.ToString("d MMM yyyy HH:mm") + " UTC" : value;
}
