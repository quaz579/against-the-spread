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
        var worksheet = package.Workbook.Worksheets[0];

        var bowlLines = new BowlLines
        {
            Games = new List<BowlGame>(),
            UploadedAt = DateTime.UtcNow,
            Year = year ?? DateTime.UtcNow.Year
        };

        // Find header row - look for "Bowl Name" or similar
        int headerRow = 0;
        int bowlNameCol = 0;
        int favoriteCol = 0;
        int lineCol = 0;
        int underdogCol = 0;
        int dateCol = 0;

        for (int row = 1; row <= 20; row++)
        {
            for (int col = 1; col <= 15; col++)
            {
                var cellValue = worksheet.Cells[row, col].Text?.Trim();
                if (cellValue != null && 
                    cellValue.Contains("Bowl", StringComparison.OrdinalIgnoreCase) &&
                    cellValue.Contains("Name", StringComparison.OrdinalIgnoreCase))
                {
                    headerRow = row;
                    bowlNameCol = col;
                }
                else if (cellValue?.Equals("Favorite", StringComparison.OrdinalIgnoreCase) == true)
                {
                    if (headerRow == 0) headerRow = row;
                    favoriteCol = col;
                }
                else if (cellValue?.Equals("Line", StringComparison.OrdinalIgnoreCase) == true)
                {
                    lineCol = col;
                }
                else if (cellValue?.Contains("Under", StringComparison.OrdinalIgnoreCase) == true)
                {
                    underdogCol = col;
                }
                else if (cellValue?.Contains("Date", StringComparison.OrdinalIgnoreCase) == true)
                {
                    dateCol = col;
                }
            }
            if (headerRow > 0 && favoriteCol > 0 && lineCol > 0 && underdogCol > 0) break;
        }

        if (favoriteCol == 0 || lineCol == 0 || underdogCol == 0)
        {
            throw new FormatException("Could not find required columns in Bowl Lines file.");
        }

        // Parse games
        int gameNumber = 0;
        var endRow = worksheet.Dimension?.End.Row ?? headerRow;
        for (int row = headerRow + 1; row <= endRow; row++)
        {
            var favoriteValue = worksheet.Cells[row, favoriteCol].Text?.Trim();
            if (string.IsNullOrEmpty(favoriteValue)) continue;

            var lineText = worksheet.Cells[row, lineCol].Text?.Trim();
            var underdog = worksheet.Cells[row, underdogCol].Text?.Trim();
            var bowlName = bowlNameCol > 0 ? worksheet.Cells[row, bowlNameCol].Text?.Trim() : $"Bowl Game {gameNumber + 1}";
            var dateText = dateCol > 0 ? worksheet.Cells[row, dateCol].Text?.Trim() : null;

            if (string.IsNullOrEmpty(lineText) || string.IsNullOrEmpty(underdog))
                continue;

            if (!decimal.TryParse(lineText, out decimal line))
                continue;

            gameNumber++;
            DateTime gameDate = DateTime.UtcNow;
            if (!string.IsNullOrEmpty(dateText) && DateTime.TryParse(dateText, out DateTime parsedDate))
            {
                gameDate = parsedDate;
            }

            var game = new BowlGame
            {
                GameNumber = gameNumber,
                BowlName = bowlName ?? $"Bowl Game {gameNumber}",
                Favorite = favoriteValue,
                Line = line,
                Underdog = underdog,
                GameDate = gameDate
            };

            bowlLines.Games.Add(game);
        }

        if (bowlLines.Games.Count == 0)
        {
            throw new FormatException("No bowl games found in Excel file.");
        }

        return await Task.FromResult(bowlLines);
    }

    private static List<(BowlGame Game, string Venue)> ReadExportGames(ExcelPackage package, CancellationToken cancellationToken)
    {
        var worksheet = package.Workbook.Worksheets[0];

        var games = new List<(BowlGame Game, string Venue)>();

        // Match the upload parser header/row selection and displayed spread exactly.
        // Keep this independent: export needs no dates or changes to the stored JSON.
        int headerRow = 0;
        int bowlNameCol = 0;
        int favoriteCol = 0;
        int lineCol = 0;
        int underdogCol = 0;
        int venueCol = 0;

        for (int row = 1; row <= 20; row++)
        {
            for (int col = 1; col <= 15; col++)
            {
                var cellValue = worksheet.Cells[row, col].Text?.Trim();
                if (cellValue != null &&
                    cellValue.Contains("Bowl", StringComparison.OrdinalIgnoreCase) &&
                    cellValue.Contains("Name", StringComparison.OrdinalIgnoreCase))
                {
                    headerRow = row;
                    bowlNameCol = col;
                }
                else if (cellValue?.Equals("Favorite", StringComparison.OrdinalIgnoreCase) == true)
                {
                    if (headerRow == 0) headerRow = row;
                    favoriteCol = col;
                }
                else if (cellValue?.Equals("Line", StringComparison.OrdinalIgnoreCase) == true)
                {
                    lineCol = col;
                }
                else if (cellValue?.Contains("Under", StringComparison.OrdinalIgnoreCase) == true)
                {
                    underdogCol = col;
                }
                else if (cellValue?.Equals("vs/at", StringComparison.OrdinalIgnoreCase) == true)
                {
                    venueCol = col;
                }
            }
            if (headerRow > 0 && favoriteCol > 0 && lineCol > 0 && underdogCol > 0) break;
        }

        if (favoriteCol == 0 || lineCol == 0 || underdogCol == 0)
        {
            throw new FormatException("Could not find required columns in Bowl Lines file.");
        }

        // Parse games
        int gameNumber = 0;
        var endRow = worksheet.Dimension?.End.Row ?? headerRow;
        for (int row = headerRow + 1; row <= endRow; row++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var favoriteValue = worksheet.Cells[row, favoriteCol].Text?.Trim();
            if (string.IsNullOrEmpty(favoriteValue)) continue;

            var lineText = worksheet.Cells[row, lineCol].Text?.Trim();
            var underdog = worksheet.Cells[row, underdogCol].Text?.Trim();
            var bowlName = bowlNameCol > 0 ? worksheet.Cells[row, bowlNameCol].Text?.Trim() : $"Bowl Game {gameNumber + 1}";

            if (string.IsNullOrEmpty(lineText) || string.IsNullOrEmpty(underdog))
                continue;

            if (!decimal.TryParse(lineText, out decimal line))
                continue;

            gameNumber++;
            // Only an accepted baseline row supplies venue. Compact legacy sheets
            // have no venue slot and retain the established neutral-site default.
            // A gap between line and underdog could hide venue, so fail closed.
            if (venueCol == 0 && underdogCol != lineCol + 1)
                throw new FormatException("Missing vs/at column in Bowl Lines file.");
            var venue = venueCol > 0 ? worksheet.Cells[row, venueCol].Text.Trim() : "vs";
            if (venue != "vs" && venue != "at")
                throw new FormatException($"Invalid vs/at value at row {row}.");

            var game = new BowlGame
            {
                GameNumber = gameNumber,
                BowlName = bowlName ?? $"Bowl Game {gameNumber}",
                Favorite = favoriteValue,
                Line = line,
                Underdog = underdog
            };

            games.Add((game, venue));
        }

        if (games.Count == 0)
        {
            throw new FormatException("No bowl games found in Excel file.");
        }

        return games;
    }

    /// <summary>
    /// Checks the stored season workbook against the UI JSON slate and uses the embedded
    /// sanitized workbook only for presentation. No games come from the layout.
    /// </summary>
    public Task<byte[]> GenerateBowlPicksExcelAsync(BowlUserPicks userPicks, Stream seasonLines, BowlLines storedLines, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(userPicks);
        ArgumentNullException.ThrowIfNull(seasonLines);
        ArgumentNullException.ThrowIfNull(storedLines);
        if (!userPicks.IsValid())
            throw new ArgumentException($"Invalid bowl picks: {userPicks.GetValidationError()}", nameof(userPicks));

        using var source = new ExcelPackage(seasonLines);
        var games = ReadExportGames(source, cancellationToken);
        // Compare in persisted order, including each side of the matchup. Picks alone
        // cannot detect changed spreads or opponents when the chosen team still matches.
        // Dates, bowl labels and venue are deliberately not part of the JSON contract.
        if (storedLines.Year != userPicks.Year || storedLines.Games == null ||
            !games.Select(g => (g.Game.GameNumber, g.Game.Favorite, g.Game.Underdog, g.Game.Line))
                .SequenceEqual(storedLines.Games.Select(g => (g.GameNumber, g.Favorite, g.Underdog, g.Line))))
            throw new InvalidOperationException("Stored bowl workbook does not match the season JSON slate.");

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
