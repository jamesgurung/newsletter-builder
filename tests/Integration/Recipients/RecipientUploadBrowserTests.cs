using System.Text;
using System.Text.Json;
using Microsoft.Playwright;
using NewsletterBuilder.Tests.Infrastructure;
using static Microsoft.Playwright.Assertions;

namespace NewsletterBuilder.Tests.Integration.Recipients;

[Trait("Category", "Integration"), Trait("Feature", "Recipients"), Trait("Infrastructure", "Browser")]
public class RecipientUploadBrowserTests(BrowserFixture browser, AppFactory factory)
{
  [Theory]
  [InlineData(200, "Upload complete. 1 stored, 1 suppressed.")]
  [InlineData(503, "Service unavailable")]
  [InlineData(400, "Invalid request")]
  public async Task UploadRecipients_OverlappingFiles_PostsAllDataRowsAndDisplaysServerCounts(int status, string message)
  {
    using var scope = factory.Tables();
    await using var context = await browser.NewContextAsync();
    var page = await BrowserFixture.OpenEditorAsync(context, factory, Roles.Admin, "/#recipients");
    await Expect(page.GetByRole(AriaRole.Tab, new() { Name = "Recipients" })).ToHaveAttributeAsync("aria-selected", "true");
    await page.RouteAsync("**/api/recipients", route => route.FulfillAsync(new()
    {
      Status = status,
      ContentType = status == 400 ? "text/plain" : "application/json",
      Body = status switch
      {
        200 => """{"stored":1,"suppressed":1}""",
        400 => "Invalid request",
        _ => "\"Service unavailable\""
      }
    }));

    var request = await page.RunAndWaitForRequestAsync(() => page.Locator("#files").SetInputFilesAsync(
    [
      new FilePayload { Name = "first.csv", MimeType = "text/csv", Buffer = Encoding.UTF8.GetBytes("header\r\n  A@Example.test \r\n") },
      new FilePayload { Name = "second.csv", MimeType = "text/csv", Buffer = Encoding.UTF8.GetBytes("\"Email Address\"\na@example.test\n\"B@EXAMPLE.TEST\"\n") }
    ]), "**/api/recipients");

    using var data = JsonDocument.Parse(request.PostData);
    Assert.Equal("POST", request.Method);
    Assert.Equal(["A@Example.test", "a@example.test", "\"B@EXAMPLE.TEST\""], data.RootElement.GetProperty("recipients").EnumerateArray().Select(item => item.GetString()));
    await Expect(page.Locator("#status")).ToHaveTextAsync(message);
    await Expect(page.Locator("#recipientcount")).ToHaveTextAsync(status == 200 ? "1" : "0");
    await Expect(page.Locator("#upload")).ToBeVisibleAsync();
  }

  [Fact]
  public async Task UploadRecipients_NoEmailAddresses_ShowsValidationAndKeepsUploadAvailable()
  {
    using var scope = factory.Tables();
    await using var context = await browser.NewContextAsync();
    var page = await BrowserFixture.OpenEditorAsync(context, factory, Roles.Admin, "/#recipients");
    await page.Locator("#files").SetInputFilesAsync(new FilePayload { Name = "empty.csv", MimeType = "text/csv", Buffer = Encoding.UTF8.GetBytes("contact\n\n") });
    await Expect(page.Locator("#status")).ToHaveTextAsync("No email addresses found in empty.csv. No recipients were changed.");
    await Expect(page.Locator("#upload")).ToBeVisibleAsync();
  }

  [Theory]
  [InlineData("new@example.test\ninvalid", 2, false)]
  [InlineData("\r\n \"E-mail Address\" \r\nnew@example.test\r\n \r\ninvalid", 5, true)]
  [InlineData("header\ncontact\nnew@example.test", 2, false)]
  public async Task UploadRecipients_InvalidRow_ShowsOriginalFileAndLineAndAllowsRetry(string rows, int line, bool multipleFiles)
  {
    using var scope = factory.Tables();
    var tables = new TableService();
    await tables.ReplaceRecipientsAsync(["old@example.test"]);
    await using var context = await browser.NewContextAsync();
    var page = await BrowserFixture.OpenEditorAsync(context, factory, Roles.Admin, "/#recipients");
    var dialogs = new List<string>();
    page.Dialog += async (_, dialog) =>
    {
      dialogs.Add(dialog.Message);
      await dialog.DismissAsync();
    };

    var files = new List<FilePayload>();
    if (multipleFiles)
      files.Add(new FilePayload { Name = "first.csv", MimeType = "text/csv", Buffer = Encoding.UTF8.GetBytes("Email\none@example.test\ntwo@example.test") });
    files.Add(new FilePayload { Name = "mixed.csv", MimeType = "text/csv", Buffer = Encoding.UTF8.GetBytes(rows) });

    var response = await page.RunAndWaitForResponseAsync(() => page.Locator("#files").SetInputFilesAsync(files), "**/api/recipients");

    Assert.Equal(400, response.Status);
    Assert.Equal(["old@example.test"], await tables.ListRecipientsAsync());
    await Expect(page.Locator("#status")).ToHaveTextAsync($"Invalid email address in mixed.csv at line {line}. No recipients were changed.");
    Assert.Empty(dialogs);
    await Expect(page.Locator("#upload")).ToBeVisibleAsync();
    await Expect(page.Locator("#files")).ToBeEnabledAsync();
  }
}
