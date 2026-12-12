using Microsoft.AspNetCore.Builder;

namespace NewsletterBuilder.Tests.Unit.Authentication;

[Trait("Category", "Unit")]
[Trait("Feature", "Authentication")]
public class AuthConfigTests
{
  [Theory]
  [InlineData("MicrosoftTenantId", null)]
  [InlineData("MicrosoftTenantId", " ")]
  [InlineData("MicrosoftClientId", null)]
  [InlineData("MicrosoftClientId", " ")]
  [InlineData("MicrosoftClientSecret", null)]
  [InlineData("MicrosoftClientSecret", " ")]
  [InlineData("EmailDomain", null)]
  [InlineData("EmailDomain", " ")]
  public void ConfigureAuth_RequiredSettingMissing_FailsStartup(string key, string value)
  {
    var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
    builder.Configuration["MicrosoftTenantId"] = "tenant";
    builder.Configuration["MicrosoftClientId"] = "client";
    builder.Configuration["MicrosoftClientSecret"] = "test-secret";
    builder.Configuration[key] = value;
    var settings = new AppSettings { EmailDomain = key == "EmailDomain" ? value : "example.test" };

    var error = Assert.Throws<InvalidOperationException>(() => builder.ConfigureAuth(settings));

    Assert.Equal($"{key} is not configured.", error.Message);
  }
}
