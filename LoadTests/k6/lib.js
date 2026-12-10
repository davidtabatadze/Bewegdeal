import http from 'k6/http';
import ws from 'k6/ws';
import exec from 'k6/execution';
import { check } from 'k6';
import { Counter, Trend } from 'k6/metrics';

// ── Settings ─────────────────────────────────────────────────────────────────

export function int(name, fallback) {
    const value = parseInt(__ENV[name] || '', 10);
    return isNaN(value) ? fallback : value;
}

export function float(name, fallback) {
    const value = parseFloat(__ENV[name] || '');
    return isNaN(value) ? fallback : value;
}

export const BASE = (__ENV.BASE_URL || 'https://bewegdeal.at').replace(/\/+$/, '');
export const USER_AGENT = 'BewegdealLoadTest/1.0 (k6)';
export const RS = '\u001e';

const PASSWORD = __ENV.LT_PASSWORD || '';
const CUSTOMERS = int('LT_CUSTOMERS', 50);
const COMPANIES = int('LT_COMPANIES', 50);
const RELOGIN_SHARE = float('RELOGIN_SHARE', 0.03);
const HUB_PER_PAGE = (__ENV.HUB_PER_PAGE || '1') === '1';
const TIMEOUT = __ENV.REQUEST_TIMEOUT || '30s';
const BRAKE_MS = int('BRAKE_MS', 5000);
const BRAKE_STRIKES = int('BRAKE_STRIKES', 3);

// ── Metrics ──────────────────────────────────────────────────────────────────

export const loginFailures = new Counter('lt_login_failures');
export const hubErrors = new Counter('lt_hub_errors');
export const hubMessages = new Counter('lt_hub_messages');
export const hubReady = new Trend('lt_hub_ready', true);
export const watchdogTime = new Trend('lt_watchdog', true);

// ── Per-VU state ─────────────────────────────────────────────────────────────

export const state = { role: '', loggedIn: false, numbers: [], chatNumbers: [], cache: {} };
const brake = { loggedIn: false, strikes: 0 };

// ── Requests ─────────────────────────────────────────────────────────────────

const LANGUAGE = 'de-AT,de;q=0.9,en;q=0.5';
const ENCODING = 'gzip, deflate, br';
const HTML = { Accept: 'text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8', 'Accept-Language': LANGUAGE, 'Accept-Encoding': ENCODING };
const XHR = { Accept: 'application/json, text/javascript, */*; q=0.01', 'X-Requested-With': 'XMLHttpRequest', 'Accept-Language': LANGUAGE, 'Accept-Encoding': ENCODING };
const FETCH = { Accept: '*/*', 'Accept-Language': LANGUAGE, 'Accept-Encoding': ENCODING };

function params(headers, name, type) {
    return { headers: headers, tags: { name: name, type: type }, timeout: TIMEOUT };
}

function verify(res, name) {
    check(res, { [name + ' 200']: (r) => r.status === 200 });
    return res;
}

export function page(path, name) {
    return verify(http.get(BASE + path, params(HTML, name, 'page')), name);
}

export function xhr(path, name) {
    return verify(http.get(BASE + path, params(XHR, name, 'xhr')), name);
}

export function fetchApi(path, name) {
    return verify(http.get(BASE + path, params(FETCH, name, 'fetch')), name);
}

export function query(values) {
    return Object.keys(values).map((k) => encodeURIComponent(k) + '=' + encodeURIComponent(values[k])).join('&');
}

export function pick(list) {
    return list.length === 0 ? '' : list[Math.floor(Math.random() * list.length)];
}

function merge(target, values, limit) {
    values.forEach((v) => {
        if (target.indexOf(v) === -1) {
            target.push(v);
        }
    });
    while (target.length > limit) {
        target.shift();
    }
}

// ── Static files ─────────────────────────────────────────────────────────────

const ASSET_PATTERN = /(?:href|src)="(\/(?!\/)[^"]+?\.(?:css|js|png|jpe?g|svg|webp|ico|woff2?)(?:\?[^"]*)?)"/g;
const IMAGE_PATTERN = /"(\/File\/Download\?key=[^"]+)"/g;

function found(body, pattern) {
    const out = [];
    if (typeof body !== 'string') {
        return out;
    }
    pattern.lastIndex = 0;
    let match = pattern.exec(body);
    while (match !== null) {
        out.push(match[1].replace(/&amp;/g, '&'));
        match = pattern.exec(body);
    }
    return out;
}

function download(paths, name) {
    const todo = paths.filter((p, i) => !state.cache[p] && paths.indexOf(p) === i);
    if (todo.length === 0) {
        return;
    }
    todo.forEach((p) => {
        state.cache[p] = true;
    });
    const responses = http.batch(todo.map((p) => ['GET', BASE + p, null, params(FETCH, name, 'asset')]));
    responses.forEach((r) => verify(r, name));
}

export function assets(res) {
    download(found(res.body, ASSET_PATTERN), 'asset');
}

export function images(res) {
    download(found(res.body, IMAGE_PATTERN), 'image');
}

export function forgetCache() {
    state.cache = {};
}

// ── Accounts ─────────────────────────────────────────────────────────────────

export function account(role) {
    const count = role === 'company' ? COMPANIES : CUSTOMERS;
    const n = ((exec.vu.idInTest - 1) % count) + 1;
    return 'lt-' + (role === 'company' ? 'f' : 'c') + String(n).padStart(3, '0') + '@loadtest.invalid';
}

export function login(role, withAssets) {
    page('/Account/Login', 'login_page');
    const email = account(role);
    const res = http.post(
        BASE + '/Account/Login',
        { email: email, password: PASSWORD, rememberMe: 'true' },
        params(HTML, 'login_submit', 'login')
    );
    const target = role === 'company' ? '/Dashboard' : '/Request/List';
    const ok = res.status === 200 && res.url.indexOf(target) !== -1;
    check(res, { 'login ok': () => ok });
    if (!ok) {
        loginFailures.add(1);
        if (res.status === 200 && res.url.indexOf('/Account/Login') !== -1) {
            exec.test.abort('Login rejected for ' + email + ': wrong test password or test data missing');
        }
        return false;
    }
    if (withAssets) {
        assets(res);
    }
    return true;
}

export function loadRequests(values, name) {
    const res = xhr('/Request/LoadRequests?' + query(Object.assign({
        draw: 1, start: 0, length: 10, sortField: 'createDate', sortDirection: 'desc',
        search: '', status: '', service: '', viewerFocus: ''
    }, values)), name || 'load_requests');
    let rows = [];
    try {
        rows = res.json('data') || [];
    } catch (e) {
        rows = [];
    }
    return rows.map((r) => r.number).filter((n) => !!n);
}

export function chatFilter(role) {
    return role === 'company' ? { viewerFocus: 'mine' } : { status: 'negotiation' };
}

export function ensureSession(role) {
    if (state.loggedIn && Math.random() < RELOGIN_SHARE) {
        http.cookieJar().clear(BASE);
        state.loggedIn = false;
        if (Math.random() < 0.5) {
            forgetCache();
        }
    }
    if (!state.loggedIn) {
        if (!login(role, true)) {
            return false;
        }
        state.role = role;
        state.loggedIn = true;
        merge(state.numbers, loadRequests({}), 50);
        merge(state.chatNumbers, loadRequests(chatFilter(role), 'load_requests_chats'), 20);
    }
    return true;
}

// ── Pages ────────────────────────────────────────────────────────────────────

export function home(role) {
    page('/', 'home');
    if (role === 'company') {
        dashboardData();
    } else {
        merge(state.numbers, loadRequests({}), 50);
    }
    hubTouch();
}

export function requestList(role) {
    page('/Request/List', 'request_list');
    const values = {};
    if (role === 'company' && Math.random() < 0.5) {
        values.viewerFocus = 'potential';
    }
    if (Math.random() < 0.2) {
        values.start = 10 * (1 + Math.floor(Math.random() * 3));
    }
    merge(state.numbers, loadRequests(values), 50);
    hubTouch();
}

export function requestView(number, withChat) {
    const encoded = encodeURIComponent(number);
    const res = page('/Request/View?number=' + encoded, withChat ? 'request_view_chat' : 'request_view');
    images(res);
    fetchApi('/RequestChat/Visibility?requestNumber=' + encoded, 'chat_visibility');
    if (withChat) {
        fetchApi('/RequestChat/Conversation?requestNumber=' + encoded, 'chat_conversation');
    }
    hubTouch();
}

function dashboardData() {
    const year = new Date().getFullYear();
    xhr('/Dashboard/GetCompanyBoardDeal?year=' + year, 'board_deal');
    xhr('/Dashboard/GetCompanyBoardIncome?year=' + year, 'board_income');
}

export function dashboard() {
    page('/Dashboard', 'dashboard');
    dashboardData();
    hubTouch();
}

export function invoiceList() {
    page('/Invoice/List', 'invoice_list');
    xhr('/Invoice/LoadInvoices?' + query({
        draw: 1, start: 0, length: 10, sortField: 'status', sortDirection: 'desc',
        search: '', status: '', amountFrom: '', amountTo: ''
    }), 'load_invoices');
    hubTouch();
}

// ── SignalR ──────────────────────────────────────────────────────────────────

export function cookieHeader() {
    const jar = http.cookieJar().cookiesForURL(BASE + '/');
    return Object.keys(jar).map((k) => k + '=' + jar[k][0]).join('; ');
}

export function wsParams(name) {
    return {
        headers: { Cookie: cookieHeader(), Origin: BASE, 'User-Agent': USER_AGENT },
        tags: { name: name, type: 'hub' }
    };
}

export function negotiate() {
    const res = http.post(BASE + '/hubs/chat/negotiate?negotiateVersion=1', null, params(XHR, 'hub_negotiate', 'hub'));
    let token = '';
    try {
        token = res.json('connectionToken') || '';
    } catch (e) {
        token = '';
    }
    if (res.status !== 200 || !token) {
        hubErrors.add(1);
    }
    return token;
}

export function hubUrl(token) {
    return BASE.replace(/^http/, 'ws') + '/hubs/chat?id=' + encodeURIComponent(token);
}

export function handshake() {
    return JSON.stringify({ protocol: 'json', version: 1 }) + RS;
}

export function invoke(target, args) {
    return JSON.stringify({ type: 1, target: target, arguments: args }) + RS;
}

export function frames(data) {
    if (typeof data !== 'string') {
        return [];
    }
    return data.split(RS).filter((f) => f.length > 0).map((f) => {
        try {
            return JSON.parse(f);
        } catch (e) {
            return { type: -1 };
        }
    });
}

export function hubTouch() {
    if (!HUB_PER_PAGE) {
        return;
    }
    const started = Date.now();
    const token = negotiate();
    if (!token) {
        return;
    }
    const res = ws.connect(hubUrl(token), wsParams('hub_page'), function (socket) {
        socket.on('open', function () {
            socket.send(handshake());
        });
        socket.on('message', function (data) {
            frames(data).forEach(function (f) {
                if (f.type === undefined) {
                    if (f.error) {
                        hubErrors.add(1);
                        socket.close();
                        return;
                    }
                    hubReady.add(Date.now() - started);
                    socket.send(invoke('Notify', []));
                    socket.setTimeout(function () {
                        socket.close();
                    }, 1000);
                } else if (f.type === 1) {
                    hubMessages.add(1);
                }
            });
        });
        socket.on('error', function () {
            hubErrors.add(1);
        });
        socket.setTimeout(function () {
            socket.close();
        }, 10000);
    });
    check(res, { 'hub 101': (r) => !!r && r.status === 101 });
}

// ── Brake ────────────────────────────────────────────────────────────────────

export function watchdog() {
    if (!brake.loggedIn) {
        brake.loggedIn = login('customer', false);
        if (!brake.loggedIn) {
            brake.strikes += 1;
        }
    }
    if (brake.loggedIn) {
        const res = http.get(BASE + '/Request/List', params(HTML, 'watchdog', 'watchdog'));
        watchdogTime.add(res.timings.duration);
        const bad = res.status !== 200 || res.timings.duration > BRAKE_MS;
        brake.strikes = bad ? brake.strikes + 1 : 0;
        if (bad) {
            console.warn('watchdog: status ' + res.status + ', ' + Math.round(res.timings.duration) + ' ms (strike ' + brake.strikes + ')');
        }
    }
    if (brake.strikes >= BRAKE_STRIKES) {
        exec.test.abort('Brake: ' + brake.strikes + ' slow or failed probes in a row');
    }
}
