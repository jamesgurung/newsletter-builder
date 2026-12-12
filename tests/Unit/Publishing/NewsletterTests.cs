using NewsletterBuilder.Entities;

namespace NewsletterBuilder.Tests.Unit.Publishing;

[Trait("Category", "Unit")]
[Trait("Feature", "Publishing")]
public class NewsletterTests
{
  [Theory]
  [InlineData("2026-01-12", 14, 59, false)]
  [InlineData("2026-01-12", 15, 29, false)]
  [InlineData("2026-01-12", 15, 30, true)]
  [InlineData("2026-01-12", 16, 0, true)]
  [InlineData("2026-07-12", 14, 29, false)]
  [InlineData("2026-07-12", 14, 30, true)]
  public void IsTimeToSend_PublicationDay_OpensAtHalfPastThreeLondonTime(string date, int utcHour, int minute, bool expected)
  {
    var newsletter = new Newsletter { RowKey = date };
    var day = DateOnly.ParseExact(date, "yyyy-MM-dd");
    var utcNow = day.ToDateTime(new TimeOnly(utcHour, minute), DateTimeKind.Utc);

    Assert.Equal(expected, newsletter.IsTimeToSend(utcNow));
  }
}
