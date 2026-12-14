# Variable quantities in a production lot

Each production submission creates one traceability lot with the entered positive integer carton count. Cartons are never divided into additional lots by a packaging standard. Each carton contains the configured number of units of the selected SKU.

Packaging Master Data accepts only productId and unitsPerCarton. Production accepts factoryCode, productionLine, productId, productionDate, expirationDate and cartonCount. The existing maximum of 9,999 cartons and 50,000 units per submission remains in force. Retired quantity fields are rejected rather than silently interpreted.

The factory reads approved carton quantities from FSCM. The `20261214063732_LinkFscmMasterPlans` migration marks synchronized rows so replaced quantities can be retired without losing batch and receipt links. See the README for integration and rollout details.

Implementation and verification:

1. Replace quantity conversion tests with one-lot previews, including 25 and 605 cartons, and packaging configured with units only.
2. Simplify production and packaging inputs and APIs; preserve SKU, line, expiry, quantity limits and idempotency checks.
3. Verify the historical schedule migration preserves existing values.
4. Test production, packaging and receipts with PostgreSQL. Check the read-only calendar and released delivery supply against the published FSCM feed.
