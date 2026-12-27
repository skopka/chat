// Run from the repository root after publishing both TimelineLoad projects (see docs/development.md).
import assert from 'node:assert/strict';
import { spawn, execFileSync } from 'node:child_process';
import { once } from 'node:events';
import { mkdir } from 'node:fs/promises';
import { resolve } from 'node:path';
import { setTimeout as pause } from 'node:timers/promises';
import { chromium, firefox } from 'playwright';

const [tag, mode, size, repeats = '1', scenario = 'scroll'] = process.argv.slice(2);
const count = Number(size);
assert.ok(['scroll', 'sessions', 'checks', 'cycles', 'fallback', 'interaction', 'reactions', 'soak', 'keyboard', 'switch'].includes(scenario));
assert.ok(/^[\w-]+$/.test(tag) && ['Client', 'Server'].includes(mode));
assert.ok(Number.isInteger(count) && count >= 100 && count <= 100000);
if (scenario === 'fallback') assert.ok(count <= 10000);
const attachments = process.env.CHAT_LOAD_ATTACHMENTS === '1';
const soakSeconds = Number(process.env.CHAT_LOAD_SECONDS ?? 120);
assert.ok(Number.isInteger(soakSeconds) && soakSeconds >= 60 && soakSeconds <= 10800);
const soakLive = process.env.CHAT_LOAD_LIVE === '1';
const sendInterval = Number(process.env.CHAT_LOAD_INTERVAL_MS ?? 5000);
assert.ok(Number.isInteger(sendInterval) && sendInterval >= 100 && sendInterval <= 5000);
const width = Number(process.env.CHAT_LOAD_WIDTH ?? 1200);
assert.ok(Number.isInteger(width) && width >= 320 && width <= 2560);
assert.ok(Number.isInteger(+repeats) && +repeats >= 1 && +repeats <= 10);
const root = resolve('artifacts/timeline', tag, mode);
const server = mode === 'Server';
const engine = process.env.CHAT_LOAD_BROWSER === 'firefox' ? firefox : chromium;
const cycles = Number(process.env.CHAT_LOAD_CYCLES ?? 15);
assert.ok(Number.isInteger(cycles) && cycles >= 5 && cycles <= 1000 && cycles % 5 === 0);
if (scenario === 'checks') assert.ok(count >= 500);
if (scenario === 'keyboard') assert.ok(count >= 500);
if (scenario === 'switch') assert.ok(!server && engine === chromium && count >= 500);
if (scenario === 'cycles') assert.ok(engine === chromium && count >= 500);
if (scenario === 'soak') assert.ok(engine === chromium && count >= 1000);
if (scenario === 'sessions') assert.ok(server);
if (scenario === 'interaction') assert.ok(count >= 500);
if (scenario === 'reactions') assert.ok(!server);
const port = server ? 5288 : 5289;
const url = 'http://127.0.0.1:' + port;
const mb = bytes => +(bytes / 1048576).toFixed(1);

// Inspect only this synthetic page. A WebAssembly runtime may retain linear memory
// after its managed heap has been collected. Release the inspector handles each time.
async function linearMemory(cdp) {
    if (server) return null;
    const objectGroup = 'timeline-memory';
    try {
        const { result } = await cdp.send('Runtime.evaluate', { expression: 'WebAssembly.Memory.prototype', objectGroup });
        const { objects } = await cdp.send('Runtime.queryObjects', { prototypeObjectId: result.objectId, objectGroup });
        const sizes = await cdp.send('Runtime.callFunctionOn', {
            objectId: objects.objectId,
            functionDeclaration: 'function () { return this.map(m => m.buffer.byteLength); }',
            returnByValue: true
        });
        assert.ok(sizes.result.value?.length > 0);
        return mb(sizes.result.value.reduce((sum, size) => sum + size, 0));
    } finally {
        await cdp.send('Runtime.releaseObjectGroup', { objectGroup });
    }
}

// Working sets include shared pages. Query only the processes of this test.
function processMemory(ids) {
    if (process.platform !== 'win32' || !ids.length) return { workingMiB: null, privateMiB: null };
    assert.ok(ids.every(id => Number.isSafeInteger(id) && id > 0));
    const bytes = execFileSync('powershell.exe', ['-NoProfile', '-Command',
        '(Get-Process -Id ' + ids.join(',') + ' | Measure-Object WorkingSet64,PrivateMemorySize64 -Sum).Sum'],
    { windowsHide: true, encoding: 'utf8' });
    const [workingMiB, privateMiB] = bytes.trim().split(/\s+/).map(mb);
    return { workingMiB, privateMiB };
}

const workingSet = ids => processMemory(ids).workingMiB;

// Sample externally in a single bounded process. Repeated inspector queries or starting
// a new process per frame would perturb the very intervals the soak test measures.
function monitorRenderers(ids) {
    const samples = [];
    if (process.platform !== 'win32' || !ids.length) return () => samples;
    assert.ok(ids.every(id => Number.isSafeInteger(id) && id > 0));
    const start = performance.now();
    const monitor = spawn('powershell.exe', ['-NoProfile', '-NonInteractive', '-Command',
        "$ErrorActionPreference='Stop'; for($i=0;$i -lt " + (soakSeconds + 5) + ";$i++){" +
        '$s=(Get-Process -Id ' + ids.join(',') + ' | Measure-Object WorkingSet64,PrivateMemorySize64 -Sum).Sum;' +
        '[Console]::WriteLine(($s -join " ")); Start-Sleep -Milliseconds 1000 }'],
    { windowsHide: true, stdio: ['ignore', 'pipe', 'ignore'] });
    let tail = '';
    monitor.stdout.setEncoding('utf8');
    monitor.stdout.on('data', chunk => {
        const lines = (tail + chunk).split('\n');
        tail = lines.pop();
        for (const line of lines) {
            const [workingMiB, privateMiB] = line.trim().split(/\s+/).map(mb);
            const ms = Math.round(performance.now() - start);
            if (soakSeconds >= 300 && Math.floor(ms / 300000) > Math.floor((samples.at(-1)?.ms ?? 0) / 300000)) {
                console.error(`Renderer at ${Math.round(ms / 1000)} s, working ${workingMiB} MiB, private ${privateMiB} MiB`);
            }
            samples.push({ ms, workingMiB, privateMiB });
        }
    });
    return () => {
        if (monitor.exitCode === null) monitor.kill();
        return samples;
    };
}

async function sessions(host, browser) {
    // Separate circuits for the same synthetic user. All deliveries fit in one mounted window.
    const clients = 8;
    const sends = 8;
    const pages = await Promise.all(Array.from({ length: clients }, async () => {
        const page = await browser.newPage();
        await page.goto(url);
        await page.waitForSelector('article');
        await page.waitForFunction(() => !!customElements.get('skopka-chat-feed'));
        return page;
    }));
    const start = performance.now();
    const latencies = await Promise.all(pages.map((page, client) => page.evaluate(async ({ client, sends }) => {
        const input = document.querySelector('.skopka-chat-composer__input');
        const send = document.querySelector('.skopka-chat-composer__send');
        const wait = async predicate => {
            const start = performance.now();
            while (!predicate()) {
                if (performance.now() - start > 10000) throw new Error('Send timeout');
                await new Promise(resolve => setTimeout(resolve, 5));
            }
        };
        const times = [];
        for (let i = 0; i < sends; i++) {
            const begin = performance.now();
            input.value = 'Synthetic delivery ' + client + '-' + i;
            input.dispatchEvent(new Event('input', { bubbles: true }));
            await wait(() => !send.disabled);
            send.click();
            await wait(() => !input.value);
            times.push(performance.now() - begin);
        }
        return times;
    }, { client, sends })));
    const elapsed = performance.now() - start;
    await Promise.all(pages.map(page => page.waitForFunction(expected => {
        const rows = [...document.querySelectorAll('.skopka-chat-message__text')]
            .map(node => node.textContent).filter(text => text.startsWith('Synthetic delivery '));
        return rows.length === expected && new Set(rows).size === expected;
    }, clients * sends, { timeout: 15000 })));
    const total = performance.now() - start;
    const times = latencies.flat().sort((a, b) => a - b);
    return { tag, count, clients, sent: times.length, perSecond: +(1000 * times.length / elapsed).toFixed(1),
        p95Ms: Math.round(times[Math.ceil(times.length * 0.95) - 1]), allVisibleMs: Math.round(total),
        hostMiB: workingSet([host.pid]) };
}

async function interaction(page) {
    const view = page.locator('.skopka-chat__timeline');
    const feed = page.locator('skopka-chat-feed');
    const message = i => page.locator('.skopka-chat-message__text')
        .filter({ hasText: 'Synthetic row ' + String(i).padStart(5, '0') });
    const settle = () => page.evaluate(() => new Promise(resolve =>
        requestAnimationFrame(() => requestAnimationFrame(() => resolve()))));
    const reading = async i => {
        await message(i).evaluate(text => {
            const view = text.closest('.skopka-chat__timeline');
            view.scrollTop = text.closest('article').offsetTop + 12;
        });
        await settle();
        return message(i).evaluate(text => text.closest('article').getBoundingClientRect().top -
            text.closest('.skopka-chat__timeline').getBoundingClientRect().top);
    };
    const assertReading = async (i, offset) => {
        await page.waitForFunction(({ i, offset }) => {
            const view = document.querySelector('.skopka-chat__timeline');
            const text = [...view.querySelectorAll('.skopka-chat-message__text')]
                .find(node => node.textContent.includes('Synthetic row ' + String(i).padStart(5, '0')));
            return text && Math.abs(text.closest('article').getBoundingClientRect().top - view.getBoundingClientRect().top - offset) < 2;
        }, { i, offset }, { timeout: 3000 });
    };
    const box = await view.boundingBox();
    await page.mouse.move(box.x + box.width / 2, box.y + box.height / 2);
    for (let i = 0; i < 18; i++) {
        await page.mouse.wheel(0, -690);
        await pause(22);
    }
    await page.waitForFunction(n => +document.querySelector('skopka-chat-feed').dataset.end < n, count);
    await view.evaluate(node => { node.scrollTop = 0; });
    await page.waitForFunction(() => document.querySelector('skopka-chat-feed').dataset.start === '0');
    const offset = await reading(24);
    const folder = resolve(root, '..', 'screens');
    await mkdir(folder, { recursive: true });
    for (const width of [360, 1200]) {
        await page.setViewportSize({ width, height: 820 });
        await settle();
        assert.ok(await view.evaluate(node => node.scrollWidth <= node.clientWidth));
        await page.locator('.skopka-chat').screenshot({ path: resolve(folder, mode + '-' + engine.name() + '-' + width + '.png') });
        await assertReading(24, offset);
    }
    if (!server) {
        const row = page.locator('article').filter({ has: message(24) });
        await row.locator('.skopka-chat-message__quick-reactions button').first().click();
        await row.locator('[aria-pressed=true]').waitFor();
        await row.getByRole('button', { name: 'Edit', exact: true }).click();
        await page.locator('.skopka-chat-composer__input').fill('Synthetic edit');
        await page.locator('.skopka-chat-composer__send').click();
        await page.locator('.skopka-chat-message__reply-text')
            .filter({ hasText: attachments ? 'synthetic-000024.pdf' : 'Synthetic edit' }).waitFor();
        // Reuse the same mounted controls for unrelated rows and return to the edit.
        const jump = async end => {
            await view.evaluate((node, end) => { node.scrollTop = end ? node.scrollHeight : 0; }, end);
            await page.waitForFunction(end => {
                const { start, end: last, count } = document.querySelector('skopka-chat-feed').dataset;
                return end ? last === count : start === '0';
            }, end);
            await settle();
        };
        await jump(true);
        assert.equal(await feed.locator('[aria-pressed=true]').count(), 0);
        const latest = feed.locator('article').last();
        await latest.locator('.skopka-chat-message__quick-reactions button').last().click();
        await latest.locator('[aria-pressed=true]').waitFor();
        await jump(false);
        assert.equal(await page.evaluate(() => !!document.activeElement?.closest('article')), false);
        const edited = feed.locator('article').filter({ has: page.locator('.skopka-chat-message__edited') });
        await edited.locator('[aria-pressed=true]').waitFor();
        assert.equal(await edited.locator('.skopka-chat-message__text').textContent(), 'Synthetic edit');
        assert.equal(await feed.locator('[aria-pressed=true]').count(), 1);
        await jump(true);
        assert.equal(await latest.locator('[aria-pressed=true]').count(), 1);
        // After a disjoint jump, reuse the bounded set of compatible cards.
        const cards = await feed.locator('article').elementHandles();
        await jump(false);
        assert.ok(await page.evaluate(previous => previous.every(card => card.isConnected), cards));
        await Promise.all(cards.map(card => card.dispose()));
        await page.fill('#count', '192');
        await page.locator('#load').click();
        await page.waitForFunction(() => document.querySelector('skopka-chat-feed')?.dataset.count === '192');
        const before = await reading(116);
        await page.locator('#burst').click();
        await page.waitForFunction(() => document.querySelector('skopka-chat-feed').dataset.count === '292');
        await assertReading(116, before);
        await page.locator('#load').click();
        await page.waitForFunction(() => document.querySelector('skopka-chat-feed')?.dataset.count === '192');
        const early = await reading(24);
        await page.locator('.skopka-chat-composer__input').fill('Synthetic transition');
        await page.locator('.skopka-chat-composer__send').click();
        await page.waitForFunction(() => document.querySelector('skopka-chat-feed').dataset.count === '193');
        await assertReading(24, early);
    }
    assert.equal(await feed.locator('article').count(), server ? 64 : 32);
    return { tag, mode, count, browser: engine.name(), interaction: true };
}

async function measure(host, browser) {
    const page = await browser.newPage({ viewport: { width, height: 820 } });
    const cdp = engine === chromium && await page.context().newCDPSession(page);
    const system = engine === chromium && await browser.newBrowserCDPSession();
    if (scenario === 'fallback') {
        await page.route('**/chatTimeline.js', route => route.abort());
    }
    const errors = [];
    page.on('pageerror', () => errors.push('script'));
    page.on('console', event => {
        if (event.type() === 'error' && !(scenario === 'fallback' && event.location().url.endsWith('chatTimeline.js'))) {
            errors.push('console');
        }
    });
    page.setDefaultTimeout(30000);
    await page.goto(url);
    await page.waitForSelector(server ? 'article' : '#load');
    if (!server) {
        await page.fill('#count', size);
        await page.locator('#count').blur();
        if (attachments) await page.check('#attachments');
    }
    const start = performance.now();
    const pages = [];
    if (!server) await page.evaluate(() => document.querySelector('#load').click());
    if (server) {
        if (scenario === 'checks') {
            await page.waitForFunction(() => {
                const view = document.querySelector('.skopka-chat__timeline');
                return !!customElements.get('skopka-chat-feed') && view.scrollHeight - view.clientHeight - view.scrollTop < 2;
            });
        }
        for (let loaded = 100; loaded < count; loaded += 100) {
            const begin = performance.now();
            let anchor;
            if (scenario === 'checks' && loaded === 100) {
                const row = await page.locator('article').first().elementHandle();
                // Request the older page in the very same task as the movement.
                const top = await row.evaluate(article => {
                    article.closest('.skopka-chat__timeline').scrollTop = 0;
                    const y = article.getBoundingClientRect().top;
                    document.querySelector('.skopka-chat__load-older').click();
                    return y;
                });
                anchor = { row, top };
            } else if (scenario === 'checks' && loaded <= 400) {
                await page.locator('.skopka-chat__timeline').evaluate(view => { view.scrollTop = 0; });
                await page.waitForFunction(() => document.querySelector('skopka-chat-feed').dataset.start === '0');
                const row = await page.locator('article').first().elementHandle();
                anchor = { row, top: (await row.boundingBox()).y };
            }
            if (scenario !== 'checks' || loaded !== 100) {
                await page.evaluate(() => document.querySelector('.skopka-chat__load-older').click());
            }
            await page.waitForFunction(n => +(document.querySelector('skopka-chat-feed').dataset.count ?? document.querySelectorAll('article').length) >= n, Math.min(count, loaded + 100));
            if (anchor) await page.waitForFunction(({ row, top }) =>
                row.isConnected && Math.abs(row.getBoundingClientRect().top - top) < 2, anchor, { timeout: 5000 });
            pages.push(Math.round(performance.now() - begin));
        }
    }
    if (scenario === 'fallback') {
        await page.waitForFunction(n => document.querySelectorAll('article').length === n, count);
        assert.deepEqual(errors, []);
        return { tag, mode, count, fallback: true };
    }
    await page.waitForFunction(n => +(document.querySelector('skopka-chat-feed')?.dataset.count ?? document.querySelectorAll('article').length) === n &&
        customElements.get('skopka-chat-feed') !== undefined, count, { timeout: 180000 });
    await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(() => resolve()))));
    const loadMs = Math.round(performance.now() - start);
    if (attachments) {
        assert.ok(await page.locator(server ? '.skopka-chat-attachment__name' : '.skopka-chat-attachment__file').count() > 0);
    }
    const viewport = '.skopka-chat__timeline';
    await page.locator(viewport).evaluate(view => { view.scrollTop = view.scrollHeight; });
    await pause(250);
    if (scenario === 'keyboard') {
        const view = page.locator(viewport);
        await view.evaluate(node => { node.scrollTop = 0; });
        await page.waitForFunction(() => document.querySelector('skopka-chat-feed').dataset.start === '0');
        await view.focus();
        await page.keyboard.press('Tab');
        const capacity = server ? 64 : 32;
        const check = async n => {
            await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(() => resolve()))));
            const result = await page.evaluate(() => {
                const row = document.activeElement?.closest('article');
                return { mounted: document.querySelectorAll('article').length,
                    number: Number(row?.querySelector('.skopka-chat-message__text')?.textContent.match(/Synthetic row (\d+)/)?.[1]) };
            });
            assert.deepEqual(result, { mounted: capacity, number: n });
        };
        await check(1);
        for (const forward of [true, false]) {
            for (let i = 1; i <= capacity + 4; i++) {
                // Skip other actions of this same row. Cross every row boundary with real Tab input.
                await page.evaluate(forward => {
                    const row = document.activeElement.closest('article');
                    const buttons = [...row.querySelectorAll('button:not(:disabled)')];
                    buttons.at(forward ? -1 : 0).focus();
                }, forward);
                await page.keyboard.press(forward ? 'Tab' : 'Shift+Tab');
                await check(forward ? 1 + i : capacity + 5 - i);
            }
        }
        assert.deepEqual(errors, []);
        return { tag, mode, count, keyboard: true, mounted: capacity };
    }
    if (scenario === 'interaction') {
        const result = await interaction(page);
        assert.deepEqual(errors, []);
        return result;
    }
    if (cdp) await cdp.send('HeapProfiler.collectGarbage');
    const heap = cdp && await cdp.send('Runtime.getHeapUsage');
    const dom = cdp && await cdp.send('Memory.getDOMCounters');
    const processes = system ? (await system.send('SystemInfo.getProcessInfo')).processInfo : [];
    const rendererIds = processes.filter(p => p.type === 'renderer').map(p => p.id);
    const { workingMiB: rendererMiB, privateMiB } = processMemory(rendererIds);
    const hostMiB = server ? workingSet([host.pid]) : null;
    if (scenario === 'switch') {
        const samples = [];
        for (let i = 0; i < 10; i++) {
            const rows = i % 2 ? count : Math.floor(count / 2);
            await page.fill('#count', String(rows));
            await page.locator('#count').blur();
            const started = performance.now();
            await page.evaluate(() => document.querySelector('#load').click());
            await page.waitForFunction(n => +document.querySelector('skopka-chat-feed')?.dataset.count === n, rows);
            await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(() => resolve()))));
            const elapsed = Math.round(performance.now() - started);
            const managedMiB = mb(await page.evaluate(() => DotNet.invokeMethodAsync('LoadClient', 'MeasureManagedBytes')));
            const previousAlive = await page.evaluate(() => DotNet.invokeMethodAsync('LoadClient', 'PreviousAlive'));
            assert.equal(previousAlive, false, 'The previous conversation remained reachable after collection');
            await cdp.send('HeapProfiler.collectGarbage');
            const counters = await cdp.send('Memory.getDOMCounters');
            assert.equal(await page.locator('article').count(), 32);
            samples.push({ rows, elapsed, managedMiB, previousAlive, linearMiB: await linearMemory(cdp),
                ...processMemory(rendererIds), nodes: counters.nodes, listeners: counters.jsEventListeners });
        }
        assert.deepEqual(errors, []);
        return { tag, mode, count, loadMs, rendererMiB, privateMiB, samples };
    }
    if (scenario === 'reactions') {
        const times = await page.evaluate(async () => {
            const samples = [];
            for (const row of [...document.querySelectorAll('article')].slice(-30).reverse()) {
                const start = performance.now();
                row.querySelector('.skopka-chat-message__quick-reactions button').click();
                do {
                    await new Promise(resolve => requestAnimationFrame(resolve));
                    if (performance.now() - start > 5000) throw new Error('Reaction timeout');
                } while (!row.querySelector('[aria-pressed=true]'));
                samples.push(+(performance.now() - start).toFixed(1));
            }
            return samples;
        });
        assert.equal(await page.locator('article [aria-pressed=true]').count(), 30);
        assert.deepEqual(errors, []);
        const sorted = times.slice().sort((a, b) => a - b);
        return { tag, mode, count, browser: engine.name(), p50: sorted[14], p95: sorted[28], max: sorted[29], times };
    }
    if (scenario === 'cycles') {
        const samples = [];
        await page.evaluate(() => {
            const feed = document.querySelector('skopka-chat-feed');
            const known = new WeakSet(feed.querySelectorAll('article'));
            const counts = window.timelineCounts = { added: 0, createdRows: 0 };
            new MutationObserver(changes => {
                for (const change of changes) {
                    counts.added += change.addedNodes.length;
                    if (change.target !== feed) continue;
                    for (const node of change.addedNodes) {
                        if (node.localName === 'article' && !known.has(node)) {
                            known.add(node);
                            counts.createdRows++;
                        }
                    }
                }
            }).observe(feed, { childList: true, subtree: true });
        });
        const managed = async () => server ? null :
            mb(await page.evaluate(() => DotNet.invokeMethodAsync('LoadClient', 'MeasureManagedBytes')));
        const managedMiB = await managed();
        const linearMiB = await linearMemory(cdp);
        for (let cycle = 1; cycle <= cycles; cycle++) {
            await page.evaluate(async () => {
                const view = document.querySelector('.skopka-chat__timeline');
                const feed = view.querySelector('skopka-chat-feed');
                for (const fraction of [0, 0.25, 0.5, 0.75, 1]) {
                    view.scrollTop = fraction * (view.scrollHeight - view.clientHeight);
                    const start = performance.now();
                    do {
                        await new Promise(resolve => requestAnimationFrame(resolve));
                        if (performance.now() - start > 5000) throw new Error('Empty viewport');
                    } while (feed.querySelector('article').offsetTop > view.scrollTop + view.clientHeight ||
                        feed.lastElementChild.offsetTop + feed.lastElementChild.offsetHeight < view.scrollTop);
                }
            });
            if (cycle % (cycle <= 100 ? 5 : 25) === 0 || cycle === cycles) {
                await pause(100);
                await cdp.send('HeapProfiler.collectGarbage');
                const current = await cdp.send('Memory.getDOMCounters');
                const memory = processMemory(rendererIds);
                samples.push({ cycle, managedMiB: await managed(), linearMiB: await linearMemory(cdp),
                    nodes: current.nodes, listeners: current.jsEventListeners,
                    ...await page.evaluate(() => window.timelineCounts),
                    jsMiB: mb((await cdp.send('Runtime.getHeapUsage')).usedSize),
                    rendererMiB: memory.workingMiB, privateMiB: memory.privateMiB,
                    hostMiB: server ? workingSet([host.pid]) : null });
            }
        }
        assert.deepEqual(errors, []);
        return { tag, mode, count, loadMs, rendererMiB, privateMiB, hostMiB, managedMiB, linearMiB,
            nodes: dom.nodes, listeners: dom.jsEventListeners, jsMiB: mb(heap.usedSize), samples };
    }
    const scroll = async (mixed, duration = 3200) => page.evaluate(async ({ viewport, mixed, duration, sendInterval }) => {
        const view = document.querySelector(viewport);
        const input = document.querySelector('.skopka-chat-composer__input');
        const send = document.querySelector('.skopka-chat-composer__send');
        const frame = () => new Promise(resolve => requestAnimationFrame(() => resolve(performance.now())));
        const bottom = view.scrollHeight - view.clientHeight;
        view.scrollTop = bottom;
        for (let i = 0; i < 10; i++) await frame();
        const times = [];
        const latency = [];
        let pending = 0;
        let clicked = false;
        let sent = 0;
        let moved = 0;
        let blank = 0;
        let drift = 0;
        let shifts = 0;
        let lost = 0;
        let direction = -1;
        let reversals = 0;
        let anchor;
        const bounds = view.getBoundingClientRect();
        const feed = view.querySelector('skopka-chat-feed');
        let previousStart = feed.dataset.start;
        let last = await frame();
        const start = last;
        const interval = duration > 3200 ? sendInterval : 450;
        const sends = mixed ? (duration > 3200 ? Math.floor(duration / interval) : 6) : 0;
        while (last - start < duration || pending || sent < sends) {
            const elapsed = last - start;
            if (elapsed > duration + 60000) throw new Error('Send timeout');
            const old = view.scrollTop;
            if (previousStart !== feed.dataset.start) {
                previousStart = feed.dataset.start;
                shifts++;
                if (anchor && (!anchor.row.isConnected || anchor.id !== anchor.row.dataset.contentId)) lost++;
            }
            if (anchor && anchor.row.isConnected) {
                drift = Math.max(drift, Math.abs(anchor.row.getBoundingClientRect().top - anchor.top));
            }
            if (duration > 3200 && ((direction < 0 && old <= 0) ||
                (direction > 0 && old + view.clientHeight >= view.scrollHeight - 1))) {
                direction = -direction;
                reversals++;
            }
            view.scrollTop = Math.max(0, old + direction * 16 * (times.at(-1) ?? 0));
            const first = feed.querySelector('article');
            if (first.getBoundingClientRect().top >= bounds.bottom ||
                feed.lastElementChild.getBoundingClientRect().bottom <= bounds.top) blank++;
            const row = document.elementFromPoint(bounds.left + 50, bounds.top + 100)?.closest('article') ??
                document.elementFromPoint(bounds.right - 50, bounds.top + 100)?.closest('article');
            anchor = row && { row, id: row.dataset.contentId, top: row.getBoundingClientRect().top };
            moved += Math.abs(view.scrollTop - old);
            if (!pending && sent < sends && elapsed >= Math.min(200, interval / 2) + sent * interval) {
                pending = performance.now();
                input.value = 'Synthetic append ' + sent;
                input.dispatchEvent(new Event('input', { bubbles: true }));
            }
            if (pending && !clicked && input.value && !send.disabled) {
                clicked = true;
                send.click();
            }
            const now = await frame();
            times.push(now - last);
            if (pending && clicked && !input.value) {
                clicked = false;
                latency.push(Math.round(now - pending));
                pending = 0;
                sent++;
            }
            last = now;
        }
        // Compute interval distributions only after the final measured frame.
        const minutes = [];
        if (duration >= 60000) {
            let elapsed = 0;
            let first = 0;
            let startMs = 0;
            for (let i = 0; i < times.length; i++) {
                elapsed += times[i];
                if (elapsed < (minutes.length + 1) * 60000 && i + 1 < times.length) continue;
                const bucket = times.slice(first, i + 1).sort((a, b) => a - b);
                minutes.push({ fps: +(1000 * bucket.length / (elapsed - startMs)).toFixed(2),
                    p99: +bucket[Math.ceil(bucket.length * 0.99) - 1].toFixed(1), max: +bucket.at(-1).toFixed(1),
                    over33: bucket.filter(t => t > 1000 / 30).length });
                first = i + 1;
                startMs = elapsed;
            }
        }
        times.sort((a, b) => a - b);
        return {
            minutes: minutes.length ? minutes : undefined,
            frames: times.length, fps: +(1000 * times.length / (last - start)).toFixed(1),
            p95: +times[Math.ceil(times.length * 0.95) - 1].toFixed(1),
            p99: +times[Math.ceil(times.length * 0.99) - 1].toFixed(1), max: +times.at(-1).toFixed(1),
            over25: times.filter(t => t > 25).length, shifts, lost,
            over33: times.filter(t => t > 1000 / 30).length, over50: times.filter(t => t > 50).length,
            pixels: Math.round(moved), reversals, blank, drift: +drift.toFixed(1), latency
        };
    }, { viewport, mixed, duration, sendInterval });
    if (scenario === 'soak') {
        // No inspector queries or forced collections during movement.
        const beforeManagedMiB = server ? null :
            mb(await page.evaluate(() => DotNet.invokeMethodAsync('LoadClient', 'MeasureManagedBytes')));
        const beforeLinearMiB = await linearMemory(cdp);
        const allocated = async () => server ? 0 :
            page.evaluate(() => DotNet.invokeMethodAsync('LoadClient', 'AllocatedBytes'));
        const beforeBytes = await allocated();
        const stop = monitorRenderers(rendererIds);
        let samples;
        const sustained = await scroll(soakLive, soakSeconds * 1000).finally(() => { samples = stop(); });
        if (process.platform === 'win32') {
            assert.ok(samples.length > soakSeconds * 0.75 && samples.every(s => s.workingMiB > 0 && s.privateMiB > 0));
        }
        const active = processMemory(rendererIds);
        const allocatedMiB = server ? null : mb(await allocated() - beforeBytes);
        const managedMiB = server ? null :
            mb(await page.evaluate(() => DotNet.invokeMethodAsync('LoadClient', 'MeasureManagedBytes')));
        await cdp.send('HeapProfiler.collectGarbage');
        const after = await cdp.send('Memory.getDOMCounters');
        const collected = processMemory(rendererIds);
        assert.deepEqual(errors, []);
        assert.ok(sustained.shifts > 0 && sustained.pixels > soakSeconds * 12000);
        assert.equal(+(await page.locator('skopka-chat-feed').getAttribute('data-count')), count + sustained.latency.length);
        return { tag, mode, count, loadMs, soakSeconds, sendInterval, allocatedMiB,
            rendererMiB, privateMiB, active, collected, managedMiB,
            beforeManagedMiB, beforeLinearMiB, linearMiB: await linearMemory(cdp),
            beforeNodes: dom.nodes, nodes: after.nodes, listeners: after.jsEventListeners, sustained, samples };
    }
    const idle = await scroll(false);
    const live = await scroll(true);
    const feed = page.locator('skopka-chat-feed');
    assert.equal(+(await feed.getAttribute('data-count') ?? await page.locator('article').count()), count + 6);
    const mounted = await page.locator('article').count();
    for (const end of [false, true]) {
        await page.locator(viewport).evaluate((view, end) => { view.scrollTop = end ? view.scrollHeight : 0; }, end);
        await page.waitForFunction(end => {
            const row = document.querySelector(end ? 'article:last-of-type' : 'article:first-of-type');
            const view = document.querySelector('.skopka-chat__timeline').getBoundingClientRect();
            const r = row.getBoundingClientRect();
            return r.bottom > view.top && r.top < view.bottom &&
                row.textContent.includes(end ? 'Synthetic append ' : 'Synthetic row 00001');
        }, end, { timeout: 5000 });
    }
    for (let i = 0; i < 6; i++) {
        assert.equal(await page.getByText('Synthetic append ' + i, { exact: true }).count(), 1);
    }
    if (scenario === 'checks') {
        assert.equal(mounted, server ? 64 : 32);
        assert.equal(idle.blank + live.blank, 0);
        assert.equal(idle.lost + live.lost, 0);
        assert.ok(Math.max(idle.drift, live.drift) < 2);
        if (!server) {
            await page.locator('#burst').click();
            await page.waitForFunction(n => document.querySelector('article:last-of-type')
                .textContent.includes('Synthetic row ' + String(n).padStart(5, '0')), count + 106);
        }
        await page.locator(viewport).focus();
        await page.keyboard.press('Tab');
        await page.waitForFunction(() => !!document.activeElement?.closest('article'));
        assert.equal(await page.locator('article').count(), mounted);
    }
    assert.deepEqual(errors, []);
    return { tag, mode, count, [engine.name()]: browser.version(), loadMs, lastPageMs: pages.at(-1),
        mounted, rendererMiB, privateMiB, hostMiB, jsMiB: heap ? mb(heap.usedSize) : null,
        backingMiB: heap ? mb(heap.backingStorageSize) : null, nodes: dom.nodes, idle, live };
}

for (let run = 1; run <= +repeats; run++) {
    const host = server
        ? spawn('dotnet', ['LoadServer.dll', '--Rows', size, '--Attachments', String(attachments), '--Live', String(scenario === 'sessions')], { cwd: root, windowsHide: true })
        : spawn(process.execPath, ['eng/browser/serve.mjs', resolve(root, 'wwwroot'), String(port)], { windowsHide: true });
    let ready = false;
    host.stdout.on('data', data => {
        if (data.toString().includes(server ? url : 'listening on loopback')) ready = true;
    });
    host.stderr.resume();
    let browser;
    try {
        for (let i = 0; i < 600 && host.exitCode === null; i++) {
            if (ready && await fetch(url).then(r => r.ok, () => false)) break;
            await pause(100);
        }
        assert.ok(ready && host.exitCode === null, 'Fixture did not bind its loopback port');
        browser = await engine.launch();
        console.log(JSON.stringify({ run, attachments, width, ...await (scenario === 'sessions' ? sessions : measure)(host, browser) }));
    } finally {
        await browser?.close();
        if (host.exitCode === null) {
            const finished = once(host, 'exit');
            host.kill();
            await finished;
        }
    }
}
