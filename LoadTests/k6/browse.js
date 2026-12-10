import http from 'k6/http';
import { sleep } from 'k6';
import {
    BASE, USER_AGENT, int, float, state, page, pick, assets, forgetCache, ensureSession,
    home, requestList, requestView, dashboard, invoiceList, watchdog
} from './lib.js';

// ── Profile ──────────────────────────────────────────────────────────────────

const PROFILE = __ENV.PROFILE || 'smoke';
const CEILING = float('CEILING', 0);
const NEW_VISITOR_SHARE = float('NEW_VISITOR_SHARE', 0.3);
const SHARES = {
    visitor: float('SHARE_VISITOR', 0.30),
    customer: float('SHARE_CUSTOMER', 0.35),
    company: float('SHARE_COMPANY', 0.35)
};

function seconds(duration) {
    const match = /^(\d+)(s|m|h)$/.exec(duration);
    if (!match) {
        throw new Error('Unsupported duration ' + duration);
    }
    return parseInt(match[1], 10) * { s: 1, m: 60, h: 3600 }[match[2]];
}

function needCeiling() {
    if (CEILING <= 0) {
        throw new Error('PROFILE=' + PROFILE + ' needs CEILING=<page views per second from the step-up test>');
    }
    return CEILING;
}

function stages() {
    if (PROFILE === 'smoke') {
        return [{ duration: __ENV.SMOKE_DURATION || '2m', target: float('SMOKE_RATE', 1) }];
    }
    if (PROFILE === 'stepup') {
        const steps = (__ENV.STEPS || '2,5,10,15,20,30,40,50,65,80,100,125,150,200,250,300').split(',').map(Number);
        const ramp = __ENV.STEP_RAMP || '30s';
        const hold = __ENV.STEP_HOLD || '2m';
        const out = [];
        steps.forEach((s) => {
            out.push({ duration: ramp, target: s });
            out.push({ duration: hold, target: s });
        });
        return out;
    }
    if (PROFILE === 'soak') {
        const level = needCeiling() * float('SOAK_SHARE', 0.7);
        return [{ duration: '2m', target: level }, { duration: __ENV.SOAK_DURATION || '60m', target: level }];
    }
    if (PROFILE === 'spike') {
        const top = needCeiling();
        const low = top * 0.1;
        return [
            { duration: '1m', target: low }, { duration: '2m', target: low },
            { duration: '10s', target: top }, { duration: '3m', target: top },
            { duration: '10s', target: low }, { duration: '3m', target: low }
        ];
    }
    throw new Error('Unknown PROFILE ' + PROFILE + ' (smoke, stepup, soak, spike)');
}

const STAGES = stages();
const TOTAL_SECONDS = STAGES.reduce((sum, s) => sum + seconds(s.duration), 0);

function perMinute(rate, share) {
    return Math.max(1, Math.round(rate * share * 60));
}

function scenario(name, share) {
    return {
        executor: 'ramping-arrival-rate',
        exec: name,
        timeUnit: '1m',
        startRate: PROFILE === 'smoke' ? perMinute(STAGES[0].target, share) : 1,
        preAllocatedVUs: int('PRE_VUS', 20),
        maxVUs: int('MAX_VUS', 600),
        stages: STAGES.map((s) => ({ duration: s.duration, target: perMinute(s.target, share) })),
        gracefulStop: '30s'
    };
}

export const options = {
    userAgent: USER_AGENT,
    noCookiesReset: true,
    summaryTrendStats: ['avg', 'med', 'p(90)', 'p(95)', 'p(99)', 'max'],
    scenarios: {
        visitor: scenario('visitor', SHARES.visitor),
        customer: scenario('customer', SHARES.customer),
        company: scenario('company', SHARES.company),
        watchdog: { executor: 'constant-vus', exec: 'probe', vus: 1, duration: TOTAL_SECONDS + 's', gracefulStop: '10s' }
    },
    thresholds: {
        'http_req_duration{type:page}': ['p(95)<2000'],
        'http_req_duration{type:xhr}': ['p(95)<2000'],
        http_req_failed: [{ threshold: 'rate<0.05', abortOnFail: true, delayAbortEval: '1m' }],
        checks: ['rate>0.95']
    }
};

// ── Visitors ─────────────────────────────────────────────────────────────────

export function visitor() {
    const fresh = Math.random() < NEW_VISITOR_SHARE;
    if (fresh) {
        forgetCache();
        http.cookieJar().clear(BASE);
    }
    const res = Math.random() < 0.67 ? page('/', 'landing') : page('/Account/Login', 'login_page');
    if (fresh) {
        assets(res);
    }
}

// ── Customers ────────────────────────────────────────────────────────────────

export function customer() {
    if (!ensureSession('customer')) {
        sleep(1);
        return;
    }
    const r = Math.random();
    if (r < 0.05) {
        home('customer');
    } else if (r < 0.40 || state.numbers.length === 0) {
        requestList('customer');
    } else if (r < 0.75 || state.chatNumbers.length === 0) {
        requestView(pick(state.numbers), false);
    } else if (r < 0.90) {
        requestView(pick(state.chatNumbers), true);
    } else {
        invoiceList();
    }
}

// ── Companies ────────────────────────────────────────────────────────────────

export function company() {
    if (!ensureSession('company')) {
        sleep(1);
        return;
    }
    const r = Math.random();
    if (r < 0.25) {
        dashboard();
    } else if (r < 0.55 || state.numbers.length === 0) {
        requestList('company');
    } else if (r < 0.85 || state.chatNumbers.length === 0) {
        requestView(pick(state.numbers), false);
    } else if (r < 0.95) {
        requestView(pick(state.chatNumbers), true);
    } else {
        invoiceList();
    }
}

// ── Brake ────────────────────────────────────────────────────────────────────

export function probe() {
    watchdog();
    sleep(5);
}
