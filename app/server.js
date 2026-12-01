'use strict';

const http = require('http');
const net = require('net');
const fs = require('fs');
const path = require('path');
const { spawn, execSync } = require('child_process');

const PORT = Number(process.env.PORT || 3000);
const BACKEND_HOST = '127.0.0.1';
const BACKEND_PORT = Number(process.env.BILI_PORT || 8080);

const ROOT = path.resolve(__dirname, '..');
const DATA_DIR = path.join(__dirname, 'data');
const CONFIG_FILE = path.join(DATA_DIR, 'config.json');
const PREFLIGHT_LOG = path.join(DATA_DIR, 'preflight.log');
const BILI_LOG = path.join(DATA_DIR, 'bilitool.log');
const GATEWAY_LOG = path.join(DATA_DIR, 'gateway.log');

// 面板运行态：源码构建产物（dotnet publish 输出）+ 本机 .NET 运行时
const BILI_APP_DIR = process.env.BILI_APP_DIR
  ? path.resolve(process.env.BILI_APP_DIR)
  : path.join(ROOT, 'bilitool', 'build', 'web');
const DOTNET = process.env.DOTNET_BIN
  ? path.resolve(process.env.DOTNET_BIN)
  : path.join(ROOT, 'dotnet-sdk', 'dotnet');
const DOTNET_ROOT = path.dirname(DOTNET);

const DEFAULT_CONFIG = {
  lastRun: null,
  lastStatus: null,
  adminUser: 'admin',
  adminPassword: ''
};

const SESSION_COOKIE = 'BiliToolWebAuth';
const SESSION_TTL_MS = 15 * 60 * 1000;
let session = { cookie: null, at: 0 };

fs.mkdirSync(DATA_DIR, { recursive: true });

function log(...args) {
  const line = `[${new Date().toISOString()}] ${args.map(String).join(' ')}`;
  console.log(line);
  try { fs.appendFileSync(GATEWAY_LOG, line + '\n'); } catch {}
}

function iso() { return new Date().toISOString(); }
function sleep(ms) { return new Promise((r) => setTimeout(r, ms)); }

function appendFile(file, text) {
  try { fs.appendFileSync(file, text.endsWith('\n') ? text : text + '\n'); } catch {}
}

function tailFile(file, lines = 200) {
  try {
    const s = fs.readFileSync(file, 'utf8');
    return s.split('\n').slice(-lines).join('\n');
  } catch {
    return '';
  }
}

function loadConfig() {
  try {
    return { ...DEFAULT_CONFIG, ...JSON.parse(fs.readFileSync(CONFIG_FILE, 'utf8')) };
  } catch {
    return { ...DEFAULT_CONFIG };
  }
}

function saveConfig(cfg) {
  fs.writeFileSync(CONFIG_FILE, JSON.stringify(cfg, null, 2), { mode: 0o600 });
  try { fs.chmodSync(CONFIG_FILE, 0o600); } catch {}
}

let config = loadConfig();
let currentRun = { running: false, source: null, startedAt: null, finishedAt: null, exitCode: null, output: '' };

function publicConfig() {
  return {
    lastRun: config.lastRun,
    lastStatus: config.lastStatus,
    running: currentRun.running,
    startedAt: currentRun.startedAt,
    finishedAt: currentRun.finishedAt,
    adminUser: config.adminUser,
    adminConfigured: Boolean(config.adminUser && config.adminPassword)
  };
}

function backendRequest(method, targetPath, options = {}) {
  return new Promise((resolve, reject) => {
    const headers = { ...(options.headers || {}) };
    const body = options.body || null;
    if (body) headers['content-length'] = Buffer.byteLength(body);
    const timeoutMs = options.timeoutMs || 20000;
    const req = http.request(
      { host: BACKEND_HOST, port: BACKEND_PORT, method, path: targetPath, headers },
      (res) => {
        const chunks = [];
        res.on('data', (c) => chunks.push(c));
        res.on('end', () =>
          resolve({
            status: res.statusCode,
            headers: res.headers,
            body: Buffer.concat(chunks).toString('utf8')
          })
        );
      }
    );
    req.setTimeout(timeoutMs, () => {
      req.destroy(new Error(`backend ${method} ${targetPath} 超时 ${timeoutMs}ms`));
    });
    req.on('error', reject);
    if (body) req.write(body);
    req.end();
  });
}

// 网关代持面板会话：预览域名点开即为已登录状态，无需手工登录。
async function loginBackend() {
  if (!config.adminUser || !config.adminPassword) return null;
  const body = new URLSearchParams({
    username: config.adminUser,
    password: config.adminPassword,
    returnUrl: '/'
  }).toString();
  const res = await backendRequest('POST', '/auth/login', {
    headers: { 'content-type': 'application/x-www-form-urlencoded' },
    body,
    timeoutMs: 90000
  });
  const setCookies = res.headers['set-cookie'] || [];
  for (const item of setCookies) {
    const pair = String(item).split(';')[0].trim();
    if (pair.startsWith(`${SESSION_COOKIE}=`)) return pair;
  }
  log(`面板登录失败：HTTP ${res.status}`);
  return null;
}

let loginInFlight = null;

async function ensureSession() {
  if (session.cookie && Date.now() - session.at < SESSION_TTL_MS) return session.cookie;
  if (loginInFlight) return loginInFlight;
  loginInFlight = (async () => {
    let lastError = null;
    for (let attempt = 1; attempt <= 3; attempt += 1) {
      try {
        const cookie = await loginBackend();
        session = { cookie, at: cookie ? Date.now() : 0 };
        if (cookie) {
          log('已获取面板会话');
          return cookie;
        }
      } catch (e) {
        lastError = e;
        log(`面板会话获取异常（第 ${attempt}/3 次）：${(e && e.message) || e}`);
      }
      if (attempt < 3) await sleep(1000 * attempt);
    }
    session = { cookie: null, at: 0 };
    if (lastError) log('面板会话获取失败，稍后请求将自动重试');
    return session.cookie;
  })();
  try {
    return await loginInFlight;
  } finally {
    loginInFlight = null;
  }
}

function attachSession(headers, sessionCookie) {
  if (!sessionCookie) return headers;
  const raw = String(headers.cookie || '');
  const parts = raw
    .split(';')
    .map((s) => s.trim())
    .filter(Boolean)
    .filter((s) => !s.startsWith(`${SESSION_COOKIE}=`));
  parts.push(sessionCookie);
  headers.cookie = parts.join('; ');
  return headers;
}

function json(res, code, data) {
  const body = JSON.stringify(data);
  res.writeHead(code, { 'content-type': 'application/json; charset=utf-8', 'cache-control': 'no-store' });
  res.end(body);
}

function checkPort(port, host = '127.0.0.1', timeoutMs = 1500) {
  return new Promise((resolve) => {
    const socket = net.connect({ port, host });
    const done = (v) => { socket.destroy(); resolve(v); };
    socket.once('connect', () => done(true));
    socket.once('error', () => done(false));
    socket.setTimeout(timeoutMs, () => done(false));
  });
}

function psList() {
  try {
    const out = execSync('ps -eo pid=,ppid=,stat=,etime=,args= --no-headers', { encoding: 'utf8' });
    const rows = [];
    for (const line of out.split('\n')) {
      const m = line.match(/^\s*(\d+)\s+(\d+)\s+(\S+)\s+(\S+)\s+(.*)$/);
      if (m) rows.push({ pid: Number(m[1]), ppid: Number(m[2]), stat: m[3], etime: m[4], args: m[5] });
    }
    return rows;
  } catch {
    return [];
  }
}

function findBili(rows) {
  return rows.filter((p) => p.args.includes('BiliBiliTool.Web.dll'));
}

function killPid(pid, signal = 'SIGKILL') {
  try { process.kill(pid, signal); return true; } catch { return false; }
}

function startBili() {
  const fd = fs.openSync(BILI_LOG, 'a');
  fs.writeSync(fd, `\n[${iso()}] 启动 BiliBiliTool Web (detached)\n`);
  const child = spawn(DOTNET, ['Ray.BiliBiliTool.Web.dll'], {
    cwd: BILI_APP_DIR,
    detached: true,
    stdio: ['ignore', fd, fd],
    env: {
      ...process.env,
      DOTNET_ROOT,
      ASPNETCORE_URLS: `http://127.0.0.1:${BACKEND_PORT}`,
      TZ: process.env.TZ || 'Asia/Shanghai'
    }
  });
  child.unref();
  try { fs.closeSync(fd); } catch {}
  return child.pid;
}

async function runPreflight(source = 'manual') {
  const lines = [];
  lines.push(`===== 预检 ${iso()} source=${source} =====`);

  const before = psList();
  lines.push(`网关进程: pid=${process.pid} 存活`);

  const zombies = before.filter((p) => p.stat.includes('Z') && p.pid !== process.pid);
  if (zombies.length) {
    lines.push(`僵死进程: ${zombies.map((p) => `${p.pid}(ppid=${p.ppid})`).join(', ')}（SIGKILL 无法回收，需父进程回收）`);
  } else {
    lines.push('僵死进程: 无');
  }

  const biliBefore = findBili(before);
  let up = await checkPort(BACKEND_PORT);
  lines.push(`哔哩面板: 端口 ${BACKEND_PORT} ${up ? '响应正常' : '无响应'}；进程 ${biliBefore.length ? biliBefore.map((p) => p.pid).join(',') : '未发现'}`);

  let restarted = false;
  if (!up || biliBefore.length === 0) {
    lines.push('哔哩面板不可用，执行清理并重启');
    for (const p of biliBefore) {
      killPid(p.pid, 'SIGKILL');
      lines.push(`已杀掉旧进程 pid=${p.pid}`);
    }
    await sleep(600);
    const newPid = startBili();
    lines.push(`已发起重启，新进程 pid=${newPid}`);
    for (let i = 0; i < 60; i += 1) {
      await sleep(500);
      up = await checkPort(BACKEND_PORT);
      if (up) break;
    }
    restarted = true;
  }

  const after = findBili(psList());
  lines.push(`${restarted ? '重启后复查' : '实时复查'}: 端口 ${BACKEND_PORT} ${up ? '正常' : '异常'}；进程 ${after.length ? after.map((p) => p.pid).join(',') : '无'}`);

  const healthy = Boolean(up && after.length > 0);
  lines.push(`预检结论: ${healthy ? '可用' : '不可用'}`);
  lines.push('');

  appendFile(PREFLIGHT_LOG, lines.join('\n'));
  return { healthy, restarted, report: lines.join('\n') };
}

async function restartBili() {
  const before = findBili(psList());
  for (const p of before) killPid(p.pid, 'SIGKILL');
  await sleep(600);
  const newPid = startBili();
  let up = false;
  for (let i = 0; i < 60; i += 1) {
    await sleep(500);
    up = await checkPort(BACKEND_PORT);
    if (up) break;
  }
  const report = `[${iso()}] 手动重启哔哩面板 source=manual killed=${before.map((p) => p.pid).join(',') || '无'} newPid=${newPid} port=${up ? '正常' : '异常'}`;
  appendFile(PREFLIGHT_LOG, report);
  return { ok: up, killed: before.map((p) => p.pid), newPid, portUp: up, report };
}

async function runTieba(source) {
  if (currentRun.running) return { ok: false, message: '已有签到任务正在运行' };

  currentRun = {
    running: true,
    source,
    startedAt: iso(),
    finishedAt: null,
    exitCode: null,
    output: ''
  };

  let pf;
  try {
    pf = await runPreflight(`tieba-${source}`);
    currentRun.output = `[预检 ${pf.healthy ? '通过' : '异常'}]\n${pf.report}\n\n`;
    if (!pf.healthy) {
      const message = '面板预检未通过，已停止触发签到任务';
      currentRun.output += `[网关] ${message}\n`;
      return { ok: false, message, preflight: pf };
    }

    const sessionCookie = await ensureSession();
    if (!sessionCookie) {
      const message = '未配置面板管理员账号，无法触发面板内置的贴吧签到任务';
      currentRun.output += `[网关] ${message}\n`;
      return { ok: false, message, preflight: pf };
    }

    const res = await backendRequest('POST', '/api/tieba/run', {
      headers: { cookie: sessionCookie }
    });

    if (res.status !== 200) {
      const message = `面板接口返回 HTTP ${res.status}：${res.body.slice(0, 200)}`;
      currentRun.output += `[网关] ${message}\n`;
      return { ok: false, message, preflight: pf };
    }

    currentRun.finishedAt = iso();
    currentRun.exitCode = 0;
    currentRun.output += '[网关] 已触发面板内置的贴吧签到任务，执行过程见哔哩日志\n';
    config.lastRun = currentRun.finishedAt;
    config.lastStatus = 'triggered';
    saveConfig(config);
    log(`tieba run triggered source=${source}`);
    return { ok: true, message: '已触发面板内的贴吧签到任务', preflight: pf };
  } catch (e) {
    const message = `触发失败：${(e && e.message) || e}`;
    currentRun.output += `[网关] ${message}\n`;
    return { ok: false, message, preflight: pf };
  } finally {
    currentRun.running = false;
    currentRun.finishedAt = iso();
    if (currentRun.exitCode === null) currentRun.exitCode = 1;
  }
}

async function backendTiebaStatus() {
  try {
    const sessionCookie = await ensureSession();
    if (!sessionCookie) return { ok: false, message: '未配置面板管理员账号' };
    const res = await backendRequest('GET', '/api/tieba/status', {
      headers: { cookie: sessionCookie }
    });
    if (res.status !== 200) return { ok: false, message: `HTTP ${res.status}` };
    return JSON.parse(res.body);
  } catch (e) {
    return { ok: false, message: (e && e.message) || String(e) };
  }
}

async function controlState() {
  const rows = psList();
  const bili = findBili(rows);
  const zombies = rows.filter((p) => p.stat.includes('Z'));
  const up = await checkPort(BACKEND_PORT);
  const tiebaStatus = await backendTiebaStatus();
  return {
    now: iso(),
    gateway: { pid: process.pid, port: PORT },
    bili: { pids: bili.map((p) => p.pid), port: BACKEND_PORT, up, log: BILI_LOG },
    tieba: {
      running: Boolean(tiebaStatus && tiebaStatus.isRunning),
      native: tiebaStatus && tiebaStatus.ok ? tiebaStatus : { ok: false, message: '面板状态不可读' }
    },
    zombies: zombies.map((p) => ({ pid: p.pid, ppid: p.ppid, stat: p.stat, args: p.args })),
    preflight: tailFile(PREFLIGHT_LOG, 120),
    config: publicConfig()
  };
}

async function handleApi(req, res, url) {
  try {
    if (url.pathname === '/api/tieba/run' && req.method === 'POST') {
      const r = await runTieba('manual');
      return json(res, r.ok ? 200 : 400, r);
    }
    if (url.pathname === '/api/tieba/status' && req.method === 'GET') {
      const native = await backendTiebaStatus();
      return json(res, 200, {
        ...publicConfig(),
        native,
        startedAt: currentRun.startedAt,
        finishedAt: currentRun.finishedAt,
        exitCode: currentRun.exitCode,
        output: currentRun.output
      });
    }
    if (url.pathname === '/api/tieba/logs' && req.method === 'GET') {
      const native = tailFile(BILI_LOG, 1200)
        .split('\n')
        .filter((line) => /贴吧|Tieba/.test(line))
        .slice(-300)
        .join('\n');
      return json(res, 200, { output: native || currentRun.output });
    }

    if (url.pathname === '/api/control/state' && req.method === 'GET') {
      return json(res, 200, await controlState());
    }
    if (url.pathname === '/api/control/preflight' && req.method === 'POST') {
      const pf = await runPreflight('manual');
      return json(res, 200, { ...pf, preflight: tailFile(PREFLIGHT_LOG, 200) });
    }
    if (url.pathname === '/api/control/restart-bili' && req.method === 'POST') {
      const r = await restartBili();
      return json(res, 200, { ...r, preflight: tailFile(PREFLIGHT_LOG, 200) });
    }
    if (url.pathname === '/api/control/logs' && req.method === 'GET') {
      const which = url.searchParams.get('which') || 'all';
      const isTiebaLine = (line) => /贴吧|Tieba/.test(line);
      const biliAll = tailFile(BILI_LOG, 1200).split('\n');
      const data = {
        preflight: tailFile(PREFLIGHT_LOG, 400),
        bili: biliAll.filter((line) => !isTiebaLine(line)).slice(-400).join('\n'),
        tieba: biliAll.filter(isTiebaLine).slice(-300).join('\n'),
        gateway: tailFile(GATEWAY_LOG, 400)
      };
      return json(res, 200, which === 'all' ? data : { [which]: data[which] || '' });
    }

    // 其余 /api/* 交给面板自身的控制器处理
    return proxy(req, res);
  } catch (e) {
    return json(res, 500, { error: String((e && e.message) || e) });
  }
}

function servePage(res, name) {
  const file = path.join(__dirname, 'public', name);
  fs.readFile(file, (err, buf) => {
    if (err) { res.writeHead(500, { 'content-type': 'text/plain; charset=utf-8' }); res.end('page missing'); return; }
    res.writeHead(200, { 'content-type': 'text/html; charset=utf-8', 'cache-control': 'no-store' });
    res.end(buf);
  });
}

const HOP_BY_HOP = ['connection', 'keep-alive', 'proxy-authenticate', 'proxy-authorization', 'te', 'trailer', 'transfer-encoding', 'upgrade'];

function outboundHeaders(req) {
  const headers = { ...req.headers };
  for (const h of HOP_BY_HOP) delete headers[h];
  delete headers['accept-encoding'];
  const incomingHost = req.headers.host || `127.0.0.1:${PORT}`;
  headers.host = incomingHost;
  headers['x-forwarded-host'] = incomingHost;
  headers['x-forwarded-proto'] = req.headers['x-forwarded-proto'] || 'http';
  const ip = (req.socket && req.socket.remoteAddress) || '';
  headers['x-forwarded-for'] = req.headers['x-forwarded-for'] ? req.headers['x-forwarded-for'] + ', ' + ip : ip;
  return headers;
}

function relativeLocation(loc) {
  if (!loc || !/^https?:\/\//i.test(loc)) return loc;
  try {
    const u = new URL(loc);
    return u.pathname + u.search + u.hash;
  } catch {
    return loc;
  }
}

const FAB = '<div style="position:fixed;left:18px;bottom:18px;z-index:2147483647;display:flex;gap:8px;font:600 13px/1 -apple-system,BlinkMacSystemFont,Segoe UI,Roboto,sans-serif"><a href="/control" style="padding:10px 14px;border-radius:999px;background:#3b82f6;color:#fff;text-decoration:none;box-shadow:0 8px 24px rgba(0,0,0,.35)">签到总控</a><a href="/tieba" style="padding:10px 14px;border-radius:999px;background:#161b22;color:#fff;text-decoration:none;box-shadow:0 8px 24px rgba(0,0,0,.35);border:1px solid rgba(255,255,255,.14)">贴吧签到</a></div>';

function rewriteLoginPath(text) {
  return text.replace(/(?<!auth)\/login(?=[?"'#\s]|$)/g, '/enter');
}

function upstreamPath(url) {
  if (url === '/enter' || url.startsWith('/enter?')) return '/login' + url.slice('/enter'.length);
  return url;
}

async function proxy(req, res) {
  const headers = outboundHeaders(req);
  const target = upstreamPath(req.url);
  const sessionCookie = await ensureSession();
  attachSession(headers, sessionCookie);
  const upstream = http.request({ host: BACKEND_HOST, port: BACKEND_PORT, method: req.method, path: target, headers }, (up) => {
    let loc = relativeLocation(up.headers.location);
    if (loc) up.headers.location = rewriteLoginPath(loc);

    // 会话由网关统一代持，浏览器侧不再保存面板登录 Cookie
    if (Array.isArray(up.headers['set-cookie'])) {
      up.headers['set-cookie'] = up.headers['set-cookie'].filter(
        (item) => !String(item).startsWith(`${SESSION_COOKIE}=`)
      );
      if (up.headers['set-cookie'].length === 0) delete up.headers['set-cookie'];
    }

    const ct = String(up.headers['content-type'] || '');
    if (ct.includes('text/html') && up.statusCode === 200) {
      const chunks = [];
      up.on('data', (c) => chunks.push(c));
      up.on('end', () => {
        let html = Buffer.concat(chunks).toString('utf8');
        html = rewriteLoginPath(html);
        html = html.includes('</body>') ? html.replace('</body>', FAB + '</body>') : html + FAB;
        const body = Buffer.from(html, 'utf8');
        delete up.headers['content-length'];
        delete up.headers['transfer-encoding'];
        delete up.headers['connection'];
        delete up.headers['keep-alive'];
        up.headers['content-length'] = String(body.length);
        res.writeHead(up.statusCode, up.headers);
        res.end(body);
      });
      return;
    }

    delete up.headers['connection'];
    delete up.headers['keep-alive'];
    res.writeHead(up.statusCode, up.headers);
    up.pipe(res);
  });

  upstream.on('error', () => {
    if (!res.headersSent) {
      res.writeHead(502, { 'content-type': 'text/plain; charset=utf-8' });
      res.end('BiliTool 服务暂不可用，请稍后刷新');
    } else {
      res.destroy();
    }
  });

  req.pipe(upstream);
}

async function proxyUpgrade(req, socket, head) {
  const sessionCookie = await ensureSession();
  const headers = { ...req.headers, host: req.headers.host || `127.0.0.1:${PORT}` };
  attachSession(headers, sessionCookie);
  const upstream = net.connect(BACKEND_PORT, BACKEND_HOST, () => {
    let raw = `${req.method} ${req.url} HTTP/1.1\r\n`;
    for (const [k, v] of Object.entries(headers)) {
      if (Array.isArray(v)) v.forEach((x) => { raw += `${k}: ${x}\r\n`; });
      else raw += `${k}: ${v}\r\n`;
    }
    raw += '\r\n';
    upstream.write(raw);
    if (head && head.length) upstream.write(head);
    socket.pipe(upstream);
    upstream.pipe(socket);
  });
  upstream.on('error', () => socket.destroy());
  socket.on('error', () => upstream.destroy());
}

const server = http.createServer(async (req, res) => {
  const url = new URL(req.url, 'http://localhost');
  if (url.pathname === '/tieba' || url.pathname === '/tieba/') {
    res.writeHead(302, { location: '/Tieba', 'cache-control': 'no-store' });
    res.end();
    return;
  }
  if (url.pathname === '/control' || url.pathname === '/control/') return servePage(res, 'control.html');
  if (url.pathname.startsWith('/api/')) return handleApi(req, res, url);
  return proxy(req, res);
});

server.on('upgrade', proxyUpgrade);

let lastPeriodicPreflight = 0;
setInterval(async () => {
  if (Date.now() - lastPeriodicPreflight > 5 * 60 * 1000) {
    lastPeriodicPreflight = Date.now();
    await runPreflight('periodic');
  }
}, 20000);

server.listen(PORT, '0.0.0.0', async () => {
  log(`gateway listening on http://0.0.0.0:${PORT} -> BiliTool ${BACKEND_HOST}:${BACKEND_PORT}`);
  const pf = await runPreflight('boot');
  log(`boot preflight healthy=${pf.healthy} restarted=${pf.restarted}`);
});
