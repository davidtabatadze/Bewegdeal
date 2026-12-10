import ws from 'k6/ws';
import exec from 'k6/execution';
import { check, sleep } from 'k6';
import {
    RS, USER_AGENT, int, float, login, loadRequests, chatFilter, fetchApi, pick, negotiate, hubUrl, wsParams,
    handshake, invoke, frames, hubErrors, hubMessages, hubReady
} from './lib.js';

// ── Settings ─────────────────────────────────────────────────────────────────

const TARGET = int('LIVE_VUS', 200);
const RAMP = __ENV.LIVE_RAMP || '10m';
const HOLD = __ENV.LIVE_HOLD || '10m';
const SESSION_MS = int('LIVE_SESSION_S', 300) * 1000;
const MESSAGE_MS = int('LIVE_MESSAGE_S', 120) * 1000;
const SENDER_SHARE = float('LIVE_SENDER_SHARE', 0.2);
const MESSAGES = [
    'Lasttest: Guten Tag, passt der Termin noch?',
    'Lasttest: Danke, wir melden uns in Kürze.',
    'Lasttest: Gibt es einen Lift im Haus?',
    'Lasttest: Wie viele Kartons sind es ungefähr?',
    'Lasttest: Der Vormittag wäre ideal.'
];

export const options = {
    userAgent: USER_AGENT,
    noCookiesReset: true,
    scenarios: {
        live: {
            executor: 'ramping-vus',
            exec: 'live',
            startVUs: 0,
            stages: [
                { duration: RAMP, target: TARGET },
                { duration: HOLD, target: TARGET },
                { duration: '1m', target: 0 }
            ],
            gracefulRampDown: '30s',
            gracefulStop: '30s'
        }
    },
    thresholds: {
        lt_hub_errors: ['count<10'],
        checks: ['rate>0.99']
    }
};

// ── Session ──────────────────────────────────────────────────────────────────

const me = { ready: false, chatKey: '' };

function findChatKey(role) {
    const number = pick(loadRequests(chatFilter(role), 'load_requests_chats'));
    if (!number) {
        return '';
    }
    const res = fetchApi('/RequestChat/Conversation?requestNumber=' + encodeURIComponent(number), 'chat_conversation');
    const match = typeof res.body === 'string' ? /data-chat-key="([0-9a-f]{32})"/.exec(res.body) : null;
    return match ? match[1] : '';
}

export function live() {
    if (!me.ready) {
        const role = exec.vu.idInTest % 2 === 0 ? 'company' : 'customer';
        if (!login(role, false)) {
            sleep(5);
            return;
        }
        if (Math.random() < SENDER_SHARE) {
            me.chatKey = findChatKey(role);
        }
        me.ready = true;
    }
    hold();
}

// ── Connection ───────────────────────────────────────────────────────────────

function hold() {
    const started = Date.now();
    const token = negotiate();
    if (!token) {
        sleep(5);
        return;
    }
    const res = ws.connect(hubUrl(token), wsParams('hub_live'), function (socket) {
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
                    if (me.chatKey) {
                        socket.send(invoke('Join', [me.chatKey]));
                        socket.setTimeout(function () {
                            socket.send(invoke('Send', [me.chatKey, pick(MESSAGES)]));
                            socket.setInterval(function () {
                                socket.send(invoke('Send', [me.chatKey, pick(MESSAGES)]));
                            }, MESSAGE_MS);
                        }, Math.floor(Math.random() * MESSAGE_MS));
                    }
                } else if (f.type === 1) {
                    hubMessages.add(1, { target: f.target || '' });
                } else if (f.type === 7 && f.error) {
                    hubErrors.add(1);
                }
            });
        });
        socket.on('error', function () {
            hubErrors.add(1);
        });
        socket.setInterval(function () {
            socket.send('{"type":6}' + RS);
        }, 15000);
        socket.setTimeout(function () {
            socket.close();
        }, Math.floor(SESSION_MS * (0.8 + Math.random() * 0.4)));
    });
    check(res, { 'hub 101': (r) => !!r && r.status === 101 });
}
