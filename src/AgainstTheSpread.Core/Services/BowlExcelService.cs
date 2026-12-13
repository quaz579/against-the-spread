using AgainstTheSpread.Core.Interfaces;
using AgainstTheSpread.Core.Models;
using OfficeOpenXml;
using System.Globalization;

namespace AgainstTheSpread.Core.Services;

/// <summary>
/// Service for parsing and generating Excel files for bowl games.
/// </summary>
public class BowlExcelService : IBowlExcelService
{
    public BowlExcelService()
    {
        ExcelPackage.LicenseContext = LicenseContext.NonCommercial;
    }

    /// <summary>
    /// Parses the bowl lines Excel file.
    /// Expected format based on "Bowl Lines" template.
    /// </summary>
    public async Task<BowlLines> ParseBowlLinesAsync(Stream excelStream, int? year = null, CancellationToken cancellationToken = default)
    {
        using var package = new ExcelPackage(excelStream);
        var season = year ?? DateTime.UtcNow.Year;
        return await Task.FromResult(new BowlLines
        {
            Year = season,
            UploadedAt = DateTime.UtcNow,
            Games = ReadGames(package, season, cancellationToken).Select(g => g.Game).ToList()
        });
    }

    private static List<(BowlGame Game, string Venue)> ReadGames(ExcelPackage package, int year, CancellationToken cancellationToken)
    {
        if (package.Workbook.Worksheets.Count == 0)
            throw new FormatException("Bowl lines workbook has no worksheet.");
        var sheet = package.Workbook.Worksheets[0];
        int header = 0, favorite = 0, line = 0, underdog = 0, venue = 0, bowl = 0, date = 0;
        for (var r = 1; r <= Math.Min(20, sheet.Dimension?.End.Row ?? 0); r++)
        {
            // All column headers must belong to the same row.
            favorite = line = underdog = venue = bowl = date = 0;
            for (var c = 1; c <= Math.Min(15, sheet.Dimension!.End.Column); c++)
            {
                switch (sheet.Cells[r, c].Text.Trim().ToLowerInvariant())
                {
                    case "favorite": favorite = c; break;
                    case "line": line = c; break;
                    case "underdog": case "under dog": underdog = c; break;
                    case "vs/at": venue = c; break;
                    case "bowl name": bowl = c; break;
                    case "date": date = c; break;
                }
            }
            if (favorite > 0 && underdog > 0)
            {
                if (line == 0 && underdog > favorite + 1) line = favorite + 1;
                if (line > 0) { header = r; break; }
            }
        }
        if (header == 0)
            throw new FormatException("Could not find required columns in Bowl Lines file.");
        // The actual season format is D:G, including a required vs/at column.
        if (favorite == 4 && underdog == 7 && venue != 6)
            throw new FormatException("Missing vs/at column in Bowl Lines file.");

        var games = new List<(BowlGame Game, string Venue)>();
        DateTime? sectionDate = null;
        for (var r = header + 1; r <= sheet.Dimension!.End.Row; r++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fav = sheet.Cells[r, favorite].Text.Trim();
            var dog = sheet.Cells[r, underdog].Text.Trim();
            var spread = sheet.Cells[r, line].Value;
            var location = venue > 0 ? sheet.Cells[r, venue].Text.Trim() : "vs";
            // Section headings precede the game columns; blank spacer rows retain the date.
            if (fav.Length == 0 && dog.Length == 0 && (spread == null || spread is string text && string.IsNullOrWhiteSpace(text)) && (venue == 0 || location.Length == 0))
            {
                for (var c = 1; c < favorite; c++)
                {
                    var heading = sheet.Cells[r, c].Text.Trim();
                    if (heading.Length == 0) continue;
                    sectionDate = TryReadDate(sheet.Cells[r, c], out var headingDate) ? headingDate : null;
                    break;
                }
                continue;
            }
            if (fav.Length == 0 || dog.Length == 0 ||
                !TryReadSpread(spread, out var points) ||
                (location != "vs" && location != "at"))
                throw new FormatException($"Incomplete or invalid bowl game at row {r}.");
            var number = games.Count + 1;
            // MinValue is the explicit unknown sentinel in the non-nullable model.
            var gameDate = sectionDate ?? DateTime.MinValue;
            if (date > 0 && !string.IsNullOrWhiteSpace(sheet.Cells[r, date].Text))
                gameDate = TryReadDate(sheet.Cells[r, date], out var parsed) ? parsed : DateTime.MinValue;
            games.Add((new BowlGame
            {
                GameNumber = number,
                BowlName = bowl > 0 ? sheet.Cells[r, bowl].Text.Trim() : $"Bowl Game {number}",
                Favorite = fav, Line = points, Underdog = dog, GameDate = gameDate
            }, location));
        }
        if (games.Count == 0) throw new FormatException("No bowl games found in Excel file.");
        return games;
    }

    private static bool TryReadDate(ExcelRange cell, out DateTime date)
    {
        if (cell.Value is DateTime typed) { date = typed; return true; }
        date = default;
        // EPPlus loads Excel date cells as numbers. Only interpret numbers with
        // a date-like format; plain numbers and time-only cells are not dates.
        if (cell.Value is double serial)
        {
            var format = System.Text.RegularExpressions.Regex.Replace(cell.Style.Numberformat.Format,
                "\"[^\"]*\"|\\\\.|\\[[^\\]]*\\]", "").ToLowerInvariant();
            if (format.Contains('d') && format.Contains('m') &&
                serial >= (cell.Worksheet.Workbook.Date1904 ? 0 : 61))
            {
                try
                {
                    date = DateTime.FromOADate(serial + (cell.Worksheet.Workbook.Date1904 ? 1462 : 0));
                    return true;
                }
                catch (ArgumentException) { return false; }
            }
            return false;
        }
        var text = cell.Text.Trim();
        // Exact formats require all three components, avoiding current-year defaults.
        string[] shortYearFormats = { "M/d/yy", "M-d-yy", "MMM d, yy", "MMMM d, yy", "MMM d yy", "MMMM d yy", "d MMM yy", "d MMMM yy" };
        if (DateTime.TryParseExact(text, shortYearFormats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out date))
            return true;
        var hasYear = System.Text.RegularExpressions.Regex.IsMatch(text, @"(?<!\d)\d{4}(?!\d)");
        return hasYear && DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
    }

    private static bool TryReadSpread(object? value, out decimal points)
    {
        // Excel numeric values are independent of culture and display formatting.
        if (value is byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal)
        {
            try
            {
                points = Convert.ToDecimal(value, CultureInfo.InvariantCulture);
                return true;
            }
            catch (OverflowException) { }
        }
        // Text accepts a sign and decimal point, never ambiguous group separators.
        const NumberStyles textStyle = NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite |
                                       NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;
        points = default;
        return value is string text && decimal.TryParse(text, textStyle, CultureInfo.InvariantCulture, out points);
    }

    /// <summary>
    /// Uses the stored season workbook as the authoritative slate and the embedded
    /// sanitized workbook only for presentation. No games come from the layout.
    /// </summary>
    public Task<byte[]> GenerateBowlPicksExcelAsync(BowlUserPicks userPicks, Stream seasonLines, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(userPicks);
        ArgumentNullException.ThrowIfNull(seasonLines);
        if (!userPicks.IsValid())
            throw new ArgumentException($"Invalid bowl picks: {userPicks.GetValidationError()}", nameof(userPicks));

        using var source = new ExcelPackage(seasonLines);
        var games = ReadGames(source, userPicks.Year, cancellationToken);
        if (games.Count != userPicks.TotalGames ||
            userPicks.Picks.Select(p => p.GameNumber).Distinct().Count() != games.Count)
            throw new ArgumentException("Picks do not match the stored bowl slate.", nameof(userPicks));
        var picks = userPicks.Picks.ToDictionary(p => p.GameNumber);
        foreach (var (game, _) in games)
        {
            var pick = picks[game.GameNumber];
            if ((pick.SpreadPick != game.Favorite && pick.SpreadPick != game.Underdog) ||
                (pick.OutrightWinner != game.Favorite && pick.OutrightWinner != game.Underdog))
                throw new ArgumentException($"Invalid team selection for game {game.GameNumber} in the stored bowl slate.", nameof(userPicks));
        }

        using var layout = typeof(BowlExcelService).Assembly.GetManifestResourceStream(
            "AgainstTheSpread.Core.Resources.BowlPicksLayout.xlsx")
            ?? throw new InvalidOperationException("Embedded bowl picks layout is missing.");
        using var package = new ExcelPackage(layout);
        var sheet = package.Workbook.Worksheets[0];
        const int firstRow = 6;
        const int layoutGames = 40;
        // Insert/delete before the footer so merges, notes and formatting travel with it.
        if (games.Count > layoutGames)
            sheet.InsertRow(firstRow + layoutGames, games.Count - layoutGames, firstRow + layoutGames - 1);
        else if (games.Count < layoutGames)
            sheet.DeleteRow(firstRow + games.Count, layoutGames - games.Count);

        sheet.Cells[3, 3].Value = $"Name: {userPicks.Name}";
        for (var i = 0; i < games.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (game, venue) = games[i];
            var pick = picks[game.GameNumber];
            var row = firstRow + i;
            sheet.Cells[row, 3].Value = game.Favorite;
            sheet.Cells[row, 4].Value = game.Line;
            // Keep the template format only when its displayed number is exact.
            if (!decimal.TryParse(sheet.Cells[row, 4].Text, NumberStyles.Number, CultureInfo.CurrentCulture, out var displayed) || displayed != game.Line)
                sheet.Cells[row, 4].Style.Numberformat.Format = "General";
            sheet.Cells[row, 5].Value = venue;
            sheet.Cells[row, 6].Value = game.Underdog;
            sheet.Cells[row, 7].Value = pick.SpreadPick;
            sheet.Cells[row, 8].Value = pick.ConfidencePoints;
            sheet.Cells[row, 9].Value = pick.OutrightWinner;
        }
        var sumRow = firstRow + games.Count;
        sheet.Cells[sumRow, 8].Formula = $"SUM(H{firstRow}:H{sumRow - 1})";
        foreach (var rule in sheet.ConditionalFormatting)
        {
            rule.Address = new ExcelAddress($"H{sumRow}");
            ((OfficeOpenXml.ConditionalFormatting.Contracts.IExcelConditionalFormattingWithFormula)rule).Formula = userPicks.ExpectedConfidenceSum.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        package.Workbook.Calculate();
        return Task.FromResult(package.GetAsByteArray());
    }
}
