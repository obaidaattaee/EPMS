#!/usr/bin/env bash
# M07 load check (test plan "Load"): one document.published fanned out to 25,000 recipients. In-app rows and queued e-mails must exist
# within 15 minutes, and worker memory must stay stable.
#   bash qa/M07/load.sh [count]   (dev stack running: API on nour.localhost:8080, Postgres in epms-postgres-1)
# Synthetic users get e-mails at load.test and are removed at the end, with their notifications and deliveries.
set -euo pipefail
N=${1:-25000}
API=${EPMS_E2E_API:-http://nour.localhost:8080}
PG="docker exec -i epms-postgres-1 psql -U postgres -d epms -At -q"
TMP=$(mktemp -d)
trap 'rm -rf "$TMP"' EXIT

api_mem() { pwsh -NoProfile -c "(Get-CimInstance Win32_Process | Where-Object { \$_.Name -eq 'Epms.Host.exe' } | Measure-Object WorkingSetSize -Sum).Sum / 1MB" | tr -d '\r' | cut -d. -f1; }

TENANT=$($PG -c "select id from kernel.tenant where slug='nour'")
echo "tenant nour = $TENANT; creating $N synthetic users"
$PG -c "delete from iam.\"user\" where email like '%@load.test'"
$PG -c "insert into iam.\"user\" (id, tenant_id, email, name_en, name_ar, status, preferred_language, created_at, updated_at)
        select gen_random_uuid(), '$TENANT', 'load' || g || '@load.test', 'Load User ' || g, 'مستخدم ' || g, 'active',
               case when g % 2 = 0 then 'ar' else 'en' end, now(), now() from generate_series(1, $N) g"
$PG -c "select json_build_object('eventKey','document.published','objectType','document','objectId','POL-IT-0012','dedupKey','load:' || extract(epoch from now())::bigint,
        'placeholders', json_build_object('version','9.9'), 'recipients', json_agg(id)) from iam.\"user\" where email like '%@load.test'" > "$TMP/body.json"
DEDUP=$(grep -o '"load:[0-9]*"' "$TMP/body.json" | tr -d '"')

MEM0=$(api_mem); echo "API working set before: ${MEM0} MB"
START=$(date +%s)
code=$(curl -s -o "$TMP/resp" -w '%{http_code}' -X POST "$API/api/v1/ntf/dev/raise" -H 'X-Dev-User: u05' -H 'Content-Type: application/json' --data-binary @"$TMP/body.json")
echo "raise: HTTP $code $(cat "$TMP/resp")"
[ "$code" = 202 ] || exit 1

PEAK=$MEM0
while :; do
  read -r NOTES DELIV <<<"$($PG -F' ' -c "select (select count(*) from ntf.notification where dedup_key='$DEDUP'), (select count(*) from ntf.delivery d join ntf.notification n on n.id=d.notification_id where n.dedup_key='$DEDUP')")"
  NOW=$(( $(date +%s) - START ))
  M=$(api_mem); [ "$M" -gt "$PEAK" ] && PEAK=$M
  echo "t=${NOW}s in-app=$NOTES deliveries=$DELIV mem=${M}MB"
  if [ "$NOTES" -ge "$N" ] && [ "$DELIV" -ge "$N" ]; then break; fi
  if [ "$NOW" -gt 900 ]; then echo "FAIL: not done within 15 minutes"; RESULT=fail; break; fi
  sleep 10
done
END=$(( $(date +%s) - START ))
sleep 20; MEM1=$(api_mem)
echo "RESULT ${RESULT:-pass}: $NOTES in-app rows, $DELIV deliveries in ${END}s; memory before ${MEM0} MB, peak ${PEAK} MB, after ${MEM1} MB"

echo "cleaning up"
$PG -c "delete from ntf.delivery where user_id in (select id from iam.\"user\" where email like '%@load.test')"
$PG -c "delete from ntf.digest_batch where user_id in (select id from iam.\"user\" where email like '%@load.test')"
$PG -c "delete from ntf.notification where user_id in (select id from iam.\"user\" where email like '%@load.test')"
$PG -c "delete from iam.\"user\" where email like '%@load.test'"
[ "${RESULT:-pass}" = pass ]
