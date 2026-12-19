using System.Text;
using Microsoft.Extensions.DependencyInjection;
using rna.Authorization.Application.Management.Audit;

namespace rna.Authentication.api.Controllers.Management;

/// <summary>
/// The activity log (audit trail) of the identity database and sign-ins. A document of its own ("Activity"): add it
/// with Documents → Find new documents, then give it to the roles that should see it. Power users see it at once.
/// </summary>
[ApiController]
[AllowParentGroupEdits]
[AllowAnyDocumentCategory]
public class ActivityController : RnaBaseController
{
    public ActivityController() : base(["userName"]) { }

    private ActivityService Service => HttpContext.RequestServices.GetRequiredService<ActivityService>();

    [HttpGet]
    public IActionResult Get([FromQuery] ActivityFilter filter, [FromQuery] UrlQueryParams param) => Ok(Service.Page(filter, param));

    [HttpGet("entry")]
    public IActionResult GetEntry([FromQuery] Guid id)
    {
        var entry = Service.Detail(id);
        return entry is null ? NotFound() : Ok(entry);
    }

    [HttpGet("export")]
    public IActionResult Export([FromQuery] ActivityFilter filter, [FromQuery] string searchValue)
    {
        var csv = Service.Csv(filter, searchValue);
        return File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(csv)).ToArray(), "text/csv", $"activity-{DateTime.UtcNow:yyyyMMdd-HHmm}.csv");
    }
}
