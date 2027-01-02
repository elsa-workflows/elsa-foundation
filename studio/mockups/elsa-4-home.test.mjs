// Run with node mockups/elsa-4-home.test.mjs from Studio.
import { strict as assert } from 'node:assert';
import { readFile } from 'node:fs/promises';
import { chromium } from '@playwright/test';

const browser = await chromium.launch({channel:'chrome'});
try {
  for (const [width,height] of [[1440,900], [390,844], [320,668]]) {
    const page = await browser.newPage({viewport:{width,height}, reducedMotion:'reduce'});
    page.setDefaultTimeout(4000);
    const errors = [];
    page.on('pageerror', error => errors.push(error.message));
    const aborted = [];
    page.on('requestfailed', request => {
      if (request.failure().errorText === 'net::ERR_ABORTED') aborted.push(request.url());
      else errors.push(request.url());
    });
    const click = (selector, name) => page.locator(selector).getByRole('button', {name,exact:true}).click();
    const text = selector => page.locator(selector).textContent();
    await page.goto(new URL('elsa-4-home.html', import.meta.url).href);
    assert.equal(await page.locator('main section').count(), 14);
    assert.equal(await text('h1'), 'The Orchestration Engine for .NET');
    assert.equal(await page.evaluate(() => document.body.scrollWidth), width);
    assert.equal(await page.evaluate(() => document.getAnimations().length), 0);
    assert.deepEqual(await page.locator('a[href^="#"]').evaluateAll(links => links.filter(a => !document.querySelector(a.hash)).map(a => a.hash)), []);
    if (width < 880) {
      await page.click('#menu');
      assert(await page.isVisible('#navigation'));
      await page.keyboard.press('Escape');
      assert(!await page.isVisible('#navigation'));
    }
    await page.locator('#amount').fill('500');
    await click('#demo', 'Run workflow →');
    assert.equal(await text('#summary'), 'Auto-approved');
    await page.locator('#amount').fill('550');
    await click('#demo', 'Run workflow →');
    await click('#time', '+30 days');
    await click('#time', 'Restart server');
    assert.equal(await text('#elapsed'), '30d');
    assert.match(await text('#events'), /manager task restored/);
    await click('#tasks', 'Reject');
    assert.equal(await text('#summary'), 'Rejected by manager');
    await click('#history', 'Simulate outage');
    assert.match(await text('#events'), /503/);
    await click('#history', 'Retry notification');
    assert.match(await text('#events'), /notification delivered/);
    await page.selectOption('#limit', '1500');
    assert.equal(await text('#summary'), 'Auto-approved');
    await click('#ai', 'Studio Assistant');
    await click('#agents', 'Preview change');
    await click('#agents', 'Apply change');
    assert.equal(await text('#version'), 'Version 1');
    await click('#agents', 'Test €6,000');
    await click('#agents', 'Undo');
    await click('#tasks', 'Approve');
    assert.equal(await text('#assignee'), 'Finance');
    await click('#tasks', 'Approve');
    assert.equal(await text('#summary'), 'Approved by finance');
    await click('#demo', 'Run again');
    await click('#demo', 'Approve');
    assert.equal(await text('#summary'), 'Approved by manager');
    assert.match(await text('#command'), /-- 6000 1500$/);

    for (const selector of ['#screens','#models-switch','#formats','#modes','#hosts']) {
      for (const button of await page.locator(`${selector} button`).all()) {
        await button.click();
        assert.equal(await button.getAttribute('aria-pressed'), 'true');
        if (selector === '#screens') await page.locator('#capture').evaluate(img => img.decode());
        if (selector === '#formats') {
          await click('#steps', 'Read expense');
          assert.equal(await page.locator('#snippet .active').getAttribute('data-step'), '0');
          await page.click('#snippet [data-step="2"]');
          assert.equal(await text('#steps .active'), 'Return route');
        }
      }
    }
    const download = page.waitForEvent('download');
    await page.click('a[download]');
    const archive = await download;
    assert.equal(archive.suggestedFilename(), 'ExpenseReview.zip');
    assert.equal(await archive.failure(), null);
    assert.deepEqual(await readFile(await archive.path()), await readFile(new URL('ExpenseReview.zip', import.meta.url)));
    // Chrome aborts the navigation when it hands the URL to the download manager.
    assert(aborted.every(url => url === archive.url()));
    assert.deepEqual(errors, []);
    await page.close();
    console.log(`${width}×${height} passed`);
  }
} finally {
  await browser.close();
}