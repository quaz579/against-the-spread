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

    private async Task<BowlUserPicks> Picks(byte[] workbook)
    {
        using var stream = new MemoryStream(workbook);
        var lines = await excel.ParseBowlLinesAsync(stream, 2025);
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
    [InlineData("Bowl Lines Test.xlsx", 5)]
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
        storage.ReceivedCalls().Should().ContainSingle(); // read only; no uploads or cache fallback
        workbook.Should().Equal(original);
        response.Body.Position = 0;
        using var output = new ExcelPackage(response.Body);
        using var layout = new ExcelPackage(new MemoryStream(Fixture("Bowl-Template-2026.xlsx")));
        var sheet = output.Workbook.Worksheets.Single();
        var reference = layout.Workbook.Worksheets[0];
        sheet.Name.Should().Be("Bowl Picks");
        sheet.Cells[3, 3].Text.Should().Be("Name: Integration Entrant");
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
                    .Should().Be(Convert.ToDecimal(sourceSheet.Cells[sourceRow, 5].Value));
                for (var col = 3; col <= 6; col++)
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
    public async Task SpreadFormats_PreserveTemplateWhenExactAndDoNotRoundFractions()
    {
        var workbook = Fixture("Bowl-Lines-2.xlsx");
        var picks = await Picks(workbook);
        using var input = new MemoryStream(workbook);
        var bytes = await excel.GenerateBowlPicksExcelAsync(picks, input);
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
    public async Task IncompleteStoredGame_IsRejectedWithoutSilentlyDroppingIt(int column, string value)
    {
        var workbook = Fixture("Bowl-Lines-2.xlsx");
        var picks = await Picks(workbook);
        using var broken = new ExcelPackage(new MemoryStream(workbook));
        broken.Workbook.Worksheets[0].Cells[9, column].Value = value;
        var damaged = broken.GetAsByteArray();
        using var stream = new MemoryStream(damaged);
        var error = await Assert.ThrowsAsync<FormatException>(() => excel.ParseBowlLinesAsync(stream, 2025));
        error.Message.Should().Contain("row 9");
        storage.GetBowlLinesWorkbookAsync(2025, Arg.Any<CancellationToken>()).Returns(damaged);
        (await Submit(picks)).StatusCode.Should().Be(HttpStatusCode.InternalServerError);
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
        using var output = new MemoryStream(await excel.GenerateBowlPicksExcelAsync(picks, source));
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
