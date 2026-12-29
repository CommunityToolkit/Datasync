# Offline synchronization protocol

A Datasync server is stateless with respect to client sync state: it only exposes the table CRUD and OData query endpoints documented in [CRUD operations & querying](operations.md). All offline synchronization logic — queuing local writes, resolving conflicts, and tracking incremental pull checkpoints — lives in the **client**.

This page specifies the client-side algorithm implemented by the reference .NET client (`OfflineDbContext`, `OperationsQueueManager`, `PullOperationManager`, `DefaultDeltaTokenStore`, and `PullRequestBuilder`) so third-party clients can implement fully compatible offline sync.

## Local state model

An offline client maintains three categories of persistent local storage (for example, tables in SQLite, Drift, Realm, CoreData, or IndexedDB):

### Local entity tables

One table per synchronized entity type. Each synchronized row must store:

* `id` (`string`, primary key) — globally unique, valid per [ID validation rules](index.md#id-validation-rules).
* `updatedAt` (`DateTimeOffset` / Unix milliseconds or ISO-8601 UTC string with **millisecond precision**, nullable).
* `version` (`string` Base64 or `byte[]`, nullable) — opaque concurrency token from the server.
* `deleted` (`bool`, optional if the server does not use soft delete).
* All synchronized domain properties (plus any client-only local properties that are excluded from wire JSON).

### Pending operations queue (`DatasyncOperation`)

Stores local mutations not yet accepted by the server. Maintain a composite index on `(itemId, entityType)` because at most **one** coalesced operation exists per `(entityType, itemId)` at any time.

| Field | Type | Description |
| --- | --- | --- |
| `id` | `string` (PK) | Unique operation ID (e.g., 32-char lowercase hex UUID). |
| `kind` | enum (`Add`, `Replace`, `Delete`) | The HTTP action to send when pushed. |
| `state` | enum (`Pending`, `Completed`, `Failed`) | Current execution status. Both `Pending` and `Failed` operations are picked up on the next push. |
| `entityType` | `string` | Logical table / entity type identifier (e.g., `TodoItem` or full type name). |
| `itemId` | `string` | The `id` of the mutated entity (max 126 chars in the reference schema). |
| `entityVersion` | `string` | Base64 `version` of the entity as last downloaded from the server (or `""` for a new `Add` or a forced write). Sent in `If-Match`. |
| `item` | `string` (JSON) | Serialized JSON snapshot of the local entity at the time of mutation (excluding client-only properties). |
| `sequence` | `int64` | Monotonically increasing sequence number assigned when a new queue entry is created. |
| `version` | `int32` | Operation revision counter; starts at `0` and increments each time the queued operation is coalesced or retried after conflict resolution. |
| `lastAttempt` | `timestamp?` | UTC timestamp of the last failed or retried push attempt. |
| `httpStatusCode` | `int32?` | HTTP status code returned by the last failed or conflicted push attempt. |

### Per-query delta token store (`DatasyncDeltaToken`)

Tracks the high-water mark (`updatedAt`) of each pull query so subsequent pulls fetch only newer changes.

| Field | Type | Description |
| --- | --- | --- |
| `id` | `string` (PK) | Query ID identifying the table and filter (see [Query IDs](#query-ids)). |
| `value` | `int64` | Maximum synchronized `updatedAt` expressed as **milliseconds since the Unix epoch** (`1970-01-01T00:00:00.000Z`). Missing row is treated as `0`. |

!!! note "Synchronization lock"
    Serialize push, pull, queue-update, discard, and delta-token-reset operations behind a client-side synchronization lock so local writes, pushes, and pulls do not interleave and corrupt queue or delta-token state.

## Operations queue & coalescing

Whenever the application saves local changes to a synchronized entity (unless saving changes applied by a push or pull, which must **not** be re-queued), update the operations queue atomically alongside the local database write:

1. Validate that the entity's `id` matches `^[a-zA-Z0-9][a-zA-Z0-9_.|:-]{0,126}$`. (For newly created offline entities, generate a UUID/ULID before saving.)
2. Look up any existing operation in the queue for `(entityType, itemId)`.
3. If **no** existing operation exists, insert a new operation with `sequence = lastSequence + 1`, `state = Pending`, `version = 0`, `entityVersion = entity.version ?? ""`, and `item = serialize(entity)`.
4. If an existing operation **does** exist, coalesce the old and new mutations using the exact state transition table from `OperationsQueueManager.UpdateExistingOperation`:

| Existing queued `kind` | New local mutation | Resulting queued `kind` | Queue action |
| --- | --- | --- | --- |
| *(none)* | `Add` | `Add` | Insert new operation (`entityVersion = ""`, `state = Pending`). |
| *(none)* | `Replace` | `Replace` | Insert new operation (`entityVersion = entity.version ?? ""`, `state = Pending`). |
| *(none)* | `Delete` | `Delete` | Insert new operation (`entityVersion = entity.version ?? ""`, `state = Pending`). |
| `Add` | `Replace` | `Add` | Replace `item` with new JSON; set `state = Pending`; increment `version`. |
| `Add` | `Delete` | *(removed)* | **Delete** the operation from the queue (the server never saw this entity). |
| `Replace` | `Replace` | `Replace` | Replace `item` with new JSON; set `state = Pending`; increment `version`. **Keep existing `entityVersion`**. |
| `Replace` | `Delete` | `Delete` | Change `kind` to `Delete`; set `state = Pending`; increment `version`. **Keep existing `entityVersion`**. |
| `Delete` | `Add` | `Replace` | Change `kind` to `Replace`; replace `item` with new JSON; set `state = Pending`; increment `version`. **Keep existing `entityVersion`**. |
| `Add` | `Add` | *(invalid)* | Error (`DatasyncQueueException`). |
| `Replace` | `Add` | *(invalid)* | Error (`DatasyncQueueException`). |
| `Delete` | `Replace` | *(invalid)* | Error (`DatasyncQueueException`). |
| `Delete` | `Delete` | *(invalid)* | Error (`DatasyncQueueException`). |

!!! tip "Why `entityVersion` is preserved during coalescing"
    When a user edits an existing record twice offline (`Replace` → `Replace`), or deletes and re-adds a record with the same ID (`Delete` → `Add`), keeping the original `entityVersion` from the first queued operation ensures the outgoing `PUT` or `DELETE` still sends `If-Match` against the version the client originally downloaded from the server. That way, concurrent edits made on the server in the meantime are still detected as `412 Precondition Failed` conflicts.

### Discarding queued operations

If an operation fails permanently (for example, `400 Bad Request` or `403 Forbidden`) or local edits should be abandoned, provide a way to delete matching entries from the operations queue under the synchronization lock without sending them to the server. Discarding an operation unblocks subsequent pulls for that table, while leaving the application in control of whether to keep, revert, or delete the local entity row.

## Push algorithm

To push pending changes for a set of entity types:

1. **Flush local writes:** Ensure any uncommitted in-memory local edits are persisted and queued.
2. **Acquire sync lock** and load all queued operations for the target entity types where `state != Completed` (this retries previously `Failed` operations alongside `Pending` ones).
3. **Execute each operation** against the table's endpoint (sequentially by default; parallel execution of 2–8 operations is optional, but operations may arrive at the server out of order):

| Operation `kind` | HTTP request | `If-Match` header | Success status codes |
| --- | --- | --- | --- |
| `Add` | `POST /tables/{table}` with `Content-Type: application/json`, body = `operation.item` | None | `200`, `201`, `204` (server returns `201`) |
| `Replace` | `PUT /tables/{table}/{itemId}` with `Content-Type: application/json`, body = `operation.item` | `If-Match: "<entityVersion>"` if `entityVersion` is non-empty; omitted if empty | `200`, `201`, `204` (server returns `200`) |
| `Delete` | `DELETE /tables/{table}/{itemId}` | `If-Match: "<entityVersion>"` if `entityVersion` is non-empty; omitted if empty | `200`, `201`, `204`, **plus `404` and `410`** |

!!! note "Idempotent deletes (`404` / `410`)"
    If a queued `DELETE` receives `404 Not Found` or `410 Gone`, treat it as **successful** (`204 No Content`) because the entity is already deleted on the server.

4. **Handle conflicts (`409 Conflict` or `412 Precondition Failed`):**

   If the response status is `409` or `412` and a conflict resolver is configured, deserialize `serverEntity` from the response body and `clientEntity` from `operation.item`, then invoke the resolver:

   * **`Client` wins (unconditional overwrite):**
     1. If `operation.kind == Add`, change `operation.kind` to `Replace` (the record already exists on the server, so the retry must be `PUT /tables/{table}/{itemId}`).
     2. Set `operation.item = serialize(resolution.entity)`.
     3. Clear `operation.entityVersion = ""` so the retry sends **no `If-Match` header** (force-write).
     4. Update `lastAttempt`, `httpStatusCode`, set `state = Pending`, increment `operation.version`, and re-execute the HTTP request **once**.
   * **`Merged` (conditional merge with bounded retry):**
     1. Extract `serverVersion` from `serverEntity.version`. If `serverVersion` is null/empty, or if the merge retry count exceeds **5 attempts** (`MaxMergeAttempts = 5`), stop and mark the operation `Failed`.
     2. If `operation.kind == Add`, change `operation.kind` to `Replace`.
     3. Set `operation.item = serialize(resolution.entity)`.
     4. Set `operation.entityVersion = serverVersion` so the retry sends `If-Match: "<serverVersion>"`.
     5. Update `lastAttempt`, `httpStatusCode`, set `state = Pending`, increment `operation.version`, and re-execute.
     6. If the server returns another `409`/`412` (another client modified the record concurrently), loop and invoke the conflict resolver again with the newer `serverEntity` (up to 5 attempts).
   * **`Server` wins:**
     1. Do not send another HTTP request; mark the operation as resolved/successful.
     2. For `Add` and `Replace`, copy `serverEntity` from the conflict response body into the local database row (preserving client-only local properties).
     3. For `Delete`, remove the queued operation. *(Note: in the reference .NET client, the local row was already deleted when the delete was queued, so the row remains absent until re-pulled; third-party clients may optionally re-insert `serverEntity` locally if desired.)*
   * **`Default` (or no resolver configured):**
     * Leave the operation in the queue with `state = Failed`, recording `lastAttempt` and `httpStatusCode`.

5. **Finalize each operation:**
   * **On failure** (non-success status code not resolved by conflict handling): update `operation.state = Failed`, `operation.lastAttempt = utcNow`, `operation.httpStatusCode = response.statusCode`, and keep it in the queue.
   * **On success:**
     * If `operation.kind != Delete`: deserialize the server's response JSON and update the local database row's properties (especially server-assigned `updatedAt`, `version`, and any fields modified by server pre-commit hooks), **preserving client-only local properties** not present on the wire. Do **not** enqueue this update back into the operations queue.
     * **Remove** the completed operation from the operations queue.
6. **Persist partial progress on network/timeout errors:**
   * If a transport error or request timeout aborts the push mid-way, commit the removal of operations that **already completed** before rethrowing the error. Leave the interrupted/unexecuted operations in the queue so the next push retries them without duplicating already-pushed writes.

## Incremental pull algorithm

### Push-before-pull invariant

Before starting a pull for an entity type, acquire the synchronization lock (after flushing any pending local saves) and count all operations in the operations queue for that entity type where `state != Completed`.

* If the count is **`> 0`**, **reject the pull** (throw an error).
* Pushing (or discarding) pending mutations first guarantees that incoming server rows never overwrite unsent local edits.

### Query IDs

Each distinct pull query stores its own independent delta token under a **Query ID**:

* **Default unfiltered pull** (empty OData query string): the entity type identifier (e.g., `MyApp.Models.TodoItem` in .NET). Note that even if a caller passes a custom query ID, an empty filter uses the entity type identifier in the reference client.
* **Named filtered pull** (non-empty OData query + caller-supplied `queryId`): `q-{entityType}-{queryId}` (e.g., `q-MyApp.Models.TodoItem-active-items`).
* **Anonymous filtered pull** (non-empty OData query without caller-supplied `queryId`): `q-{entityType}-{md5Hex}` where `md5Hex` is the lowercase hex MD5 hash of the UTF-8 OData query string.

The Query ID is **strictly client-local** and is never sent over HTTP; third-party clients may use any deterministic, collision-free key per `(table, filter)` as long as each distinct pull query maintains its own delta token.

### Initial vs. incremental pull query construction

Before sending the first HTTP request for a pull:

1. Look up `lastSyncMs` from the delta token store for `queryId` (defaults to `0` if absent).
2. Let `isIncremental = lastSyncMs > 0`.
3. If `!isIncremental`, check `hasLocalEntities` (whether the local table currently holds at least one row).
4. Construct the OData query parameters (`PullOperationManager.PrepareQueryDescription`):

| Query parameter | Initial pull, empty local table (`!isIncremental && !hasLocalEntities`) | Initial pull, non-empty local table (`!isIncremental && hasLocalEntities`) | Incremental pull (`isIncremental`) |
| --- | --- | --- | --- |
| `$filter` | User filter `F` (if any), else omitted | User filter `F` (if any), else omitted | `updatedAt gt cast(<tokenUtc>,Edm.DateTimeOffset)` — or `(F and (updatedAt gt cast(<tokenUtc>,Edm.DateTimeOffset)))` if user filter `F` is present |
| `$orderby` | `updatedAt` (ascending; server appends `,id`) | `updatedAt` (ascending; server appends `,id`) | `updatedAt` (ascending; server appends `,id`) |
| `$count` | `true` | `true` | `true` |
| `__includedeleted` | **Omitted** (avoids downloading historical tombstones) | `true` | `true` |
| `$skip`, `$top` | Omitted (server uses `PageSize`) | Omitted (server uses `PageSize`) | Omitted (server uses `PageSize`) |

Format `<tokenUtc>` as `yyyy-MM-dd'T'HH:mm:ss.fffZ` (UTC, 3-digit milliseconds) from `lastSyncMs`.

**Example initial pull request (empty local table):**

```http
GET /tables/todoitem?$orderby=updatedAt&$count=true HTTP/1.1
Host: example.com
Authorization: Bearer eyJhbGciOiJSUzI1NiIs...
```

**Example incremental pull request (after `2026-04-15T14:30:00.123Z`):**

```http
GET /tables/todoitem?$filter=(updatedAt%20gt%20cast(2026-04-15T14%3A30%3A00.123Z,Edm.DateTimeOffset))&$orderby=updatedAt&$count=true&__includedeleted=true HTTP/1.1
Host: example.com
Authorization: Bearer eyJhbGciOiJSUzI1NiIs...
```

### Paging, applying changes, and delta-token checkpointing

Fetch pages sequentially for a given pull request (`GET {requestUri}`), following `nextLink` as `{tableEndpoint}?{nextLink}` until `nextLink` is `null` or empty (`completed = true`).

For each non-empty page (applied sequentially to the local database, **without** adding to the operations queue):

1. Read the current `lastSynchronization` for `queryId` and initialize `latestUpdate = lastSynchronization`.
2. For each `item` in `page.items`:
   * Look up `existing` in the local table by `item.id`.
   * **`existing == null && !item.deleted`:** Insert `item` into the local table.
   * **`existing != null && item.deleted`:** Delete `existing` from the local table.
   * **`existing != null && !item.deleted`:** Update `existing`'s synchronized columns with `item`'s values, **preserving client-only local properties**.
   * **`existing == null && item.deleted`:** No-op (skip).
   * If `item.updatedAt > latestUpdate`, set `latestUpdate = item.updatedAt`.
3. **Compute the delta-token checkpoint (millisecond precision):**

   ```text
   checkpoint = completed ? latestUpdate : latestUpdate - 1 millisecond
   ```

   If `checkpoint > lastSynchronization`, update the stored delta token for `queryId` to `checkpoint` (in Unix epoch milliseconds).

!!! warning "Why intermediate pages checkpoint 1 millisecond behind"
    Incremental pulls filter with strict greater-than (`updatedAt gt cast(<token>,Edm.DateTimeOffset)`), and delta tokens have millisecond precision. Multiple server rows can share the exact same millisecond `updatedAt` value across a page boundary.

    * On **intermediate pages** (`nextLink != null`), advancing the delta token to `latestUpdate` would permanently skip any remaining rows with that same millisecond timestamp if the next page fails (network drop, app crash, or local storage error).
    * Staying **1 ms behind** (`latestUpdate - 1 ms`) on intermediate pages guarantees that on retry, rows sharing that boundary millisecond are re-fetched and applied idempotently, while still advancing the checkpoint forward across pages.
    * On the **final page** (`nextLink == null`), all rows up through `latestUpdate` have been fetched, so the token advances to the exact `latestUpdate`.

4. **Commit after each page** (recommended, matching `SaveAfterEveryServiceRequest = true` default): persist the page's local entity updates and updated delta token atomically so a later network failure resumes from this checkpoint rather than starting over.

### Failure and rollback recovery

If applying or saving a page locally throws an error (for example, a constraint error or disk failure):

1. **Roll back** every local entity insert, update, delete, and delta-token modification staged for that failed page.
2. **Stop the query:** mark `queryId` as stopped so no subsequent pages fetched for that query are applied. Applying a later page after skipping a failed page would advance the delta token past the failed page's rows and silently lose data.
3. Because the delta token remains at the last successfully committed page's checkpoint (at least 1 ms behind the failed page), the next pull will re-fetch and recover the missing rows.

### Full re-synchronization

To force a full re-sync of a table:

1. Discard pending operations for that table from the operations queue (if you do not want to push them).
2. Delete the delta token(s) for the table (and any named filtered queries for that table).
3. Optionally clear the local table rows (without adding deletes to the operations queue) if you also want to remove rows that no longer match your query or were hard-deleted on the server.
4. Run a pull — with no delta token, it fetches from the beginning.

## End-to-end synchronization flow

The following diagram illustrates a complete **Push → Conflict Resolution (`412` + `Merged` retry) → Incremental Pull** cycle across multiple pages:

```mermaid
sequenceDiagram
    participant App as Client App
    participant Local as Local Store (Tables / Queue / Tokens)
    participant Server as Datasync Server (/tables/todoitem)

    Note over App,Local: 1. Offline mutations & queue coalescing
    App->>Local: Insert item-2, edit item-1 twice
    Local->>Local: Queue: [Add(item-2), Replace(item-1, ver="v1")]

    Note over App,Server: 2. Push queued operations
    App->>Local: Acquire sync lock & read pending queue
    App->>Server: POST /tables/todoitem (item-2)
    Server-->>App: 201 Created (ETag: "v1", updatedAt: T1)
    App->>Local: Update item-2 metadata & remove Add from queue

    App->>Server: PUT /tables/todoitem/item-1 (If-Match: "v1")
    Server-->>App: 412 Precondition Failed (ETag: "v2", server item-1 JSON)

    Note over App,Server: 3. Conflict resolution (Merged retry)
    App->>App: ConflictResolver(client item-1, server item-1) -> Merged
    App->>Server: PUT /tables/todoitem/item-1 (If-Match: "v2", merged JSON)
    Server-->>App: 200 OK (ETag: "v3", updatedAt: T2)
    App->>Local: Update item-1 metadata & remove Replace from queue

    Note over App,Server: 4. Incremental pull (queue is now empty)
    App->>Local: Verify queue count == 0; read delta token = T0
    App->>Server: GET /tables/todoitem?$filter=updatedAt gt cast(T0,Edm.DateTimeOffset)&$orderby=updatedAt&$count=true&__includedeleted=true
    Server-->>App: 200 OK { items: [...max T3], count: 150, nextLink: "...&$skip=100" }
    App->>Local: Upsert/delete page 1 rows; checkpoint token = T3 - 1ms

    App->>Server: GET /tables/todoitem?...&$skip=100
    Server-->>App: 200 OK { items: [...max T4], count: 150, nextLink: null }
    App->>Local: Upsert/delete page 2 rows; commit final token = T4
```

## Third-party client implementation checklist

Use this checklist to verify protocol compliance in a custom client:

* [ ] Generates valid entity IDs matching `^[a-zA-Z0-9][a-zA-Z0-9_.|:-]{0,126}$` for offline inserts.
* [ ] Serializes camelCase JSON, UTC ISO-8601 timestamps with millisecond precision (`yyyy-MM-dd'T'HH:mm:ss.fffZ`), enum names as strings, Base64 `version` strings, and GeoJSON `Point` as `[longitude, latitude]`.
* [ ] Sends `Content-Type: application/json` on `POST` and `PUT`, uses `PUT` (never `PATCH`) for updates, and wraps `version` in double quotes for `If-Match: "<version>"`.
* [ ] Treats `200`, `201`, and `204` as success, treats `409` and `412` as conflicts carrying the current server entity in the JSON body, and treats `404` / `410` on queued `DELETE` pushes as success.
* [ ] Formats OData literals in invariant culture (`cast(<utc>,Edm.DateTimeOffset)`, `''`-escaped strings) and follows `nextLink` as `{tableEndpoint}?{nextLink}`.
* [ ] Coalesces local `Add` / `Replace` / `Delete` operations per `(entityType, itemId)` while preserving `entityVersion` on `Replace → Replace`, `Replace → Delete`, and `Delete → Add`.
* [ ] Enforces the push-before-pull invariant, sends `__includedeleted=true` whenever a delta token exists or local rows exist, orders pulls by `updatedAt`, checkpoints intermediate pages at `latestUpdate - 1 ms`, and rolls back + halts a query on local page save errors.
