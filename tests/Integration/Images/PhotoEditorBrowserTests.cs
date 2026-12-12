using System.Buffers.Binary;
using System.Text.Json;
using Microsoft.Playwright;
using NewsletterBuilder.Entities;
using NewsletterBuilder.Tests.Infrastructure;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using static Microsoft.Playwright.Assertions;

namespace NewsletterBuilder.Tests.Integration.Images;

[Trait("Category", "Integration"), Trait("Feature", "Images"), Trait("Infrastructure", "Browser")]
public class PhotoEditorBrowserTests(BrowserFixture browser, AppFactory factory)
{
  [Theory]
  [InlineData(1120, 630)]
  [InlineData(1600, 1200)]
  public async Task UploadPhoto_AcceptableDimensions_SavesNewsletterSizeCaptionAndUncheckedConsent(int width, int height)
  {
    using var scope = factory.Tables();
    await ArticleData.CreateIssueAsync();
    await ArticleData.CreateArticleAsync(content: null);
    await using var context = await browser.NewContextAsync();
    var page = await BrowserFixture.OpenEditorAsync(context, factory, Roles.Contributor, $"/{ArticleData.Date}/music");
    var png = await page.EvaluateAsync<string>("""
      ([width, height]) => {
        const canvas = document.createElement('canvas');
        canvas.width = width;
        canvas.height = height;
        const paint = canvas.getContext('2d');
        paint.fillStyle = 'green';
        paint.fillRect(0, 0, width / 2, height);
        return canvas.toDataURL('image/png').split(',')[1];
      }
      """, new[] { width, height });
    var uploadUrl = $"**/api/articles/{ArticleData.Key}/image";
    await page.RouteAsync(uploadUrl, route => route.FulfillAsync(new() { Json = "choir.png" }));
    await page.RouteAsync(uploadUrl + "/choir.png/describe", route => route.FulfillAsync(new() { Json = "School choir" }));
    var contentUrl = $"**/api/articles/{ArticleData.Key}/content";
    await page.RouteAsync(contentUrl, route => route.FulfillAsync(new() { Json = "saved" }));
    var saved = page.WaitForRequestAsync(contentUrl);
    var upload = await page.RunAndWaitForRequestAsync(async () =>
    {
      await page.Locator(".section-image input[type=file]").First.SetInputFilesAsync(new FilePayload { Name = "camera.png", MimeType = "image/png", Buffer = Convert.FromBase64String(png) });
      if (width > 1120)
      {
        await Expect(page.Locator("#image-editor")).ToHaveCSSAsync("opacity", "1");
        await page.Locator("#image-upload").ClickAsync();
      }
    }, uploadUrl);

    Assert.Equal("image/png", upload.Headers["content-type"]);
    Assert.Equal(1120, BinaryPrimitives.ReadInt32BigEndian(upload.PostDataBuffer.AsSpan(16)));
    Assert.Equal(630, BinaryPrimitives.ReadInt32BigEndian(upload.PostDataBuffer.AsSpan(20)));
    using var content = JsonDocument.Parse((await saved).PostData);
    var photo = content.RootElement.GetProperty("sections")[0];
    Assert.Equal("choir.png", photo.GetProperty("image").GetString());
    Assert.Equal("School choir", photo.GetProperty("alt").GetString());
    Assert.False(photo.GetProperty("consent").GetBoolean());
    await Expect(page.Locator(".consent input").First).Not.ToBeCheckedAsync();
  }

  [Fact]
  public async Task BlurPhoto_SelectedRegion_ReplacesImageAndPreservesCaptionAndConsent()
  {
    using var scope = factory.Tables();
    await ArticleData.CreateIssueAsync();
    await ArticleData.CreateArticleAsync(content: JsonSerializer.Serialize(new ArticleContentData
    {
      Headline = "The concert",
      Sections = [new() { Text = "Our school choir performed.", Image = "choir.png", Alt = "The choir", IncludeImage = true, Consent = true }]
    }));
    await using var context = await browser.NewContextAsync();
    var page = await BrowserFixture.OpenEditorAsync(context, factory, Roles.Contributor, $"/{ArticleData.Date}/music");
    var imageUrl = $"**/api/articles/{ArticleData.Key}/image";
    var stripes = await page.EvaluateAsync<string>("""
      () => {
        const canvas = document.createElement('canvas');
        canvas.width = 1120;
        canvas.height = 630;
        const paint = canvas.getContext('2d');
        for (let x = 0; x < canvas.width; x += 8) {
          paint.fillStyle = x % 16 ? 'white' : 'black';
          paint.fillRect(x, 0, 8, canvas.height);
        }
        return canvas.toDataURL().split(',')[1];
      }
      """);
    await page.RouteAsync("**/choir.png?*", route => route.FulfillAsync(new() { ContentType = "image/png", BodyBytes = Convert.FromBase64String(stripes), Headers = new Dictionary<string, string> { ["Access-Control-Allow-Origin"] = "*" } }));
    await page.RouteAsync(imageUrl, route => route.FulfillAsync(new() { Json = "blurred.jpg" }));
    await page.RouteAsync(imageUrl + "/blurred.jpg/duplicate/choir.png", route => route.FulfillAsync(new() { Json = false }));
    await page.RouteAsync(imageUrl + "/choir.png", route => route.FulfillAsync(new() { Status = 204 }));
    var contentUrl = $"**/api/articles/{ArticleData.Key}/content";
    await page.RouteAsync(contentUrl, route => route.FulfillAsync(new() { Json = "saved" }));

    await page.Locator(".blur-start").ClickAsync();
    await page.WaitForFunctionAsync("() => document.getElementById('blur-canvas').getContext('2d').getImageData(0, 0, 1, 1).data[3] === 255");
    await page.Locator("#blur-canvas").ClickAsync(new() { Position = new() { X = 60, Y = 80 } });
    page.Dialog += async (_, dialog) => await dialog.AcceptAsync();
    var upload = page.WaitForRequestAsync(imageUrl);
    var delete = page.WaitForRequestAsync(imageUrl + "/choir.png");
    var saved = await page.RunAndWaitForRequestAsync(() => page.Locator("#blur-save").ClickAsync(), contentUrl);

    var request = await upload;
    Assert.Equal("image/jpeg", request.Headers["content-type"]);
    using var result = Image.Load<L8>(request.PostDataBuffer);
    // Adjacent stripes should blend at the selected point but retain contrast outside the blur radius.
    Assert.InRange(Math.Abs(result[60, 80].PackedValue - result[68, 80].PackedValue), 0, 30);
    Assert.InRange(Math.Abs(result[156, 80].PackedValue - result[164, 80].PackedValue), 220, 255);
    using var content = JsonDocument.Parse(saved.PostData);
    var section = content.RootElement.GetProperty("sections")[0];
    Assert.Equal("blurred.jpg", section.GetProperty("image").GetString());
    Assert.Equal("The choir", section.GetProperty("alt").GetString());
    Assert.True(section.GetProperty("consent").GetBoolean());
    Assert.Equal("DELETE", (await delete).Method);
    await Expect(page.Locator("#blur-editor")).ToBeHiddenAsync();
  }
}
