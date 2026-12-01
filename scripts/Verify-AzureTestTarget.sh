#!/usr/bin/env bash
set -euo pipefail

[[ "${BUILD_SOURCEBRANCH:-}" == refs/heads/develop ]]
test_backend=app-fmcg-api-dev-e4f6bdg2h2bfehbq.southeastasia-01.azurewebsites.net
status="$(curl -sS --max-time 20 -o /dev/null -w '%{http_code}' \
  -H 'Content-Type: application/json' --data '["00000000-0000-0000-0000-000000000001"]' \
  "https://$test_backend/api/v1/factory-traceability/production-holds")"
if [[ "$status" != 401 ]]; then
  echo "The recall endpoint on Backend test is not ready ($status)." >&2
  exit 1
fi

umask 077
settings_dir="$(mktemp -d)"
trap 'rm -rf -- "$settings_dir"' EXIT
for app in fscm-traceability traceability-production; do
  group="$(az resource list --name "$app" --resource-type Microsoft.Web/sites --query '[0].resourceGroup' -o tsv)"
  [[ -n "$group" ]]
  az webapp config appsettings list -g "$group" -n "$app" \
    --query "[?name=='ConnectionStrings__TraceabilityConnection' || name=='Fscm__BaseUrl'].{name:name,value:value}" \
    -o json > "$settings_dir/$app.settings.json"
  az webapp config connection-string list -g "$group" -n "$app" \
    --query "[?name=='TraceabilityConnection'].{name:name,value:value}" -o json > "$settings_dir/$app.connections.json"
done

python3 - "$settings_dir" "$test_backend" <<'PY'
import json
import pathlib
import re
import sys
from urllib.parse import urlsplit

directory = pathlib.Path(sys.argv[1])

def identify(app):
    values = {}
    for source in ("connections", "settings"):
        for row in json.loads((directory / f"{app}.{source}.json").read_text()):
            values[row["name"]] = row["value"]
    value = values.get("ConnectionStrings__TraceabilityConnection") or values.get("TraceabilityConnection") or ""
    fields = []
    for key in (r"host|server", r"database|initial catalog"):
        matches = re.findall(rf"(?:^|;)\s*(?:{key})\s*=\s*([^;]+)", value, re.I)
        if len(matches) != 1:
            raise SystemExit(f"Cannot verify database identity for {app}.")
        fields.append(matches[0].strip().strip(chr(34) + chr(39)).casefold())
    return tuple(fields), urlsplit(values.get("Fscm__BaseUrl") or "").hostname

test_id, backend = identify("fscm-traceability")
production_id, _ = identify("traceability-production")
if test_id == production_id or backend != sys.argv[2]:
    raise SystemExit("Traceability test isolation could not be verified. No deployment attempted.")
print("Verified the Traceability test database and Backend test endpoint.")
PY
