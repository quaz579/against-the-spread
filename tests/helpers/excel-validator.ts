import * as ExcelJS from 'exceljs';
import JSZip from 'jszip';
import { promises as fs } from 'fs';

/**
 * Validation result from Excel file checks
 */
export interface ValidationResult {
  isValid: boolean;
  errors: string[];
}

/**
 * Validates an Excel file generated from user picks
 * Expected structure:
 * - Row 1: Empty
 * - Row 2: Empty  
 * - Row 3: Headers (Name, Pick 1, Pick 2, ..., Pick 6)
 * - Row 4: User data (name and 6 picks)
 * 
 * @param filePath - Path to the Excel file to validate
 * @param expectedName - Expected name in the picks file
 * @param expectedPickCount - Number of picks expected (default: 6)
 * @returns Validation result with errors if any
 */
export async function validatePicksExcel(
  filePath: string,
  expectedName: string,
  expectedPickCount: number = 6
): Promise<ValidationResult> {
  const errors: string[] = [];
  
  try {
    const workbook = new ExcelJS.Workbook();
    await workbook.xlsx.readFile(filePath);
    
    const worksheet = workbook.worksheets[0];
    if (!worksheet) {
      return { isValid: false, errors: ['No worksheet found in Excel file'] };
    }
    
    // Check Row 1 is empty (ExcelJS uses 1-based indexing, so values[0] is always undefined)
    const row1 = worksheet.getRow(1);
    const row1Values = row1.values;
    if (row1Values && Array.isArray(row1Values) && row1Values.slice(1).some(v => v !== undefined && v !== null && v !== '')) {
      errors.push(`Row 1 should be empty but contains data`);
    }
    
    // Check Row 2 is empty
    const row2 = worksheet.getRow(2);
    const row2Values = row2.values;
    if (row2Values && Array.isArray(row2Values) && row2Values.slice(1).some(v => v !== undefined && v !== null && v !== '')) {
      errors.push(`Row 2 should be empty but contains data`);
    }
    
    // Check Row 3 headers
    const row3 = worksheet.getRow(3);
    const expectedHeaders = ['Name', ...Array.from({ length: expectedPickCount }, (_, i) => `Pick ${i + 1}`)];
    
    for (let i = 0; i < expectedHeaders.length; i++) {
      const cellValue = row3.getCell(i + 1).value?.toString();
      if (cellValue !== expectedHeaders[i]) {
        errors.push(`Header at column ${i + 1} should be "${expectedHeaders[i]}" but was "${cellValue}"`);
      }
    }
    
    // Check Row 4 data
    const row4 = worksheet.getRow(4);
    const actualName = row4.getCell(1).value?.toString();
    
    if (actualName !== expectedName) {
      errors.push(`Name should be "${expectedName}" but was "${actualName}"`);
    }
    
    // Check all picks are present
    let actualPickCount = 0;
    for (let i = 2; i <= expectedPickCount + 1; i++) {
      const pickValue = row4.getCell(i).value;
      if (pickValue !== null && pickValue !== undefined && pickValue !== '') {
        actualPickCount++;
      }
    }
    
    if (actualPickCount !== expectedPickCount) {
      errors.push(`Expected ${expectedPickCount} picks but found ${actualPickCount}`);
    }
    
    return {
      isValid: errors.length === 0,
      errors
    };
    
  } catch (error) {
    return {
      isValid: false,
      errors: [`Failed to read Excel file: ${error}`]
    };
  }
}

/**
 * Get all picks from the Excel file
 * 
 * @param filePath - Path to the Excel file
 * @returns Array of pick values
 */
export async function getPicksFromExcel(filePath: string): Promise<string[]> {
  const workbook = new ExcelJS.Workbook();
  await workbook.xlsx.readFile(filePath);
  
  const worksheet = workbook.worksheets[0];
  if (!worksheet) {
    return [];
  }
  
  const row4 = worksheet.getRow(4);
  const picks: string[] = [];
  
  // Picks are in columns 2-7 (Pick 1 through Pick 6)
  for (let i = 2; i <= 7; i++) {
    const pickValue = row4.getCell(i).value?.toString();
    if (pickValue) {
      picks.push(pickValue);
    }
  }
  
  return picks;
}

/**
 * A bowl pick captured from the browser and expected in the workbook.
 */
export interface ExpectedBowlPick {
  gameNumber: number;
  spreadPick: string;
  confidence: number;
  outrightWinner: string;
}

/**
 * Bowl picks validation result
 */
export interface BowlValidationResult {
  isValid: boolean;
  errors: string[];
  gameCount: number;
  confidenceSum: number;
  expectedConfidenceSum: number;
}

export interface ExpectedBowlGame {
  Favorite: string;
  Line: number;
  VsAt: string;
  Underdog: string;
}

const BOWL_HEADERS = ['Favorite', null, null, 'Underdog', 'Winner Against the Spread', 'Confidence Points', 'Outright Winner'] as const;

function isBlankCellValue(value: unknown): boolean {
  return value === null || value === undefined || (typeof value === 'string' && value.trim() === '');
}

function rowHasAnyValue(row: ExcelJS.Row): boolean {
  let hasValue = false;
  row.eachCell({ includeEmpty: false }, cell => {
    if (!isBlankCellValue(cell.value)) {
      hasValue = true;
    }
  });
  return hasValue;
}

function rowHasGameData(row: ExcelJS.Row): boolean {
  return [3, 4, 5, 6, 7, 8, 9].some(column => !isBlankCellValue(row.getCell(column).value));
}

function observedValue(value: unknown): string {
  return isBlankCellValue(value) ? '<blank>' : String(value);
}

/**
 * Validates the exact bowl workbook schema and browser-submitted selections.
 */
export async function validateBowlPicksExcel(
  filePath: string,
  expectedName: string,
  expectedPicks: readonly ExpectedBowlPick[],
  expectedGames: readonly ExpectedBowlGame[]
): Promise<BowlValidationResult> {
  const errors: string[] = [];
  const expectedGameCount = expectedPicks.length;
  const expectedConfidenceSum = (expectedGameCount * (expectedGameCount + 1)) / 2;
  let gameCount = 0;
  let confidenceSum = 0;

  try {
    // ExcelJS expects the literal r:id attribute, although the stored layout
    // uses an equivalent ns1:id binding. Normalize only the in-memory copy.
    const archive = await JSZip.loadAsync(await fs.readFile(filePath));
    const workbookPart = archive.file('xl/workbook.xml');
    if (!workbookPart) throw new Error('Missing xl/workbook.xml');
    let xml = await workbookPart.async('string');
    const relationshipNamespace = /xmlns:([\w]+)="http:\/\/schemas\.openxmlformats\.org\/officeDocument\/2006\/relationships"/g;
    const prefixes = [...xml.matchAll(relationshipNamespace)].map(match => match[1]);
    xml = xml.replace(relationshipNamespace, 'xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"');
    for (const prefix of prefixes) {
      xml = xml.replace(new RegExp(`\\b${prefix}:id=`, 'g'), 'r:id=');
    }
    archive.file('xl/workbook.xml', xml);
    const workbook = new ExcelJS.Workbook();
    await workbook.xlsx.load(await archive.generateAsync({ type: 'arraybuffer' }));

    const worksheet = workbook.worksheets[0];
    if (!worksheet) {
      return {
        isValid: false,
        errors: ['No worksheet found in Excel file'],
        gameCount,
        confidenceSum,
        expectedConfidenceSum
      };
    }

    const label = worksheet.getCell('C3').value;
    if (label !== 'Name:') {
      errors.push(`C3 label should be "Name:" but was "${observedValue(label)}"`);
    }
    const actualName = worksheet.getCell('C4').value;
    if (actualName !== expectedName) {
      errors.push(`C4 name should be "${expectedName}" but was "${observedValue(actualName)}"`);
    }
    BOWL_HEADERS.forEach((expectedHeader, index) => {
      const cell = worksheet.getRow(5).getCell(index + 3);
      if (cell.value !== expectedHeader) {
        errors.push(`Header ${cell.address} should be "${expectedHeader}" but was "${observedValue(cell.value)}"`);
      }
    });

    const gameRows: ExcelJS.Row[] = [];
    for (let rowNumber = 6; rowNumber < 6 + expectedGameCount; rowNumber++) {
      const row = worksheet.getRow(rowNumber);
      if (!rowHasGameData(row)) {
        break;
      }
      gameRows.push(row);
    }
    gameCount = gameRows.length;

    if (gameCount !== expectedGameCount) {
      errors.push(`Expected ${expectedGameCount} contiguous game rows but found ${gameCount}`);
    }

    const confidenceValues: number[] = [];
    gameRows.forEach((row, index) => {
      const expectedGame = expectedGames[index];
      if (!expectedGame) {
        errors.push(`Missing expected slate game ${index + 1}`);
      } else {
        [expectedGame.Favorite, expectedGame.Line, expectedGame.VsAt, expectedGame.Underdog].forEach((value, column) => {
          const cell = row.getCell(column + 3);
          if (cell.value !== value) {
            errors.push(`Slate ${cell.address} should be "${value}" but was "${observedValue(cell.value)}"`);
          }
        });
      }

      // Only accept the known template formats when they cannot round the value.
      // ExcelJS does not render number formats in cell.text.
      const spreadCell = row.getCell(4);
      const spreadFormat = spreadCell.numFmt ?? 'General';
      const spreadValue = spreadCell.value;
      const exactTemplateFormat = typeof spreadValue === 'number' &&
        ((spreadFormat === '0' && Number.isInteger(spreadValue)) ||
         (spreadFormat === '0.0' && Math.abs(spreadValue * 10 - Math.round(spreadValue * 10)) < 1e-9));
      if (spreadFormat !== 'General' && !exactTemplateFormat) {
        errors.push(`Slate ${spreadCell.address} number format should be "General" but was "${spreadFormat}"`);
      }

      const confidence = row.getCell(8).value;
      if (typeof confidence === 'number') {
        confidenceValues.push(confidence);
        confidenceSum += confidence;
      }

      const expectedPick = expectedPicks.find(pick => pick.gameNumber === index + 1);
      if (!expectedPick) {
        errors.push(`Missing expected pick for game ${index + 1}`);
        return;
      }

      const spreadPick = row.getCell(7).value;
      if (typeof spreadPick !== 'string' || spreadPick.trim() === '') {
        errors.push(`Game ${expectedPick.gameNumber} spread pick is blank`);
      } else if (spreadPick !== expectedPick.spreadPick) {
        errors.push(
          `Game ${expectedPick.gameNumber} spread pick should be "${expectedPick.spreadPick}" but was "${spreadPick}"`
        );
      }

      if (confidence !== expectedPick.confidence) {
        errors.push(
          `Game ${expectedPick.gameNumber} confidence should be ${expectedPick.confidence} but was ${typeof confidence === 'number' ? confidence : 'not numeric'}`
        );
      }

      const outrightWinner = row.getCell(9).value;
      if (typeof outrightWinner !== 'string' || outrightWinner.trim() === '') {
        errors.push(`Game ${expectedPick.gameNumber} outright winner is blank`);
      } else if (outrightWinner !== expectedPick.outrightWinner) {
        errors.push(
          `Game ${expectedPick.gameNumber} outright winner should be "${expectedPick.outrightWinner}" but was "${outrightWinner}"`
        );
      }
    });

    const sortedConfidenceValues = [...confidenceValues].sort((left, right) => left - right);
    const hasExpectedConfidenceSet = sortedConfidenceValues.length === expectedGameCount
      && sortedConfidenceValues.every((confidence, index) => confidence === index + 1);
    if (!hasExpectedConfidenceSet) {
      errors.push(
        `Confidence values must be the unique set 1..${expectedGameCount}; observed [${confidenceValues.join(', ')}]`
      );
    }

    if (confidenceSum !== expectedConfidenceSum) {
      errors.push(`Confidence sum should be ${expectedConfidenceSum} but was ${confidenceSum}`);
    }

    const totalRowNumber = 6 + expectedGameCount;
    const totalFormulaCell = worksheet.getRow(totalRowNumber).getCell(8);
    const expectedFormula = `SUM(H6:H${5 + expectedGameCount})`;
    if (totalFormulaCell.formula !== expectedFormula) {
      errors.push(`H${totalRowNumber} formula should be "${expectedFormula}" but was "${observedValue(totalFormulaCell.formula)}"`);
    }
    if (totalFormulaCell.result !== expectedConfidenceSum) {
      errors.push(`H${totalRowNumber} cached total should be ${expectedConfidenceSum} but was ${observedValue(totalFormulaCell.result)}`);
    }
    if (worksheet.getCell(`C${totalRowNumber + 1}`).value !== '*  Add name here') {
      errors.push('Missing name instruction below the confidence total');
    }
    for (const [rowNumber, allowedAddress] of [
      [totalRowNumber, `H${totalRowNumber}`],
      [totalRowNumber + 1, `C${totalRowNumber + 1}`]
    ] as const) {
      worksheet.getRow(rowNumber).eachCell({ includeEmpty: false }, cell => {
        // Merged instruction cells alias C; they are not additional data.
        if (cell.master.address !== allowedAddress && !isBlankCellValue(cell.value)) {
          errors.push(`Unexpected data in footer at ${cell.address}`);
        }
      });
    }
    for (let row = totalRowNumber + 2; row <= worksheet.rowCount; row++) {
      if (rowHasAnyValue(worksheet.getRow(row))) errors.push(`Unexpected data after footer at row ${row}`);
    }

    return {
      isValid: errors.length === 0,
      errors,
      gameCount,
      confidenceSum,
      expectedConfidenceSum
    };
  } catch (error) {
    return {
      isValid: false,
      errors: [`Failed to read Excel file: ${error}`],
      gameCount,
      confidenceSum,
      expectedConfidenceSum
    };
  }
}
