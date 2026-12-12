using System.Text;
using System.Text.Json;
using Azure.Storage;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Azure.Storage.Blobs.Specialized;
using Azure.Storage.Sas;
using NewsletterBuilder.Entities;

namespace NewsletterBuilder;

public class BlobService
{
  internal sealed record Settings(BlobServiceClient Client, StorageSharedKeyCredential Credential, string Prefix);

  internal static Settings Defaults { get; set; }

  public static void Configure(string connectionString, string accountKey, string prefix)
  {
    var service = new BlobServiceClient(connectionString);
    Defaults = new Settings(service, new StorageSharedKeyCredential(service.AccountName, accountKey), prefix);
    PhotosUri = $"{service.Uri}photos/{prefix}/";
  }

  public static string PhotosUri { get; private set; }

  private readonly Settings settings;
  private readonly TimeProvider clock;
  private BlobServiceClient Client => (settings ?? Defaults).Client;
  private StorageSharedKeyCredential Credential => (settings ?? Defaults).Credential;
  private string StoragePrefix => (settings ?? Defaults).Prefix;

  public BlobService() => clock = TimeProvider.System;

  internal BlobService(Settings settings, TimeProvider clock)
  {
    this.settings = settings;
    this.clock = clock;
  }

  private static readonly JsonSerializerOptions jsonOptions = new() { WriteIndented = true };

  public async Task UploadImageAsync(string articleKey, string imageName, Stream stream)
  {
    ArgumentNullException.ThrowIfNull(imageName);
    var container = Client.GetBlobContainerClient("photos");
    var blobName = $"{StoragePrefix}/{articleKey}/{imageName}";
    var blob = container.GetBlockBlobClient(blobName);
    var contentType = imageName.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ? "image/jpeg" : "image/png";
    var options = new BlobUploadOptions { HttpHeaders = new BlobHttpHeaders { ContentType = contentType } };
    await blob.UploadAsync(stream, options);
  }

  public async Task<bool> DeleteImageAsync(string articleKey, string imageName)
  {
    var container = Client.GetBlobContainerClient("photos");
    var blobName = $"{StoragePrefix}/{articleKey}/{imageName}";
    return (await container.DeleteBlobIfExistsAsync(blobName, DeleteSnapshotsOption.IncludeSnapshots)).Value;
  }

  public async Task<List<string>> DeleteArticleImagesAsync(string articleKey)
  {
    var container = Client.GetBlobContainerClient("photos");
    var getBlobsOptions = new GetBlobsOptions { Prefix = $"{StoragePrefix}/{articleKey}/" };
    var imageNames = new List<string>();
    await foreach (var item in container.GetBlobsAsync(getBlobsOptions))
    {
      await container.DeleteBlobIfExistsAsync(item.Name, DeleteSnapshotsOption.IncludeSnapshots);
      imageNames.Add(item.Name.Split('/').Last());
    }
    return imageNames;
  }

  public async Task MoveImagesAsync(string oldArticleKey, string newArticleKey)
  {
    var container = Client.GetBlobContainerClient("photos");
    var getBlobsOptions = new GetBlobsOptions { Prefix = $"{StoragePrefix}/{oldArticleKey}/" };
    await foreach (var item in container.GetBlobsAsync(getBlobsOptions))
    {
      var source = container.GetBlockBlobClient(item.Name);
      var imageName = item.Name.Split('/').Last();
      var dest = container.GetBlockBlobClient($"{StoragePrefix}/{newArticleKey}/{imageName}");
      var resp = await dest.SyncCopyFromUriAsync(new Uri($"{source.Uri}?{GetSasQueryString()}"));
      if (resp.Value.CopyStatus == CopyStatus.Success)
      {
        await source.DeleteAsync();
      }
    }
  }

  public string GetSasQueryString()
  {
    var builder = new BlobSasBuilder()
    {
      BlobContainerName = "photos",
      Resource = "c",
      StartsOn = clock.GetUtcNow().AddMinutes(-2),
      ExpiresOn = clock.GetUtcNow().AddDays(1),
      Protocol = SasProtocol.Https
    };
    builder.SetPermissions(BlobSasPermissions.Read);
    return builder.ToSasQueryParameters(Credential).ToString();
  }

  public string GetSasQueryString(string articleKey, string imageName)
  {
    var builder = new BlobSasBuilder()
    {
      BlobContainerName = "photos",
      BlobName = $"{StoragePrefix}/{articleKey}/{imageName}",
      Resource = "b",
      StartsOn = clock.GetUtcNow().AddMinutes(-2),
      ExpiresOn = clock.GetUtcNow().AddMinutes(5),
      Protocol = SasProtocol.Https
    };
    builder.SetPermissions(BlobSasPermissions.Read);
    return builder.ToSasQueryParameters(Credential).ToString();
  }

  public async Task<bool> ImageExistsAsync(string articleKey, string imageName)
  {
    var container = Client.GetBlobContainerClient("photos");
    var blobName = $"{StoragePrefix}/{articleKey}/{imageName}";
    return await container.GetBlobClient(blobName).ExistsAsync();
  }

  public async Task<byte[]> DownloadImageAsync(string articleKey, string imageName)
  {
    var container = Client.GetBlobContainerClient("photos");
    var blobName = $"{StoragePrefix}/{articleKey}/{imageName}";
    var response = await container.GetBlobClient(blobName).DownloadContentAsync();
    return response.Value.Content.ToArray();
  }

  public async Task PublishImagesAsync(string articleKey, IList<string> imageOrder)
  {
    ArgumentNullException.ThrowIfNull(articleKey);
    ArgumentNullException.ThrowIfNull(imageOrder);
    if (imageOrder.Count == 0) return;
    var sourceContainer = Client.GetBlobContainerClient("photos");
    var destContainer = Client.GetBlobContainerClient("$web");
    var articleKeyParts = articleKey.Split('_');
    var getBlobsOptions = new GetBlobsOptions { Prefix = $"{StoragePrefix}/{articleKey}/" };
    await foreach (var item in sourceContainer.GetBlobsAsync(getBlobsOptions))
    {
      if (!item.Name.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) && !item.Name.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
      {
        continue;
      }
      var source = sourceContainer.GetBlockBlobClient(item.Name);
      var sourceName = item.Name.Split('/').Last();
      var index = imageOrder.IndexOf(sourceName);
      if (index < 0) continue;
      var destName = imageOrder.Count == 1 ? articleKeyParts[1] : $"{articleKeyParts[1]}{index + 1}";
      var extension = sourceName.Split('.').Last();
      var dest = destContainer.GetBlockBlobClient($"{articleKeyParts[0]}/{destName}.{extension}");
      await dest.SyncCopyFromUriAsync(new Uri($"{source.Uri}?{GetSasQueryString()}"));
      await dest.SetHttpHeadersAsync(new BlobHttpHeaders
      {
        ContentType = extension.Equals("jpg", StringComparison.OrdinalIgnoreCase) ? "image/jpeg" : "image/png",
        CacheControl = "public, max-age=31536000"
      });
    }
  }

  public async Task AppendToNewsletterListAsync(NewsletterListItem item)
  {
    var container = Client.GetBlobContainerClient("$web");
    var blob = container.GetBlockBlobClient("list.json");
    var response = await blob.DownloadContentAsync();
    var list = JsonSerializer.Deserialize<List<NewsletterListItem>>(response.Value.Content);
    var existing = list.FirstOrDefault(x => x.Date == item.Date);
    if (existing is not null) list.Remove(existing);
    list.Insert(0, item);
    var json = JsonSerializer.Serialize(list.OrderByDescending(o => o.Date), jsonOptions);
    using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
    var options = new BlobUploadOptions { HttpHeaders = new BlobHttpHeaders { ContentType = "application/json" } };
    await blob.UploadAsync(stream, options);
  }

  public async Task PublishNewsletterAsync(string date, string webHtml, string emailHtml, string emailPlainText)
  {
    var container = Client.GetBlobContainerClient("$web");
    var files = new[] { ("index.html", webHtml, "text/html"), ("email.html", emailHtml, "text/html"), ("email.txt", emailPlainText, "text/plain") };
    foreach (var (fileName, contents, contentType) in files)
    {
      var blob = container.GetBlockBlobClient($"{date}/{fileName}");
      using var stream = new MemoryStream(Encoding.UTF8.GetBytes(contents));
      var options = new BlobUploadOptions { HttpHeaders = new BlobHttpHeaders { ContentType = contentType + "; charset=UTF-8" } };
      await blob.UploadAsync(stream, options);
    }
  }

  public async Task<string> ReadTextAsync(string date, string fileName)
  {
    var container = Client.GetBlobContainerClient("$web");
    var blob = container.GetBlockBlobClient($"{date}/{fileName}");
    var response = await blob.DownloadContentAsync();
    return response.Value.Content.ToString();
  }
}
