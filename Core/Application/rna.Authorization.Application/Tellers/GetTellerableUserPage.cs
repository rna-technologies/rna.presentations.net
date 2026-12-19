namespace rna.Authorization.Application.Tellers;

public class GetTellerableUserPage : IRequest<PaginationInfo<CustomUserModel>>
{
    public required UrlQueryParams Params { get; set; }
    /// <summary>Leave out (null) to list every tellerable user, as before.</summary>
    public int? AppId { get; set; }
}
public class GetTellerableUserPageHandler : BaseRequestHandler<GetTellerableUserPage, PaginationInfo<CustomUserModel>>
{
    public GetTellerableUserPageHandler(IServiceProvider serviceProvider) : base(serviceProvider) { }
    public override async Task<PaginationInfo<CustomUserModel>> Handle(GetTellerableUserPage request, CancellationToken cancellationToken)
    {
        var queryable = await Mediator.Send(new GetTellerableUserQuery { AppId = request.AppId }, cancellationToken).ConfigureAwait(false);

        var pageable = await queryable.ToPageableAsync(Identity.DbContext(), request.Params);

        return pageable;
    }
}
