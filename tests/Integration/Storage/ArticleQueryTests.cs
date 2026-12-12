using System.Net;
using Azure.Core.Pipeline;
using Azure.Data.Tables;
using Microsoft.AspNetCore.WebUtilities;

namespace NewsletterBuilder.Tests.Integration.Storage;

[Trait("Category", "Integration")]
[Trait("Feature", "Storage")]
[Trait("Infrastructure", "InProcess")]
public class ArticleQueryTests
{
  [Fact]
  public async Task ListArticles_ContinuationToken_UsesSdkDateFilterOnBothPages()
  {
    using var pages = new ArticlePages();
    using var http = new HttpClient(pages);
    var options = new TableClientOptions { Transport = new HttpClientTransport(http) };
    var credential = new TableSharedKeyCredential("fixture", Convert.ToBase64String(new byte[32]));
    var client = new TableServiceClient(new Uri("https://fixture.table.example.test"), credential, options);
    var tables = new TableService(client, "example.test");

    var articles = await tables.ListArticlesAsync("2028-02-29");

    Assert.Equal(["2028-02-29_intro", "2028-02-29_music"], articles.Select(article => article.RowKey));
    Assert.Equal(2, pages.Requests.Count);
    Assert.All(pages.Requests, uri =>
    {
      Assert.Equal("/articles()", uri.AbsolutePath);
      var filter = QueryHelpers.ParseQuery(uri.Query)["$filter"].ToString();
      Assert.Equal("PartitionKey eq 'example.test' and RowKey ge '2028-02-29' and RowKey lt '2028-03-01'", filter);
    });
    var second = QueryHelpers.ParseQuery(pages.Requests[1].Query);
    Assert.Equal("partition-token", second["NextPartitionKey"].ToString());
    Assert.Equal("row-token", second["NextRowKey"].ToString());
  }

  // The memory store evaluates LINQ locally. Let the real SDK translate it to OData
  // and consume continuation headers without making any network calls.
  private sealed class ArticlePages : HttpMessageHandler
  {
    public List<Uri> Requests { get; } = [];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
      Requests.Add(request.RequestUri);
      Assert.Equal(HttpMethod.Get, request.Method);
      Assert.InRange(Requests.Count, 1, 2);
      var name = Requests.Count == 1 ? "intro" : "music";
      var response = new HttpResponseMessage(HttpStatusCode.OK)
      {
        Content = JsonContent.Create(new { value = new[] { new { PartitionKey = "example.test", RowKey = $"2028-02-29_{name}" } } },
          options: System.Text.Json.JsonSerializerOptions.Default)
      };
      if (Requests.Count == 1)
      {
        response.Headers.Add("x-ms-continuation-NextPartitionKey", "partition-token");
        response.Headers.Add("x-ms-continuation-NextRowKey", "row-token");
      }
      return Task.FromResult(response);
    }
  }
}
