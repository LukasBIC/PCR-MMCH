#!/usr/bin/env bash
# End-to-end průchod hlavních scénářů (PČR, MMCH, administrátor) v Playwrightu se snímky obrazovek.
# Spouští se: server jako vyvojar (nebo vývojový stroj s Dockerem), z libovolného adresáře repozitáře:
#   deploy/tools/e2e/run.sh
# Jen syntetická data – dočasné prostředí v tmpfs na interní síti, po skončení se odstraní. Produkce ani vývojové
# prostředí (pcr-mmch, pcr-mmch-dev) se nepoužívají.
#
# Proměnné (volitelné):
#   E2E_APP_IMAGE  testovaný image (výchozí pcr-mmch:git-<12 znaků HEAD>; musí existovat)
#   E2E_OUT        výstupní adresář (výchozí tests/TestResults/e2e) – report.html, results.json, snímky
set -euo pipefail

here="$(cd "$(dirname "$0")" && pwd)"
repo="$(cd "$here/../../.." && pwd)"
project=pcr-mmch-e2e
pw_image="mcr.microsoft.com/playwright:v1.57.0-noble"   # Chromium (BSD), Playwright (Apache-2.0)
npm_volume=pcr-mmch-navody-npm                         # závislosti sdílené s generátorem návodů
navody="$repo/deploy/tools/navody"
export E2E_APP_IMAGE="${E2E_APP_IMAGE:-pcr-mmch:git-$(git -C "$repo" rev-parse --short=12 HEAD)}"
out="${E2E_OUT:-$repo/tests/TestResults/e2e}"

docker image inspect "$E2E_APP_IMAGE" >/dev/null 2>&1 || { echo "Image $E2E_APP_IMAGE neexistuje (deploy/build-image.sh)." >&2; exit 2; }
rm -rf "$out"; mkdir -p "$out/snimky"
compose=(docker compose -p "$project" -f "$here/docker-compose.e2e.yml")
cleanup() { "${compose[@]}" down --remove-orphans >/dev/null 2>&1 || true; }
trap cleanup EXIT

echo "1/5 Závislosti (playwright-core, pdf-lib) podle package-lock.json generátoru návodů…"
lock_hash="$(sha256sum "$navody/package-lock.json" | cut -c1-64)"
if ! docker run --rm -v "$npm_volume":/deps "$pw_image" sh -c "test \"\$(cat /deps/.lock-hash 2>/dev/null)\" = '$lock_hash'"; then
  docker run --rm -v "$npm_volume":/deps -v "$navody/package.json":/in/package.json:ro -v "$navody/package-lock.json":/in/package-lock.json:ro \
    -w /deps "$pw_image" sh -c "cp /in/package.json /in/package-lock.json . && npm ci --no-audit --no-fund --loglevel=error >/dev/null && echo '$lock_hash' > .lock-hash && mkdir -p src"
fi

echo "2/5 Dočasná databáze, Mailpit a migrace (tmpfs, image $E2E_APP_IMAGE)…"
cleanup
"${compose[@]}" up -d --wait db mailpit >/dev/null 2>&1
"${compose[@]}" run --rm -T migrate >/dev/null 2>&1
E2E_ADMIN_PASSWORD="$("${compose[@]}" run --rm -T app create-admin --username spravce.e2e 2>/dev/null | sed -n 's/^Dočasné heslo[^:]*: //p')"
[ -n "$E2E_ADMIN_PASSWORD" ] || { echo "Nepodařilo se založit syntetického správce." >&2; exit 1; }
export E2E_ADMIN_PASSWORD

echo "3/5 Spuštění aplikace…"
"${compose[@]}" up -d --wait app >/dev/null 2>&1 || { "${compose[@]}" logs --tail 40 app >&2; exit 1; }

echo "4/5 Průchod scénářů v prohlížeči…"
set +e
docker run --rm --network "${project}_e2e" --user "$(id -u):$(id -g)" -e HOME=/tmp \
  -e APP_URL=http://app:8080 -e MAILPIT_URL=http://mailpit:8025 -e E2E_ADMIN_USER=spravce.e2e -e E2E_ADMIN_PASSWORD \
  -e E2E_APP_IMAGE -e TZ=Europe/Prague \
  -v "$npm_volume":/deps -v "$here":/deps/src:ro -v "$out":/out \
  "$pw_image" node /deps/src/e2e.mjs
rc=$?
set -e

echo "5/5 Skartace – dry-run výpis kandidátů (retention-report, nic se nemaže)…"
"${compose[@]}" run --rm -T app retention-report > "$out/retention-report.txt" 2>&1 || echo "retention-report skončil chybou" >> "$out/retention-report.txt"
"${compose[@]}" logs --no-color app > "$out/app.log" 2>&1 || true
python3 -I - "$out" <<'PY'
import json, sys, pathlib, re
out = pathlib.Path(sys.argv[1]); res = json.loads((out / "results.json").read_text())
txt = (out / "retention-report.txt").read_text()
due = res.get("shredCandidate")
ok = "nic se nemaže" in txt and bool(due) and due in txt
res["results"].append({"id": "SK-02", "area": "Skartace", "name": "Dry-run výpis kandidátů výmazu (CLI retention-report)",
  "ok": ok, "detail": f"Výpis obsahuje {due} a hlášku 'nic se nemaže'" if ok else f"Výpis neobsahuje očekávané údaje ({due})", "shots": []})
leak = [p for p in ("Password=", "PRIVATE KEY") if p in (out / "app.log").read_text()]
res["results"].append({"id": "BZ-09", "area": "Bezpečnost", "name": "Log aplikace bez hesel a klíčů", "ok": not leak,
  "detail": "žádný výskyt" if not leak else "nalezeno: " + ", ".join(leak), "shots": []})
(out / "results.json").write_text(json.dumps(res, ensure_ascii=False, indent=2))
PY
docker run --rm --user "$(id -u):$(id -g)" -e HOME=/tmp -v "$npm_volume":/deps -v "$here":/deps/src:ro -v "$out":/out \
  "$pw_image" node /deps/src/e2e.mjs --report-only
rm -f "$out/app.log"   # log z dočasného prostředí se do výsledků nepřibaluje (jen syntetická data, ale zbytečný)
failed=$(python3 -I -c 'import json,sys; r=json.load(open(sys.argv[1]))["results"]; print(sum(1 for x in r if not x["ok"]))' "$out/results.json")
echo "Hotovo: $out/report.html (neúspěšných kontrol: $failed)"
[ "$rc" -eq 0 ] && [ "$failed" -eq 0 ]
