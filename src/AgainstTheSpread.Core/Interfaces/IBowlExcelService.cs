using AgainstTheSpread.Core.Models;

namespace AgainstTheSpread.Core.Interfaces;

/// <summary>
/// Service for parsing and generating Excel files for bowl games.
/// Separate from regular season to avoid breaking existing functionality.
/// </summary>
public interface IBowlExcelService
{
    /// <summary>
    /// Parses the bowl lines Excel file uploaded by admin
    /// </summary>
    Task<BowlLines> ParseBowlLinesAsync(Stream excelStream, int? year = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Generates picks only when the ordered workbook slate matches the stored season JSON.
    /// Dates are excluded; game number, favorite, underdog and spread must match exactly.
    /// </summary>
    Task<byte[]> GenerateBowlPicksExcelAsync(BowlUserPicks userPicks, Stream seasonLines, BowlLines storedLines, CancellationToken cancellationToken = default);
}
