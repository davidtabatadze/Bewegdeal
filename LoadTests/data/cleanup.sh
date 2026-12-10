#!/usr/bin/env bash
set -euo pipefail

# ── Settings ─────────────────────────────────────────────────────────────────

DB="${LT_DATABASE:-bewegdeal}"
P="${LT_PREFIX:-prod_}"
STORAGE="${LT_STORAGE:-/var/lib/bewegdeal/storage}"
DOMAIN="loadtest.invalid"
APPLY=0
if [[ "${1:-}" == "--yes" ]]; then
    APPLY=1
fi

USERS="SELECT Id FROM ${P}Users WHERE Email LIKE '%@${DOMAIN}'"
REQUESTS="SELECT Id FROM ${P}Requests WHERE CustomerId IN (${USERS})"
CHATS="SELECT Id FROM ${P}Chats WHERE CustomerId IN (${USERS}) OR CompanyId IN (${USERS}) OR RequestId IN (${REQUESTS})"

sql() {
    mysql --batch --skip-column-names --default-character-set=utf8mb4 "$DB" -e "$1"
}

counts() {
    sql "
        SELECT 'users',          COUNT(*) FROM ${P}Users WHERE Email LIKE '%@${DOMAIN}';
        SELECT 'contacts',       COUNT(*) FROM ${P}UserContacts WHERE UserId IN (${USERS});
        SELECT 'ratings',        COUNT(*) FROM ${P}UserRatings WHERE UserId IN (${USERS}) OR EvaluatorId IN (${USERS});
        SELECT 'requests',       COUNT(*) FROM ${P}Requests WHERE CustomerId IN (${USERS});
        SELECT 'request files',  COUNT(*) FROM ${P}RequestFiles WHERE RequestId IN (${REQUESTS});
        SELECT 'proposals',      COUNT(*) FROM ${P}RequestProposals WHERE CustomerId IN (${USERS}) OR CompanyId IN (${USERS}) OR RequestId IN (${REQUESTS});
        SELECT 'invoices',       COUNT(*) FROM ${P}Invoices WHERE CustomerId IN (${USERS}) OR CompanyId IN (${USERS}) OR RequestId IN (${REQUESTS});
        SELECT 'chats',          COUNT(*) FROM ${P}Chats WHERE CustomerId IN (${USERS}) OR CompanyId IN (${USERS}) OR RequestId IN (${REQUESTS});
        SELECT 'chat messages',  COUNT(*) FROM ${P}ChatMessages WHERE ChatId IN (${CHATS}) OR SenderId IN (${USERS});
    " | awk -F'\t' '{ printf "  %-14s %s\n", $1, $2 }'
}

# ── Dry run ──────────────────────────────────────────────────────────────────

echo "Load-test data in ${DB} (prefix ${P}):"
counts

if [[ "$APPLY" -ne 1 ]]; then
    echo "Dry run only. Run again with --yes to delete."
    exit 0
fi

# ── Uploaded files ───────────────────────────────────────────────────────────

removed=0
while IFS= read -r token; do
    key="${token%%=*}"
    if [[ "$key" =~ ^[A-Za-z0-9._-]+$ && "$key" != "0-image.png" && -f "${STORAGE}/${key}" ]]; then
        rm -f -- "${STORAGE}/${key}"
        removed=$((removed + 1))
    fi
done < <(sql "SELECT File FROM ${P}RequestFiles WHERE RequestId IN (${REQUESTS})")
echo "Removed ${removed} uploaded files from ${STORAGE}"

# ── Rows ─────────────────────────────────────────────────────────────────────

sql "
    START TRANSACTION;
    DELETE FROM ${P}ChatMessages WHERE ChatId IN (${CHATS}) OR SenderId IN (${USERS});
    DELETE FROM ${P}Chats WHERE CustomerId IN (${USERS}) OR CompanyId IN (${USERS}) OR RequestId IN (${REQUESTS});
    DELETE FROM ${P}Invoices WHERE CustomerId IN (${USERS}) OR CompanyId IN (${USERS}) OR RequestId IN (${REQUESTS});
    DELETE FROM ${P}RequestProposals WHERE CustomerId IN (${USERS}) OR CompanyId IN (${USERS}) OR RequestId IN (${REQUESTS});
    DELETE FROM ${P}RequestFiles WHERE RequestId IN (${REQUESTS});
    DELETE FROM ${P}Requests WHERE CustomerId IN (${USERS});
    DELETE FROM ${P}UserRatings WHERE UserId IN (${USERS}) OR EvaluatorId IN (${USERS});
    DELETE FROM ${P}UserContacts WHERE UserId IN (${USERS});
    DELETE FROM ${P}Users WHERE Email LIKE '%@${DOMAIN}';
    COMMIT;
"

# ── Counters ─────────────────────────────────────────────────────────────────

for table in Users UserContacts UserRatings Requests RequestFiles RequestProposals Invoices Chats ChatMessages; do
    sql "ALTER TABLE ${P}${table} AUTO_INCREMENT = 1"
done

echo "After cleanup:"
counts
sql "
    SET SESSION information_schema_stats_expiry = 0;
    SELECT CONCAT('  next ids: Users ', AUTO_INCREMENT) FROM information_schema.TABLES WHERE TABLE_SCHEMA = '${DB}' AND TABLE_NAME = '${P}Users';
    SELECT CONCAT('            Requests ', AUTO_INCREMENT) FROM information_schema.TABLES WHERE TABLE_SCHEMA = '${DB}' AND TABLE_NAME = '${P}Requests';
    SELECT CONCAT('            Invoices ', AUTO_INCREMENT) FROM information_schema.TABLES WHERE TABLE_SCHEMA = '${DB}' AND TABLE_NAME = '${P}Invoices';
"
