using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NewsletterBuilder.Entities;
using NewsletterBuilder.Tests.Infrastructure;

namespace NewsletterBuilder.Tests.Integration.Authentication;

[Trait("Category", "Integration")]
[Trait("Feature", "Authentication")]
public class MicrosoftSignInTests(AppFactory factory)
{
  [Theory]
  [InlineData(null)]
  [InlineData("@example.test")]
  [InlineData("alex@@example.test")]
  [InlineData("alex@other.test")]
  [InlineData("unknown@example.test")]
  public async Task ReceiveTicket_UnrecognisedIdentity_RedirectsToAccessDenied(string upn)
  {
    using var scope = factory.Tables();
    await new TableService().CreateUserAsync(new User { RowKey = "alex", DisplayName = "Alex", FirstName = "Alex" });

    var result = await ReceiveTicketAsync(upn);
    Assert.True(result.Result.Handled);
    Assert.Equal(StatusCodes.Status302Found, result.Response.StatusCode);
    Assert.Equal("/auth/denied", result.Response.Headers.Location.ToString());
  }

  [Theory]
  [InlineData(false, false, Roles.Contributor)]
  [InlineData(true, false, Roles.Editor)]
  [InlineData(true, true, "Editor, Admin")]
  public async Task ReceiveTicket_RegisteredIdentity_IssuesLocalClaimsFromDirectory(bool editor, bool admin, string roles)
  {
    using var scope = factory.Tables();
    await new TableService().CreateUserAsync(new User
    {
      RowKey = "alex", FirstName = "Alex", DisplayName = "Alex Example", IsEditor = editor, IsAdmin = admin
    });

    var result = await ReceiveTicketAsync("ALEX@EXAMPLE.TEST");
    Assert.Null(result.Result);
    Assert.Equal(AuthConfig.AuthVersion, result.Principal.FindFirstValue(ClaimTypes.Version));
    Assert.Equal("Alex Example", result.Principal.Identity.Name);
    Assert.Equal("Alex", result.Principal.GetFirstName());
    Assert.Equal("alex@example.test", result.Principal.GetEmail());
    Assert.Equal(roles, result.Principal.GetRoles());
  }

  private async Task<TicketReceivedContext> ReceiveTicketAsync(string upn)
  {
    var options = factory.Services.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get("Microsoft");
    var scheme = await factory.Services.GetRequiredService<IAuthenticationSchemeProvider>().GetSchemeAsync("Microsoft");
    var identity = new ClaimsIdentity("Microsoft");
    if (upn != null) identity.AddClaim(new Claim("upn", upn));
    var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), "Microsoft");
    var context = new TicketReceivedContext(new DefaultHttpContext(), scheme, options, ticket);
    await options.Events.TicketReceived(context);
    return context;
  }
}
