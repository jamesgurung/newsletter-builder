using System.Security.Claims;

namespace NewsletterBuilder.Tests.Unit.Authentication;

[Trait("Category", "Unit")]
[Trait("Feature", "Authentication")]
public class ClaimsTests
{
  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public void ReadClaims_AbsentPrincipalOrEmptyIdentity_ReturnsNoProfileOrRoles(bool hasPrincipal)
  {
    var principal = hasPrincipal ? new ClaimsPrincipal(new ClaimsIdentity()) : null;

    Assert.Null(principal.GetUsername());
    Assert.Null(principal.GetEmail());
    Assert.Null(principal.GetFirstName());
    Assert.Empty(principal.GetRoles());
  }
}
