// Exercise the published WASM application through its public sign-in button.
const { chromium } = require(process.env.PLAYWRIGHT_MODULE || 'playwright');

(async () => {
    const browser = await chromium.launch({
        args: ['--ignore-certificate-errors-spki-list=' + process.env.STAGE_SPKI]
    });
    try {
        const page = await browser.newPage({ locale: 'en-US' });
        page.setDefaultTimeout(45000);
        const origin = process.env.STAGE_ORIGIN;
        await page.goto(origin);
        await page.getByRole('button', { name: 'Sign in', exact: true }).click();
        await page.locator('#username').fill(process.env.BROWSER_USERNAME);
        await page.locator('#password').fill(process.env.BROWSER_PASSWORD);
        await page.locator('#kc-login').click();
        await page.locator('a.directory-row', { hasText: 'Issue tracker' }).waitFor();
        await page.locator('a.directory-row', { hasText: 'Inventory' }).click();
        await page.getByRole('heading', { name: 'Inventory', exact: true }).first().waitFor();
        await page.reload();
        await page.getByRole('heading', { name: 'Inventory', exact: true }).first().waitFor();
        await page.locator('.rail-group').getByText('Stock', {exact: true}).click();
        await page.getByRole('link', {name: 'Stock on hand', exact: true}).click();
        await page.getByText('Pencil', {exact: true}).waitFor();
        const search = page.getByRole('searchbox', {name: 'Search this collection'});
        await search.fill('no matching number');
        await search.press('Enter');
        await page.getByText('No matching records on this page.').waitFor();
        await page.getByRole('button', {name: 'Clear search'}).click();
        await page.getByText('Pencil', {exact: true}).waitFor();
        console.log('Published client signed in, reloaded Inventory and filtered Stock on hand.');
    } finally {
        await browser.close();
    }
})().catch(error => { console.error(error.message); process.exitCode = 1; });
