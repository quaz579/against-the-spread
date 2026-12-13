`BowlPicksLayout.xlsx` is a sanitized, embedded layout derived from
`reference-docs/Bowl-Template-2026.xlsx`. It contains only static labels and
formatting: no sample games, picks, cached formulas, author information, personal
paths, printer settings, or team drawing remnants. The original reference is
unchanged. The omitted printer binary contains vendor-specific driver and device
configuration; copying it would propagate opaque machine-specific metadata. Standard
worksheet page setup, including orientation, remains in the sanitized workbook.
Rebuild it from the repository root with:

```sh
python tools/sanitize-bowl-layout.py
```

The exporter reads game rows from the requested season's stored
`bowl-lines/bowls-{year}.xlsx`, not from this layout or the JSON cache. The real
lines format is D:G (favorite, line, vs/at, underdog), with date headings and blank
rows between games. Export requires an explicit `vs/at` header and a source
`vs` or `at` value for every accepted game, including on compact worksheets.
Missing venue headers fail closed; no venue is inferred.
Row selection and displayed spread parsing match the baseline upload parser,
which skips incomplete rows. The export compares game numbers, teams, and spreads
against stored season JSON and fails closed on a mismatch. Date parsing and UI
rendering remain unchanged; export does not use dates.

Output keeps the reference's C3 name field, row 5 headers, C:F game information,
G:I selections, and footer. It inserts/deletes game rows to fit the actual slate
and updates the confidence sum and conditional-format thresholds to N(N+1)/2.
Missing season XLSX files return 404; stale/mismatched picks return 400; malformed
stored workbooks fail with a server error instead of exporting a partial slate.
