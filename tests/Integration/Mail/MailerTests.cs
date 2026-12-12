using NewsletterBuilder.Tests.Infrastructure;

namespace NewsletterBuilder.Tests.Integration.Mail;

[Collection(StandaloneStorageCollection.Name)]
[Trait("Category", "Integration")]
[Trait("Feature", "Mail")]
[Trait("Infrastructure", "InProcess")]
public class MailerTests
{
  [Theory]
  [InlineData(true, "broadcast", "Newsletter")]
  [InlineData(false, "outbound", "Reminder")]
  public async Task Send_QueuedMessage_DeliversOnceWithSelectedStream(bool broadcast, string stream, string tag)
  {
    using var scope = new MailScope();
    scope.Mail.ExpectBatch(1);
    var mailer = new Mailer();
    mailer.Enqueue("reader@example.test", "Issue", "school@example.test", "editor@example.test", broadcast, "<p>News</p>", "News");

    await mailer.SendAsync();
    await mailer.SendAsync();

    var message = Assert.Single(scope.Mail.Messages);
    Assert.Equal("reader@example.test", message.GetProperty("To").GetString());
    Assert.Equal("school@example.test", message.GetProperty("From").GetString());
    Assert.Equal("editor@example.test", message.GetProperty("ReplyTo").GetString());
    Assert.Equal("Issue", message.GetProperty("Subject").GetString());
    Assert.Equal("<p>News</p>", message.GetProperty("HtmlBody").GetString());
    Assert.Equal("News", message.GetProperty("TextBody").GetString());
    Assert.Equal(stream, message.GetProperty("MessageStream").GetString());
    Assert.Equal(tag, message.GetProperty("Tag").GetString());
  }

  [Fact]
  public async Task Send_DevelopmentMode_DeliversOnlyFirstTwoMessagesToReplyAddress()
  {
    using var scope = new MailScope(development: true);
    scope.Mail.ExpectBatch(1);
    scope.Mail.ExpectBatch(1);
    var mailer = new Mailer();
    for (var i = 1; i <= 3; i++)
    {
      mailer.Enqueue($"reader{i}@example.test", $"Draft {i}", "school@example.test", "editor@example.test", true, "Draft");
      await mailer.SendAsync();
    }

    Assert.Equal(["Draft 1", "Draft 2"], scope.Mail.Messages.Select(message => message.GetProperty("Subject").GetString()));
    Assert.All(scope.Mail.Messages, message =>
    {
      Assert.Equal("editor@example.test", message.GetProperty("To").GetString());
      Assert.Equal("Newsletter Test", message.GetProperty("Tag").GetString());
    });
  }

  [Fact]
  public async Task Enqueue_FullBatch_RejectsExtraMessageAndSendsFirstFiveHundred()
  {
    using var scope = new MailScope();
    scope.Mail.ExpectBatch(500);
    var mailer = new Mailer();
    for (var i = 0; i < 500; i++)
      mailer.Enqueue($"reader{i}@example.test", "Issue", "school@example.test", null, true, "News");

    Assert.Throws<InvalidOperationException>(() => mailer.Enqueue("extra@example.test", "Issue", "school@example.test", null, true, "News"));
    await mailer.SendAsync();

    Assert.Equal(500, scope.Mail.Messages.Count);
    Assert.DoesNotContain(scope.Mail.Messages, message => message.GetProperty("To").GetString() == "extra@example.test");
  }

  [Fact]
  public async Task GetSuppressedRecipients_MixedCaseDuplicates_ReturnsUniqueCaseInsensitiveAddresses()
  {
    using var scope = new MailScope();
    scope.Mail.ExpectSuppressions("Reader@example.test", "reader@example.test", "Other@example.test");

    var suppressed = await Mailer.GetSuppressedRecipientsAsync();

    Assert.Equal(2, suppressed.Count);
    Assert.Contains("READER@EXAMPLE.TEST", suppressed);
    Assert.Contains("OTHER@EXAMPLE.TEST", suppressed);
  }

  [Fact]
  public async Task Send_ProviderRejectsRecipient_CompletesWithoutRetryingRejectedMessage()
  {
    using var scope = new MailScope();
    scope.Mail.ExpectBatch(1);
    scope.Mail.ExpectBatch(1);
    scope.Mail.RejectMessages = true;
    var mailer = new Mailer();
    mailer.Enqueue("inactive@example.test", "Issue", "school@example.test", null, true, "News");

    await mailer.SendAsync();
    Assert.Equal("inactive@example.test", Assert.Single(scope.Mail.Messages).GetProperty("To").GetString());

    scope.Mail.RejectMessages = false;
    mailer.Enqueue("reader@example.test", "Issue", "school@example.test", null, true, "News");
    await mailer.SendAsync();

    Assert.Equal(["inactive@example.test", "reader@example.test"], scope.Mail.Messages.Select(message => message.GetProperty("To").GetString()));
  }

  [Fact]
  public async Task Send_TransportUnavailable_PreservesQueuedMessageForRetry()
  {
    using var scope = new MailScope();
    scope.Mail.ExpectBatch(1);
    scope.Mail.ExpectBatch(1);
    var mailer = new Mailer();
    mailer.Enqueue("reader@example.test", "Issue", "school@example.test", null, true, "News");
    scope.Mail.Offline = true;

    var failure = await Record.ExceptionAsync(mailer.SendAsync);
    Assert.NotNull(failure);
    Assert.Empty(scope.Mail.Messages);

    scope.Mail.Offline = false;
    await mailer.SendAsync();
    Assert.Equal("reader@example.test", Assert.Single(scope.Mail.Messages).GetProperty("To").GetString());
  }
}
