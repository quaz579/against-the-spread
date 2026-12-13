using AgainstTheSpread.Core.Models;
using AgainstTheSpread.Core.Services;
using AwesomeAssertions;
using OfficeOpenXml;
using Xunit;
using System.Globalization;

namespace AgainstTheSpread.Tests.Services;

public class BowlExcelServiceTests
{
    private readonly BowlExcelService _service;

    public BowlExcelServiceTests()
    {
        _service = new BowlExcelService();
    }

    private Stream CreateBowlLinesExcel(List<(string BowlName, string Favorite, decimal Line, string Underdog)> games)
    {
        ExcelPackage.LicenseContext = LicenseContext.NonCommercial;
        var stream = new MemoryStream();
        using (var package = new ExcelPackage())
        {
            var worksheet = package.Workbook.Worksheets.Add("Bowl Lines");

            // Headers in row 1
            worksheet.Cells[1, 1].Value = "Bowl Name";
            worksheet.Cells[1, 2].Value = "Favorite";
            worksheet.Cells[1, 3].Value = "Line";
            worksheet.Cells[1, 4].Value = "Under Dog";

            // Data rows
            int row = 2;
            foreach (var game in games)
            {
                worksheet.Cells[row, 1].Value = game.BowlName;
                worksheet.Cells[row, 2].Value = game.Favorite;
                worksheet.Cells[row, 3].Value = game.Line;
                worksheet.Cells[row, 4].Value = game.Underdog;
                row++;
            }

            package.SaveAs(stream);
        }
        stream.Position = 0;
        return stream;
    }

    [Theory]
    [InlineData("en-US", false, "General")]
    [InlineData("en-US", false, "0")]
    [InlineData("de-DE", false, "General")]
    [InlineData("de-DE", false, "0")]
    [InlineData("en-US", true, "General")]
    [InlineData("de-DE", true, "General")]
    public async Task ParseBowlLinesAsync_SpreadIsIndependentOfCultureAndDisplayFormat(string culture, bool text, string numberFormat)
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
            using var original = CreateBowlLinesExcel(new() { ("Bowl", "Favorite", -8.5m, "Underdog") });
            using var package = new ExcelPackage(original);
            var cell = package.Workbook.Worksheets[0].Cells[2, 3];
            cell.Value = text ? " -8.5 " : -8.5;
            // A numeric cell's display may round its underlying authoritative value.
            cell.Style.Numberformat.Format = numberFormat;
            using var stream = new MemoryStream(package.GetAsByteArray());
            var result = await _service.ParseBowlLinesAsync(stream, 2026);
            result.Games.Single().Line.Should().Be(-8.5m);
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Theory]
    [InlineData("en-US", "-8,5")]
    [InlineData("de-DE", "-8,5")]
    [InlineData("en-US", "1,234")]
    [InlineData("de-DE", "1,234")]
    public async Task ParseBowlLinesAsync_AmbiguousTextSpread_IsRejected(string culture, string spread)
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
            using var original = CreateBowlLinesExcel(new() { ("Bowl", "Favorite", -8.5m, "Underdog") });
            using var package = new ExcelPackage(original);
            package.Workbook.Worksheets[0].Cells[2, 3].Value = spread;
            using var stream = new MemoryStream(package.GetAsByteArray());
            await Assert.ThrowsAsync<FormatException>(() => _service.ParseBowlLinesAsync(stream, 2026));
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Fact]
    public async Task ParseBowlLinesAsync_ValidFile_ReturnsParsedLines()
    {
        // Arrange
        var games = new List<(string, string, decimal, string)>
        {
            ("Rose Bowl", "Oregon", -3.5m, "Ohio State"),
            ("Sugar Bowl", "Georgia", -6.5m, "Baylor"),
            ("Orange Bowl", "Florida State", -2.5m, "Oklahoma")
        };
        using var stream = CreateBowlLinesExcel(games);

        // Act
        var result = await _service.ParseBowlLinesAsync(stream, 2024);

        // Assert
        result.Should().NotBeNull();
        result.Year.Should().Be(2024);
        result.Games.Should().HaveCount(3);
        result.Games[0].BowlName.Should().Be("Rose Bowl");
        result.Games[0].Favorite.Should().Be("Oregon");
        result.Games[0].Line.Should().Be(-3.5m);
        result.Games[0].Underdog.Should().Be("Ohio State");
        result.Games[0].GameNumber.Should().Be(1);
    }

    [Fact]
    public async Task ParseBowlLinesAsync_DefaultYear_UsesCurrentYear()
    {
        // Arrange
        var games = new List<(string, string, decimal, string)>
        {
            ("Rose Bowl", "Oregon", -3.5m, "Ohio State")
        };
        using var stream = CreateBowlLinesExcel(games);

        // Act
        var result = await _service.ParseBowlLinesAsync(stream);

        // Assert
        result.Year.Should().Be(DateTime.UtcNow.Year);
    }

    [Fact]
    public async Task ParseBowlLinesAsync_EmptyFile_ThrowsFormatException()
    {
        // Arrange
        ExcelPackage.LicenseContext = LicenseContext.NonCommercial;
        using (var package = new ExcelPackage())
        {
            var worksheet = package.Workbook.Worksheets.Add("Bowl Lines");
            worksheet.Cells[1, 1].Value = "Bowl Name";
            worksheet.Cells[1, 2].Value = "Favorite";
            worksheet.Cells[1, 3].Value = "Line";
            worksheet.Cells[1, 4].Value = "Under Dog";

            var stream = new MemoryStream();
            package.SaveAs(stream);
            stream.Position = 0;

            // Act & Assert
            await Assert.ThrowsAsync<FormatException>(() => 
                _service.ParseBowlLinesAsync(stream, 2024));
        }
    }

    [Fact]
    public async Task ParseBowlLinesAsync_MissingColumns_ThrowsFormatException()
    {
        // Arrange
        ExcelPackage.LicenseContext = LicenseContext.NonCommercial;
        using (var package = new ExcelPackage())
        {
            var worksheet = package.Workbook.Worksheets.Add("Bowl Lines");
            worksheet.Cells[1, 1].Value = "Only One Column";

            var stream = new MemoryStream();
            package.SaveAs(stream);
            stream.Position = 0;

            // Act & Assert
            await Assert.ThrowsAsync<FormatException>(() => 
                _service.ParseBowlLinesAsync(stream, 2024));
        }
    }

    [Fact]
    public async Task ParseBowlLinesAsync_RealBowlLines2File_UsesSectionDates()
    {
        using var stream = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Bowl-Lines-2.xlsx"));
        var result = await _service.ParseBowlLinesAsync(stream, 2025);
        result.Games[0].GameDate.Should().Be(new DateTime(2025, 12, 13));
        result.Games[1].GameDate.Should().Be(new DateTime(2025, 12, 16));
    }

    [Fact]
    public async Task ParseBowlLinesAsync_UnknownDate_UsesExplicitUnknownSentinel()
    {
        using var stream = CreateBowlLinesExcel(new() { ("Bowl", "Favorite", -3m, "Underdog") });
        var result = await _service.ParseBowlLinesAsync(stream, 2025);
        result.Games[0].GameDate.Should().Be(DateTime.MinValue);
    }

    [Fact]
    public async Task ParseBowlLinesAsync_ExplicitTwoDigitYear_IsPreserved()
    {
        using var source = CreateBowlLinesExcel(new() { ("Bowl", "Favorite", -3m, "Underdog") });
        using var package = new ExcelPackage(source);
        package.Workbook.Worksheets[0].Cells[1, 5].Value = "Date";
        package.Workbook.Worksheets[0].Cells[2, 5].Value = "12/31/25";
        using var stream = new MemoryStream(package.GetAsByteArray());
        var result = await _service.ParseBowlLinesAsync(stream, 2025);
        result.Games[0].GameDate.Should().Be(new DateTime(2025, 12, 31));
    }

    [Theory]
    [InlineData("mmm d")]
    [InlineData("m/d")]
    public async Task ParseBowlLinesAsync_ExcelSerialWithYearlessDisplay_PreservesFullDate(string format)
    {
        using var source = CreateBowlLinesExcel(new() { ("Bowl", "Favorite", -3m, "Underdog") });
        using var package = new ExcelPackage(source);
        package.Workbook.Worksheets[0].Cells[1, 5].Value = "Date";
        var cell = package.Workbook.Worksheets[0].Cells[2, 5];
        cell.Value = new DateTime(2025, 12, 31).ToOADate();
        cell.Style.Numberformat.Format = format;
        using var stream = new MemoryStream(package.GetAsByteArray());
        var result = await _service.ParseBowlLinesAsync(stream, 2026);
        result.Games[0].GameDate.Should().Be(new DateTime(2025, 12, 31));
    }

    [Theory]
    [InlineData("12-31-25")]
    [InlineData("Dec 31, 25")]
    public async Task ParseBowlLinesAsync_LegacyExplicitShortYearFormats_PreserveDate(string value)
    {
        using var source = CreateBowlLinesExcel(new() { ("Bowl", "Favorite", -3m, "Underdog") });
        using var package = new ExcelPackage(source);
        package.Workbook.Worksheets[0].Cells[1, 5].Value = "Date";
        package.Workbook.Worksheets[0].Cells[2, 5].Value = value;
        using var stream = new MemoryStream(package.GetAsByteArray());
        var result = await _service.ParseBowlLinesAsync(stream, 2026);
        result.Games[0].GameDate.Should().Be(new DateTime(2025, 12, 31));
    }

    [Theory]
    [InlineData("December 2025")]
    [InlineData("Dec 2026")]
    public async Task ParseBowlLinesAsync_MonthAndYearWithoutDay_RemainsUnknown(string value)
    {
        using var source = CreateBowlLinesExcel(new() { ("Bowl", "Favorite", -3m, "Underdog") });
        using var package = new ExcelPackage(source);
        package.Workbook.Worksheets[0].Cells[1, 5].Value = "Date";
        package.Workbook.Worksheets[0].Cells[2, 5].Value = value;
        using var stream = new MemoryStream(package.GetAsByteArray());
        (await _service.ParseBowlLinesAsync(stream, 2026)).Games[0].GameDate.Should().Be(DateTime.MinValue);
    }

    [Fact]
    public async Task ParseBowlLinesAsync_InactiveDateFormat_DoesNotTurnNumberIntoDate()
    {
        using var source = CreateBowlLinesExcel(new() { ("Bowl", "Favorite", -3m, "Underdog") });
        using var package = new ExcelPackage(source);
        package.Workbook.Worksheets[0].Cells[1, 5].Value = "Date";
        var cell = package.Workbook.Worksheets[0].Cells[2, 5];
        cell.Value = 46022d;
        cell.Style.Numberformat.Format = "0;0;mmm d";
        using var stream = new MemoryStream(package.GetAsByteArray());
        (await _service.ParseBowlLinesAsync(stream, 2026)).Games[0].GameDate.Should().Be(DateTime.MinValue);
    }

    [Fact]
    public async Task ParseBowlLinesAsync_YearlessHeading_DoesNotInventYear()
    {
        using var source = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Bowl-Lines-2.xlsx"));
        using var package = new ExcelPackage(source);
        package.Workbook.Worksheets[0].Cells[7, 3].Value = "December 13";
        using var stream = new MemoryStream(package.GetAsByteArray());
        var result = await _service.ParseBowlLinesAsync(stream, 2025);
        result.Games[0].GameDate.Should().Be(DateTime.MinValue);
    }

    [Fact]
    public async Task ParseBowlLinesAsync_RealBowlLines2File_ParsesCorrectly()
    {
        using var fileStream = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Bowl-Lines-2.xlsx"));

        // Act
        var result = await _service.ParseBowlLinesAsync(fileStream, 2025);

        // Assert
        result.Should().NotBeNull();
        result.Year.Should().Be(2025);
        result.Games.Should().HaveCount(35); // The actual file has 35 games
        result.TotalGames.Should().Be(35);

        // Expected confidence sum = N * (N + 1) / 2 = 35 * 36 / 2 = 630
        var expectedSum = result.TotalGames * (result.TotalGames + 1) / 2;
        expectedSum.Should().Be(630);

        // Verify first game
        var firstGame = result.Games[0];
        firstGame.GameNumber.Should().Be(1);
        firstGame.Favorite.Should().Be("Washington");
        firstGame.Line.Should().Be(-8.5m);
        firstGame.Underdog.Should().Be("Boise State");

        // Verify last game
        var lastGame = result.Games[34];
        lastGame.GameNumber.Should().Be(35);
        lastGame.Favorite.Should().Be("Mississippi State");
        lastGame.Line.Should().Be(-3m);
        lastGame.Underdog.Should().Be("Wake Forest");
    }
}
