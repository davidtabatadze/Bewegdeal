#!/usr/bin/env bash
set -uo pipefail

# ── Arguments ────────────────────────────────────────────────────────────────

OUT="${1:?usage: recorder.sh <output.csv> [interval-seconds]}"
INTERVAL="${2:-5}"
HZ="$(getconf CLK_TCK)"
DB="${LT_DATABASE:-bewegdeal}"

# ── Readers ──────────────────────────────────────────────────────────────────

main_pid() {
    systemctl show -p MainPID --value "$1" 2>/dev/null || echo 0
}

ticks() {
    if [[ "$1" -gt 0 && -r "/proc/$1/stat" ]]; then
        awk '{ print $14 + $15 }' "/proc/$1/stat"
    else
        echo 0
    fi
}

status_field() {
    if [[ "$1" -gt 0 && -r "/proc/$1/status" ]]; then
        awk -v key="$2:" '$1 == key { print $2 }' "/proc/$1/status"
    else
        echo 0
    fi
}

cpu_line() {
    awk '/^cpu / { print $2 + $3, $4, $5, $6, $7 + $8, $9 }' /proc/stat
}

mysql_status() {
    mysql --batch --skip-column-names "$DB" -e "SHOW GLOBAL STATUS WHERE Variable_name IN ('Threads_connected', 'Threads_running', 'Questions', 'Slow_queries')" 2>/dev/null \
        | awk '{ v[$1] = $2 } END { print (v["Questions"] + 0), (v["Threads_connected"] + 0), (v["Threads_running"] + 0), (v["Slow_queries"] + 0) }'
}

connections() {
    ss -Htn state established "( sport = :$1 )" 2>/dev/null | wc -l
}

# ── Loop ─────────────────────────────────────────────────────────────────────

echo "time,cpu_user,cpu_system,cpu_iowait,cpu_steal,cpu_idle,load1,mem_used_mb,mem_available_mb,app_cpu,app_rss_mb,app_threads,mysql_cpu,mysql_rss_mb,caddy_cpu,caddy_rss_mb,mysql_qps,mysql_connected,mysql_running,mysql_slow,conn_443,conn_5000" > "$OUT"

read -r u0 s0 i0 w0 q0 t0 <<< "$(cpu_line)"
read -r mq0 _ _ _ <<< "$(mysql_status)"
APP=$(main_pid bewegdeal); MYSQL=$(main_pid mysql); CADDY=$(main_pid caddy)
a0=$(ticks "$APP"); m0=$(ticks "$MYSQL"); c0=$(ticks "$CADDY")

while true; do
    sleep "$INTERVAL"
    APP=$(main_pid bewegdeal); MYSQL=$(main_pid mysql); CADDY=$(main_pid caddy)
    read -r u1 s1 i1 w1 q1 t1 <<< "$(cpu_line)"
    read -r mq1 mconn mrun mslow <<< "$(mysql_status)"
    a1=$(ticks "$APP"); m1=$(ticks "$MYSQL"); c1=$(ticks "$CADDY")
    read -r mem_total mem_avail <<< "$(awk '/^MemTotal:/ { t = $2 } /^MemAvailable:/ { a = $2 } END { print t, a }' /proc/meminfo)"

    awk -v t="$(date '+%Y-%m-%d %H:%M:%S')" \
        -v u="$((u1 - u0))" -v s="$((s1 - s0))" -v i="$((i1 - i0))" -v w="$((w1 - w0))" -v q="$((q1 - q0))" -v st="$((t1 - t0))" \
        -v load1="$(cut -d' ' -f1 /proc/loadavg)" -v mt="$mem_total" -v ma="$mem_avail" \
        -v a="$((a1 - a0))" -v m="$((m1 - m0))" -v c="$((c1 - c0))" -v hz="$HZ" -v iv="$INTERVAL" \
        -v arss="$(status_field "$APP" VmRSS)" -v athr="$(status_field "$APP" Threads)" \
        -v mrss="$(status_field "$MYSQL" VmRSS)" -v crss="$(status_field "$CADDY" VmRSS)" \
        -v qps="$(( (mq1 - mq0) / INTERVAL ))" -v mconn="$mconn" -v mrun="$mrun" -v mslow="$mslow" \
        -v c443="$(connections 443)" -v c5000="$(connections 5000)" \
        'BEGIN {
            total = u + s + i + w + q + st; if (total <= 0) { total = 1 }
            pct = 100 / (hz * iv)
            printf "%s,%.1f,%.1f,%.1f,%.1f,%.1f,%s,%d,%d,%.1f,%d,%d,%.1f,%d,%.1f,%d,%d,%d,%d,%d,%d,%d\n",
                t, 100 * u / total, 100 * (s + q) / total, 100 * w / total, 100 * st / total, 100 * i / total,
                load1, (mt - ma) / 1024, ma / 1024, a * pct, arss / 1024, athr, m * pct, mrss / 1024, c * pct,
                crss / 1024, qps, mconn, mrun, mslow, c443, c5000
        }' >> "$OUT"

    u0=$u1; s0=$s1; i0=$i1; w0=$w1; q0=$q1; t0=$t1; mq0=$mq1; a0=$a1; m0=$m1; c0=$c1
done
