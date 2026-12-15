using AgainstTheSpread.Core.Interfaces;
using AgainstTheSpread.Core.Models;
using AgainstTheSpread.Core.Services;
using AgainstTheSpread.Functions;
using AwesomeAssertions;
using Azure.Core.Serialization;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using OfficeOpenXml;
using System.Net;
using System.IO.Compression;
using System.Xml.Linq;
using System.Text;
using System.Text.Json;

namespace AgainstTheSpread.Tests.Functions;

// Real parser + exporter + HTTP function; only the storage boundary is substituted.
public class BowlPicksExportIntegrationTests
{
    private readonly BowlExcelService excel = new();
    private readonly IStorageService storage = Substitute.For<IStorageService>();

    private static byte[] Fixture(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    private async Task<BowlLines> ReadLines(byte[] workbook)
    {
        using var stream = new MemoryStream(workbook);
        return await excel.ParseBowlLinesAsync(stream, 2025);
    }

    private async Task<BowlUserPicks> Picks(byte[] workbook)
    {
        var lines = await ReadLines(workbook);
        storage.GetBowlLinesAsync(2025, Arg.Any<CancellationToken>()).Returns(lines);
        return new BowlUserPicks
        {
            Name = "Integration Entrant", Year = 2025, TotalGames = lines.TotalGames,
            Picks = lines.Games.Select(g => new BowlPick
            {
                GameNumber = g.GameNumber, SpreadPick = g.Favorite,
                ConfidencePoints = g.GameNumber, OutrightWinner = g.Underdog
            }).Reverse().ToList()
        };
    }

    private async Task<HttpResponseData> Submit(BowlUserPicks picks)
    {
        var context = Substitute.For<FunctionContext>();
        context.InstanceServices.Returns(new ServiceCollection()
            .AddSingleton<IOptions<WorkerOptions>>(Options.Create(new WorkerOptions
            {
                Serializer = new JsonObjectSerializer(new JsonSerializerOptions(JsonSerializerDefaults.Web))
            })).BuildServiceProvider());
        var response = Substitute.For<HttpResponseData>(context);
        response.Headers.Returns(new HttpHeadersCollection());
        response.Body = new MemoryStream();
        var request = Substitute.For<HttpRequestData>(context);
        request.Body.Returns(new MemoryStream(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(picks))));
        request.CreateResponse().Returns(response);
        return await new BowlPicksFunction(NullLogger<BowlPicksFunction>.Instance, excel, storage)
            .SubmitBowlPicks(request);
    }

    [Theory]
    [InlineData("Bowl-Lines-2.xlsx", 35)]
    public async Task StoredSeasonWorkbook_ExportsRealGamesInReferenceLayout(string fixture, int count)
    {
        var workbook = Fixture(fixture);
        var original = workbook.ToArray();
        var picks = await Picks(workbook);
        storage.GetBowlLinesWorkbookAsync(2025, Arg.Any<CancellationToken>()).Returns(workbook);

        var response = await Submit(picks);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.GetValues("Content-Type").Should().ContainSingle("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        response.Headers.GetValues("Content-Disposition").Single().Should().Contain("Integration_Entrant_Bowl_Picks_2025.xlsx");
        await storage.Received(1).GetBowlLinesWorkbookAsync(2025, Arg.Any<CancellationToken>());
        await storage.Received(1).GetBowlLinesAsync(2025, Arg.Any<CancellationToken>());
        storage.ReceivedCalls().Should().HaveCount(2); // read only; workbook and JSON
        workbook.Should().Equal(original);
        response.Body.Position = 0;
        using var output = new ExcelPackage(response.Body);
        using var layout = new ExcelPackage(new MemoryStream(Fixture("Bowl-Template-2026.xlsx")));
        var sheet = output.Workbook.Worksheets.Single();
        var reference = layout.Workbook.Worksheets[0];
        sheet.Name.Should().Be("Bowl Picks");
        sheet.Cells[3, 3].Text.Should().Be("Name:");
        sheet.Cells[4, 3].Text.Should().Be("Integration Entrant");
        sheet.Cells[4, 3].Style.Fill.BackgroundColor.Rgb.Should().Be("FFFFFF00");
        sheet.Cells[4, 3].StyleID.Should().Be(reference.Cells[4, 3].StyleID);
        sheet.MergedCells.Should().Contain("C3:F3").And.Contain("C4:F4").And.Contain($"C{count + 7}:D{count + 7}");
        sheet.Cells[5, 7].Text.Should().Be("Winner Against the Spread");
        sheet.Cells[5, 8].Text.Should().Be("Confidence Points");
        sheet.Cells[5, 9].Text.Should().Be("Outright Winner");
        for (var col = 1; col <= 9; col++)
            sheet.Column(col).Width.Should().Be(reference.Column(col).Width);
        sheet.View.ShowGridLines.Should().Be(reference.View.ShowGridLines);
        sheet.WorksheetXml.SelectSingleNode("//*[local-name()='pane']/@topLeftCell")!.Value.Should().Be(
            reference.WorksheetXml.SelectSingleNode("//*[local-name()='pane']/@topLeftCell")!.Value);
        sheet.PrinterSettings.Orientation.Should().Be(reference.PrinterSettings.Orientation);
        sheet.Protection.IsProtected.Should().Be(reference.Protection.IsProtected);
        using var source = new ExcelPackage(new MemoryStream(workbook));
        var sourceSheet = source.Workbook.Worksheets[0];
        var sourceRows = Enumerable.Range(6, sourceSheet.Dimension.End.Row - 5)
            .Where(r => !string.IsNullOrWhiteSpace(sourceSheet.Cells[r, 4].Text)).ToArray();
        foreach (var pick in picks.Picks)
        {
            var row = pick.GameNumber + 5;
            sheet.Cells[row, 7].Text.Should().Be(pick.SpreadPick);
            sheet.Cells[row, 8].GetValue<int>().Should().Be(pick.ConfidencePoints);
            sheet.Cells[row, 9].Text.Should().Be(pick.OutrightWinner);
            sheet.Row(row).Height.Should().Be(reference.Row(6).Height);
            sheet.Cells[row, 7].Style.Fill.BackgroundColor.Rgb.Should().Be(reference.Cells[6, 7].Style.Fill.BackgroundColor.Rgb);
            if (fixture == "Bowl-Lines-2.xlsx")
            {
                var sourceRow = sourceRows[pick.GameNumber - 1];
                decimal.Parse(sheet.Cells[row, 4].Text, System.Globalization.CultureInfo.InvariantCulture)
                    .Should().Be(decimal.Parse(sourceSheet.Cells[sourceRow, 5].Text));
                foreach (var col in new[] { 3, 5, 6 })
                    sheet.Cells[row, col].Value.Should().Be(sourceSheet.Cells[sourceRow, col + 1].Value);
            }
        }
        sheet.Cells[count + 6, 8].Formula.Should().Be($"SUM(H6:H{count + 5})");
        sheet.Cells[count + 6, 8].GetValue<int>().Should().Be(count * (count + 1) / 2);
        sheet.ConditionalFormatting.Should().HaveCount(3);
        foreach (var rule in sheet.ConditionalFormatting)
        {
            rule.Address.Address.Should().Be($"H{count + 6}");
            ((OfficeOpenXml.ConditionalFormatting.Contracts.IExcelConditionalFormattingWithFormula)rule).Formula.Should().Be((count * (count + 1) / 2).ToString());
        }
        sheet.Cells[count + 7, 3].Text.Should().Be("*  Add name here");
        sheet.Cells[count + 8, 3, count + 15, 9].Any(c => c.Value != null).Should().BeFalse();
        sheet.Cells[6, 3].Text.Should().NotBe("Tulsa");
    }

    [Fact]
    public async Task CompactFixtureWithoutVenue_ParsesBaselineButExportFailsClosed()
    {
        // Use the original fixture unchanged: it contains no source venue marker.
        var workbook = Fixture("Bowl Lines Test.xlsx");
        var original = workbook.ToArray();
        var lines = await ReadLines(workbook);
        lines.TotalGames.Should().Be(5);
        var picks = await Picks(workbook);
        using var source = new MemoryStream(workbook);
        var error = await Assert.ThrowsAsync<FormatException>(() =>
            excel.GenerateBowlPicksExcelAsync(picks, source, lines));
        error.Message.Should().Be("Missing vs/at column in Bowl Lines file.");
        storage.GetBowlLinesWorkbookAsync(2025, Arg.Any<CancellationToken>()).Returns(workbook);

        var response = await Submit(picks);

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        response.Headers.Contains("Content-Disposition").Should().BeFalse();
        workbook.Should().Equal(original);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Venue")]
    [InlineData("vs/at")]
    public async Task CompactWorksheet_RequiresExplicitVenueHeaderAndPreservesSourceValues(string? venueHeader)
    {
        using var package = new ExcelPackage();
        var sheet = package.Workbook.Worksheets.Add("Lines");
        sheet.Cells[1, 1].Value = "Favorite";
        sheet.Cells[1, 2].Value = "Line";
        sheet.Cells[1, 3].Value = "Underdog"; // no gap after line
        sheet.Cells[1, 4].Value = venueHeader;
        for (var row = 2; row <= 3; row++)
        {
            sheet.Cells[row, 1].Value = $"Favorite {row}";
            sheet.Cells[row, 2].Value = -3.5;
            sheet.Cells[row, 3].Value = $"Underdog {row}";
            sheet.Cells[row, 4].Value = row == 2 ? "at" : "vs";
        }
        var workbook = package.GetAsByteArray();
        var lines = await ReadLines(workbook);
        lines.Games.Select(g => g.GameNumber).Should().Equal(1, 2);
        lines.Games.Select(g => g.Favorite).Should().Equal("Favorite 2", "Favorite 3");
        lines.Games.Select(g => g.Underdog).Should().Equal("Underdog 2", "Underdog 3");
        lines.Games.Select(g => g.Line).Should().Equal(-3.5m, -3.5m);
        var picks = await Picks(workbook);
        using var source = new MemoryStream(workbook);
        if (venueHeader != "vs/at")
        {
            var error = await Assert.ThrowsAsync<FormatException>(() =>
                excel.GenerateBowlPicksExcelAsync(picks, source, lines));
            error.Message.Should().Be("Missing vs/at column in Bowl Lines file.");
            return;
        }

        using var output = new ExcelPackage(new MemoryStream(
            await excel.GenerateBowlPicksExcelAsync(picks, source, lines)));
        output.Workbook.Worksheets[0].Cells[6, 5].Text.Should().Be("at");
        output.Workbook.Worksheets[0].Cells[7, 5].Text.Should().Be("vs");
    }

    [Fact]
    public async Task SpreadFormats_MatchBaselineDisplayedSourceSpread()
    {
        var workbook = Fixture("Bowl-Lines-2.xlsx");
        var picks = await Picks(workbook);
        using var input = new MemoryStream(workbook);
        var bytes = await excel.GenerateBowlPicksExcelAsync(picks, input, await ReadLines(workbook));
        using var output = new ExcelPackage(new MemoryStream(bytes));
        using var reference = new ExcelPackage(new MemoryStream(Fixture("Bowl-Template-2026.xlsx")));
        var actual = output.Workbook.Worksheets[0];
        actual.Cells[6, 4].GetValue<decimal>().Should().Be(-8.5m);
        actual.Cells[6, 4].Text.Should().Be("-8.5");
        actual.Cells[7, 4].Style.Numberformat.Format.Should().Be(reference.Workbook.Worksheets[0].Cells[7, 4].Style.Numberformat.Format);
    }

    [Theory]
    [InlineData(5)]
    [InlineData(10)]
    public async Task FortyOrMoreGames_PreservesOutputAndLayout(int extraGames)
    {
        using var source = new ExcelPackage(new MemoryStream(Fixture("Bowl-Lines-2.xlsx")));
        var sheet = source.Workbook.Worksheets[0];
        for (var i = 0; i < extraGames; i++)
        {
            sheet.Cells[83 + i, 4].Value = $"Extra Favorite {i}";
            sheet.Cells[83 + i, 5].Value = -2.5;
            sheet.Cells[83 + i, 6].Value = "at";
            sheet.Cells[83 + i, 7].Value = $"Extra Underdog {i}";
        }
        var workbook = source.GetAsByteArray();
        var picks = await Picks(workbook);
        storage.GetBowlLinesWorkbookAsync(2025, Arg.Any<CancellationToken>()).Returns(workbook);
        var response = await Submit(picks);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Body.Position = 0;
        using var result = new ExcelPackage(response.Body);
        var actual = result.Workbook.Worksheets[0];
        var count = 35 + extraGames;
        picks.TotalGames.Should().Be(count);
        using var reference = new ExcelPackage(new MemoryStream(Fixture("Bowl-Template-2026.xlsx")));
        var layout = reference.Workbook.Worksheets[0];
        for (var col = 1; col <= 9; col++)
            actual.Column(col).Width.Should().Be(layout.Column(col).Width);
        foreach (var pick in picks.Picks)
        {
            var row = pick.GameNumber + 5;
            actual.Cells[row, 7].Text.Should().Be(pick.SpreadPick);
            actual.Cells[row, 8].GetValue<int>().Should().Be(pick.ConfidencePoints);
            actual.Cells[row, 9].Text.Should().Be(pick.OutrightWinner);
            actual.Row(row).Height.Should().Be(layout.Row(6).Height);
        }
        actual.Cells[count + 5, 3].Text.Should().Be($"Extra Favorite {extraGames - 1}");
        actual.Cells[count + 5, 5].Text.Should().Be("at");
        actual.Cells[count + 5, 4].GetValue<decimal>().Should().Be(-2.5m);
        actual.Cells[count + 5, 7].StyleID.Should().Be(actual.Cells[6, 7].StyleID);
        actual.Cells[count + 6, 8].Formula.Should().Be($"SUM(H6:H{count + 5})");
        actual.Cells[count + 6, 8].GetValue<int>().Should().Be(count * (count + 1) / 2);
        actual.MergedCells.Should().Contain($"C{count + 7}:D{count + 7}");
        actual.Cells[count + 7, 3].Text.Should().Be("*  Add name here");
        actual.Cells[count + 8, 3, count + 15, 9].Any(c => c.Value != null).Should().BeFalse();
        actual.ConditionalFormatting.Should().HaveCount(3);
        foreach (var rule in actual.ConditionalFormatting)
        {
            rule.Address.Address.Should().Be($"H{count + 6}");
            ((OfficeOpenXml.ConditionalFormatting.Contracts.IExcelConditionalFormattingWithFormula)rule).Formula
                .Should().Be((count * (count + 1) / 2).ToString());
        }
    }

    [Fact]
    public async Task MissingStoredWorkbook_ReturnsNotFoundInsteadOfSampleGames()
    {
        storage.GetBowlLinesWorkbookAsync(2025, Arg.Any<CancellationToken>()).Returns(Task.FromResult<byte[]?>(null));
        var response = await Submit(await Picks(Fixture("Bowl-Lines-2.xlsx")));
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData("count")]
    [InlineData("duplicate")]
    [InlineData("spread")]
    [InlineData("outright")]
    [InlineData("swapped")]
    public async Task MismatchedPicks_ReturnBadRequest(string mismatch)
    {
        var workbook = Fixture("Bowl-Lines-2.xlsx");
        var picks = await Picks(workbook);
        if (mismatch == "count") { picks.Picks.RemoveAt(0); picks.TotalGames--; }
        if (mismatch == "duplicate") picks.Picks[0].GameNumber = picks.Picks[1].GameNumber;
        if (mismatch == "spread") picks.Picks[0].SpreadPick = "Tulsa";
        if (mismatch == "outright") picks.Picks[0].OutrightWinner = "Tulsa";
        if (mismatch == "swapped") (picks.Picks[0].GameNumber, picks.Picks[1].GameNumber) = (picks.Picks[1].GameNumber, picks.Picks[0].GameNumber);
        storage.GetBowlLinesWorkbookAsync(2025, Arg.Any<CancellationToken>()).Returns(workbook);
        (await Submit(picks)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Theory]
    [InlineData(4, "")]
    [InlineData(5, "")]
    [InlineData(5, "bad spread")]
    [InlineData(6, "")]
    [InlineData(6, "home")]
    [InlineData(7, "")]
    public async Task ChangedStoredGame_FailsClosedAgainstOriginalPicks(int column, string value)
    {
        var workbook = Fixture("Bowl-Lines-2.xlsx");
        var picks = await Picks(workbook);
        using var broken = new ExcelPackage(new MemoryStream(workbook));
        broken.Workbook.Worksheets[0].Cells[9, column].Value = value;
        var damaged = broken.GetAsByteArray();
        using var stream = new MemoryStream(damaged);
        var parsed = await excel.ParseBowlLinesAsync(stream, 2025);
        parsed.TotalGames.Should().Be(column == 6 ? picks.TotalGames : picks.TotalGames - 1);
        storage.GetBowlLinesWorkbookAsync(2025, Arg.Any<CancellationToken>()).Returns(damaged);
        (await Submit(picks)).StatusCode.Should().Be(HttpStatusCode.InternalServerError);
    }

    [Theory]
    [InlineData("spread")]
    [InlineData("favorite")]
    [InlineData("opponent")]
    [InlineData("roles")]
    [InlineData("number")]
    [InlineData("order")]
    [InlineData("count")]
    [InlineData("year")]
    public async Task StoredJsonMismatch_FailsClosedEvenWhenSelectedTeamsStillMatch(string mismatch)
    {
        var workbook = SparseWorkbook();
        var picks = await Picks(workbook);
        // Selecting the unchanged side for both picks bypassed the old team-only check.
        foreach (var pick in picks.Picks)
            pick.OutrightWinner = pick.SpreadPick;
        using var input = new MemoryStream(workbook);
        var stored = await excel.ParseBowlLinesAsync(input, 2025);
        if (mismatch == "spread") stored.Games[0].Line -= 1m;
        if (mismatch == "favorite")
        {
            stored.Games[0].Favorite = "Old Favorite";
            var pick = picks.Picks.Single(p => p.GameNumber == 1);
            pick.SpreadPick = pick.OutrightWinner = stored.Games[0].Underdog;
        }
        if (mismatch == "opponent") stored.Games[0].Underdog = "Old Opponent";
        if (mismatch == "roles")
            (stored.Games[0].Favorite, stored.Games[0].Underdog) = (stored.Games[0].Underdog, stored.Games[0].Favorite);
        if (mismatch == "number") stored.Games[0].GameNumber = 2;
        if (mismatch == "order") stored.Games.Reverse();
        if (mismatch == "count") stored.Games.RemoveAt(0);
        if (mismatch == "year") stored.Year = 2024;
        storage.GetBowlLinesAsync(2025, Arg.Any<CancellationToken>()).Returns(stored);
        storage.GetBowlLinesWorkbookAsync(2025, Arg.Any<CancellationToken>()).Returns(workbook);

        var response = await Submit(picks);

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        response.Headers.Contains("Content-Disposition").Should().BeFalse();
        response.Body.Position = 0;
        (await new StreamReader(response.Body).ReadToEndAsync()).Should().Contain("Failed to generate bowl picks file");
    }

    [Fact]
    public async Task RepeatedMatchupsWithSwappedSpreads_FailClosed()
    {
        using var package = new ExcelPackage(new MemoryStream(SparseWorkbook()));
        var sheet = package.Workbook.Worksheets[0];
        sheet.Cells[9, 2].Value = sheet.Cells[7, 2].Value;
        sheet.Cells[9, 5].Value = sheet.Cells[7, 5].Value;
        var workbook = package.GetAsByteArray();
        var picks = await Picks(workbook);
        using var input = new MemoryStream(workbook);
        var stored = await excel.ParseBowlLinesAsync(input, 2025);
        (stored.Games[0].Line, stored.Games[1].Line) = (stored.Games[1].Line, stored.Games[0].Line);
        storage.GetBowlLinesAsync(2025, Arg.Any<CancellationToken>()).Returns(stored);
        storage.GetBowlLinesWorkbookAsync(2025, Arg.Any<CancellationToken>()).Returns(workbook);

        (await Submit(picks)).StatusCode.Should().Be(HttpStatusCode.InternalServerError);
    }

    [Fact]
    public async Task MissingStoredJson_ReturnsNotFoundInsteadOfExportingWorkbook()
    {
        var workbook = SparseWorkbook();
        var picks = await Picks(workbook);
        storage.GetBowlLinesAsync(2025, Arg.Any<CancellationToken>()).Returns(Task.FromResult<BowlLines?>(null));
        storage.GetBowlLinesWorkbookAsync(2025, Arg.Any<CancellationToken>()).Returns(workbook);

        (await Submit(picks)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    private static byte[] SparseWorkbook(string? venueHeader = "vs/at")
    {
        using var package = new ExcelPackage();
        var sheet = package.Workbook.Worksheets.Add("Lines");
        // Split headers deliberately: baseline accumulates columns across rows.
        sheet.Cells[1, 1].Value = "Bowl Name";
        sheet.Cells[1, 2].Value = "Favorite";
        sheet.Cells[2, 3].Value = "Line";
        sheet.Cells[2, 4].Value = venueHeader;
        sheet.Cells[2, 5].Value = "Under Dog";
        sheet.Cells[2, 6].Value = "Date";
        for (var row = 3; row <= 9; row++)
        {
            sheet.Cells[row, 1].Value = $"Bowl {row}";
            sheet.Cells[row, 2].Value = $"Favorite {row}";
            sheet.Cells[row, 3].Value = -8.5;
            sheet.Cells[row, 4].Value = "invalid skipped venue";
            sheet.Cells[row, 5].Value = $"Underdog {row}";
            sheet.Cells[row, 6].Value = "not a date";
        }
        sheet.Cells[3, 2].Value = null; // missing favorite
        sheet.Cells[4, 3].Value = null; // missing spread
        sheet.Cells[5, 5].Value = null; // missing underdog
        sheet.Cells[6, 3].Value = "no line"; // unparseable spread
        sheet.Cells[7, 4].Value = "at";
        sheet.Cells[7, 3].Style.Numberformat.Format = "0"; // displayed value is authoritative
        sheet.Cells[8, 2].Value = null; // gap between accepted games
        sheet.Cells[9, 4].Value = "vs";
        return package.GetAsByteArray();
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("de-DE")]
    public async Task SkippedRows_KeepBaselineNumberingSpreadAndSourceVenue(string culture)
    {
        var previous = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo(culture);
            var workbook = SparseWorkbook();
            using var input = new MemoryStream(workbook);
            var lines = await excel.ParseBowlLinesAsync(input, 2025);
            lines.Games.Select(g => g.GameNumber).Should().Equal(1, 2);
            lines.Games.Select(g => g.Favorite).Should().Equal("Favorite 7", "Favorite 9");
            var picks = await Picks(workbook);
            using var source = new MemoryStream(workbook);
            using var output = new ExcelPackage(new MemoryStream(await excel.GenerateBowlPicksExcelAsync(picks, source, await ReadLines(workbook))));
            var sheet = output.Workbook.Worksheets[0];
            for (var i = 0; i < 2; i++)
            {
                sheet.Cells[6 + i, 3].Text.Should().Be(lines.Games[i].Favorite);
                sheet.Cells[6 + i, 4].GetValue<decimal>().Should().Be(lines.Games[i].Line);
                decimal.Parse(sheet.Cells[6 + i, 4].Text).Should().Be(lines.Games[i].Line);
                sheet.Cells[6 + i, 7].Text.Should().Be(lines.Games[i].Favorite);
                sheet.Cells[6 + i, 8].GetValue<int>().Should().Be(i + 1);
            }
            sheet.Cells[6, 5].Text.Should().Be("at");
            sheet.Cells[7, 5].Text.Should().Be("vs");
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = previous; }
    }

    [Fact]
    public async Task MissingLineHeader_IsRejectedWithoutInferringAColumn()
    {
        using var package = new ExcelPackage(new MemoryStream(SparseWorkbook()));
        package.Workbook.Worksheets[0].Cells[2, 3].Value = null;
        var workbook = package.GetAsByteArray();
        var picks = await Picks(SparseWorkbook());
        using var parserInput = new MemoryStream(workbook);
        await Assert.ThrowsAsync<FormatException>(() => excel.ParseBowlLinesAsync(parserInput, 2025));
        using var exportInput = new MemoryStream(workbook);
        await Assert.ThrowsAsync<FormatException>(async () => await excel.GenerateBowlPicksExcelAsync(picks, exportInput, await ReadLines(SparseWorkbook())));
    }

    [Fact]
    public async Task MissingVenueHeader_WithPossibleVenueSlot_FailsClosed()
    {
        var workbook = SparseWorkbook(null);
        var picks = await Picks(workbook);
        using var source = new MemoryStream(workbook);
        await Assert.ThrowsAsync<FormatException>(async () => await excel.GenerateBowlPicksExcelAsync(picks, source, await ReadLines(workbook)));
    }

    [Fact]
    public async Task OldJsonWithoutVenue_RemainsCompatibleWithRawWorkbookExport()
    {
        // Legacy persisted JSON has no venue field. Venue comes only from XLSX.
        var legacy = JsonSerializer.Deserialize<BowlLines>("""
            {"Year":2025,"Games":[
              {"GameNumber":1,"BowlName":"Old Bowl","Favorite":"Favorite 7","Line":-9,"Underdog":"Underdog 7","GameDate":"2025-12-01T00:00:00"},
              {"GameNumber":2,"BowlName":"Old Bowl 2","Favorite":"Favorite 9","Line":-8.5,"Underdog":"Underdog 9","GameDate":"2025-12-02T00:00:00"}
            ]}
            """)!;
        var picks = new BowlUserPicks
        {
            Name = "Legacy Entrant", Year = legacy.Year, TotalGames = legacy.TotalGames,
            Picks = legacy.Games.Select(g => new BowlPick
            {
                GameNumber = g.GameNumber, SpreadPick = g.Favorite,
                OutrightWinner = g.Underdog, ConfidencePoints = g.GameNumber
            }).ToList()
        };
        storage.GetBowlLinesAsync(2025, Arg.Any<CancellationToken>()).Returns(legacy);
        storage.GetBowlLinesWorkbookAsync(2025, Arg.Any<CancellationToken>()).Returns(SparseWorkbook());
        var response = await Submit(picks);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        await storage.Received(1).GetBowlLinesAsync(2025, Arg.Any<CancellationToken>());
        storage.ReceivedCalls().Should().HaveCount(2);
        response.Body.Position = 0;
        using var output = new ExcelPackage(response.Body);
        output.Workbook.Worksheets[0].Cells[6, 5].Text.Should().Be("at");
        output.Workbook.Worksheets[0].Cells[7, 5].Text.Should().Be("vs");
    }

    private static void AssertNamespaceBindings(Stream workbook)
    {
        using var archive = new ZipArchive(workbook, ZipArchiveMode.Read, leaveOpen: true);
        XNamespace compatibility = "http://schemas.openxmlformats.org/markup-compatibility/2006";
        foreach (var entry in archive.Entries.Where(e => e.FullName.EndsWith(".xml") || e.FullName.EndsWith(".rels")))
        {
            using var xml = entry.Open();
            var document = XDocument.Load(xml);
            foreach (var element in document.Descendants())
            {
                var ignorable = (string?)element.Attribute(compatibility + "Ignorable");
                if (ignorable == null) continue;
                foreach (var prefix in ignorable.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                    element.GetNamespaceOfPrefix(prefix).Should().NotBeNull(
                        $"{entry.FullName} must declare the mc:Ignorable prefix {prefix}");
            }
        }
    }

    [Fact]
    public async Task LayoutAndGeneratedWorkbook_HaveValidXmlNamespaceBindings()
    {
        using var layout = typeof(BowlExcelService).Assembly.GetManifestResourceStream("AgainstTheSpread.Core.Resources.BowlPicksLayout.xlsx")!;
        AssertNamespaceBindings(layout);
        var workbook = Fixture("Bowl-Lines-2.xlsx");
        var picks = await Picks(workbook);
        using var source = new MemoryStream(workbook);
        using var output = new MemoryStream(await excel.GenerateBowlPicksExcelAsync(picks, source, await ReadLines(workbook)));
        AssertNamespaceBindings(output);
    }

    [Fact]
    public void EmbeddedLayout_ContainsOnlyStaticLabelsAndNoSampleDataOrPersonalMetadata()
    {
        using var stream = typeof(BowlExcelService).Assembly.GetManifestResourceStream("AgainstTheSpread.Core.Resources.BowlPicksLayout.xlsx");
        stream.Should().NotBeNull();
        using var archive = new System.IO.Compression.ZipArchive(stream!);
        foreach (var entry in archive.Entries)
        {
            entry.FullName.Should().NotContain("drawing").And.NotContain("person").And.NotContain("printerSettings");
            using var reader = new StreamReader(entry.Open());
            var content = reader.ReadToEnd();
            content.Should().NotContain("Tulsa").And.NotContain("Kennesaw").And.NotContain("Gary").And.NotContain("d.docs.live.net");
        }
    }
}
