namespace rna.Authorization.Application.Management.Accounts;

public class TellerRowModel
{
    public int Id { get; set; }
    public string UserId { get; set; } = "";
    public string FullName { get; set; } = "";
    public string? Email { get; set; }
    public string? PhoneNumber { get; set; }
    public int AppId { get; set; }
    public string AppName { get; set; } = "";
    public DateTime RegisteredDate { get; set; }
    public bool HasOpenRegister { get; set; }
    public string? OpenRegisterGroup { get; set; }
    public DateTime? LastOpened { get; set; }
}

/// <summary>The tellers of an app (users registered to open a till), for the Tellers page.</summary>
public sealed class TellerAdminService(AdminScope scope)
{
    public PaginationInfo<TellerRowModel> Tellers(int? appId, UrlQueryParams? param)
    {
        var apps = scope.IsPowerUser ? null : scope.Apps().Select(a => a.Id).ToList();
        var query = scope.Db.Set<Teller>().AsNoTracking()
            .Where(t => !t.IsDeleted && (apps == null || apps.Contains(t.AppId)));
        if (appId is int id) query = query.Where(t => t.AppId == id);
        if (param.Search() is string s) query = query.Where(t => t.User!.FullName.Contains(s) || t.User.Email!.Contains(s) || t.User.PhoneNumber!.Contains(s));

        var total = query.Count();
        var rows = query.OrderBy(t => t.User!.FullName)
            .Skip(PageExtensions.Skip(param)).Take(PageExtensions.PageSize(param))
            .Select(t => new TellerRowModel
            {
                Id = t.Id,
                UserId = t.UserId,
                FullName = t.User!.FullName,
                Email = t.User.Email,
                PhoneNumber = t.User.PhoneNumber,
                AppId = t.AppId,
                AppName = t.App!.Name,
                RegisteredDate = t.RegisteredDate,
                HasOpenRegister = t.TellerRegisters.Any(r => r.CloseDate == null),
                OpenRegisterGroup = t.TellerRegisters.Where(r => r.CloseDate == null).Select(r => r.Group.Name).FirstOrDefault(),
                LastOpened = t.TellerRegisters.Max(r => (DateTime?)r.OpenDate),
            }).ToList();
        return rows.ToPage(total, param);
    }
}
