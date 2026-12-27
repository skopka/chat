// Run after a Release build. Each engine gets a fresh in-memory sample, with synthetic accounts only.
import { strict as assert } from 'node:assert';
import { spawn } from 'node:child_process';
import { setTimeout as delay } from 'node:timers/promises';
import { fileURLToPath } from 'node:url';
import { chromium, firefox } from 'playwright';

const sample = fileURLToPath(new URL('../../samples/Skopka.Chat.ServerTrusted.Sample/', import.meta.url));
const origin = 'http://127.0.0.1:5217';
const timeline = '.skopka-chat__timeline';
const composer = '.skopka-chat-composer__input';
const atBottom = page => page.waitForFunction(selector => {
    const view = document.querySelector(selector);
    return view.scrollHeight - view.scrollTop - view.clientHeight < 2;
}, timeline);

for (const engine of [chromium, firefox]) {
    const host = spawn('dotnet', ['bin/Release/net10.0/Skopka.Chat.ServerTrusted.Sample.dll',
        '--urls', origin, '--ConnectionStrings:ServerTrusted='], {
        cwd: sample, windowsHide: true, stdio: ['ignore', 'pipe', 'ignore'],
        env: { ...process.env, ASPNETCORE_ENVIRONMENT: 'Development' }
    });
    let browser;
    try {
        let ready = false;
        host.stdout.on('data', data => { if (data.toString().includes(origin)) ready = true; });
        for (let i = 0; i < 150 && !ready && host.exitCode === null; i++) await delay(100);
        assert.ok(ready && host.exitCode === null, 'Could not start the isolated sample');
        browser = await engine.launch();
        const errors = [];
        async function signIn(role, width) {
            const page = await browser.newPage({ viewport: { width, height: 820 }, reducedMotion: 'reduce' });
            page.setDefaultTimeout(10000);
            page.on('pageerror', () => errors.push('page error'));
            page.on('console', event => { if (event.type() === 'error') errors.push('console error'); });
            await page.goto(origin);
            await page.locator('button[value="' + role + '"]').click();
            await page.waitForURL('**/Chat');
            await page.waitForFunction(() => !!window.sampleChatAsk?.target);
            await page.waitForFunction(() => !!customElements.get('skopka-chat-feed'));
            return page;
        }

        const learner = await signIn('learner', 360);
        const teacher = await signIn('teacher', 1200);
        const input = learner.locator(composer);
        const send = async text => {
            await input.fill(text);
            await learner.locator('.skopka-chat-composer__send').click();
            await learner.waitForFunction(selector => document.querySelector(selector).value === '', composer);
        };
        await input.fill('Синтетический вопрос');
        const image = {
            name: 'sample.png', mimeType: 'image/png',
            buffer: Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=', 'base64')
        };
        const chip = learner.locator('.skopka-chat-chip--attachment');
        for (let attempt = 0; attempt < 2; attempt++) {
            await learner.locator('input[type=file]').setInputFiles(image);
            await chip.filter({ hasText: image.name }).waitFor();
            await chip.locator('button').click();
            await chip.waitFor({ state: 'detached' });
        }
        await learner.locator('[data-ask-id="7"]').click();
        await learner.locator('.skopka-chat-chip').filter({ hasText: 'Задача 7' }).waitFor();
        await learner.getByRole('button', { name: 'Ответить', exact: true }).click();
        await learner.locator('[data-ask-id="8"]').click();
        await learner.locator('.skopka-chat-chip').filter({ hasText: 'Задача 8' }).waitFor();
        assert.equal(await input.inputValue(), 'Синтетический вопрос');
        await learner.setViewportSize({ width: 320, height: 600 });
        for (let count = 1; count <= 3; count++) {
            await learner.locator('input[type=file]').setInputFiles({ ...image, name: 'image-'.repeat(12) + count + '.png' });
            await chip.nth(count - 1).waitFor();
        }
        await input.fill('Первая строка\n'.repeat(20));
        if (process.env.CHAT_REVIEW_SCREENSHOTS && engine === chromium) {
            await learner.screenshot({ path: 'artifacts/review-draft.png', fullPage: true });
        }
        assert.ok(await learner.locator('.skopka-chat-composer__send').evaluate(button => {
            const root = button.closest('.skopka-chat');
            return button.getBoundingClientRect().bottom <= Math.min(innerHeight, root.getBoundingClientRect().bottom) &&
                root.scrollWidth <= root.clientWidth + 1 && root.scrollHeight <= root.clientHeight + 1;
        }), 'Attachments and multiline input clipped the send button');
        for (let count = 3; count > 0; count--) {
            await chip.first().locator('button').click();
            await chip.nth(count - 1).waitFor({ state: 'detached' });
        }
        await learner.setViewportSize({ width: 360, height: 820 });
        await send('Синтетический вопрос');
        await teacher.locator('.skopka-chat-message__reply').waitFor();
        await teacher.locator('.skopka-chat-message__references').filter({ hasText: 'Задача 8' }).waitFor();
        if (process.env.CHAT_REVIEW_SCREENSHOTS && engine === chromium) {
            for (const [page, name] of [[learner, 'mobile'], [teacher, 'desktop']]) {
                await page.screenshot({ path: 'artifacts/review-' + name + '.png', fullPage: true });
            }
        }

        for (let i = 0; i < 8; i++) await send('Строка ' + i);
        await teacher.getByText('Строка 7', { exact: true }).waitFor();
        await atBottom(teacher);
        await atBottom(learner);
        await teacher.locator(timeline).evaluate(view => { view.scrollTop = 42; });
        await teacher.waitForFunction(selector => document.querySelector(selector).scrollTop === 42, timeline);
        await send('ДлиннаяСтрока'.repeat(60));
        await teacher.locator('article').nth(10).waitFor();
        assert.equal(await teacher.locator(timeline).evaluate(view => view.scrollTop), 42);
        await atBottom(learner);
        for (const width of [320, 390, 768]) {
            await learner.setViewportSize({ width, height: 740 });
            assert.ok(await learner.evaluate(selector => [document.documentElement, document.querySelector(selector),
                document.querySelector('.skopka-chat-composer')].every(node => node.scrollWidth <= node.clientWidth + 1), timeline),
            'Layout overflow at ' + width);
        }

        for (let i = 8; i < 50; i++) await send('Строка ' + i);
        await teacher.getByText('Строка 49', { exact: true }).waitFor();
        await teacher.reload();
        await teacher.waitForFunction(() => !!customElements.get('skopka-chat-feed'));
        await atBottom(teacher);
        const older = teacher.locator('.skopka-chat__load-older');
        await older.scrollIntoViewIfNeeded();
        const before = await teacher.locator('article').first().elementHandle();
        const top = (await before.boundingBox()).y;
        await older.click();
        await older.waitFor({ state: 'detached' });
        await teacher.waitForFunction(({ before, top }) => Math.abs(before.getBoundingClientRect().top - top) < 2, { before, top });
        const observer = await signIn('parent', 390);
        assert.equal(await observer.locator(composer).count(), 0);
        assert.equal(await observer.locator('[data-ask-id]').count(), 0);
        assert.deepEqual(errors, []);
        console.log(engine.name() + ' passed: live replies, draft, attachments, narrow layouts, scroll following, prepend and observer.');
    } finally {
        await browser?.close();
        host.kill();
    }
}
