using System.Collections;
using System.Reflection;
using PostmarkDotNet;

namespace NewsletterBuilder.Tests.Infrastructure;

// Program configures these legacy services before building the host. Snapshot them
// before startup or an exclusive override so a failed initialisation is reversible.
internal sealed class StaticSettings(params Type[] services) : IDisposable
{
  private readonly Func<ISimpleHttpClient> previousFactory = PostmarkClientBase.ClientFactory;
  private readonly Dictionary<FieldInfo, object> previous = services
    .SelectMany(type => type.GetFields(BindingFlags.Static | BindingFlags.NonPublic))
    .Where(field => !field.IsInitOnly && !field.IsLiteral)
    .ToDictionary(field => field, field => field.GetValue(null));

  public void Dispose()
  {
    PostmarkClientBase.ClientFactory = previousFactory;
    foreach (var (field, value) in previous)
      field.SetValue(null, value);
  }
}

// Only the image cache is a mutable readonly field. Restore only the partition
// owned by this test, leaving concurrent tests' entries alone.
internal sealed class ImageHashPartition : IDisposable
{
  private static readonly IDictionary cache = (IDictionary)typeof(DuplicationDetectionService)
    .GetField("imageHashCaches", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
  private readonly string key;
  private readonly object previous;

  public ImageHashPartition(string key)
  {
    this.key = key;
    previous = cache[key];
    cache.Remove(key);
  }

  public void Dispose()
  {
    if (previous is null) cache.Remove(key);
    else cache[key] = previous;
  }
}
