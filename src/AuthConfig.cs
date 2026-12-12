using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using NewsletterBuilder.Entities;

namespace NewsletterBuilder;

public static class AuthConfig
{
  internal const string AuthVersion = "1";

  public static void ConfigureAuth(this WebApplicationBuilder builder, AppSettings appSettings)
  {
    ArgumentNullException.ThrowIfNull(builder);
    ArgumentNullException.ThrowIfNull(appSettings);
    if (string.IsNullOrWhiteSpace(appSettings.EmailDomain))
      throw new InvalidOperationException($"{nameof(appSettings.EmailDomain)} is not configured.");
    var tenantId = RequiredSetting("MicrosoftTenantId");
    var clientId = RequiredSetting("MicrosoftClientId");
    var clientSecret = RequiredSetting("MicrosoftClientSecret");

    builder.Services
      .AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
      .AddCookie(o =>
      {
        o.Cookie.Path = "/";
        o.Cookie.HttpOnly = true;
        o.Cookie.SecurePolicy = CookieSecurePolicy.Always;
        o.Cookie.SameSite = SameSiteMode.Lax;
        o.LoginPath = "/auth/login";
        o.LogoutPath = "/auth/logout";
        o.ExpireTimeSpan = TimeSpan.FromDays(60);
        o.SlidingExpiration = false;
        o.ReturnUrlParameter = "path";
        o.Events = new()
        {
          OnRedirectToAccessDenied = context =>
          {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
          },
          OnValidatePrincipal = async context =>
          {
            if (context.Principal?.FindFirstValue(ClaimTypes.Version) != AuthVersion ||
              GetLocalUsername(context.Principal.GetEmail(), appSettings) is not { } username)
            {
              context.RejectPrincipal();
              await context.HttpContext.SignOutAsync();
              return;
            }

            var now = context.Options.TimeProvider.GetUtcNow();
            if (context.Properties.IssuedUtc is { } issued && now - issued < TimeSpan.FromMinutes(15)) return;

            var user = await new TableService().GetUserAsync(username);
            if (user is null)
            {
              context.RejectPrincipal();
              await context.HttpContext.SignOutAsync();
              return;
            }

            context.ReplacePrincipal(CreatePrincipal(user));
            if (context.Properties.IssuedUtc is null || context.Properties.ExpiresUtc is null)
            {
              context.Properties.IssuedUtc = now;
              context.Properties.ExpiresUtc = now + context.Options.ExpireTimeSpan;
            }
            context.ShouldRenew = true;
          }
        };
      })
      .AddOpenIdConnect("Microsoft", o =>
      {
        o.Authority = $"https://login.microsoftonline.com/{tenantId}/v2.0/";
        o.ClientId = clientId;
        o.ClientSecret = clientSecret;
        o.ResponseType = OpenIdConnectResponseType.Code;
        o.ResponseMode = OpenIdConnectResponseMode.Query;
        o.MapInboundClaims = false;
        o.Scope.Clear();
        o.Scope.Add("openid");
        o.Scope.Add("profile");
        o.Events = new()
        {
          OnTicketReceived = async context =>
          {
            var email = context.Principal.FindFirstValue("upn")?.ToLowerInvariant();
            if (GetLocalUsername(email, appSettings) is { } username && await new TableService().GetUserAsync(username) is { } user)
            {
              context.Principal = CreatePrincipal(user);
            }
            else
            {
              context.Fail("Unauthorised");
              context.Response.Redirect("/auth/denied");
              context.HandleResponse();
            }
          }
        };
      });

    builder.Services.AddAuthorizationBuilder().SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());

    string RequiredSetting(string key)
    {
      var value = builder.Configuration[key];
      return string.IsNullOrWhiteSpace(value) ? throw new InvalidOperationException($"{key} is not configured.") : value;
    }
  }

  private static string GetLocalUsername(string email, AppSettings appSettings)
  {
    if (email?.Split('@') is not [var username, var domain] || !domain.Equals(appSettings.EmailDomain, StringComparison.OrdinalIgnoreCase))
      return null;
    return TableService.IsValidRowKey(username) && !username.Any(char.IsWhiteSpace) ? username : null;
  }

  private static ClaimsPrincipal CreatePrincipal(User user)
  {
    var identity = new ClaimsIdentity(CookieAuthenticationDefaults.AuthenticationScheme);
    identity.AddClaim(new Claim(ClaimTypes.Version, AuthVersion));
    identity.AddClaim(new Claim(ClaimTypes.Name, user.DisplayName));
    identity.AddClaim(new Claim(ClaimTypes.Email, $"{user.RowKey}@{user.PartitionKey}"));
    identity.AddClaim(new Claim(ClaimTypes.GivenName, user.FirstName));
    identity.AddClaim(new Claim(ClaimTypes.Role, user.IsEditor ? Roles.Editor : Roles.Contributor));
    if (user.IsAdmin) identity.AddClaim(new Claim(ClaimTypes.Role, Roles.Admin));
    return new ClaimsPrincipal(identity);
  }

  private static readonly string[] authenticationSchemes = ["Microsoft"];

  public static void MapAuthPaths(this WebApplication app)
  {
    app.MapGet("/auth/login/challenge", [AllowAnonymous] (HttpRequest request, [FromQuery] string path = null) =>
    {
      var redirectUri = RedirectHttpResult.IsLocalUrl(path) ? path : request.PathBase.Add("/").Value;
      if (redirectUri.StartsWith("~/", StringComparison.Ordinal))
        redirectUri = request.PathBase.Value + redirectUri[1..];
      var authProperties = new AuthenticationProperties { RedirectUri = redirectUri, AllowRefresh = true, IsPersistent = true };
      return Results.Challenge(authProperties, authenticationSchemes);
    });

    app.MapPost("/auth/logout", async (HttpContext context) =>
    {
      await context.SignOutAsync();
      return Results.Redirect("/auth/login");
    }).RequireAuthorization().ValidateAntiforgery();
  }

  public static string GetEmail(this ClaimsPrincipal user) => user?.Claims.FirstOrDefault(o => o.Type == ClaimTypes.Email)?.Value;
  public static string GetFirstName(this ClaimsPrincipal user) => user?.Claims.FirstOrDefault(o => o.Type == ClaimTypes.GivenName)?.Value;
  public static string GetRoles(this ClaimsPrincipal user) => string.Join(", ", user?.Claims.Where(o => o.Type == ClaimTypes.Role).Select(o => o.Value) ?? []);
  public static string GetUsername(this ClaimsPrincipal user) => user?.Claims.FirstOrDefault(o => o.Type == ClaimTypes.Email)?.Value.Split('@')[0];
}

public static class Roles
{
  public const string Contributor = nameof(Contributor);
  public const string Editor = nameof(Editor);
  public const string Admin = nameof(Admin);
}
