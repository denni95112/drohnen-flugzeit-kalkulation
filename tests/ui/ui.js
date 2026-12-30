// Checks the pages in a real browser with the demo. Needs the built program (npm run build, dotnet build) and Playwright:
//   node tests/ui/ui.js          PLAYWRIGHT=<path of the package> if it is not installed here
'use strict';
const { spawn } = require('node:child_process');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const { chromium } = require(process.env.PLAYWRIGHT || 'playwright');

const root = path.join(__dirname, '..', '..');
const build = ['Release', 'Debug'].map(name => path.join(root, `src/FlightTime.Server/bin/${name}/net10.0/Flugzeit.dll`)).filter(file => fs.existsSync(file))
    .sort((a, b) => fs.statSync(b).mtimeMs - fs.statSync(a).mtimeMs)[0];
const port = 20000 + Math.floor(Math.random() * 20000);
const base = `http://127.0.0.1:${port}`;
const data = fs.mkdtempSync(path.join(os.tmpdir(), 'flugzeit-ui-'));
const wait = ms => new Promise(done => setTimeout(done, ms));
let failures = 0;
function ok(name, passed, detail) {
    if (!passed) failures++;
    console.log(passed ? 'ok  ' : 'FAIL', name, passed || detail === undefined ? '' : String(detail).slice(0, 400));
}
async function until(name, check, seconds = 20) {
    let last;
    for (let i = 0; i < seconds * 5; i++) {
        last = await check().catch(error => error.message);
        if (last === true) return ok(name, true);
        await wait(200);
    }
    ok(name, false, last);
}

(async () => {
    const start = age => spawn('dotnet', [build, '--demo', `--data=${data}`, `--urls=${base}`, age], { stdio: 'ignore' });
    let server = start('--DemoAge=165');
    const browser = await chromium.launch();
    try {
        for (let i = 0; i < 60 && !(await fetch(`${base}/api/session`).catch(() => null)); i++) await wait(500);
        const context = await browser.newContext({ viewport: { width: 1366, height: 800 }, locale: 'de-DE', timezoneId: 'Europe/Berlin' });
        // No requests to the outside
        await context.route('https://tile.openstreetmap.org/**', route => route.fulfill({ contentType: 'image/svg+xml', body: '<svg xmlns="http://www.w3.org/2000/svg" width="256" height="256"/>' }));
        const page = await context.newPage();
        const problems = [];
        let ending = false;
        page.on('pageerror', error => problems.push(error.message));
        page.on('console', message => { if (message.type() === 'error' && !ending) problems.push(message.text()); });
        const panel = () => page.innerText('.live-side .range-panel');

        // ---- Live ----
        await page.goto(base);
        await until('two drones in the air', async () => (await page.locator('.live-tabs button').count()) === 2 || panel());
        ok('demo is named', /Vorführung/.test(await page.innerText('.demo-note')));
        ok('trial is named', /Erprobung.*Kein Rot ist keine Freigabe/.test(await page.innerText('.range-trial')));
        ok('line on the map', await page.evaluate(() => document.querySelector('.range-line').getAttribute('d').length > 200));
        await page.locator('.live-tabs button', { hasText: 'Drohne 2' }).click();
        await until('the chosen drone is shown', async () => /Drohne 2/.test(await panel()));
        ok('the other one is on the map', (await page.locator('.map-name', { hasText: 'Drohne 1' }).count()) === 1);
        await until('alarm of the other drone', async () => /Drohne 1: Jetzt umkehren/.test(await page.innerText('.live-others')), 60);
        ok('title tells the alarm', /^Jetzt umkehren – Drohne 1/.test(await page.title()), await page.title());
        await page.locator('.live-others button').click();
        await until('alarm in the panel', async () => (await page.getAttribute('.live-side .range-panel', 'class')).includes('range-alarm') && /Jetzt umkehren/.test(await panel()));
        await until('way home on the map', async () => page.evaluate(() => document.querySelector('.range-home').getAttribute('d').length > 10));

        // ---- Entries ----
        await page.click('.change summary');
        await until('battery is found by its serial number', async () => /Akku \d/.test(await page.innerText('.live-heart')) && /an der Seriennummer erkannt/.test(await page.innerText('.change')));
        await page.fill('#wind', '14');
        await page.click('form:has(#wind) button');
        await until('wind of the controller counts', async () => /Zu viel Gegenwind|mit 15 m\/s Gegenwind/.test(await panel()));
        await page.selectOption('#form-drone', { label: 'Drohne 2' });
        await page.waitForSelector('#battery-name');
        await page.fill('#battery-name', '15');
        await page.click('form:has(#battery-name) button');
        await until('a new battery gets its number', async () => /15\s+an der Seriennummer erkannt/.test(await page.innerText('.change')));
        await page.selectOption('#zone', { index: 1 });
        await until('line in UAV-BOS', async () => /Uhr in UAV-BOS gezeichnet/.test(await page.innerText('.change')));
        await page.locator('.live-tabs button', { hasText: 'Drohne 1' }).click();
        await until('the form follows the chosen drone', async () => page.evaluate(() => document.querySelector('#form-drone').selectedOptions[0].textContent === 'Drohne 1'));
        await page.click('.leaflet-control-zoom-in');
        await wait(800); // the map zooms with an animation
        const scale = await page.innerText('.leaflet-control-scale');
        await wait(2500);
        ok('zoom stays', (await page.innerText('.leaflet-control-scale')) === scale, `${scale} ${await page.innerText('.leaflet-control-scale')}`);
        await page.click('.map-fit');
        await page.click('.live-heart button');
        await until('sound is on', async () => (await page.innerText('.live-heart button')) === 'Ton ausschalten');
        ok('screen readers do not hear every second', await page.evaluate(() => new Promise(done => {
            let changes = 0;
            const observer = new MutationObserver(() => { changes++; });
            document.querySelectorAll('.live-side [role=alert], .live-side [role=status]').forEach(element => observer.observe(element, { childList: true, characterData: true, subtree: true }));
            setTimeout(() => done(changes <= 1), 4000);
        })));

        // ---- Other pages ----
        await page.click('.app-nav a[href="/auswertung"]');
        await until('alarm on the other pages', async () => /Drohne 1: Jetzt umkehren/.test(await page.innerText('.alarm-bar')) && /Jetzt umkehren – Drohne 1/.test(await page.title()));
        await until('evaluation is filled', async () => (await page.locator('.report table').first().innerText()).includes('M30T') || page.innerText('main'), 60);
        await page.click('.app-nav a[href="/nachspielen"]');
        await page.waitForSelector('.chart path.home');
        await page.locator('.events tr', { hasText: 'Jetzt umkehren' }).first().locator('button').click();
        ok('moment chosen in the list', /Jetzt umkehren/.test(await page.innerText('.replay-stage .range-panel')));
        const before = await page.innerText('.events');
        await page.selectOption('#forecast', 'none');
        await until('without a forecast red comes earlier', async () => (await page.innerText('.events')) !== before);
        await page.selectOption('#flight', 'demo-battery');
        await until('failure of a battery', async () => /Akku-Ausfall möglich/.test(await page.innerText('.events')));
        await page.click('text=Abspielen');
        await wait(1500);
        ok('it plays', (await page.innerText('.replay-clock')) !== '0:00');
        await page.goto(`${base}/nachspielen?flug=demo-gap`);
        await until('link to a flight', async () => (await page.inputValue('#flight')) === 'demo-gap');
        await page.click('.app-nav a[href="/umkehrkarte"]');
        await until('card', async () => /45 %/.test(await page.innerText('.turn-card')) && /nicht so weit/.test(await page.innerText('.turn-card')));
        await page.click('.app-nav a[href="/einstellungen"]');
        await page.waitForSelector('#floor');
        // Meanwhile somebody else makes another setting stricter
        await page.evaluate(() => fetch('/api/flight', { method: 'PUT', headers: { 'Content-Type': 'application/json', 'X-Requested-With': 'test' }, body: '{"minHeadwind":9}' }));
        await page.fill('#floor', '30');
        await page.click('form:has(#floor) button[type=submit]');
        await until('setting is saved', async () => /Gespeichert, gilt sofort für alle/.test(await page.innerText('main')));

        ok('the setting of others stays', (await page.evaluate(() => fetch('/api/entries').then(answer => answer.json()))).flight.minHeadwind === 9 && (await page.inputValue('#minHeadwind')) === '9');
        await page.click('form:has(#floor) button[type=submit]');
        await until('nothing changed is told', async () => /Nichts geändert/.test(await page.innerText('main')));

        // ---- Sizes ----
        for (const [width, height] of [[360, 740], [768, 1024], [1920, 1080]]) {
            await page.setViewportSize({ width, height });
            for (const address of ['/', '/auswertung', '/nachspielen', '/umkehrkarte', '/einstellungen', '/ueber', '/changelog']) {
                await page.goto(base + address);
                await wait(700);
                const over = await page.evaluate(() => document.documentElement.scrollWidth - window.innerWidth);
                ok(`${width} px: ${address}`, over <= 0, `${over} px too wide`);
            }
        }
        await page.setViewportSize({ width: 1366, height: 800 });
        await page.goto(base);
        await until('the new reserve counts', async () => /Mindestakku 30 %/.test(await panel()));
        await until('live fits on the screen', async () => page.evaluate(() => document.documentElement.scrollHeight <= window.innerHeight));

        // ---- The server is gone ----
        const alarm = await page.evaluate(() => document.querySelector('.live-side .range-panel').classList.contains('range-alarm'));
        ending = true;
        server.kill('SIGKILL');
        await until('nothing calms without the server', async () => {
            const text = await panel();
            return (alarm ? /Keine Verbindung zum Server/.test(text) : /Keine Daten seit|Keine Aussage/.test(text) && !/Zuhause noch/.test(text)) || text;
        }, 10);
        await page.click('.app-nav a[href="/umkehrkarte"]');
        ok('the card is there without the server', /45 %/.test(await page.innerText('.turn-card')));
        await page.click('.app-nav a[href="/"]');
        ok('no line without the server', await page.evaluate(() => document.querySelector('.range-line').getAttribute('d') === 'M0 0'));
        ok('no errors in the pages', problems.length === 0, problems.join(' | '));

        // ---- The server starts again, but has not read anything yet ----
        if (alarm) {
            server = start('--DemoAge=10');
            await until('red stays until the server has looked', async () => /neu gestartet|Keine Verbindung/.test(await panel()), 15);
            await until('then its statement counts', async () => /Keine Drohne in der Luft|Landen|Umkehren/.test(await panel()), 30);
        }
    } finally {
        server.kill('SIGKILL');
        await browser.close();
        fs.rmSync(data, { recursive: true, force: true });
    }
    console.log('failures', failures);
    process.exit(failures ? 1 : 0);
})().catch(error => {
    console.error(error);
    process.exit(1);
});
