import http from 'k6/http';
import { check, sleep } from 'k6';
import { BASE, USER_AGENT, int, login, page } from './lib.js';

// ── Settings ─────────────────────────────────────────────────────────────────

const VUS = int('UPLOAD_VUS', 5);
const ITERATIONS = int('UPLOAD_ITERATIONS', 2);
const IMAGE_COUNT = int('UPLOAD_IMAGES', 5);
const IMAGE_BYTES = int('UPLOAD_IMAGE_BYTES', 3000000);
const VIDEO_BYTES = int('UPLOAD_VIDEO_BYTES', 12000000);
const BOUNDARY = '----BewegdealLoadTest7d1c2e';

export const options = {
    userAgent: USER_AGENT,
    noCookiesReset: true,
    scenarios: {
        upload: { executor: 'per-vu-iterations', exec: 'upload', vus: VUS, iterations: ITERATIONS, maxDuration: '20m' }
    },
    thresholds: {
        checks: ['rate==1']
    }
};

// ── Body ─────────────────────────────────────────────────────────────────────

const FIELDS = {
    Service: 'moving',
    Title: 'Lasttest Upload',
    Description: 'Automatisch erzeugter Lasttest-Auftrag, wird nach dem Test geloescht.',
    PickupAddress: 'Teststrasse 1, Wien',
    PickupZipCode: '1020',
    DeliveryAddress: 'Teststrasse 2, Wien',
    DeliveryZipCode: '1100',
    Cost: '500',
    IsASAP: 'true',
    MainImageIndex: '0',
    PresentElevator: 'false',
    PresentParking: 'false'
};

function parts() {
    const out = [];
    Object.keys(FIELDS).forEach((name) => {
        out.push({ head: '--' + BOUNDARY + '\r\nContent-Disposition: form-data; name="' + name + '"\r\n\r\n' + FIELDS[name] + '\r\n', size: 0 });
    });
    for (let i = 1; i <= IMAGE_COUNT; i++) {
        out.push({ head: '--' + BOUNDARY + '\r\nContent-Disposition: form-data; name="Images"; filename="lasttest-' + i + '.jpg"\r\nContent-Type: image/jpeg\r\n\r\n', size: IMAGE_BYTES });
    }
    if (VIDEO_BYTES > 0) {
        out.push({ head: '--' + BOUNDARY + '\r\nContent-Disposition: form-data; name="Videos"; filename="lasttest.mp4"\r\nContent-Type: video/mp4\r\n\r\n', size: VIDEO_BYTES });
    }
    return out;
}

function build() {
    const list = parts();
    const closing = '--' + BOUNDARY + '--\r\n';
    let total = closing.length;
    list.forEach((p) => {
        total += p.head.length + p.size + (p.size > 0 ? 2 : 0);
    });
    const bytes = new Uint8Array(total);
    let offset = 0;
    const write = (text) => {
        for (let i = 0; i < text.length; i++) {
            bytes[offset++] = text.charCodeAt(i) & 0xff;
        }
    };
    list.forEach((p) => {
        write(p.head);
        if (p.size > 0) {
            offset += p.size;
            write('\r\n');
        }
    });
    write(closing);
    return bytes.buffer;
}

const BODY = build();

// ── Upload ───────────────────────────────────────────────────────────────────

const me = { ready: false };

export function upload() {
    if (!me.ready) {
        me.ready = login('customer', false);
        if (!me.ready) {
            sleep(5);
            return;
        }
    }
    page('/Request/Create', 'request_form');
    const res = http.post(BASE + '/Request/Create', BODY, {
        headers: {
            'Content-Type': 'multipart/form-data; boundary=' + BOUNDARY,
            Accept: 'application/json',
            'X-Requested-With': 'XMLHttpRequest'
        },
        tags: { name: 'request_create', type: 'upload' },
        timeout: '300s'
    });
    let success = false;
    try {
        success = res.json('success') === true;
    } catch (e) {
        success = false;
    }
    check(res, { 'upload accepted': () => res.status === 200 && success });
    if (!success) {
        console.warn('upload failed: status ' + res.status + ' ' + String(res.body).substring(0, 200));
    }
    sleep(5);
}
