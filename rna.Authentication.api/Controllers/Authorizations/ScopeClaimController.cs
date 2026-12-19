using System.Text;
using Microsoft.Extensions.DependencyInjection;
using rna.Authorization.Application.Management.Access;
using rna.Authorization.Application.Management.Audit;
using rna.Core.Infrastructure.Logics.ScopeClaims;
using rna.Core.Infrastructure.Logics.ScopeClaims.Models;

namespace rna.Authentication.api.Controllers.Authorizations
{
    [ApiController]
    [AllowParentGroupEdits]
    [AllowAnyDocumentCategory]
    public class ScopeClaimController : RnaBaseController
    {
        public ScopeClaimController() : base(new string[] { "name" }) { }

        [HttpGet]
        public async Task<IActionResult> Get([FromQuery] UrlQueryParams param)
        {
            return param?.Id is int id
            ? Ok(await Mediator.Send(new GetScopeClaim { ScopeClaimId = id }).ConfigureAwait(false))
            : Ok(await Mediator.Send(new GetScopeClaimPage { Params = param }).ConfigureAwait(false));
        }

        [HttpGet("user-groups")]
        public async Task<IActionResult> GetUserScopeGroup([FromQuery] string userId, [FromQuery] UrlQueryParams param)
        {
            param.SearchFields = new string[] { "GroupName", "DepartmentName", "AppName" };
            param.OrderByFields = param.SearchFields;
            return Ok(await Mediator.Send(new GetUserScopeGroupPage
            {
                UserId = userId,
                Params = param
            }).ConfigureAwait(false));
        }


        [HttpGet("logged-user-apps")]
        public async Task<IActionResult> GeLoggerScopeApps([FromQuery] UrlQueryParams param)
        {
            return Ok(await Mediator.Send(new GetLoggerScopeAppPage { Params = param }).ConfigureAwait(false));
        }

        [HttpGet("logged-user-groups")]
        public async Task<IActionResult> GeLoggerScopeGroups([FromQuery] int appId, [FromQuery] UrlQueryParams param)
        {
            return Ok(await Mediator.Send(new GetLoggerScopeGroupPage
            {
                AppId = appId,
                Params = param
            }).ConfigureAwait(false));
        }

        [HttpGet("logged-user-account-types")]
        public async Task<IActionResult> GetLoggerAccountTypes([FromQuery] int appId, [FromQuery] int groupId, [FromQuery] UrlQueryParams param)
        {
            return Ok(await Mediator.Send(new GetLoggerScopeDepartmentPage
            {
                AppId = appId,
                GroupId = groupId,
                Params = param
            }).ConfigureAwait(false));
        }

        [HttpGet("logged-user-roles")]
        public async Task<IActionResult> GetLoggerScopeRoles([FromQuery] int appId, [FromQuery] UrlQueryParams param)
        {
            return Ok(await Mediator.Send(new GetLoggerScopeRolePage
            {
                AppId = appId,
                Params = param
            }).ConfigureAwait(false));
        }

        [HttpPost]
        public async Task<IActionResult> Post([FromBody] ScopeClaimModel model)
        {
            await Mediator.Send(new CreateScopeClaim
            {
                Model = model
            })
            .ConfigureAwait(false);
            return NoContent();
        }

        [HttpPut]
        public async Task<IActionResult> Put([FromQuery] bool? isActive, [FromQuery] int scopeClaimId, [FromQuery] int roleId)
        {
            await Mediator.Send(new UpdateScopeClaim
            {
                ScopeClaimId = scopeClaimId,
                RoleId = roleId,
                IsActive = isActive,
            })
            .ConfigureAwait(false);
            return NoContent();
        }

        [HttpDelete]
        public async Task<IActionResult> Delete([FromQuery] int id)
        {
            await Mediator.Send(new DeleteScopeClaim { Id = id }).ConfigureAwait(false);
            return NoContent();
        }

        // Management ---------------------------------------------------------------------------------------------

        private AccessService Access => HttpContext.RequestServices.GetRequiredService<AccessService>();

        /// <summary>Access lines: who has access where, with which role, paused or ending.</summary>
        [HttpGet("lines")]
        public IActionResult GetLines([FromQuery] AccessFilter filter, [FromQuery] UrlQueryParams param) => Ok(Access.Lines(filter, param));

        [HttpGet("lines/export")]
        public IActionResult ExportLines([FromQuery] AccessFilter filter, [FromQuery] string searchValue)
        {
            var sb = new StringBuilder("Name,User name,Email,App,Group,Department,Role,Status,Custom permissions,Ends (UTC),Note\n");
            foreach (var l in Access.AllLines(filter, searchValue))
            {
                var status = !l.IsActive ? (l.ExpiredAt != null ? "Ended" : "Paused") : !l.RoleActive ? "Role off" : "Active";
                sb.AppendLine(string.Join(',', new[] { l.FullName, l.UserName, l.Email, l.AppName, l.GroupName, l.DepartmentName, l.RoleName, status,
                    l.CustomPermissions ? "Yes" : "No", l.ExpiresAt?.ToString("yyyy-MM-dd HH:mm"), l.Note }.Select(ActivityService.CsvCell)));
            }
            return File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray(), "text/csv", $"access-{DateTime.UtcNow:yyyyMMdd}.csv");
        }

        /// <summary>Pauses or resumes access lines; nothing is deleted.</summary>
        [HttpPut("pause")]
        public IActionResult PutPause([FromBody] PauseAccessModel model) => Ok(new { Changed = Access.Pause(model) });

        /// <summary>Sets or removes the end date of access lines.</summary>
        [HttpPut("term")]
        public IActionResult PutTerm([FromBody] AccessTermModel model) => Ok(new { Changed = Access.SetTerm(model) });

        [HttpPost("copy")]
        public IActionResult PostCopy([FromBody] CopyAccessModel model) => Ok(Access.Copy(model));

        [HttpPost("bulk")]
        public IActionResult PostBulk([FromBody] BulkGrantModel model) => Ok(Access.BulkGrant(model));
    }
}
