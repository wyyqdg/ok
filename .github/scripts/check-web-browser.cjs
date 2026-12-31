const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { chromium, webkit } = require(process.env.PLAYWRIGHT_MODULE);

const origin = new URL(process.argv[2]).origin;
const workspace = process.env.GITHUB_WORKSPACE;
const webRoot = path.join(workspace, 'BiliBiliToolPro/src/Ray.BiliBiliTool.Web');
const initializer = fs.readFileSync(path.join(workspace, 'BiliBiliToolPro/src/Ray.BiliBiliTool.Infrastructure.EF/DbInitializer.cs'), 'utf8');
const initialLogin = new Map([...initializer.matchAll(/const\s+string\s+(DefaultUserName|DefaultPassword)\s*=\s*("(?:\\.|[^"\\])*")/g)]
    .map(match => [match[1], JSON.parse(match[2])]));
assert.equal(initialLogin.size, 2, 'Cannot identify isolated fixture login');

const routes = [
    ['/Today', 'Components/Pages/Today/Today.razor'],
    ['/BiliAccount', 'Components/Pages/BiliAccount/BiliAccount.razor'],
    ['/Configurations/DailyJobConfig', 'Components/Pages/Configs/DailyJobConfig.razor'],
    ['/Configurations/ChargeTaskConfig', 'Components/Pages/Configs/ChargeTaskConfig.razor'],
    ['/Configurations/LiveFansMedalTaskConfig', 'Components/Pages/Configs/LiveFansMedalTaskConfig.razor'],
    ['/Configurations/VipBigPointConfig', 'Components/Pages/Configs/VipBigPointConfig.razor'],
    ['/Schedules', 'Components/Pages/Schedules/Schedules.razor'],
    ['/Tieba', 'Components/Pages/Tieba/Tieba.razor'],
];

function titleFor(source) {
    const markup = fs.readFileSync(path.join(webRoot, source), 'utf8');
    return markup.match(/<PageTitle>([^<]+)<\/PageTitle>/)[1];
}

async function ready(page) {
    await page.locator('.app-shell[aria-busy="false"]').waitFor();
}

async function checkWidth(page, label) {
    const dimensions = await page.evaluate(() => ({
        viewport: document.documentElement.clientWidth,
        document: document.documentElement.scrollWidth,
        body: document.body.scrollWidth,
    }));
    assert.ok(dimensions.document <= dimensions.viewport + 1 && dimensions.body <= dimensions.viewport + 1,
        label + ': document exceeds viewport (' + JSON.stringify(dimensions) + ')');
}

async function track(page) {
    const errors = [];
    page.on('pageerror', error => errors.push(error.name));
    page.on('console', message => {
        if (message.type() === 'error' && /unhandled exception|circuit will be terminated/i.test(message.text()))
            errors.push('UnhandledBlazorCircuitError');
    });
    await page.route('**/*', route => new URL(route.request().url()).origin === origin ? route.continue() : route.abort());
    return errors;
}

async function login(page) {
    await page.goto(origin + '/Today?compat=1');
    await page.waitForURL(url => url.pathname.toLowerCase() === '/login');
    const returned = [...new URL(page.url()).searchParams].find(([key]) => key.toLowerCase() === 'returnurl');
    assert.equal(returned?.[1], '/Today?compat=1');
    await page.locator('.app-login-shell[aria-busy="false"]').waitFor();
    await page.locator('input[name="username"]').fill(initialLogin.get('DefaultUserName'));
    await page.locator('input[type="password"]').fill(initialLogin.get('DefaultPassword'));
    const responses = [];
    page.on('response', response => {
        if (new URL(response.url()).pathname === '/auth/login') responses.push(response.status());
    });
    await page.getByRole('button', { name: '登录', exact: true }).click();
    try {
        await page.waitForURL(url => url.pathname === '/Today');
    } catch {
        const diagnostic = await page.evaluate(() => ({
            pathname: location.pathname,
            initialized: document.querySelector('.app-login-shell')?.getAttribute('aria-busy'),
            requiredFields: [...document.querySelectorAll('form input[required]')].map(input => ({
                type: input.type, present: input.value.length > 0, invalid: !input.validity.valid,
            })),
        }));
        throw new Error('Login did not navigate: ' + JSON.stringify({ ...diagnostic, responses }));
    }
    await ready(page);
    assert.equal(new URL(page.url()).searchParams.get('compat'), '1');
    assert.equal(await page.locator('html').getAttribute('lang'), 'zh-CN');
}

async function navigation(page, width) {
    await page.evaluate(() => { window.webCompatibilityNavigation = true; });
    if (width < 960)
        await page.getByRole('button', { name: '打开或关闭菜单', exact: true }).click();
    await page.locator('.app-drawer-nav').getByRole('link', { name: '账号管理', exact: true }).click();
    await page.waitForURL(url => url.pathname === '/BiliAccount');
    await page.waitForFunction(expected => document.title === expected, titleFor(routes[1][1]));
    assert.equal(await page.evaluate(() => window.webCompatibilityNavigation), true, 'Navigation unexpectedly reloaded the document');
    await page.getByRole('button', { name: '手动添加', exact: true }).click();
    await page.getByRole('dialog').waitFor();
    await checkWidth(page, 'account dialog');
    await page.getByRole('button', { name: '取消', exact: true }).click();
    await page.getByRole('dialog').waitFor({ state: 'hidden' });
}

async function runBrowser(name, launcher) {
    const browser = await launcher.launch({ headless: true });
    try {
        const loginContext = await browser.newContext({ viewport: { width: 1280, height: 800 } });
        const loginPage = await loginContext.newPage();
        const loginErrors = await track(loginPage);
        await login(loginPage);
        const state = await loginContext.storageState();
        assert.deepEqual(loginErrors, [], name + ': login script error');
        await loginContext.close();

        for (const width of [320, 768, 1280]) {
            const context = await browser.newContext({ storageState: state, viewport: { width, height: 800 } });
            try {
                const page = await context.newPage();
                const errors = await track(page);
                for (const [route, source] of routes) {
                    await page.goto(origin + route);
                    await ready(page);
                    await page.waitForFunction(expected => document.title === expected, titleFor(source));
                    if (route === '/Schedules') {
                        const points = page.locator('.schedule-jobs tr').filter({ hasText: 'VipBigPointJob' }).first();
                        await points.getByText('大会员积分', { exact: true }).waitFor();
                        await points.getByRole('button', { name: '执行整组' }).waitFor();
                        assert.equal(await points.getByText('任务设置').getAttribute('href'), '/Configurations/VipBigPointConfig');
                        assert.equal(await points.getByText('去今日任务单独补看').getAttribute('href'), '/Today');
                        await points.getByRole('button', { name: '执行整组' }).click();
                        await page.getByText('只补观看请取消', { exact: false }).waitFor();
                        await page.getByRole('button', { name: '取消', exact: true }).click();
                        await page.locator('.mud-dialog').waitFor({ state: 'hidden' });
                    }
                    await checkWidth(page, name + ' ' + width + ' ' + route);
                }
                await page.goto(origin + '/Today');
                await ready(page);
                await navigation(page, width);
                await page.getByRole('button', { name: '切换暗色模式', exact: true }).click();
                await page.waitForFunction(() => localStorage.getItem('bilitool-dark') === '1');
                await page.reload();
                await ready(page);
                assert.equal(await page.evaluate(() => localStorage.getItem('bilitool-dark')), '1');
                assert.deepEqual(errors, [], name + ' ' + width + ': script error');
                console.log('BROWSER_PASS ' + name + ' width=' + width + ': login, routes, interactive title, drawer, dialog, theme, viewport');
            } finally {
                await context.close();
            }
        }

        const blocked = await browser.newContext({ storageState: state, viewport: { width: 390, height: 844 } });
        try {
            await blocked.addInitScript(() => {
                Object.defineProperty(window, 'localStorage', { get() { throw new DOMException('Storage disabled', 'SecurityError'); } });
            });
            const page = await blocked.newPage();
            const errors = await track(page);
            await page.goto(origin + '/Today');
            await ready(page);
            const color = await page.evaluate(() => getComputedStyle(document.body).getPropertyValue('--mud-palette-background'));
            await page.getByRole('button', { name: '切换暗色模式', exact: true }).click();
            await page.waitForFunction(previous => getComputedStyle(document.body).getPropertyValue('--mud-palette-background') !== previous, color);
            await navigation(page, 390);
            assert.deepEqual(errors, [], name + ': blocked storage terminated the circuit');
            console.log('BROWSER_PASS ' + name + ': storage disabled, theme toggle and navigation remain functional');
        } finally {
            await blocked.close();
        }
    } finally {
        await browser.close();
    }
}

(async () => {
    await runBrowser('Chromium', chromium);
    await runBrowser('WebKit', webkit);
})().catch(error => {
    console.error(error.stack);
    process.exitCode = 1;
});
