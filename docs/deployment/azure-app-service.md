# Deploy to Azure App Service (Windows code deployment)

FSCM Traceability is an ASP.NET Core .NET 10 app. Its UI in `wwwroot` and API
are published together as one ZIP package; no container or separate frontend
deployment is required.

## Azure Web App

Create a Windows Web App with Publish set to **Code**, Runtime Stack set to
**.NET 10 (LTS)**, and the same region as FSCM. The Free F1 plan is suitable
only for demonstration or testing. Use the app's default HTTPS hostname or a
custom domain to access both the UI (`/`) and API (`/api/...`).

## Required App Service settings

Set these in **Environment variables > App settings**, never in repository
files or pipeline YAML:

| Setting | Required value |
|---|---|
| `ASPNETCORE_ENVIRONMENT` | `Production` |
| `ConnectionStrings__TraceabilityConnection` | PostgreSQL connection for `fscm_traceability` |
| `Fscm__BaseUrl` | Public HTTPS FSCM API origin, ending in `/` |
| `Integration__ApiKey` | Random shared service key of at least 32 characters |
| `DataProtection__KeyPath` | `D:\home\site\keys` |

The integration key must equal `Traceability__ApiKey` in FSCM Backend. The
Data Protection folder persists encrypted authentication-cookie keys across
application restarts and package deployments.

## Azure DevOps pipeline

The pipeline in `azure-pipelines.yml` builds and tests once per run. The
`develop` branch deploys the published ZIP to test; `main` deploys to production.
Promote changes through `develop → staging → main`; staging is the integration
checkpoint and does not deploy either App Service.
It follows the FSCM Backend delivery setup and uses its existing
Azure Resource Manager service connection, `sc-fscm-dev`.

| Pipeline value | Configured value |
|---|---|
| Azure service connection | `sc-fscm-dev` |
| Resource group | `rg-fmcg-dev` |
| Test Web App | `fscm-traceability` |
| Production Web App | `traceability-production` |

The service connection must retain the permissions already used by Backend to
deploy into `rg-fmcg-dev`.

## Automatic Azure DevOps delivery

GitHub is the source of truth. The GitHub workflow
`.github/workflows/mirror-to-azure.yml` mirrors every GitHub branch to the
Azure DevOps repository. Create an Azure DevOps PAT with **Code: Read & write**
for that repository, then store it only as the GitHub repository Actions secret
`AZURE_DEVOPS_PAT`. Azure DevOps receives the mirrored `main` branch and the
pipeline automatically validates and deploys it to the production App Service.

## Database migrations before deployment

Both deploy stages now run migrations before replacing the application ZIP:

| Source branch | App Service/database target |
| --- | --- |
| develop | fscm-traceability / test |
| main | traceability-production / production |
| staging and other branches | No migration/deployment |

The migration task downloads the current run's package, reads the corresponding
Azure App Service settings, verifies test/production use different host+database,
and extracts the package into a private temporary directory. It runs the published
assembly with --list-migrations, then --migrate using only the target's settings.
Secret files are deleted on exit and are never added to artifacts or source.
Existing startup auto-migration behavior is preserved, but is no longer the only
release migration mechanism. Backend's pipeline does not migrate this database.

Migration or validation failure blocks the following deploy task (succeeded()).
There is no seed/reset/drop/downgrade command or fallback to another database.
Keep both App Services configured correctly; the existing service connection
sc-fscm-dev must be able to read both apps' settings and the agent must reach
PostgreSQL. Unresolved Key Vault references or access/network errors fail closed.
The selected database login must have permission to apply the reviewed migrations.

Review migration changes in the PR, release on develop/test first and inspect the
pending migration IDs in logs. Promote to main only after test verification.
For destructive changes use multiple compatible releases; a migration may already
be applied even if a later package deployment fails. Inspect history and recover
forward rather than deleting history or resetting data.

For an explicitly requested manual maintenance run, Kudu in
`D:\home\site\wwwroot` can use:

```powershell
dotnet .\FSCM.Traceability.dll --list-migrations
dotnet .\FSCM.Traceability.dll --migrate
```

The command applies only pending Entity Framework migrations then exits. Do not
run reset or drop commands against this database.

## Verification

After deployment and migration, verify:

```text
https://<app-domain>/health
https://<app-domain>/health/ready
https://<app-domain>/
```

Then log in with an FSCM Admin account and confirm products and warehouses load
from the configured FSCM API.

## DEV retry when hosted minutes are unavailable

After the normal Azure build has failed, run Traceability CI on develop with
the current full develop commit in alternate_dev_source_sha. The validation
job for the push must already have passed. The workflow checks GitHub and
Azure branch tips, the failed build and the pipeline definition. It runs the
same Azure pipeline on a temporary Ubuntu agent and removes its own queue
and pool on exit. The agent needs the existing Azure DevOps service account
to have build queue and agent pool management permissions.

Check the workflow artifact for both migration and deployment task results
and the cleaned flag. Verify the deployed calendar against FSCM before
retrying any failure after migration. Other branches keep the hosted pool.
