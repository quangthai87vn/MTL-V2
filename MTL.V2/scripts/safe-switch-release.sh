#!/usr/bin/env sh
set -eu

PROJECT_DIR=$(CDPATH= cd -- "$(dirname -- "$0")/.." && pwd)
COMPOSE_FILE=${COMPOSE_FILE:-$PROJECT_DIR/compose.prod.yml}
ENV_FILE=${ENV_FILE:-$PROJECT_DIR/.env}
RECOVERY_STATE_DIR=${RECOVERY_STATE_DIR:-$PROJECT_DIR/recovery-state}
TARGET_TAG=${1:-}
OPERATION_ID=${2:-}
EXPECTED_API_DIGEST=${3:-}
EXPECTED_WEB_DIGEST=${4:-}

case "$TARGET_TAG" in
  sha-[0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f]) ;;
  *) echo "Target must be an immutable sha-<40 hex> image tag." >&2; exit 1 ;;
esac

case "$OPERATION_ID" in
  *[!0-9a-f]*|'') echo "Operation id is invalid." >&2; exit 1 ;;
esac

case "$EXPECTED_API_DIGEST" in sha256:[0-9a-f]*) ;; *) echo "Expected API digest is invalid." >&2; exit 1 ;; esac
case "$EXPECTED_WEB_DIGEST" in sha256:[0-9a-f]*) ;; *) echo "Expected Web digest is invalid." >&2; exit 1 ;; esac

if [ ! -f "$ENV_FILE" ]; then
  echo "Missing environment file: $ENV_FILE" >&2
  exit 1
fi

API_REPOSITORY=ghcr.io/quangthai87vn/mtl-v2-api
WEB_REPOSITORY=ghcr.io/quangthai87vn/mtl-v2-web
FALLBACK_TAG=recovery-$OPERATION_ID

api_container=$(docker compose --env-file "$ENV_FILE" -f "$COMPOSE_FILE" ps -q api)
web_container=$(docker compose --env-file "$ENV_FILE" -f "$COMPOSE_FILE" ps -q web)
if [ -z "$api_container" ] || [ -z "$web_container" ]; then
  echo "API/Web containers must be running before a safe release switch." >&2
  exit 1
fi

api_image_id=$(docker inspect --format '{{.Image}}' "$api_container")
web_image_id=$(docker inspect --format '{{.Image}}' "$web_container")
docker tag "$api_image_id" "$API_REPOSITORY:$FALLBACK_TAG"
docker tag "$web_image_id" "$WEB_REPOSITORY:$FALLBACK_TAG"

docker pull "$API_REPOSITORY:$TARGET_TAG"
docker pull "$WEB_REPOSITORY:$TARGET_TAG"

api_repo_digests=$(docker image inspect "$API_REPOSITORY:$TARGET_TAG" --format '{{join .RepoDigests " "}}')
web_repo_digests=$(docker image inspect "$WEB_REPOSITORY:$TARGET_TAG" --format '{{join .RepoDigests " "}}')
case "$api_repo_digests" in *"@$EXPECTED_API_DIGEST"*) ;; *) echo "API image digest does not match approved manifest." >&2; exit 1 ;; esac
case "$web_repo_digests" in *"@$EXPECTED_WEB_DIGEST"*) ;; *) echo "Web image digest does not match approved manifest." >&2; exit 1 ;; esac

export IMAGE_TAG=$TARGET_TAG
if ! docker compose --env-file "$ENV_FILE" -f "$COMPOSE_FILE" up -d --no-deps --wait api web; then
  echo "Target release failed health checks; restoring the exact pre-switch local images." >&2
  export IMAGE_TAG=$FALLBACK_TAG
  docker compose --env-file "$ENV_FILE" -f "$COMPOSE_FILE" up -d --no-deps --wait api web || true
  exit 1
fi

mkdir -p "$RECOVERY_STATE_DIR"
state_tmp="$RECOVERY_STATE_DIR/current-release.json.tmp"
state_file="$RECOVERY_STATE_DIR/current-release.json"
printf '{\n  "imageTag": "%s",\n  "operationId": "%s",\n  "switchedAtUtc": "%s"\n}\n' \
  "$TARGET_TAG" "$OPERATION_ID" "$(date -u +%Y-%m-%dT%H:%M:%SZ)" > "$state_tmp"
mv "$state_tmp" "$state_file"

echo "API/Web switched to approved immutable release: $TARGET_TAG"
