import { expect, test } from '@playwright/test';
import * as ExcelJS from 'exceljs';
import JSZip from 'jszip';
import { promises as fs } from 'fs';
import * as os from 'os';
import * as path from 'path';
import { type ExpectedBowlPick, validateBowlPicksExcel } from '../helpers/excel-validator';

const EXPECTED_NAME = 'Bowl Validator Test User';
const EXPECTED_PICKS: readonly ExpectedBowlPick[] = [
  { gameNumber: 1, spreadPick: 'Falcons', confidence: 1, outrightWinner: 'Hawks' },
  { gameNumber: 2, spreadPick: 'Bears', confidence: 2, outrightWinner: 'Wolves' }
];
const EXPECTED_GAMES = [
  { Favorite: 'Falcons', Line: -1.5, VsAt: 'vs', Underdog: 'Hawks' },
  { Favorite: 'Bears', Line: -2, VsAt: 'at', Underdog: 'Wolves' }
];
let tempDir: string;

async function writeWorkbook(configure: (worksheet: ExcelJS.Worksheet) => void): Promise<string> {
  const workbook = new ExcelJS.Workbook();
  const worksheet = workbook.addWorksheet('Bowl Picks');
  configure(worksheet);

  const filePath = path.join(tempDir, 'bowl-picks.xlsx');
  await workbook.xlsx.writeFile(filePath);
  return filePath;
}

function populateValidWorksheet(worksheet: ExcelJS.Worksheet): void {
  worksheet.getCell('C3').value = 'Name:';
  worksheet.getCell('C4').value = EXPECTED_NAME;
  worksheet.getRow(5).values = [null, null, 'Favorite', null, null, 'Underdog', 'Winner Against the Spread', 'Confidence Points', 'Outright Winner'];
  worksheet.getRow(6).values = [null, null, 'Falcons', -1.5, 'vs', 'Hawks', 'Falcons', 1, 'Hawks'];
  worksheet.getRow(7).values = [null, null, 'Bears', -2, 'at', 'Wolves', 'Bears', 2, 'Wolves'];
  worksheet.getCell('H8').value = { formula: 'SUM(H6:H7)', result: 3 };
  worksheet.getCell('C9').value = '*  Add name here';
}

test.beforeEach(async () => {
  tempDir = await fs.mkdtemp(path.join(os.tmpdir(), 'bowl-validator-'));
});

test.afterEach(async () => {
  await fs.rm(tempDir, { recursive: true, force: true });
});

test('accepts the generated bowl workbook schema and exact expected picks', async () => {
  const filePath = await writeWorkbook(populateValidWorksheet);

  const result = await validateBowlPicksExcel(filePath, EXPECTED_NAME, EXPECTED_PICKS, EXPECTED_GAMES);

  expect(result).toEqual({
    isValid: true,
    errors: [],
    gameCount: 2,
    confidenceSum: 3,
    expectedConfidenceSum: 3
  });
});

test('rejects a workbook with no game rows', async () => {
  const filePath = await writeWorkbook(worksheet => {
    worksheet.getCell('B1').value = EXPECTED_NAME;
    worksheet.getCell('A2').value = 'not a game row';
  });

  const result = await validateBowlPicksExcel(filePath, EXPECTED_NAME, EXPECTED_PICKS, EXPECTED_GAMES);

  expect(result.isValid).toBe(false);
});

test('rejects a game row with no spread pick', async () => {
  const filePath = await writeWorkbook(worksheet => {
    populateValidWorksheet(worksheet);
    worksheet.getCell('G6').value = null;
  });

  const result = await validateBowlPicksExcel(filePath, EXPECTED_NAME, EXPECTED_PICKS, EXPECTED_GAMES);

  expect(result.isValid).toBe(false);
  expect(result.errors).toContain('Game 1 spread pick is blank');
});

test('rejects a game row with no outright winner', async () => {
  const filePath = await writeWorkbook(worksheet => {
    populateValidWorksheet(worksheet);
    worksheet.getCell('I6').value = null;
  });

  const result = await validateBowlPicksExcel(filePath, EXPECTED_NAME, EXPECTED_PICKS, EXPECTED_GAMES);

  expect(result.isValid).toBe(false);
  expect(result.errors).toContain('Game 1 outright winner is blank');
});

test('rejects duplicate confidence values', async () => {
  const filePath = await writeWorkbook(worksheet => {
    populateValidWorksheet(worksheet);
    worksheet.getCell('H7').value = 1;
  });

  const result = await validateBowlPicksExcel(filePath, EXPECTED_NAME, EXPECTED_PICKS, EXPECTED_GAMES);

  expect(result.isValid).toBe(false);
  expect(result.errors).toContain('Confidence values must be the unique set 1..2; observed [1, 1]');
  expect(result.confidenceSum).toBe(2);
});

test('rejects an incorrect confidence sum', async () => {
  const filePath = await writeWorkbook(worksheet => {
    populateValidWorksheet(worksheet);
    worksheet.getCell('H7').value = 3;
  });

  const result = await validateBowlPicksExcel(filePath, EXPECTED_NAME, EXPECTED_PICKS, EXPECTED_GAMES);

  expect(result.isValid).toBe(false);
  expect(result.errors).toContain('Confidence sum should be 3 but was 4');
  expect(result.confidenceSum).toBe(4);
});

test('rejects a spread pick that differs from the expected browser selection', async () => {
  const filePath = await writeWorkbook(worksheet => {
    populateValidWorksheet(worksheet);
    worksheet.getCell('G6').value = 'Hawks';
  });

  const result = await validateBowlPicksExcel(filePath, EXPECTED_NAME, EXPECTED_PICKS, EXPECTED_GAMES);

  expect(result.errors).toContain('Game 1 spread pick should be "Falcons" but was "Hawks"');
});

test('rejects an outright winner that is incorrectly copied from the spread selection', async () => {
  const filePath = await writeWorkbook(worksheet => {
    populateValidWorksheet(worksheet);
    worksheet.getCell('I6').value = 'Falcons';
  });

  const result = await validateBowlPicksExcel(filePath, EXPECTED_NAME, EXPECTED_PICKS, EXPECTED_GAMES);

  expect(result.errors).toContain('Game 1 outright winner should be "Hawks" but was "Falcons"');
});

test('rejects a confidence value assigned to the wrong game', async () => {
  const filePath = await writeWorkbook(worksheet => {
    populateValidWorksheet(worksheet);
    worksheet.getCell('H6').value = 2;
    worksheet.getCell('H7').value = 1;
  });

  const result = await validateBowlPicksExcel(filePath, EXPECTED_NAME, EXPECTED_PICKS, EXPECTED_GAMES);

  expect(result.isValid).toBe(false);
  expect(result.errors).toContain('Game 1 confidence should be 1 but was 2');
});

for (const [cell, value] of [['C6', 'Wrong Favorite'], ['D6', -9], ['E7', 'vs'], ['F7', 'Wrong Underdog']] as const) {
  test(`rejects incorrect stored slate value at ${cell}`, async () => {
    const filePath = await writeWorkbook(worksheet => {
      populateValidWorksheet(worksheet);
      worksheet.getCell(cell).value = value;
    });
    const result = await validateBowlPicksExcel(filePath, EXPECTED_NAME, EXPECTED_PICKS, EXPECTED_GAMES);
    expect(result.isValid).toBe(false);
    expect(result.errors.some(error => error.startsWith(`Slate ${cell} should be`))).toBe(true);
  });
}

test('accepts the stored layout relationship namespace prefix', async () => {
  const filePath = await writeWorkbook(populateValidWorksheet);
  const archive = await JSZip.loadAsync(await fs.readFile(filePath));
  const xml = await archive.file('xl/workbook.xml')!.async('string');
  expect(xml).toContain('r:id=');
  archive.file('xl/workbook.xml', xml.replace(/xmlns:r=/g, 'xmlns:ns1=').replace(/r:id=/g, 'ns1:id='));
  await fs.writeFile(filePath, await archive.generateAsync({ type: 'nodebuffer' }));
  const result = await validateBowlPicksExcel(filePath, EXPECTED_NAME, EXPECTED_PICKS, EXPECTED_GAMES);
  expect(result.errors).toEqual([]);
});

// Leave the valid total/instruction intact so each case isolates the extra cell.
test('accepts the merged footer instruction used by the stored layout', async () => {
  const filePath = await writeWorkbook(worksheet => {
    populateValidWorksheet(worksheet);
    worksheet.mergeCells('C9:D9');
    worksheet.getCell('J8').font = { bold: true };
    worksheet.getCell('J9').value = '   ';
  });

  const result = await validateBowlPicksExcel(filePath, EXPECTED_NAME, EXPECTED_PICKS, EXPECTED_GAMES);

  expect(result.errors).toEqual([]);
});

for (const cell of ['A8', 'C8', 'D8', 'G8', 'I8', 'J8', 'A9', 'D9', 'G9', 'H9', 'I9', 'J9']) {
  test(`rejects extra matchup data in footer cell ${cell}`, async () => {
    const filePath = await writeWorkbook(worksheet => {
      populateValidWorksheet(worksheet);
      worksheet.getCell(cell).value = 'Extra matchup';
    });

    const result = await validateBowlPicksExcel(filePath, EXPECTED_NAME, EXPECTED_PICKS, EXPECTED_GAMES);

    expect(result.isValid).toBe(false);
    expect(result.errors).toContain(`Unexpected data in footer at ${cell}`);
  });
}

for (const source of ['cell', 'row', 'column'] as const) {
  test(`rejects a ${source} number format that rounds a half-point spread`, async () => {
    const filePath = await writeWorkbook(worksheet => {
      populateValidWorksheet(worksheet);
      if (source === 'row') worksheet.getRow(6).numFmt = '0';
      else if (source === 'column') worksheet.getColumn(4).numFmt = '0';
      else worksheet.getCell('D6').numFmt = '0';
    });

    // Verify this is a display-only mutation: the authoritative value is intact.
    const workbook = new ExcelJS.Workbook();
    await workbook.xlsx.readFile(filePath);
    expect(workbook.worksheets[0].getCell('D6').value).toBe(-1.5);
    expect(workbook.worksheets[0].getCell('D6').numFmt).toBe('0');

    const result = await validateBowlPicksExcel(filePath, EXPECTED_NAME, EXPECTED_PICKS, EXPECTED_GAMES);

    expect(result.isValid).toBe(false);
    expect(result.errors).toContain('Slate D6 number format should be "General" but was "0"');
  });
}
