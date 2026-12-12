using System.Globalization;
using NewsletterBuilder.Entities;

namespace NewsletterBuilder.Tests.Unit.Calendar;

[Trait("Category", "Unit")]
[Trait("Feature", "Calendar")]
public class CalendarEventTests
{
  [Theory]
  [InlineData("2028-02-29", "", "29 Feb")]
  [InlineData("2028-02-29", "2028-02-29", "29 Feb")]
  [InlineData("2028-02-26", "2028-02-29", "26-29 Feb")]
  [InlineData("2028-02-29", "2028-03-01", "29 Feb-1 Mar")]
  [InlineData("2028-12-31", "2029-01-01", "31 Dec-1 Jan")]
  public void DisplayDate_CalendarRange_FormatsDatesAndPreservesTitle(string start, string end, string expected)
  {
    var original = CultureInfo.CurrentCulture;
    try
    {
      CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
      var item = new CalendarEvent { RowKey = $"{start}_{end}_Sports Day" };

      Assert.Equal(expected, item.DisplayDate);
      Assert.Equal(start, item.StartDate);
      Assert.Equal(end, item.EndDate);
      Assert.Equal("Sports Day", item.DisplayTitle);
    }
    finally
    {
      CultureInfo.CurrentCulture = original;
    }
  }
}
