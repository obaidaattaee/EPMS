#!/usr/bin/env bash
# M08 load check, second part (test plan "Load"): the SLA sweep over 50,000 open tasks must finish in under 2 minutes.
#   bash qa/M08/sweep-load.sh [count] [due]   (dev stack running; Postgres in epms-postgres-1)
# Clones the open seeded task WT-2291 <count> times (numbers from 900000). <due> of them fall due today, so reminders really go out;
# the rest are due in 60 days. Everything synthetic is removed at the end: tasks, SLA marks, notifications and deliveries.
set -euo pipefail
N=${1:-50000}
DUE=${2:-200}
API=${EPMS_E2E_URL:-http://nour.localhost:5173}
PG="docker exec -i epms-postgres-1 psql -U postgres -d epms -At -q"

cleanup() {
  # Deliveries go with their notification (ON DELETE CASCADE); the dedup key names the task.
  $PG -c "delete from ntf.notification where dedup_key in
          (select 'task:' || replace(id::text, '-', '') || ':' || m from wf.task, unnest(array['remind-0','remind-3']) m where number >= 900000)"
  $PG -c "delete from wf.sla_mark where task_id in (select id from wf.task where number >= 900000)"
  $PG -c "delete from wf.task where number >= 900000"
}
trap cleanup EXIT

$PG -c "delete from wf.sla_mark where task_id in (select id from wf.task where number >= 900000)"
$PG -c "delete from wf.task where number >= 900000"
echo "cloning WT-2291 into $N open tasks ($DUE due today)"
$PG -c "insert into wf.task (id, tenant_id, number, instance_id, step_run_id, unit_node_id, assignee_id, assignee_source, status, created_at, due_at)
        select gen_random_uuid(), t.tenant_id, 900000 + g, t.instance_id, t.step_run_id, t.unit_node_id, t.assignee_id, t.assignee_source, 'open', now(),
               case when g <= $DUE then date_trunc('day', now() at time zone 'Asia/Riyadh') at time zone 'Asia/Riyadh' + interval '1 day' - interval '1 second'
                    else now() + interval '60 days' end
        from wf.task t, generate_series(1, $N) g where t.number = 2291"
echo "open tasks now: $($PG -c "select count(*) from wf.task where status = 'open'")"

START=$(date +%s%3N)
RESULT=$(curl -s -X POST "$API/api/v1/wf/dev/sla" -H 'X-Dev-User: u05')
END=$(date +%s%3N)
MS=$((END - START))
echo "sweep: $RESULT in ${MS} ms"
MARKS=$($PG -c "select count(*) from wf.sla_mark where task_id in (select id from wf.task where number >= 900000)")
echo "SLA marks written for the synthetic tasks: $MARKS"

# Second run: idempotent, nothing new is sent.
RESULT2=$(curl -s -X POST "$API/api/v1/wf/dev/sla" -H 'X-Dev-User: u05')
echo "second sweep: $RESULT2"
if [ "$MS" -lt 120000 ]; then echo "result: PASS (target < 120000 ms)"; else echo "result: FAIL (target < 120000 ms)"; fi
