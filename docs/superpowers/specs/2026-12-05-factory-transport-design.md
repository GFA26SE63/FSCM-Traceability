# Factory transport master data

Factory operators maintain vehicles and drivers in the existing Master Data page and select active records when dispatching whole pallets, batches or replacement cartons. Factory-owned transport is separate from warehouse outbound fleet: warehouse ownership does not describe transport from the factory.

Vehicles have an immutable normalized plate, type, carton capacity and active status. Drivers have an immutable code, full name, phone, driving licence and active status. Admin creates/edits/deactivates records; there is no destructive delete. Duplicate identities are rejected.

New dispatches submit vehicle/driver IDs. The server resolves active records in the dispatch transaction and snapshots their plate/name on the note; later edits or deactivation never rewrite issued notes. Existing notes retain their text and nullable master references. Split-operation replay returns the original issued note even after a transport record is deactivated.

Reuse the existing factory UI, authentication, EF migrations and API patterns. Empty/error states direct the operator to Master Data; no free-text escape hatch on dispatch. No change to warehouse fleets, live data or deployment configuration.
