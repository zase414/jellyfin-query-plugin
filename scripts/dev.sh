#!/usr/bin/env bash
# Containerized tooling for the Media Query plugin. Nothing is installed on the host:
# the .NET SDK, Jellyfin and the mock API all run in podman (or docker) containers, and every
# file they write lives in ./.dev (gitignored). `./scripts/dev.sh purge` removes all of it.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
DEV="$ROOT/.dev"
ENGINE="${CONTAINER_ENGINE:-$(command -v podman || command -v docker)}"

SDK_IMAGE="mcr.microsoft.com/dotnet/sdk:10.0"
JELLYFIN_IMAGE="docker.io/jellyfin/jellyfin:${JELLYFIN_VERSION:-12.4}"
PYTHON_IMAGE="docker.io/library/python:3.13-alpine"

POD="mediaquery-dev"
PORT="${JELLYFIN_PORT:-8096}"
PLUGIN_DIR_NAME="Media Query_1.0.0.0"
VERSION="$(grep -oP '(?<=<AssemblyVersion>)[^<]+' "$ROOT/src/Jellyfin.Plugin.MediaQuery/Jellyfin.Plugin.MediaQuery.csproj")"

run_sdk() {
  mkdir -p "$DEV/nuget" "$DEV/dotnet-home"
  "$ENGINE" run --rm \
    -v "$ROOT:/src:Z" -v "$DEV/nuget:/nuget:Z" -v "$DEV/dotnet-home:/home/dotnet:Z" \
    -e NUGET_PACKAGES=/nuget -e DOTNET_CLI_HOME=/home/dotnet \
    -e DOTNET_CLI_TELEMETRY_OPTOUT=1 -e DOTNET_NOLOGO=1 -e DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1 \
    -w /src "$SDK_IMAGE" "$@"
}

cmd_build() {
  run_sdk dotnet publish src/Jellyfin.Plugin.MediaQuery/Jellyfin.Plugin.MediaQuery.csproj \
    -c Release -o /src/.dev/publish --nologo -v quiet -p:UseAppHost=false
  rm -rf "$ROOT/dist" && mkdir -p "$ROOT/dist/plugin"
  cp "$DEV/publish/Jellyfin.Plugin.MediaQuery.dll" "$ROOT/dist/plugin/"
  cat > "$ROOT/dist/plugin/meta.json" <<JSON
{
  "category": "General",
  "changelog": "Separate backends for music, movies and TV series libraries (MEDIA_* renamed to MOVIES_* / SERIES_*); .env values shown read-only in the settings page",
  "description": "Search external music and media REST APIs from the library header and run configurable actions on the results.",
  "guid": "6b0d3a52-3f7e-4f63-9a3e-2c8f2f1f6a11",
  "name": "Media Query",
  "overview": "Search external REST APIs for music and media",
  "owner": "zase414",
  "targetAbi": "12.4.0.0",
  "timestamp": "$(date -u +%Y-%m-%dT%H:%M:%SZ)",
  "version": "$VERSION",
  "status": "Active",
  "autoUpdate": false,
  "assemblies": [ "Jellyfin.Plugin.MediaQuery.dll" ]
}
JSON
  (cd "$ROOT/dist/plugin" && run_zip)
  echo "Built: dist/plugin/ and dist/media-query_${VERSION}.zip"
}

run_zip() {
  # zip inside a container too, so the host needs no zip tool
  "$ENGINE" run --rm -v "$ROOT/dist:/dist:Z" -w /dist/plugin "$PYTHON_IMAGE" \
    python -c "import zipfile,os; z=zipfile.ZipFile('/dist/media-query_${VERSION}.zip','w',zipfile.ZIP_DEFLATED); [z.write(f) for f in os.listdir('.')]; z.close()"
}

cmd_up() {
  [ -f "$ROOT/dist/plugin/Jellyfin.Plugin.MediaQuery.dll" ] || cmd_build
  mkdir -p "$DEV/jellyfin/config/plugins/$PLUGIN_DIR_NAME" "$DEV/jellyfin/cache" "$DEV/media/music" "$DEV/media/movies"
  cp "$ROOT"/dist/plugin/* "$DEV/jellyfin/config/plugins/$PLUGIN_DIR_NAME/"
  # dev configuration: points both backends at the mock API
  mkdir -p "$DEV/jellyfin/config/plugins/configurations"
  cp "$ROOT/dev/mediaquery.env" "$DEV/jellyfin/config/plugins/configurations/Jellyfin.Plugin.MediaQuery.env"

  if ! "$ENGINE" pod exists "$POD" 2>/dev/null; then
    "$ENGINE" pod create --name "$POD" -p "127.0.0.1:$PORT:8096" >/dev/null
  fi
  "$ENGINE" rm -f "$POD-mock" "$POD-jellyfin" >/dev/null 2>&1 || true
  "$ENGINE" run -d --name "$POD-mock" --pod "$POD" -v "$ROOT/dev/mock-api:/app:ro,Z" "$PYTHON_IMAGE" \
    python -u /app/server.py >/dev/null
  "$ENGINE" run -d --name "$POD-jellyfin" --pod "$POD" \
    -v "$DEV/jellyfin/config:/config:Z" -v "$DEV/jellyfin/cache:/cache:Z" -v "$DEV/media:/media:Z" \
    "$JELLYFIN_IMAGE" >/dev/null
  echo "Jellyfin: http://127.0.0.1:$PORT   (mock API inside the pod at http://127.0.0.1:9000)"
}

cmd_reload() {
  # rebuild + restart Jellyfin with the new DLL
  cmd_build
  cp "$ROOT"/dist/plugin/* "$DEV/jellyfin/config/plugins/$PLUGIN_DIR_NAME/"
  "$ENGINE" restart "$POD-jellyfin" >/dev/null
  echo "Jellyfin restarted with the new build."
}

cmd_logs() { "$ENGINE" logs -f "$POD-jellyfin"; }

cmd_down() {
  "$ENGINE" pod rm -f "$POD" >/dev/null 2>&1 || true
  echo "Stopped and removed pod $POD."
}

cmd_clean() {
  cmd_down
  # files written by containers may belong to sub-uids: delete them from inside a container
  if [ -d "$DEV" ]; then
    "$ENGINE" run --rm -v "$ROOT:/w:Z" "$PYTHON_IMAGE" sh -c 'rm -rf /w/.dev /w/dist /w/src/Jellyfin.Plugin.MediaQuery/bin /w/src/Jellyfin.Plugin.MediaQuery/obj'
  fi
  echo "Removed .dev/, dist/, bin/, obj/."
}

cmd_purge() {
  cmd_clean
  "$ENGINE" rmi -f "$SDK_IMAGE" "$JELLYFIN_IMAGE" "$PYTHON_IMAGE" >/dev/null 2>&1 || true
  echo "Removed container images used by this project."
}

case "${1:-}" in
  build)  cmd_build ;;
  up)     cmd_up ;;
  reload) cmd_reload ;;
  logs)   cmd_logs ;;
  down)   cmd_down ;;
  clean)  cmd_clean ;;
  purge)  cmd_purge ;;
  *) cat <<USAGE
Usage: $0 <command>
  build    compile the plugin in a .NET 10 SDK container -> dist/
  up       start Jellyfin ${JELLYFIN_IMAGE##*:} + mock REST API in a pod, with the plugin installed
  reload   rebuild and restart Jellyfin
  logs     follow Jellyfin logs
  down     stop and remove the pod
  clean    down + delete .dev/, dist/, bin/, obj/
  purge    clean + remove the container images
USAGE
     exit 1 ;;
esac
