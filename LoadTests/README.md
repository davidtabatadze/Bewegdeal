# Bewegdeal load tests

Stress test of the production site (https://bewegdeal.at) on the current Hetzner server (CPX22: 2 shared vCPU, 4 GB RAM).
Goal: find how much traffic the server carries before it slows down, and what runs out first.

This folder is not part of the published app (excluded in `Bewegdeal.csproj`).

## Files

| File | Runs on | Purpose |
|---|---|---|
| `k6/lib.js` | load server | Shared code: login, pages, SignalR, brake |
| `k6/browse.js` | load server | Main test: visitors, customers and companies browsing (profiles `smoke`, `stepup`, `soak`, `spike`) |
| `k6/live.js` | load server | Open chat/notification connections (SignalR), some companies and customers sending chat messages |
| `k6/upload.js` | load server | A few request creations with 27 MB of media each |
| `k6/run.sh` | load server | Runs one test with the password from the file, saves results and dashboard |
| `data/seed.py` | production | Creates the temporary test accounts and data |
| `data/cleanup.sh` | production | Deletes all test data and uploaded test files, resets the ID counters |
| `server/recorder.sh` | production | Records CPU, memory, MySQL and connections every 5 seconds to a CSV |

## Safety rules

- Nothing here sends email or SMS: registration, verification, password reset and resend are never called.
- No proposals and no invoices are created.
- All test accounts use the reserved domain `@loadtest.invalid` (it can never receive mail). Everything is found and deleted through these accounts.
- The test password is chosen by the person running the test and lives only in `/root/loadtest-password` (mode 600) on both servers.
- `browse.js` has a brake: one probe user opens the request list every 5 seconds. Three slow (> 5 s) or failed probes in a row stop the whole test. k6 also stops by itself when more than 5 % of requests fail.
- The k6 dashboard only listens on 127.0.0.1 of the load server.

## Test data

`seed.py` creates, in one transaction:

- 50 customers `lt-c001@loadtest.invalid` … `lt-c050@…` and 50 companies `lt-f001@…` … `lt-f050@…` (all active, terms accepted, How-it-works seen)
- one contact per company
- 2,000 requests: 300 in negotiation with an ongoing chat and 10 messages each, the rest pending (85 %) or cancelled (15 %)

Real users will see the test requests in their lists while the test data exists (company@ sees all pending requests).

## Runbook

### 1. Before the day

- Tell Giorgi: UptimeRobot alerts go to him and the site may stall for seconds.
- Create the load server in the Hetzner Console: CPX42 (8 vCPU, 16 GB), location Nuremberg, Ubuntu 26.04, David's SSH key, name `bewegdeal-loadgen`. Delete it after the test.

### 2. Password file (on both servers)

On each server, as root:

```bash
install -m 600 /dev/null /root/loadtest-password
read -rsp 'Test password: ' p && printf '%s\n' "$p" > /root/loadtest-password && unset p && echo
```

### 3. Copy the scripts

From the project folder on the PC (repeat with the load server's IP):

```bash
tar -C LoadTests -czf - . | ssh root@178.105.18.140 "rm -rf /root/loadtests && mkdir -p /root/loadtests /root/loadtest-results && tar -C /root/loadtests --no-same-owner -xzf - && find /root/loadtests -type f -exec sed -i 's/\r$//' {} + && chmod +x /root/loadtests/*/*.sh /root/loadtests/data/seed.py"
```

### 4. Install k6 (load server only)

Install from Grafana's own package repository, following the Debian/Ubuntu section of https://grafana.com/docs/k6/latest/set-up/install-k6/. Check with `k6 version`.

### 5. Prepare production

```bash
/usr/local/bin/bewegdeal-backup.sh && ls -lh /var/backups/bewegdeal | tail -2
```

Turn the app's routine logging down for the test (every SQL query is written to the journal otherwise). systemd ignores setting names that contain dots, so only the default level can be set here:

```bash
echo 'Logging__LogLevel__Default=Warning' >> /etc/bewegdeal/bewegdeal.env
systemctl restart bewegdeal && sleep 5 && systemctl is-active bewegdeal && curl -s -o /dev/null -w '%{http_code}\n' https://bewegdeal.at/
```

The restart takes the site down for a few seconds. "Application started" no longer appears in the journal while this is set.

### 6. Test data

Optional rehearsal in a scratch database first (structure only, no production rows):

```bash
mysql -e "CREATE DATABASE lt_check"
mysqldump --no-data bewegdeal $(mysql -N bewegdeal -e "SHOW TABLES LIKE 'prod\_%'") | mysql lt_check
python3 /root/loadtests/data/seed.py --database lt_check
LT_DATABASE=lt_check bash /root/loadtests/data/cleanup.sh --yes
mysql -e "DROP DATABASE lt_check"
```

Then for real:

```bash
python3 /root/loadtests/data/seed.py
```

### 7. Start the recorder (production)

```bash
systemd-run --unit=lt-recorder /root/loadtests/server/recorder.sh /root/loadtest-results/server-$(date +%Y%m%d-%H%M%S).csv
```

`app_cpu`, `mysql_cpu` and `caddy_cpu` are percent of one core (the server has two, so the maximum is 200).

### 8. Run the tests (load server)

Each run creates a folder in `/root/loadtest-results/` with `k6.log`, `metrics.csv.gz` and `dashboard.html`. To watch live, open an SSH tunnel as printed by `run.sh`.

| Step | Command | Duration |
|---|---|---|
| Smoke (1 page view/s) | `/root/loadtests/k6/run.sh browse PROFILE=smoke` | 2 min |
| Step-up until the brake | `/root/loadtests/k6/run.sh browse PROFILE=stepup` | up to 40 min |
| Soak at 70 % | `/root/loadtests/k6/run.sh browse PROFILE=soak CEILING=<n>` plus, in a second terminal, `/root/loadtests/k6/run.sh live LIVE_VUS=<users> LIVE_HOLD=50m` | 60 min |
| Spike to 100 % in 10 s | `/root/loadtests/k6/run.sh browse PROFILE=spike CEILING=<n>` | 10 min |
| Open connections | `/root/loadtests/k6/run.sh live LIVE_VUS=2000` | 21 min |
| Uploads | `/root/loadtests/k6/run.sh upload` | a few minutes |

`CEILING` is the highest page-view rate per second of the step-up test at which pages still answered well (95 % under 1–2 seconds, under 1 % errors).

Main settings (pass as `NAME=VALUE`):

| Setting | Default | Meaning |
|---|---|---|
| `STEPS` | `2,5,10,15,20,30,40,50,65,80,100,125,150,200,250,300` | Page views per second for each step |
| `STEP_RAMP`, `STEP_HOLD` | `30s`, `2m` | Time to reach and to hold each step |
| `SOAK_DURATION`, `SOAK_SHARE` | `60m`, `0.7` | Soak length and share of the ceiling |
| `SHARE_VISITOR`, `SHARE_CUSTOMER`, `SHARE_COMPANY` | `0.30`, `0.35`, `0.35` | Traffic mix |
| `NEW_VISITOR_SHARE` | `0.3` | Visitors who load all CSS/JS/images (empty browser cache) |
| `RELOGIN_SHARE` | `0.03` | Page views that start with a new login |
| `HUB_PER_PAGE` | `1` | Each logged-in page opens the notification connection, as the real pages do |
| `MAX_VUS`, `PRE_VUS` | `600`, `20` | Virtual users available per scenario |
| `BRAKE_MS`, `BRAKE_STRIKES` | `5000`, `3` | Brake limit |
| `LIVE_VUS`, `LIVE_RAMP`, `LIVE_HOLD` | `200`, `10m`, `10m` | Open connections and timing |
| `LIVE_SENDER_SHARE`, `LIVE_MESSAGE_S`, `LIVE_SESSION_S` | `0.2`, `120`, `300` | Users who chat, message interval, reconnect interval |
| `UPLOAD_VUS`, `UPLOAD_ITERATIONS` | `5`, `2` | Parallel uploaders and uploads each |

k6 exit codes: `0` passed, `99` a threshold failed (expected for the step-up test), `108` stopped by the brake.

### 9. Afterwards

On production:

```bash
systemctl stop lt-recorder
bash /root/loadtests/data/cleanup.sh          # shows what would be deleted
bash /root/loadtests/data/cleanup.sh --yes    # deletes it
sed -i '/^Logging__LogLevel__Default=Warning$/d' /etc/bewegdeal/bewegdeal.env && systemctl restart bewegdeal
rm -f /root/loadtest-password
```

Copy the results to the PC for the report, then delete the load server in the Hetzner Console.
