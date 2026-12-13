import { expect, test } from '@playwright/test';
import * as fs from 'fs';
import { cleanupDownloads, getDefaultDownloadDir, waitForDownloadAndSave } from '../helpers/download-helper';
import { validateBowlPicksExcel } from '../helpers/excel-validator';
import { bowlLines, seedAzuriteFixtures } from '../helpers/seed-azurite-fixtures';
import { BowlPicksPage } from '../pages/bowl-picks-page';

const TEST_NAME = 'Bowl E2E Test User';
const TEST_YEAR = new Date().getUTCFullYear();
const DOWNLOAD_DIR = getDefaultDownloadDir();

test.describe('Complete bowl user flow', () => {
  test.beforeAll(async () => {
    await seedAzuriteFixtures();
    cleanupDownloads(DOWNLOAD_DIR);
  });

  test.beforeEach(() => cleanupDownloads(DOWNLOAD_DIR));
  test.afterAll(() => cleanupDownloads(DOWNLOAD_DIR));

  test('loads seeded bowl lines, makes picks, and downloads a valid workbook', async ({ page }) => {
    const bowlPicksPage = new BowlPicksPage(page);
    await bowlPicksPage.goto();
    await bowlPicksPage.waitForLoadingComplete();
    await bowlPicksPage.enterName(TEST_NAME);
    await bowlPicksPage.selectYearAndContinue(TEST_YEAR);

    expect(await bowlPicksPage.areGamesLoaded()).toBe(true);
    const gameCount = await bowlPicksPage.getGameCount();
    expect(gameCount).toBe(bowlLines().Games.length);

    const expectedPicks = await bowlPicksPage.makeAllPicks(gameCount);
    await page.locator('#confidence-1').selectOption('3');
    for (const pick of expectedPicks) {
      if (pick.confidence === 1) pick.confidence = 3;
      else if (pick.confidence <= 3) pick.confidence--;
    }
    expect(expectedPicks).toHaveLength(gameCount);
    expect(await bowlPicksPage.isConfidenceSumValid()).toBe(true);
    expect(await bowlPicksPage.isDownloadButtonEnabled()).toBe(true);

    const downloadPath = await waitForDownloadAndSave(
      page,
      () => bowlPicksPage.clickDownload(),
      DOWNLOAD_DIR
    );
    expect(fs.existsSync(downloadPath)).toBe(true);

    const validation = await validateBowlPicksExcel(downloadPath, TEST_NAME, expectedPicks, bowlLines().Games);
    expect(validation.errors).toEqual([]);
    expect(validation.isValid).toBe(true);
  });

  test('inserts confidence ranks in both directions while preserving picks', async ({ page }) => {
    const bowlPicksPage = new BowlPicksPage(page);
    await bowlPicksPage.goto();
    await bowlPicksPage.enterName('Validation Test User');
    await bowlPicksPage.selectYearAndContinue(TEST_YEAR);
    expect(await bowlPicksPage.getGameCount()).toBeGreaterThanOrEqual(4);

    await page.locator('#confidence-1').locator('xpath=ancestor::div[contains(@class,"bowl-game-card")]').locator('.bowl-control--spread button').first().click();
    await page.locator('#confidence-1').selectOption('3');
    await expect(page.locator('.bowl-game-card select')).toHaveCount(4);
    for (const [index, game] of [2, 3, 1, 4].entries()) {
      await expect(page.locator('.bowl-game-card select').nth(index)).toHaveId(`confidence-${game}`);
    }
    await expect(page.locator('#confidence-1').locator('xpath=ancestor::div[contains(@class,"bowl-game-card")]').locator('.bowl-control--spread button').first()).toHaveAttribute('aria-pressed', 'true');
    await page.locator('#confidence-1').selectOption('1');
    for (const [index, game] of [1, 2, 3, 4].entries()) {
      await expect(page.locator('.bowl-game-card select').nth(index)).toHaveId(`confidence-${game}`);
    }
    expect(await bowlPicksPage.hasDuplicateConfidenceWarning()).toBe(false);
  });
});
