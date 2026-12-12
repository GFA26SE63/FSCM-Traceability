# Variable quantities in a production lot

Each production submission creates one traceability lot with the entered positive integer carton count. Cartons are never divided into additional lots by a packaging standard. Each carton contains the configured number of units of the selected SKU.

Packaging Master Data accepts only productId and unitsPerCarton. Production accepts factoryCode, productionLine, productId, productionDate, expirationDate and cartonCount. The existing maximum of 9,999 cartons and 50,000 units per submission remains in force. Retired quantity fields are rejected rather than silently interpreted.

Production schedules plan carton quantities directly using cartonCount. Existing planned quantities are preserved by backfilling the new stored total from the old count and size. Historic columns remain stored, but do not appear as active inputs or determine new quantities.

Implementation and verification:

1. Replace quantity conversion tests with one-lot previews, including 25 and 605 cartons, and packaging configured with units only.
2. Simplify production and packaging inputs and APIs; preserve SKU, line, expiry, quantity limits and idempotency checks.
3. Convert scheduling to direct carton quantities and migrate existing totals without deleting historical values.
4. Verify real PostgreSQL production, packaging, schedule persistence and migration; run the JavaScript suite and browser checks of all three forms.
