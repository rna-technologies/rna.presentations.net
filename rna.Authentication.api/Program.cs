using System.IO;
using System.Reflection;
using Autofac.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using rna.Authorization.Application.Management;
using rna.Authorization.Application.Tellers;
using rna.Core.Base.Infrastructure.Model.Constants;
using rna.Core.Infrastructure.Logics.Users.Verifications.ContactSignInVerification;
using rna.Core.Infrastructure.Services.MiddleWare;


RnaWebApplication.Run(args, o =>
{
    // Audit trail, account holds, access end dates and the management endpoints (see Management/Sql).
    o.Builder.AddAuthorizationManagement();

    o
.AddApplicationAssembly(Assembly.GetExecutingAssembly())
.AllowAnyCorsOrigin()
.AddRnaCommandHandlers()
//.AddRnaIdentity<SuiteIdentityContext,User>("DefaultIdentityConnection")
.AddRnaIdentity()
.AddAuthentication()
.AddSms()
.AddEmail()
.AddMediatRAssemblies(typeof(VerifyUserEmailHandler), typeof(GetRegisterableTellerPage));
});
