// Run each scenario against a fresh, disposable BoardWalkthrough.
const { chromium } = require(process.env.PLAYWRIGHT_MODULE || 'playwright');
const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const port = Number(process.env.OPENKERN_WALKTHROUGH_PORT || 5194);
const origin = 'http://localhost:' + port;
const button = (page, name) => page.getByRole('button', {name, exact: true});
const link = (page, name) => page.getByRole('link', {name, exact: true});
const search = async (page, query) => {
    const input = page.getByRole('searchbox', {name: 'Search this collection'});
    await input.fill(query);
    await input.press('Enter');
};

async function chooseReference(page, trigger, query, label) {
    await trigger.press('Enter');
    const input = page.getByPlaceholder('Search by name or number');
    const results = page.waitForResponse(r => new URL(r.url()).searchParams.get('referenceText') === query);
    await input.fill(query);
    assert.ok((await results).ok());
    await page.getByRole('option', {name: label, exact: true}).click();
    await input.waitFor({state: 'hidden'});
}

async function signIn(browser, user) {
    const page = await browser.newPage({locale: 'en-US', viewport: {width: 1440, height: 940}});
    page.setDefaultTimeout(20000);
    page.on('pageerror', err => console.error(err.message));
    await page.goto(origin);
    await button(page, 'Sign in').click();
    await page.locator('#username').fill(user);
    assert.equal(new URL(page.url()).hostname, 'localhost');
    await page.locator('#password').fill('b');
    await page.locator('#kc-login').click();
    await page.locator('a.directory-row').first().waitFor();
    assert.deepEqual((await page.locator('a.directory-row strong').allTextContents()).sort(),
        ['Inventory', 'Project management', 'Workshop reservations']);
    assert.equal(await link(page, 'New workspace').count(), user === 'admin' ? 1 : 0);
    return page;
}

async function openIssues(browser, user) {
    const page = await signIn(browser, user);
    await page.locator('a.directory-row').filter({has: page.getByText('Project management', {exact:true})}).click();
    await page.locator('.rail-group').getByText('Issue', {exact:true}).click();
    await link(page, 'Open issues').click();
    await page.locator('.lanes').waitFor();
    await page.getByText('1–50 of 1005', {exact:true}).waitFor();
    const configures = user === 'admin' || user === 'workspace-admin';
    for (const name of ['Configuration', 'Team views'])
        assert.equal(await link(page, name).count(), configures ? 1 : 0, user + ' / ' + name);
    assert.equal(await link(page, 'Integrations').count(), user === 'admin' ? 1 : 0);
    assert.equal(await page.locator('.new-document-link').count(), user === 'reader' ? 0 : 1);
    assert.equal(await button(page, 'Export CSV').count(), user === 'reader' ? 0 : 1);
    return page;
}

async function stockHistory(browser) {
    for (const user of ['reader', 'editor', 'workspace-admin', 'admin']) {
        const page = await signIn(browser, user);
        await page.locator('a.directory-row').filter({has: page.getByText('Inventory', {exact:true})}).click();
        await page.locator('.rail-group').getByText('Stock', {exact:true}).click();
        await link(page, 'Stock on hand').click();
        const table = page.getByRole('table', {name:'Stock on hand', exact:true});
        await link(table, 'STK-2').click();
        const preview = page.locator('.record-preview');
        await link(preview, 'Shipping labels').waitFor();
        await link(preview, 'Revision history').click();
        await page.getByRole('heading', {name:'STK-2', exact:true}).waitFor();
        await page.getByRole('heading', {name:'Revision 1 · Created', exact:true}).waitFor();
        assert.equal(await link(page, 'Edit Stock').count(), user === 'reader' ? 0 : 1);
        if (user === 'reader') assert.equal(await page.locator('.record-header .record-actions > *').count(), 0);
        await link(page, 'Back to document').click();
        await link(preview, 'Shipping labels').waitFor();
        await page.keyboard.press('Escape');
        await link(table, 'STK-2').waitFor();
        await page.locator('.rail-group').getByText('Stocktake', {exact:true}).click();
        await link(page, 'ST-1').click();
        await link(page, 'Revision history').click();
        await page.getByRole('heading', {name:'Revision 1 · Created', exact:true}).waitFor();
        assert.equal(await link(page, 'Edit Stocktake').count(), user === 'reader' ? 0 : 1);
        if (user === 'editor') await stockReferences(page);
        await page.close();
    }
    console.log('Stock and Stocktake history passed for all four accounts.');
}

async function approveStocktake(browser) {
    const page = await signIn(browser, 'editor');
    await page.locator('a.directory-row').filter({hasText:'Inventory'}).click();
    await page.locator('.rail-group').getByText('Stocktake', {exact:true}).click();
    await link(page, 'ST-1').click();
    const form = page.locator('.transition-form');
    await button(page, 'Submit').click();
    await button(form, 'Submit').click();
    await button(page, 'Approve').click();
    assert.equal(await form.locator('#transition-count').inputValue(), '175');
    await button(form, 'Approve').click();
    await page.getByText('Approved', {exact:true}).first().waitFor();
    await page.keyboard.press('Escape');
    await page.locator('.rail-group').getByText('Stock', {exact:true}).click();
    await link(page, 'Stock on hand').click();
    // Delivery happens in a separate process. Reload until the new revision arrives.
    const row = page.getByRole('row').filter({has: link(page, 'STK-2')});
    const deadline = Date.now() + 30000;
    for (;;) {
        await row.waitFor();
        if (await row.getByText('175', {exact:true}).count()) break;
        assert.ok(Date.now() < deadline, 'Timed out waiting for the approved quantity');
        await page.reload();
    }
    await row.getByText('North warehouse', {exact:true}).waitFor();
    await row.getByText('Shipping labels', {exact:true}).waitFor();
    await link(row, 'STK-2').click();
    await link(page, 'Revision history').click();
    const changes = page.locator('.revision-entry');
    await changes.nth(1).waitFor();
    assert.equal(await changes.count(), 2);
    assert.equal(await changes.first().locator('.revision-meta strong').innerText(), 'inventory-service');
    assert.deepEqual(await changes.first().locator('td').allTextContents(), ['180', '175']);
    console.log('Approved ST-1. STK-2 history shows a single inventory-service edit from 180 to 175.');
}

async function reviewProposal(browser) {
    const page = await signIn(browser, 'workspace-admin');
    // Stage a proposal using the same local account as the reviewer.
    const directory = page.waitForResponse(r => new URL(r.url()).pathname === '/api/workspaces');
    await page.reload();
    const response = await directory;
    const {workspaces, issuer} = await response.json();
    const workspace = '/workspaces/' + workspaces.find(w => w.label === 'Project management').workspaceId;
    const authorization = await response.request().headerValue('authorization');
    async function api(path, method = 'GET', data, revision) {
        const headers = {authorization};
        if (revision) headers['If-Match'] = '"' + revision + '"';
        const r = await page.request.fetch(origin + '/api' + workspace + path,
            {headers, method, data, maxRedirects:0});
        assert.ok(r.ok(), method + ' ' + path + ' returned ' + r.status());
        if (r.status() !== 204) return r.json();
    }
    const {version, definition} = await api('/definition');
    assert.equal(version, 1, 'Restart the walkthrough before running this check.');
    await api('/role-assignments', 'PUT', {issuer, subject:'preview-subject', roleId:'reader'});
    definition.views.openIssues.label = 'Reviewed issues';
    const {proposalId} = await api('/proposals?baseVersion=1', 'POST', definition);
    const path = '/proposals/' + proposalId;
    const url = origin + workspace + '/views/manage?proposal=' + proposalId;
    const first = await api(path);
    await page.goto(url);
    const publish = button(page, 'Publish changes');
    await publish.waitFor();
    delete definition.documentTypes.issue.fields.relatedProjects;
    delete definition.roles.reader;
    definition.claimMappings = definition.claimMappings.filter(m => m.role !== 'reader');
    await api(path, 'PUT', definition, first.revision);
    const apply = () => page.waitForResponse(origin + '/api' + workspace + path + '/apply');
    const stale = apply();
    await publish.click();
    assert.equal((await stale).status(), 412);
    await button(page, 'Reload').waitFor();
    assert.equal(await publish.count(), 0);
    const latest = await api(path);
    assert.ok(latest.ready && latest.canApply);
    await page.goto(url);
    await link(page, 'Review proposal').waitFor();
    assert.equal(await publish.count(), 0);
    await link(page, 'Review proposal').click();
    await page.getByRole('heading', {name:'Retiring fields'}).waitFor();
    await page.getByText('issue / relatedProjects', {exact:true}).waitFor();
    await page.getByRole('heading', {name:'Role assignments to revoke'}).waitFor();
    await page.getByRole('cell', {name:'preview-subject', exact:true}).waitFor();
    const activated = apply();
    await button(page, 'Activate version 2').click();
    const result = await activated;
    assert.equal(await result.request().headerValue('if-match'), '"' + latest.revision + '"');
    assert.equal(result.status(), 200);
    assert.equal((await api('/definition')).version, 2);
    assert.deepEqual(await api('/role-assignments'), []);
    console.log('Stale quick publish rejected. Mixed proposal required full review before activation.');
}

async function stockReferences(page) {
    await page.locator('.rail-group').getByText('Stocktake', {exact:true}).click();
    await page.getByRole('link', {name:/New Stocktake$/}).click();
    const stock = page.locator('#doc-stock');
    await stock.press('Enter');
    const input = page.getByPlaceholder('Search by name or number');
    const options = page.getByRole('option');
    const pages = page.locator('.reference-pages');
    const first = pages.getByText('1–50 of 54', {exact:true});
    const last = pages.getByText('51–54 of 54', {exact:true});
    await first.waitFor();
    assert.equal(await options.count(), 50);
    await button(pages, 'Next').press('Enter');
    await last.waitFor();
    const remaining = await options.allTextContents();
    assert.equal(remaining.length, 4);
    const number = remaining[0].split(' ')[0];

    await input.fill('warehouse');
    await first.waitFor();
    const nextPage = page.waitForResponse(r => {
        const params = new URL(r.url()).searchParams;
        return params.get('referenceText') === 'warehouse' && params.get('offset') === '50' && params.get('limit') === '50';
    });
    await button(pages, 'Next').press('Enter');
    assert.ok((await nextPage).ok());
    await last.waitFor();
    assert.deepEqual(await options.allTextContents(), remaining);
    assert.equal(await input.inputValue(), 'warehouse');
    await input.fill('missing stock');
    await input.press('Enter');
    await page.getByText('No matching records.', {exact:true}).waitFor();
    await input.fill('shipping labels');
    await options.nth(2).waitFor({state:'attached'});
    assert.equal(await pages.count(), 0);
    assert.ok((await options.allTextContents()).every(label => label.includes('Shipping labels')));
    await input.fill(number);
    const match = page.getByRole('option', {name:new RegExp('^' + number + ' ')});
    await match.waitFor();
    await match.click();
    assert.ok((await stock.innerText()).startsWith(number + ' '));
    console.log('Stock reference search paged 50 then 4 records and reset after typing a new query.');
}

async function editor(browser) {
    const page = await openIssues(browser, 'editor');
    await link(page, 'Next').click();
    await page.getByText('51–100 of 1005').waitFor();
    await search(page, 'QA-01');
    await page.getByText('1–50 of 100', {exact:true}).waitFor();
    const counts = await page.locator('.lane-count').allTextContents();
    assert.equal(counts.reduce((total, count) => total + Number(count), 0), 100);
    await link(page, 'Table').click();
    await link(page, 'Next').click();
    await page.getByText('51–100 of 100', {exact:true}).waitFor();
    await page.reload();
    await page.getByText('51–100 of 100', {exact:true}).waitFor();
    const download = page.waitForEvent('download', {timeout: 60000});
    await button(page, 'Export CSV').click();
    const file = await download;
    const rows = (await fs.readFile(await file.path(), 'utf8')).trimEnd().split('\r\n');
    assert.equal(rows.length, 101);
    assert.ok(rows.slice(1).every(row => row.includes('QA-01')));
    console.log('Search, lane counts, reload and filtered 100-row export passed.');

    await page.locator('.rail-group').getByText('Project', {exact:true}).click();
    await page.getByText('Billing', {exact:true}).click();
    await page.getByText('Issue · Related projects', {exact:true}).click();
    await button(page, 'Link existing…').click();
    await search(page, 'QA-1000');
    await page.locator('.incoming-records .filter-chip').filter({hasText:/^1$/}).waitFor();
    await page.getByRole('button', {name:/^Link .*QA-1000/}).click();
    await button(page, 'Link record').click();
    await page.getByText('Record linked.').waitFor();
    await page.reload();
    await page.getByRole('button', {name:/^Remove link to .*QA-1000/}).click();
    await button(page, 'Remove link').click();
    await page.getByText('Link removed.').waitFor();
    await page.getByText('No incoming records.').waitFor();
    console.log('Added and removed one membership across reload.');

    await page.locator('.rail-group').getByText('Issue', {exact:true}).click();
    await link(page, 'Open issues').click();
    const table = page.getByRole('table', {name:'Open issues', exact:true});
    await table.waitFor();
    await link(page, 'Board').click();
    await page.locator('.lanes').waitFor();
    await page.goBack();
    await table.waitFor();
    await link(page, 'All documents').click();
    await page.locator('.lanes').waitFor();
    await page.reload();
    await page.locator('.lanes').waitFor();
    await link(page, 'Open issues').click();
    await page.locator('.lanes').waitFor();
    console.log('Table and Board were remembered across views and reload, and Back restored the previous layout.');
    await search(page, 'Fix invoice rounding');
    await page.getByText('Fix invoice rounding', {exact:true}).click();
    await button(page, 'Cancel request').click();
    await button(page, 'Keep waiting').click();
    await button(page, 'Cancel request').click();
    await button(page, 'Confirm cancellation').click();
    await page.getByText('Request cancelled', {exact:true}).waitFor();
    await button(page, 'Close').first().waitFor();
    assert.equal(await page.locator('.pending-panel').count(), 0);
    console.log('Cancelled the pending request and unlocked the issue.');
    await page.close();
}

async function createAndRestore(browser) {
    const page = await openIssues(browser, 'editor');
    await page.setViewportSize({width:390, height:844});
    const title = 'Confirm invoice adjustments';
    await page.locator('.new-document-link').press('Enter');
    const create = button(page, 'Create Issue');
    await create.press('Enter');
    const field = page.locator('#doc-title');
    assert.ok(await field.evaluate(e => !e.validity.valid));
    await field.fill(title);
    const related = page.locator('#doc-relatedProjects');
    await chooseReference(page, related, 'portal', 'PRJ-2 · Customer portal');
    await chooseReference(page, related, 'billing', 'PRJ-1 · Billing');
    await button(page, 'Remove link to PRJ-2 · Customer portal').click();
    await button(page, 'Remove link to PRJ-1 · Billing').click();
    const project = page.locator('#doc-project');
    await chooseReference(page, project, 'PRJ-2', 'PRJ-2 · Customer portal');
    await button(page, 'Clear value').click();
    await chooseReference(page, project, 'bill', 'PRJ-1 · Billing');
    await create.press('Enter');
    await page.getByRole('heading', {name:title}).waitFor();
    assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth));
    const record = new URL(page.url()).pathname;
    await page.reload();
    await link(page, 'Billing').click();
    await page.locator('.incoming-records').getByText(title).waitFor();
    await page.getByRole('button', {name:/^Move .*Confirm invoice adjustments/}).click();
    await chooseReference(page, page.locator('.relationship-move .reference-trigger'), 'PRJ-2', 'PRJ-2 · Customer portal');
    await button(page, 'Move').click();
    await link(page, 'Open destination').click();
    await page.locator('.incoming-records').getByText(title).click();
    await link(page, 'Customer portal').waitFor();
    assert.equal(new URL(page.url()).pathname, record);
    await page.locator('summary[aria-label="Record actions"]').click();
    await button(page, 'Archive document').click();
    await button(page, 'Confirm archive').click();
    await page.getByText('Document archived.').waitFor();
    await button(page, 'Navigation').click();
    await link(page, 'Archive').click();
    await search(page, 'invoice adjustments');
    await page.getByText('1 archived document', {exact:true}).waitFor();
    await page.getByText(title, {exact:true}).click();
    await button(page, 'Restore document').click();
    await button(page, 'Confirm restore').click();
    await page.getByText('Document restored.').waitFor();
    assert.equal(new URL(page.url()).pathname, record);
    await link(page, 'Revision history').click();
    const revisions = page.locator('.revision-heading h2');
    await revisions.nth(3).waitFor();
    assert.deepEqual(await revisions.allTextContents(), [
        'Revision 4 · Restored', 'Revision 3 · Archived', 'Revision 2 · Moved', 'Revision 1 · Created'
    ]);
    await link(page, 'View snapshot').nth(2).click();
    await page.getByText('Snapshot at revision 2', {exact:true}).waitFor();
    console.log('Keyboard creation, project move, archive search, restore and history passed.');
    await page.close();
}

async function reader(browser) {
    const page = await openIssues(browser, 'reader');
    await page.setViewportSize({width:390, height:844});
    await search(page, 'Fix invoice rounding');
    await page.getByText('1–1 of 1', {exact:true}).waitFor();
    assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth));
    const boardUrl = page.url();
    const lane = name => page.locator('.lane-heading').getByRole('heading', {name, exact:true});
    await button(page, 'Language').click();
    await button(page, 'Deutsch').click();
    await button(page, 'Sprache').waitFor();
    await lane('In Bearbeitung').waitFor();
    await lane('In Review').waitFor();
    assert.equal(await page.locator('html').getAttribute('lang'), 'de');
    assert.equal(page.url(), boardUrl);
    await page.reload();
    await lane('In Bearbeitung').waitFor();
    await button(page, 'Sprache').click();
    assert.equal(await button(page, 'Deutsch').getAttribute('aria-pressed'), 'true');
    await button(page, 'Browsersprache').click();
    await button(page, 'Language').waitFor();
    await lane('In Progress').waitFor();
    assert.equal(await page.locator('html').getAttribute('lang'), 'en');
    assert.equal(page.url(), boardUrl);
    console.log('Language choice, fallback labels, reload and browser language reset passed on the filtered board.');
    await page.getByText('Fix invoice rounding', {exact:true}).click();
    await page.locator('.pending-panel').waitFor();
    assert.equal(await button(page, 'Cancel request').count(), 0);
    await link(page.locator('.record-preview'), 'Revision history').waitFor();
    await page.keyboard.press('Escape');
    await button(page, 'Clear search').click();
    await page.getByText('1–50 of 1005', {exact:true}).waitFor();
    await page.close();
    console.log('Phone search, clear and reader permissions passed.');
}

(async () => {
    const browser = await chromium.launch();
    try {
        if (process.argv[2] === '--review-proposal') return await reviewProposal(browser);
        if (process.argv[2] === '--approve-stocktake') return await approveStocktake(browser);
        assert.equal(process.argv[2], undefined, 'Unknown browser check');
        await stockHistory(browser);
        for (const user of ['admin', 'workspace-admin']) {
            const page = await openIssues(browser, user);
            await page.close();
        }
        await reader(browser);
        await editor(browser);
        await createAndRestore(browser);
    } finally { await browser.close(); }
})().catch(err => { console.error(err); process.exitCode = 1; });
