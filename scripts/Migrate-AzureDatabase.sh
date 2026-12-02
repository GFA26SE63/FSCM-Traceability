#!/usr/bin/env bash
set -euo pipefail

case "${BUILD_SOURCEBRANCH:-}" in
  refs/heads/develop) target_app=fscm-traceability ;;
  refs/heads/main) target_app=traceability-production ;;
  *) echo 'Only develop/test and main/production may run database migrations.' >&2; exit 1 ;;
esac
package="${1:?Published Traceability ZIP is required.}"
[[ -f "$package" ]]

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

python3 - "$settings_dir" "$target_app" "$package" <<'PY'
import json
import os
import pathlib
import re
import subprocess
import sys
import zipfile

directory = pathlib.Path(sys.argv[1])

def identify(app):
    values = {}
    for source in ("connections", "settings"):
        for row in json.loads((directory / f"{app}.{source}.json").read_text()):
            values[row["name"]] = row["value"]
    value = values.get("ConnectionStrings__TraceabilityConnection") or values.get("TraceabilityConnection")
    if not value or value.startswith("@Microsoft.KeyVault("):
        raise SystemExit(f"No resolved database setting available for {app}.")
    fields = []
    for key in (r"host|server", r"database|initial catalog"):
        matches = re.findall(rf"(?:^|;)\s*(?:{key})\s*=\s*([^;]+)", value, re.I)
        if len(matches) != 1:
            raise SystemExit(f"Cannot verify database identity for {app}.")
        fields.append(matches[0].strip().strip(chr(34) + chr(39)).casefold())
    return tuple(fields), value, values.get("Fscm__BaseUrl")

targets = {app: identify(app) for app in ("fscm-traceability", "traceability-production")}
if targets["fscm-traceability"][0] == targets["traceability-production"][0]:
    raise SystemExit("Test and production point to the same database. No migration applied.")
_, connection, backend_url = targets[sys.argv[2]]
if not backend_url:
    raise SystemExit("The target Traceability app is missing Fscm__BaseUrl.")

# Run migrations from the exact package that will be deployed. Private Azure
# settings exist only in this temporary directory and the migration subprocess.
runtime = directory / "runtime"
runtime.mkdir()
with zipfile.ZipFile(sys.argv[3]) as archive:
    for item in archive.infolist():
        if not (runtime / item.filename).resolve().is_relative_to(runtime.resolve()):
            raise SystemExit("Invalid migration package path.")
    archive.extractall(runtime)
assembly = (runtime / "FSCM.Traceability.dll").resolve()
if not assembly.is_file():
    raise SystemExit("Traceability migration assembly is absent from the package.")
environment = dict(os.environ)
for key in list(environment):
    normalized = key.replace(":", "__").casefold()
    if normalized in {"connectionstrings__traceabilityconnection", "fscm__baseurl"} or normalized.endswith("connstr_traceabilityconnection"):
        del environment[key]
environment["ConnectionStrings__TraceabilityConnection"] = connection
environment["Fscm__BaseUrl"] = backend_url
print(f"Verified database isolation. Migration target: {sys.argv[2]}.", flush=True)
subprocess.run(["dotnet", str(assembly), "--list-migrations"], cwd=runtime, env=environment, check=True)
subprocess.run(["dotnet", str(assembly), "--migrate"], cwd=runtime, env=environment, check=True)
PY
