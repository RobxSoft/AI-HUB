#!/usr/bin/env bash
# Updates AI Hub on macOS or Linux from its git remote: pulls the new code, rebuilds dist/AIHub and (with --restart)
# starts it again.
#   ./update.sh               update now (close AI Hub first)
#   ./update.sh --check-only  only say whether an update is waiting
# AI Hub runs it in two steps when you click "Update and restart", so its agents keep working: --build-only (pull and
# build dist/AIHub.next while AI Hub is open), then --swap-only --wait-pid <pid> --restart once it has closed. The
# arguments it was started with come in AIHUB_RESTART_ARGS.
set -uo pipefail
root="$(cd "$(dirname "$0")" && pwd)"
wait_pid=0; restart=0; check_only=0; build_only=0; swap_only=0
while [ $# -gt 0 ]; do
  case "$1" in
    --wait-pid) wait_pid="$2"; shift 2 ;;
    --restart) restart=1; shift ;;
    --check-only) check_only=1; shift ;;
    --build-only) build_only=1; shift ;;
    --swap-only) swap_only=1; shift ;;
    *) echo "Unknown option: $1" >&2; exit 2 ;;
  esac
done
exe="$root/dist/AIHub"
app="$root/dist/AI Hub.app"
if [ "$(uname -s)" = "Darwin" ]; then logdir="$HOME/Library/Application Support/AI-Hub"; else logdir="${XDG_CONFIG_HOME:-$HOME/.config}/AI-Hub"; fi
mkdir -p "$logdir"
logfile="$logdir/update.log"

log() { local line; line="$(date '+%Y-%m-%d %H:%M:%S')  $1"; echo "$line"; echo "$line" >> "$logfile"; }

start_hub() {
  [ "$restart" = 1 ] || return 0
  # shellcheck disable=SC2086
  if [ "$(uname -s)" = "Darwin" ] && [ -d "$app" ]; then open -n "$app" --args ${AIHUB_RESTART_ARGS:-}
  elif [ -x "$exe" ]; then (cd "$root" && nohup "$exe" ${AIHUB_RESTART_ARGS:-} >/dev/null 2>&1 &)
  else log "No $exe to start."; fi
}

fail() {
  log "FAILED: $1"
  if [ "$wait_pid" -gt 0 ]; then
    local msg="AI Hub could not update: $1  The previous version is started again. Log: $logfile"
    if [ "$(uname -s)" = "Darwin" ]; then osascript -e "display dialog \"${msg//\"/\'}\" with title \"AI Hub update\" buttons {\"OK\"}" >/dev/null 2>&1 || true
    elif command -v zenity >/dev/null 2>&1; then zenity --error --title="AI Hub update" --text="$msg" >/dev/null 2>&1 || true
    elif command -v notify-send >/dev/null 2>&1; then notify-send "AI Hub update" "$msg" || true; fi
  fi
  start_hub
  exit 1
}

if [ "$swap_only" = 1 ]; then
  if [ "$wait_pid" -gt 0 ]; then
    for _ in $(seq 1 120); do kill -0 "$wait_pid" 2>/dev/null || break; sleep 0.5; done
    kill -0 "$wait_pid" 2>/dev/null && fail "AI Hub (pid $wait_pid) did not close."
  fi
  [ -f "$root/dist/AIHub.next" ] || fail "No built update (dist/AIHub.next)."
  mv -f "$root/dist/AIHub.next" "$exe"
  bash "$root/build.sh" --bundle-only >/dev/null 2>&1 || true
  log "Swapped in the new $exe."
  start_hub
  exit 0
fi
if [ "$build_only" = 1 ]; then wait_pid=0; restart=0; fi

command -v git >/dev/null 2>&1 || fail "git is not installed or not on PATH."
[ -d "$root/.git" ] || fail "$root is not a git clone."
branch="$(git -C "$root" rev-parse --abbrev-ref HEAD 2>&1)" || fail "git rev-parse failed: $branch"
upstream="$(git -C "$root" rev-parse --abbrev-ref --symbolic-full-name '@{u}' 2>/dev/null)" || fail "Branch '$branch' has no upstream. Run: git -C \"$root\" branch --set-upstream-to origin/$branch"
err="$(git -C "$root" fetch --quiet 2>&1)" || fail "git fetch failed: $err"
behind="$(git -C "$root" rev-list --count 'HEAD..@{u}')"
if [ "$check_only" = 1 ]; then
  if [ "$behind" -gt 0 ]; then echo "$behind update(s) waiting on $upstream:"; git -C "$root" log --oneline 'HEAD..@{u}'; else echo "Up to date with $upstream."; fi
  exit 0
fi
if [ "$behind" -eq 0 ] && [ "$build_only" = 0 ]; then log "Already up to date with $upstream."; start_hub; exit 0; fi

before="$(git -C "$root" rev-parse --short HEAD)"
if [ "$behind" -gt 0 ]; then
  log "Pulling $behind change(s) from $upstream (at $before)."
  err="$(git -C "$root" pull --ff-only --quiet 2>&1)" || fail "git pull failed: $err"
fi
after="$(git -C "$root" rev-parse --short HEAD)"
if [ "$build_only" = 1 ]; then
  rm -f "$root/dist/AIHub.next"
  out="$(bash "$root/build.sh" --out "$root/dist/AIHub.next" 2>&1)" || fail "The build failed: $(echo "$out" | tail -n 5)"
  [ -f "$root/dist/AIHub.next" ] || fail "The build produced no program."
  log "Built $before -> $after into dist/AIHub.next (AI Hub swaps it in when it restarts)."
  exit 0
fi

if [ "$wait_pid" -gt 0 ]; then
  log "Waiting for AI Hub (pid $wait_pid) to close."
  for _ in $(seq 1 240); do kill -0 "$wait_pid" 2>/dev/null || break; sleep 0.5; done
  kill -0 "$wait_pid" 2>/dev/null && fail "AI Hub (pid $wait_pid) did not close."
fi

# Build next to the old program and swap only on success, so a failed build never leaves a broken AIHub.
next="$root/dist/AIHub.next"
rm -f "$next"
out="$(bash "$root/build.sh" --out "$next" 2>&1)" || fail "The build failed: $(echo "$out" | tail -n 5)"
[ -f "$next" ] || fail "The build produced no program."
mv -f "$next" "$exe"
bash "$root/build.sh" --bundle-only >/dev/null 2>&1 || true
log "Updated $before -> $after and rebuilt $exe."
start_hub
exit 0
