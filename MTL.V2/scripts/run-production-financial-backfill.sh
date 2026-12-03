#!/usr/bin/env sh
set -eu

PROJECT_DIR=$(CDPATH= cd -- "$(dirname -- "$0")/.." && pwd)
COMPOSE_FILE=${COMPOSE_FILE:-$PROJECT_DIR/compose.prod.yml}
ENV_FILE=${ENV_FILE:-$PROJECT_DIR/.env}
MANIFEST_FILE=${MANIFEST_FILE:-$PROJECT_DIR/docs/reconciliation/P03_PRODUCTION_MANIFEST.json}
REPORT_DIR=${REPORT_DIR:-$PROJECT_DIR/artifacts/reconciliation}
MODE=${1:-}
AS_OF_UTC=${2:-}
APPROVED_FINGERPRINT=${3:-}
APPROVAL_REFERENCE=USER-APPROVAL-PRODUCTION-BACKFILL-20261203

case "$MODE" in
  dry-run|apply) ;;
  *) echo "Usage: $0 dry-run|apply AS_OF_UTC [APPROVED_FINGERPRINT]" >&2; exit 1 ;;
esac

if [ -z "$AS_OF_UTC" ]; then
  echo "AS_OF_UTC is required and must be reused unchanged for dry-run and apply." >&2
  exit 1
fi
if [ "$MODE" = "apply" ] && [ -z "$APPROVED_FINGERPRINT" ]; then
  echo "Apply requires the exact SourceFingerprint from the approved dry-run." >&2
  exit 1
fi
if [ ! -f "$ENV_FILE" ] || [ ! -f "$MANIFEST_FILE" ]; then
  echo "Missing production .env or approved production manifest." >&2
  exit 1
fi

cd "$PROJECT_DIR"
POSTGRES_CONTAINER=$(docker compose --env-file "$ENV_FILE" -f "$COMPOSE_FILE" ps -q postgres)
if [ -z "$POSTGRES_CONTAINER" ]; then
  echo "Production PostgreSQL container is not running." >&2
  exit 1
fi

POSTGRES_DB=$(docker compose --env-file "$ENV_FILE" -f "$COMPOSE_FILE" exec -T postgres printenv POSTGRES_DB)
POSTGRES_USER=$(docker compose --env-file "$ENV_FILE" -f "$COMPOSE_FILE" exec -T postgres printenv POSTGRES_USER)
POSTGRES_PASSWORD=$(docker compose --env-file "$ENV_FILE" -f "$COMPOSE_FILE" exec -T postgres printenv POSTGRES_PASSWORD)
POSTGRES_NETWORK=$(docker inspect --format '{{range $name, $_ := .NetworkSettings.Networks}}{{println $name}}{{end}}' "$POSTGRES_CONTAINER" | sed -n '1p')
if [ -z "$POSTGRES_DB" ] || [ -z "$POSTGRES_USER" ] || [ -z "$POSTGRES_PASSWORD" ] || [ -z "$POSTGRES_NETWORK" ]; then
  echo "Cannot resolve production PostgreSQL connection metadata." >&2
  exit 1
fi

if [ "$MODE" = "apply" ]; then
  "$PROJECT_DIR/scripts/backup-postgres.sh"
  LATEST_BACKUP=$(find "$PROJECT_DIR/backups/postgres" -maxdepth 1 -type f -name 'mtl-v2-*.dump' -printf '%T@ %p\n' | sort -nr | sed -n '1s/^[^ ]* //p')
  if [ -z "$LATEST_BACKUP" ] || [ ! -s "$LATEST_BACKUP" ]; then
    echo "A non-empty PostgreSQL backup is required immediately before apply." >&2
    exit 1
  fi
  echo "Verified pre-apply backup: $LATEST_BACKUP"
fi

mkdir -p "$REPORT_DIR"
STAMP=$(date -u +%Y%m%d-%H%M%S)
REPORT_NAME="P03_PRODUCTION_${MODE}_$STAMP.json"

run_tool() {
  docker run --rm \
    --network "$POSTGRES_NETWORK" \
    --volume "$PROJECT_DIR:/source:ro" \
    --volume "$REPORT_DIR:/reports" \
    --env PGHOST=postgres \
    --env PGPORT=5432 \
    --env PGDATABASE="$POSTGRES_DB" \
    --env PGUSER="$POSTGRES_USER" \
    --env PGPASSWORD="$POSTGRES_PASSWORD" \
    mcr.microsoft.com/dotnet/sdk:10.0 \
    sh -c 'mkdir -p /work && cp -a /source/src /source/tools /source/Directory.Build.props /source/Directory.Packages.props /source/global.json /work/ && cd /work && dotnet run --project tools/MTL.FinancialRehearsal -- "$@"' sh "$@"
}

if [ "$MODE" = "dry-run" ]; then
  run_tool \
    --manifest /source/docs/reconciliation/P03_PRODUCTION_MANIFEST.json \
    --report "/reports/$REPORT_NAME" \
    --target production \
    --expected-database "$POSTGRES_DB" \
    --production-approval-reference "$APPROVAL_REFERENCE" \
    --as-of-utc "$AS_OF_UTC" \
    --confirm-production-read
else
  run_tool \
    --manifest /source/docs/reconciliation/P03_PRODUCTION_MANIFEST.json \
    --report "/reports/$REPORT_NAME" \
    --target production \
    --expected-database "$POSTGRES_DB" \
    --production-approval-reference "$APPROVAL_REFERENCE" \
    --as-of-utc "$AS_OF_UTC" \
    --confirm-production-read \
    --confirm-production-backfill \
    --confirm-legacy-writer \
    --approval-fingerprint "$APPROVED_FINGERPRINT" \
    --apply
fi

echo "Production financial report: $REPORT_DIR/$REPORT_NAME"
