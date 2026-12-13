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
    /// Generates picks using the stored season lines for game data and an embedded layout.
    /// </summary>
    Task<byte[]> GenerateBowlPicksExcelAsync(BowlUserPicks userPicks, Stream seasonLines, CancellationToken cancellationToken = default);
}
