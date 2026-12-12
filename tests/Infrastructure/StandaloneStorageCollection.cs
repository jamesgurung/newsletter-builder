namespace NewsletterBuilder.Tests.Infrastructure;

// The application installs static SDK clients at host startup. Standalone tests
// replace and restore those clients without overlapping the HTTP fixture.
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class StandaloneStorageCollection
{
  public const string Name = "Standalone storage clients";
}

public abstract class TableServiceTest
{
  protected TableStore Store { get; } = new();
  protected TableService Tables { get; }
  protected TableServiceTest() => Tables = new TableService(Store, TestContext.Current.Test.UniqueID);
}
