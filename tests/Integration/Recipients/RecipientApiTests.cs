using System.Net;
using NewsletterBuilder.Tests.Infrastructure;

namespace NewsletterBuilder.Tests.Integration.Recipients;

[Trait("Category", "Integration")]
[Trait("Feature", "Recipients")]
public class RecipientApiTests(AppFactory factory)
{
  private static readonly string[] OptedOutRecipients = [" opted-out@example.test "];

  [Fact]
  public async Task ReplaceRecipients_AdminUpload_PersistsDistinctNormalisedUnsuppressedAddresses()
  {
    using var scope = factory.Tables();
    scope.Mail.ExpectSuppressions("opted-out@example.test");
    var tables = new TableService();
    await tables.ReplaceRecipientsAsync(["old@example.test"]);
    using var admin = await factory.ClientAsync(Roles.Admin);
    var input = new[] { "Parent@Example.Test", " \"parent@example.test\" ", "\"OPTED-OUT@example.test\"", "\"Other@example.test\"", null, " " };

    var response = await admin.PostAsJsonAsync("/api/recipients", new { Recipients = input }, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    var counts = await response.Content.ReadFromJsonAsync<Dictionary<string, int>>(TestContext.Current.CancellationToken);
    Assert.Equal(2, counts["stored"]);
    Assert.Equal(1, counts["suppressed"]);
    Assert.Equal(["other@example.test", "parent@example.test"], await tables.ListRecipientsAsync());
  }

  [Fact]
  public async Task ReplaceRecipients_EmptyArray_ClearsExistingRecipients()
  {
    using var scope = factory.Tables();
    var tables = new TableService();
    await tables.ReplaceRecipientsAsync(["old@example.test"]);
    using var admin = await factory.ClientAsync(Roles.Admin);

    scope.Mail.ExpectSuppressions();
    var response = await admin.PostAsJsonAsync("/api/recipients", new { Recipients = Array.Empty<string>() }, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    Assert.Empty(await tables.ListRecipientsAsync());
  }

  [Theory]
  [InlineData("parent#1@example.test")]
  [InlineData("parent/1@example.test")]
  [InlineData("parent?1@example.test")]
  public async Task ReplaceRecipients_InvalidTableKeyInSecondBatch_RejectsUploadBeforePostmark(string invalid)
  {
    using var scope = factory.Tables();
    var tables = new TableService();
    await tables.ReplaceRecipientsAsync(["old@example.test"]);
    using var admin = await factory.ClientAsync(Roles.Admin);
    var recipients = Enumerable.Range(1, 100).Select(i => $"new{i}@example.test").Append(invalid).ToArray();

    using var response = await admin.PostAsJsonAsync("/api/recipients", new { recipients }, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    Assert.Equal("101", Assert.Single(response.Headers.GetValues("X-Invalid-Recipient-Row")));
    Assert.Equal(["old@example.test"], await tables.ListRecipientsAsync());
  }

  [Theory]
  [InlineData("missing-at")]
  [InlineData("incomplete@")]
  [InlineData("\"unclosed@example.test")]
  [InlineData("\"one@example.test\",\"two@example.test\"")]
  public async Task ReplaceRecipients_InvalidRowAmongValidAddresses_RejectsWholeUploadBeforePostmark(string invalidRow)
  {
    using var scope = factory.Tables();
    var tables = new TableService();
    await tables.ReplaceRecipientsAsync(["old@example.test"]);
    using var admin = await factory.ClientAsync(Roles.Admin);
    scope.Mail.Offline = true;
    var input = new[] { "new@example.test", invalidRow };

    using var response = await admin.PostAsJsonAsync("/api/recipients", new { Recipients = input }, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    Assert.Equal("Invalid email address at row 2. No recipients were changed.", await response.Content.ReadFromJsonAsync<string>(TestContext.Current.CancellationToken));
    Assert.Equal(["old@example.test"], await tables.ListRecipientsAsync());
  }

  [Theory]
  [InlineData(null)]
  [InlineData(" ")]
  [InlineData("not-an-address")]
  [InlineData("incomplete@")]
  public async Task ReplaceRecipients_InvalidOnly_PreservesRecipientsWithoutCallingPostmark(string input)
  {
    using var scope = factory.Tables();
    var tables = new TableService();
    await tables.ReplaceRecipientsAsync(["old@example.test"]);
    using var admin = await factory.ClientAsync(Roles.Admin);
    scope.Mail.Offline = true;

    using var response = await admin.PostAsJsonAsync("/api/recipients", new { Recipients = new[] { input } }, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    Assert.Equal(["old@example.test"], await tables.ListRecipientsAsync());
  }

  [Theory]
  [InlineData(Roles.Contributor)]
  [InlineData(Roles.Editor)]
  public async Task ReplaceRecipients_NonAdmin_PreservesExistingRecipients(string role)
  {
    using var scope = factory.Tables();
    var tables = new TableService();
    await tables.ReplaceRecipientsAsync(["original@example.test"]);
    using var client = await factory.ClientAsync(role);

    var response = await client.PostAsJsonAsync("/api/recipients", new { Recipients = Array.Empty<string>() }, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    Assert.Equal(["original@example.test"], await tables.ListRecipientsAsync());
  }

  [Fact]
  public async Task ReplaceRecipients_SuppressedAddressWithWhitespace_ExcludesAddress()
  {
    using var scope = factory.Tables();
    scope.Mail.ExpectSuppressions("opted-out@example.test");
    await new TableService().ReplaceRecipientsAsync(["old@example.test"]);
    using var admin = await factory.ClientAsync(Roles.Admin);

    var response = await admin.PostAsJsonAsync("/api/recipients", new { Recipients = OptedOutRecipients }, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    Assert.Empty(await new TableService().ListRecipientsAsync());
  }
}
