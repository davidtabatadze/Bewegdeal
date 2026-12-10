#!/usr/bin/env python3
import argparse
import base64
import hashlib
import os
import random
import subprocess
import sys
import uuid
from datetime import datetime, timedelta

# ── Constants ────────────────────────────────────────────────────────────────

DOMAIN = "loadtest.invalid"
SERVICES = ["moving", "removal", "pickup", "transport"]
SERVICE_TITLES = {
    "moving": "Umzug",
    "removal": "Entrümpelung",
    "pickup": "Abholung",
    "transport": "Fahrzeugtransport",
}
VEHICLE_TYPES = ["PKW", "Motorrad", "Kleintransporter", "Anhänger"]
VEHICLE_CONDITIONS = ["works-properly", "can-run", "damaged"]
ZIP_CODES = ["1010", "1020", "1030", "1040", "1050", "1060", "1070", "1080", "1090", "1100",
             "1110", "1120", "1130", "1140", "1150", "1160", "1170", "1180", "1190", "1200",
             "1210", "1220", "1230", "2100", "2340", "2500", "3100", "4020", "5020", "8010"]
STREETS = ["Teststraße", "Lastgasse", "Probeweg", "Musterplatz", "Beispielallee", "Versuchsring"]
DESCRIPTION_SENTENCES = [
    "Dies ist ein automatisch erzeugter Lasttest-Auftrag.",
    "Bitte nicht bearbeiten, er wird nach dem Test gelöscht.",
    "Die Wohnung liegt im dritten Stock, ein Lift ist vorhanden.",
    "Es handelt sich um etwa zwanzig Umzugskartons und einige Möbel.",
    "Ein Kleiderschrank muss vor dem Transport zerlegt werden.",
    "Parkmöglichkeiten gibt es direkt vor dem Haus.",
    "Der Keller ist über eine schmale Treppe erreichbar.",
    "Wir sind flexibel beim Termin, vormittags wäre ideal.",
    "Zerbrechliche Gegenstände sind bereits gut verpackt.",
    "Das Sofa ist etwa zwei Meter lang und recht schwer.",
]
COMPANY_MESSAGES = [
    "Guten Tag, wir hätten Interesse an Ihrem Auftrag.",
    "Wie viele Kartons sind es ungefähr?",
    "Gibt es einen Lift im Haus?",
    "Wir könnten den Termin gut einrichten.",
    "Passt Ihnen ein Termin am Vormittag?",
    "Wir melden uns mit einem Angebot.",
]
CUSTOMER_MESSAGES = [
    "Hallo, danke für die Nachricht.",
    "Es sind etwa zwanzig Kartons.",
    "Ja, ein Lift ist vorhanden.",
    "Der Vormittag passt mir gut.",
    "Das klingt gut, ich warte auf Ihr Angebot.",
    "Können Sie auch einen Schrank zerlegen?",
]


# ── Arguments ────────────────────────────────────────────────────────────────

def parse_args():
    parser = argparse.ArgumentParser(description="Create Bewegdeal load-test data.")
    parser.add_argument("--database", default="bewegdeal")
    parser.add_argument("--prefix", default="prod_")
    parser.add_argument("--password-file", default="/root/loadtest-password")
    parser.add_argument("--customers", type=int, default=50)
    parser.add_argument("--companies", type=int, default=50)
    parser.add_argument("--requests", type=int, default=2000)
    parser.add_argument("--chats", type=int, default=300)
    parser.add_argument("--messages", type=int, default=10)
    parser.add_argument("--seed", type=int, default=20261210)
    parser.add_argument("--sql", action="store_true", help="print the SQL instead of applying it")
    return parser.parse_args()


# ── Helpers ──────────────────────────────────────────────────────────────────

class Raw(str):
    pass


def q(value):
    if value is None:
        return "NULL"
    if isinstance(value, Raw):
        return str(value)
    if isinstance(value, bool):
        return "1" if value else "0"
    if isinstance(value, int):
        return str(value)
    if isinstance(value, datetime):
        return "'" + value.strftime("%Y-%m-%d %H:%M:%S.%f") + "'"
    return "'" + str(value).replace("\\", "\\\\").replace("'", "''") + "'"


def row(values):
    return "(" + ", ".join(q(v) for v in values) + ")"


def insert(table, columns, rows):
    cols = ", ".join("`" + c + "`" for c in columns)
    return "INSERT INTO `" + table + "` (" + cols + ") VALUES\n" + ",\n".join(row(r) for r in rows) + ";"


def mysql(args, sql=None, query=None):
    command = ["mysql", "--batch", "--skip-column-names", "--default-character-set=utf8mb4", args.database]
    if query is not None:
        command += ["-e", query]
    result = subprocess.run(command, input=sql, text=True, encoding="utf-8", capture_output=True)
    if result.returncode != 0:
        sys.exit("mysql failed: " + result.stderr.strip())
    return result.stdout


def read_password(path):
    try:
        with open(path, encoding="utf-8") as handle:
            password = handle.read().rstrip("\r\n")
    except OSError as error:
        sys.exit("cannot read password file " + path + ": " + error.strerror)
    if not password:
        sys.exit("password file " + path + " is empty")
    return password


def hash_password(password):
    salt = os.urandom(32)
    key = hashlib.pbkdf2_hmac("sha256", password.encode("utf-8"), salt, 100_000, 32)
    return base64.b64encode(key).decode("ascii"), base64.b64encode(salt).decode("ascii")


def email(letter, number):
    return "lt-" + letter + str(number).zfill(3) + "@" + DOMAIN


def past(rng, now, max_days):
    return now - timedelta(days=rng.uniform(1, max_days), minutes=rng.randint(0, 600))


# ── Users ────────────────────────────────────────────────────────────────────

def build_users(args, rng, now, password):
    p = args.prefix
    sql = []
    companies = {}
    user_columns = ["ContactId", "Role", "Status", "Name", "Email", "Mobile", "Password", "Salt", "Number",
                    "Interests", "Avatar", "Theme", "AcquaintedHIW", "CreateDate", "TermsAndConditionsAcceptDate",
                    "Rating"]

    for n in range(1, args.customers + 1):
        pw_hash, salt = hash_password(password)
        sql.append(insert(p + "Users", user_columns, [[
            0, "customer", "active", "Lasttest Kunde " + str(n).zfill(3), email("c", n),
            "+430000" + str(10000 + n), pw_hash, salt, None, "", None, "light", True,
            past(rng, now, 90), now, Raw("0.0"),
        ]]))
        sql.append("SET @c" + str(n) + " = LAST_INSERT_ID();")

    for n in range(1, args.companies + 1):
        pw_hash, salt = hash_password(password)
        interests = sorted(rng.sample(SERVICES, rng.randint(2, 4)), key=SERVICES.index)
        companies[n] = interests
        sql.append(insert(p + "Users", user_columns, [[
            0, "company", "active", "Lasttest Firma " + str(n).zfill(3), email("f", n),
            "+430000" + str(20000 + n), pw_hash, salt, "LT" + str(n).zfill(4), ",".join(interests), None,
            "light", True, past(rng, now, 90), now, Raw("0.0"),
        ]]))
        sql.append("SET @f" + str(n) + " = LAST_INSERT_ID();")
        sql.append(insert(p + "UserContacts", ["UserId", "Address", "Owner", "City", "ZipCode", "ServiceTerms",
                                               "CreateDate"], [[
            Raw("@f" + str(n)), rng.choice(STREETS) + " " + str(rng.randint(1, 99)), "Lasttest Inhaber " + str(n),
            "Wien", rng.choice(ZIP_CODES), None, now,
        ]]))
        sql.append("UPDATE `" + p + "Users` SET `ContactId` = LAST_INSERT_ID() WHERE `Id` = @f" + str(n) + ";")

    return sql, companies


# ── Requests and chats ───────────────────────────────────────────────────────

REQUEST_COLUMNS = ["Number", "CreateDate", "Status", "Service", "Title", "Description", "PickupAddress",
                   "PickupZipCode", "DeliveryAddress", "DeliveryZipCode", "CustomerId", "CompanyId", "Companies",
                   "Cost", "Currency", "ASAP", "Date", "Time", "AgreementId", "VehicleType", "VehicleCondition",
                   "PresentElevator", "PresentParking"]


def build_request(rng, now, index, customer, service, status, companies):
    created = past(rng, now, 60)
    asap = rng.random() < 0.3
    date = None
    time = None
    if not asap:
        day = (now + timedelta(days=rng.randint(3, 60))).replace(hour=0, minute=0, second=0, microsecond=0)
        date = day
        time = Raw("'" + str(rng.randint(7, 17)).zfill(2) + ":" + rng.choice(["00", "30"]) + ":00'")
    transport = service == "transport"
    title = "Lasttest " + SERVICE_TITLES[service] + " " + str(index).zfill(4)
    description = " ".join(rng.sample(DESCRIPTION_SENTENCES, 4))
    return [
        uuid.UUID(int=rng.getrandbits(128)).hex, created, status, service, title, description,
        rng.choice(STREETS) + " " + str(rng.randint(1, 99)) + ", Wien", rng.choice(ZIP_CODES),
        "" if service == "removal" else rng.choice(STREETS) + " " + str(rng.randint(1, 99)) + ", Wien",
        None if service == "removal" else rng.choice(ZIP_CODES),
        Raw("@c" + str(customer)), None, companies,
        Raw(str(rng.randint(80, 3000)) + ".00"), "EUR", asap, date, time, None,
        rng.choice(VEHICLE_TYPES) if transport else None,
        rng.choice(VEHICLE_CONDITIONS) if transport else None,
        rng.random() < 0.5, rng.random() < 0.5,
    ]


def build_requests(args, rng, now, companies):
    p = args.prefix
    sql = []
    index = 0

    for k in range(args.chats):
        index += 1
        customer = (k % args.customers) + 1
        company = rng.randint(1, args.companies)
        service = rng.choice(companies[company])
        values = build_request(rng, now, index, customer, service, "negotiation",
                               Raw("CONCAT('#', @f" + str(company) + ", '#')"))
        number = values[0]
        sql.append(insert(p + "Requests", REQUEST_COLUMNS, [values]))
        sql.append("SET @r = LAST_INSERT_ID();")

        chat_created = min(values[1] + timedelta(hours=rng.randint(1, 48)), now - timedelta(hours=1))
        sql.append(insert(p + "Chats", ["Key", "RequestId", "RequestNumber", "CustomerId", "CompanyId", "Fraud",
                                        "Status", "CreateDate"], [[
            uuid.UUID(int=rng.getrandbits(128)).hex, Raw("@r"), number, Raw("@c" + str(customer)),
            Raw("@f" + str(company)), "safe", "ongoing", chat_created,
        ]]))
        sql.append("SET @ch = LAST_INSERT_ID();")

        messages = []
        sent = chat_created
        for m in range(args.messages):
            sent = min(sent + timedelta(minutes=rng.randint(5, 180)), now)
            from_company = m % 2 == 0
            messages.append([
                Raw("@ch"), Raw("@f" + str(company)) if from_company else Raw("@c" + str(customer)),
                rng.choice(COMPANY_MESSAGES if from_company else CUSTOMER_MESSAGES), sent,
                not (m == args.messages - 1 and rng.random() < 0.5), False, False,
            ])
        if messages:
            sql.append(insert(p + "ChatMessages", ["ChatId", "SenderId", "Content", "SentDate", "IsRead",
                                                   "IsFraud", "IsAutoGenerated"], messages))

    batch = []
    for _ in range(args.requests - args.chats):
        index += 1
        status = "cancelled" if rng.random() < 0.15 else "pending"
        batch.append(build_request(rng, now, index, rng.randint(1, args.customers), rng.choice(SERVICES),
                                   status, ""))
        if len(batch) == 200:
            sql.append(insert(p + "Requests", REQUEST_COLUMNS, batch))
            batch = []
    if batch:
        sql.append(insert(p + "Requests", REQUEST_COLUMNS, batch))

    return sql


# ── Main ─────────────────────────────────────────────────────────────────────

def main():
    args = parse_args()
    if args.chats > args.requests:
        sys.exit("--chats cannot be larger than --requests")
    if args.customers > 999 or args.companies > 999:
        sys.exit("at most 999 customers and 999 companies")

    p = args.prefix
    lt_users = "SELECT COUNT(*) FROM `" + p + "Users` WHERE `Email` LIKE '%@" + DOMAIN + "'"
    if not args.sql:
        existing = int(mysql(args, query=lt_users).strip() or "0")
        if existing > 0:
            sys.exit(str(existing) + " load-test users already exist; run cleanup.sh first")

    rng = random.Random(args.seed)
    now = datetime.now().replace(microsecond=0)
    password = read_password(args.password_file)

    user_sql, companies = build_users(args, rng, now, password)
    request_sql = build_requests(args, rng, now, companies)
    sql = "\n".join(["SET NAMES utf8mb4;", "START TRANSACTION;"] + user_sql + request_sql + ["COMMIT;", ""])

    if args.sql:
        sys.stdout.write(sql)
        return

    mysql(args, sql=sql)
    lt_requests = "SELECT `Id` FROM `" + p + "Requests` WHERE `CustomerId` IN (SELECT `Id` FROM `" + p + \
                  "Users` WHERE `Email` LIKE '%@" + DOMAIN + "')"
    summary = mysql(args, query=
                    lt_users + ";"
                    "SELECT COUNT(*) FROM `" + p + "Requests` WHERE `Id` IN (" + lt_requests + ");"
                    "SELECT COUNT(*) FROM `" + p + "Chats` WHERE `RequestId` IN (" + lt_requests + ");"
                    "SELECT COUNT(*) FROM `" + p + "ChatMessages` WHERE `ChatId` IN (SELECT `Id` FROM `" + p +
                    "Chats` WHERE `RequestId` IN (" + lt_requests + "));").split()
    print("Load-test data created: " + summary[0] + " users, " + summary[1] + " requests, " +
          summary[2] + " chats, " + summary[3] + " messages")


if __name__ == "__main__":
    main()
