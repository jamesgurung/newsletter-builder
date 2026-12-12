using System.Text.Json;
using NewsletterBuilder.Entities;
using NewsletterBuilder.Tests.Infrastructure;
using static Microsoft.Playwright.Assertions;

namespace NewsletterBuilder.Tests.Integration.Articles;

[Trait("Category", "Integration"), Trait("Feature", "Articles"), Trait("Infrastructure", "Browser")]
public class ArticleEditorBrowserTests(BrowserFixture browser, AppFactory factory)
{
  [Theory]
  [InlineData(0, null, null, false, "Article cannot contain empty paragraphs.")]
  [InlineData(39, null, null, false, "Paragraphs must be at least 40 characters.")]
  [InlineData(501, null, null, false, "Paragraphs must be no longer than 500 characters.")]
  [InlineData(40, null, null, false, "All paragraphs must contain a photo.")]
  [InlineData(40, "photo.jpg", "invalid", true, "All photos must be of students, staff, or student work.")]
  [InlineData(40, "photo.jpg", "duplicate", true, "Photos cannot duplicate previously used photos.")]
  [InlineData(40, "photo.jpg", null, true, "All photos must include a description.")]
  [InlineData(500, "photo.jpg", "The choir", false, "All photos must be ticked for photo consent. You can blur faces if needed.")]
  public async Task RequestReview_InvalidParagraphOrPhoto_ExplainsWhatMustBeFixed(int length, string image, string alt, bool consent, string message)
  {
    using var scope = factory.Tables();
    await ArticleData.CreateIssueAsync();
    await ArticleData.CreateArticleAsync(content: JsonSerializer.Serialize(new ArticleContentData
    {
      Headline = "The concert",
      Sections = [new() { Text = new string('x', length), IncludeImage = true, Image = image, Alt = alt, Consent = consent }]
    }));
    await using var context = await browser.NewContextAsync();
    var page = await BrowserFixture.OpenEditorAsync(context, factory, Roles.Contributor, $"/{ArticleData.Date}/music");
    var dialogText = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
    page.Dialog += async (_, dialog) =>
    {
      await dialog.DismissAsync();
      dialogText.TrySetResult(dialog.Message);
    };

    await page.Locator("#requestaifeedback").ClickAsync();
    Assert.Equal($"Unable to request review: {message}", await dialogText.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
    await Expect(page.Locator("#aifeedback")).ToBeHiddenAsync();
  }

  [Fact]
  public async Task EditHeadline_LeavingTheField_AutosavesTrimmedTextWithExistingParagraphs()
  {
    using var scope = factory.Tables();
    await ArticleData.CreateIssueAsync();
    var original = await ArticleData.CreateArticleAsync();
    await using var context = await browser.NewContextAsync();
    var page = await BrowserFixture.OpenEditorAsync(context, factory, Roles.Contributor, $"/{ArticleData.Date}/music");
    var url = $"**/api/articles/{ArticleData.Key}/content";
    var tables = new TableService();

    await page.Locator("#headline").FillAsync("  Summer  concert ");
    var first = await page.RunAndWaitForResponseAsync(() => page.Locator(".section-text").ClickAsync(), url);
    Assert.Equal(200, first.Status);
    Assert.False(string.IsNullOrEmpty(await first.Request.HeaderValueAsync("x-xsrf-token")));
    var saved = await tables.GetArticleAsync(ArticleData.Key);
    Assert.NotEqual(original.ETag, saved.ETag);
    var content = JsonSerializer.Deserialize<ArticleContentData>(saved.Content);
    Assert.Equal("Summer concert", content.Headline);
    Assert.Equal("The choir performed.", Assert.Single(content.Sections).Text);

    await page.Locator(".section-text").FillAsync("The choir returned.");
    var second = await page.RunAndWaitForResponseAsync(() => page.Locator("#headline").ClickAsync(), url);
    Assert.Equal(200, second.Status);
    var updated = await tables.GetArticleAsync(ArticleData.Key);
    Assert.NotEqual(saved.ETag, updated.ETag);
    var edited = JsonSerializer.Deserialize<ArticleContentData>(updated.Content);
    Assert.Equal("Summer concert", edited.Headline);
    Assert.Equal("The choir returned.", Assert.Single(edited.Sections).Text);
  }

  [Fact]
  public async Task RequestReview_CaptionedPhoto_IncludesCaptionInReviewRequest()
  {
    using var scope = factory.Tables();
    await ArticleData.CreateIssueAsync();
    await ArticleData.CreateArticleAsync(content: JsonSerializer.Serialize(new ArticleContentData
    {
      Headline = "The concert",
      Sections = [new() { Text = "The school choir performed their spring concert.", IncludeImage = true, Image = "photo.jpg", Alt = "Choir on stage", Consent = true }]
    }));
    await using var context = await browser.NewContextAsync();
    var page = await BrowserFixture.OpenEditorAsync(context, factory, Roles.Contributor, $"/{ArticleData.Date}/music");
    await page.RouteAsync("**/api/aifeedback", route => route.FulfillAsync(new() { ContentType = "text/plain", Body = "- Looks good." }));
    var request = await page.RunAndWaitForRequestAsync(() => page.Locator("#requestaifeedback").ClickAsync(), "**/api/aifeedback");

    using var review = JsonDocument.Parse(request.PostData);
    Assert.Contains("[Photo - Caption: Choir on stage]", review.RootElement.GetProperty("Content").GetString());
  }

  [Theory]
  [InlineData(40)]
  [InlineData(500)]
  public async Task SubmitArticle_ReviewedParagraphWithPhotoConsent_ShowsFeedbackAndLocksEditing(int length)
  {
    using var scope = factory.Tables();
    await ArticleData.CreateIssueAsync();
    await ArticleData.CreateArticleAsync(content: JsonSerializer.Serialize(new ArticleContentData
    {
      Headline = "The concert",
      Sections = [new() { Text = new string('a', length), IncludeImage = true, Image = "choir.jpg", Alt = "The choir", Consent = true }]
    }));
    await using var context = await browser.NewContextAsync();
    var page = await BrowserFixture.OpenEditorAsync(context, factory, Roles.Contributor, $"/{ArticleData.Date}/music");
    await page.RouteAsync("**/api/aifeedback", route => route.FulfillAsync(new() { ContentType = "text/plain", Body = "- Clear description.\n- Check spelling." }));
    await page.RouteAsync($"**/api/articles/{ArticleData.Key}/submit", route => route.FulfillAsync(new() { ContentType = "application/json", Body = "\"submitted\"" }));

    await page.Locator("#requestaifeedback").ClickAsync();
    await Expect(page.Locator("#aifeedbackcontent li")).ToHaveTextAsync(["Clear description.", "Check spelling."]);
    page.Dialog += async (_, dialog) => await dialog.AcceptAsync();
    await page.Locator("#submit").ClickAsync();
    await Expect(page.Locator("#submit")).ToHaveTextAsync("Submitted to editor");
    await Expect(page.Locator("#headline")).ToHaveAttributeAsync("contenteditable", "false");
    await Expect(page.Locator(".consent input")).ToBeDisabledAsync();
  }
}
