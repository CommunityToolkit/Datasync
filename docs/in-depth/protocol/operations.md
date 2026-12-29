# CRUD operations & querying

This page details the HTTP wire contract for single-entity CRUD operations and OData v4 collection queries on a Datasync `TableController<TEntity>`. See [Overview & wire format](index.md) for entity metadata, JSON serialization, headers, and `ETag` formatting rules.

## CRUD operations

### Summary of endpoints and status codes

| Operation | Request | Success | Common errors |
| --- | --- | --- | --- |
| **Create** | `POST /tables/{table}` | `201 Created` (entity JSON + `Location`, `ETag`, `Last-Modified`) | `400`, `401`/`403`, `409` (server entity JSON), `415` |
| **Read** | `GET /tables/{table}/{id}` | `200 OK` (entity JSON + `ETag`, `Last-Modified`) or `304 Not Modified` | `401`/`403`, `404`, `410`, `412` (server entity JSON) |
| **Replace** | `PUT /tables/{table}/{id}` | `200 OK` (entity JSON + `ETag`, `Last-Modified`) | `400`, `401`/`403`, `404`, `409`/`412` (server entity JSON), `410`, `415` |
| **Delete** | `DELETE /tables/{table}/{id}` | `204 No Content` (empty body) | `401`/`403`, `404`, `409`/`412` (server entity JSON), `410` |

!!! note "Success status codes"
    The reference client treats **only** `200 OK`, `201 Created`, and `204 No Content` as successful CRUD responses (`304 Not Modified` is handled only when using conditional `GET`). Both `409 Conflict` and `412 Precondition Failed` are treated as conflict status codes.

---

### Create (`POST /tables/{table}`)

Creates a new entity in the table.

* **Client-generated vs. server-generated `id`:**
  * Clients may supply a valid `id` matching `^[a-zA-Z0-9][a-zA-Z0-9_.|:-]{0,126}$`. Offline clients **must** generate the `id` locally so the entity can be stored and referenced before pushing.
  * Online clients may omit `id` (or send `null` / `""`), in which case the server repository generates a globally unique ID (default: 32-character lowercase hex UUID).
* **`updatedAt` and `version`:** Omit or send `null` (and `null`/empty for `version`). The server always assigns `updatedAt` (UTC) and `version` upon insert.
* **Duplicate ID handling:**
  * If an entity with the same `id` already exists **and is visible** in the caller's `IAccessControlProvider.GetDataView()`, the server returns **`409 Conflict`** with the existing server entity in the JSON body, plus its `ETag` and `Last-Modified` headers.
  * If an entity with the same `id` already exists **outside** the caller's data view, the server returns **`400 Bad Request`** with an empty body so it does not leak another user's data.
* **Validation and media type errors:**
  * Non-JSON `Content-Type` → **`415 Unsupported Media Type`**.
  * Invalid JSON → **`400 Bad Request`**.
  * Data-annotation validation failure → **`400 Bad Request`** with a JSON array of validation errors.
  * Authorization failure → **`401 Unauthorized`** (or the server's configured `UnauthorizedStatusCode`, such as `403 Forbidden`).

#### Example: Create succeeded (`201 Created`)

```http
POST /tables/todoitem HTTP/1.1
Host: example.com
Authorization: Bearer eyJhbGciOiJSUzI1NiIs...
Content-Type: application/json

{
  "id": "b1a7c2e4-8d3f-4e1a-9b2c-1d2e3f4a5b6c",
  "title": "Buy groceries",
  "isComplete": false
}
```

```http
HTTP/1.1 201 Created
Content-Type: application/json; charset=utf-8
Location: https://example.com/tables/todoitem/b1a7c2e4-8d3f-4e1a-9b2c-1d2e3f4a5b6c
ETag: "AAAAAAAAF9E="
Last-Modified: Wed, 15 Apr 2026 14:30:00 GMT

{
  "id": "b1a7c2e4-8d3f-4e1a-9b2c-1d2e3f4a5b6c",
  "updatedAt": "2026-04-15T14:30:00.123Z",
  "version": "AAAAAAAAF9E=",
  "deleted": false,
  "title": "Buy groceries",
  "isComplete": false
}
```

#### Example: Duplicate ID conflict (`409 Conflict`)

```http
HTTP/1.1 409 Conflict
Content-Type: application/json; charset=utf-8
ETag: "AAAAAAAAF9E="
Last-Modified: Wed, 15 Apr 2026 14:30:00 GMT

{
  "id": "b1a7c2e4-8d3f-4e1a-9b2c-1d2e3f4a5b6c",
  "updatedAt": "2026-04-15T14:30:00.123Z",
  "version": "AAAAAAAAF9E=",
  "deleted": false,
  "title": "Buy groceries",
  "isComplete": false
}
```

---

### Read (`GET /tables/{table}/{id}`)

Retrieves a single entity by its `id`.

* **Success (`200 OK`):** Returns the entity JSON along with `ETag` and `Last-Modified` headers.
* **Conditional caching (`304 Not Modified`):**
  * Send `If-None-Match: "<version>"` (preferred) or `If-Modified-Since: <RFC 1123 date>`.
  * If the entity has not changed, the server returns **`304 Not Modified`** with an empty body.
  * If `If-Match` or `If-Unmodified-Since` is sent on `GET` and fails, the server returns **`412 Precondition Failed`** with the server entity body.
* **Missing or hidden entity (`404 Not Found`):** Returned when no entity exists with `{id}` **or** the entity is excluded by the caller's `GetDataView()`.
* **Soft-deleted entity (`410 Gone`):** When `TableControllerOptions.EnableSoftDelete` is `true` and `entity.Deleted` is `true`, `GET /tables/{table}/{id}` returns **`410 Gone`** unless the query parameter `?__includedeleted=true` is appended.

#### Example: Conditional read (`200 OK` and `304 Not Modified`)

```http
GET /tables/todoitem/b1a7c2e4-8d3f-4e1a-9b2c-1d2e3f4a5b6c HTTP/1.1
Host: example.com
Authorization: Bearer eyJhbGciOiJSUzI1NiIs...
If-None-Match: "AAAAAAAAF9E="
```

If unchanged:

```http
HTTP/1.1 304 Not Modified
```

If modified on the server (or no `If-None-Match` sent):

```http
HTTP/1.1 200 OK
Content-Type: application/json; charset=utf-8
ETag: "AAAAAAAAG0I="
Last-Modified: Wed, 15 Apr 2026 14:35:12 GMT

{
  "id": "b1a7c2e4-8d3f-4e1a-9b2c-1d2e3f4a5b6c",
  "updatedAt": "2026-04-15T14:35:12.456Z",
  "version": "AAAAAAAAG0I=",
  "deleted": false,
  "title": "Buy groceries and milk",
  "isComplete": false
}
```

#### Example: Reading a soft-deleted entity

```http
GET /tables/todoitem/b1a7c2e4-8d3f-4e1a-9b2c-1d2e3f4a5b6c?__includedeleted=true HTTP/1.1
Host: example.com
Authorization: Bearer eyJhbGciOiJSUzI1NiIs...
```

Without `?__includedeleted=true`, the same request returns `410 Gone`.

---

### Replace (`PUT /tables/{table}/{id}`)

Replaces an existing entity in full (`PATCH` is not supported).

* **ID matching:** The `id` in the JSON body must exactly match `{id}` in the URL path; otherwise the server returns **`400 Bad Request`**.
* **Optimistic concurrency:**
  * Include `If-Match: "<version>"` (using the entity's last known Base64 `version`) to guard against overwriting concurrent updates.
  * Omit `If-Match` (or pass `If-Match: *`) to perform an **unconditional ("force") overwrite**.
  * `If-Unmodified-Since` is also evaluated when `If-Match` is omitted, though `If-Match` is strongly preferred because HTTP-dates have only 1-second resolution.
* **`412 Precondition Failed` vs. `409 Conflict`:**
  * **`412 Precondition Failed`** is returned when a conditional header (`If-Match`, `If-Unmodified-Since`, `If-None-Match`, `If-Modified-Since`) fails either in the controller or in the repository version check.
  * **`409 Conflict`** is returned if a concurrent write races inside the database (for example, an EF Core `DbUpdateConcurrencyException`).
  * In **both** `409` and `412`, the server returns the **current server entity as JSON** in the response body along with its current `ETag` and `Last-Modified` headers. Clients should treat both `409` and `412` identically as write conflicts.
* **Soft-delete and undelete rules:**
  * If `EnableSoftDelete` is `true` and the existing entity on the server has `deleted: true`, `PUT /tables/{table}/{id}` returns **`410 Gone`**.
  * To **undelete** (or update) a soft-deleted entity, append `?__includedeleted=true` to the URL and send `"deleted": false` in the JSON body (along with the appropriate `If-Match` header if performing a conditional update).
* **Missing or hidden entity:** Returns **`404 Not Found`** if the entity does not exist or is outside the caller's data view.

#### Example: Conditional replace succeeded (`200 OK`)

```http
PUT /tables/todoitem/b1a7c2e4-8d3f-4e1a-9b2c-1d2e3f4a5b6c HTTP/1.1
Host: example.com
Authorization: Bearer eyJhbGciOiJSUzI1NiIs...
Content-Type: application/json
If-Match: "AAAAAAAAF9E="

{
  "id": "b1a7c2e4-8d3f-4e1a-9b2c-1d2e3f4a5b6c",
  "title": "Buy groceries",
  "isComplete": true
}
```

```http
HTTP/1.1 200 OK
Content-Type: application/json; charset=utf-8
ETag: "AAAAAAAAG0M="
Last-Modified: Wed, 15 Apr 2026 14:40:05 GMT

{
  "id": "b1a7c2e4-8d3f-4e1a-9b2c-1d2e3f4a5b6c",
  "updatedAt": "2026-04-15T14:40:05.789Z",
  "version": "AAAAAAAAG0M=",
  "deleted": false,
  "title": "Buy groceries",
  "isComplete": true
}
```

#### Example: Stale version conflict (`412 Precondition Failed`)

```http
HTTP/1.1 412 Precondition Failed
Content-Type: application/json; charset=utf-8
ETag: "AAAAAAAAG0I="
Last-Modified: Wed, 15 Apr 2026 14:35:12 GMT

{
  "id": "b1a7c2e4-8d3f-4e1a-9b2c-1d2e3f4a5b6c",
  "updatedAt": "2026-04-15T14:35:12.456Z",
  "version": "AAAAAAAAG0I=",
  "deleted": false,
  "title": "Buy groceries and milk",
  "isComplete": false
}
```

---

### Delete (`DELETE /tables/{table}/{id}`)

Deletes an existing entity.

* **Optimistic concurrency:** Send `If-Match: "<version>"` (or omit for an unconditional delete). If the version does not match, the server returns **`412 Precondition Failed`** (or **`409 Conflict`** on a database race) with the current server entity JSON and its `ETag` / `Last-Modified` headers.
* **Success (`204 No Content`):** Returned with an empty body for both hard delete and soft delete.
* **Hard delete vs. soft delete:**
  * When `TableControllerOptions.EnableSoftDelete` is `false` (default): the repository permanently removes the record (`Repository.DeleteAsync`). Note that offline clients cannot learn about hard deletions during incremental pulls.
  * When `EnableSoftDelete` is `true`: the controller sets `entity.Deleted = true` and persists it via `Repository.ReplaceAsync`, which updates `updatedAt` and `version`. Subsequent incremental pulls with `__includedeleted=true` receive the tombstone record and delete it locally.
* **Already deleted or missing:**
  * If the entity does not exist (or is outside the caller's data view) → **`404 Not Found`**.
  * If `EnableSoftDelete` is `true` and `entity.Deleted` is already `true` → **`410 Gone`** (even if `?__includedeleted=true` is passed).
  * Note: During an offline push, `404 Not Found` and `410 Gone` on `DELETE` are treated as **success** because the entity is already deleted on the server.

#### Example: Conditional delete succeeded (`204 No Content`)

```http
DELETE /tables/todoitem/b1a7c2e4-8d3f-4e1a-9b2c-1d2e3f4a5b6c HTTP/1.1
Host: example.com
Authorization: Bearer eyJhbGciOiJSUzI1NiIs...
If-Match: "AAAAAAAAG0M="
```

```http
HTTP/1.1 204 No Content
```

---

## Querying & pagination (`GET /tables/{table}`)

Collection queries accept a subset of [OData v4](https://www.odata.org/documentation/) system query options plus one Datasync-specific parameter (`__includedeleted`). Property names in OData expressions use `camelCase` by default (matching the JSON representation), and the server resolves property names case-insensitively (`UnqualifiedODataUriResolver { EnableCaseInsensitive = true }`).

### Supported query parameters

| Parameter | Type / Syntax | Example | Description |
| --- | --- | --- | --- |
| `$filter` | OData boolean expression | `$filter=isComplete eq false` | Restricts returned entities. URL-encode the expression. |
| `$orderby` | Comma-separated `prop [asc\|desc]` | `$orderby=updatedAt,title desc` | Orders results. Default direction is ascending. The server **always** appends `id` ascending as a tie-breaker (`EnsureStableOrdering = true`) so pagination is deterministic. |
| `$skip` | Non-negative integer | `$skip=100` | Number of matching items to skip before returning items. |
| `$top` | Non-negative integer | `$top=25` | Maximum total number of items requested across the query (validated against `MaxTop`; capped per page by `PageSize`). |
| `$count` | `true` | `$count=true` | Populates `count` in the response with the total number of matching items (ignoring `$skip`/`$top`/paging). |
| `$select` | Comma-separated property names | `$select=id,title,isComplete` | Projects each returned entity to only the listed properties. |
| `__includedeleted` | `true` (case-insensitive) | `__includedeleted=true` | Datasync extension. When `EnableSoftDelete` is enabled on the server, soft-deleted entities are excluded by default; passing `__includedeleted=true` includes them. |
| Custom parameters | `key=value` | `tenant=acme` | Arbitrary user-defined query parameters (ignored by Datasync OData, available to custom server controllers/access control). Custom keys must not start with `$` or `__`. |

!!! note "Unsupported OData options and server-side evaluation"
    The server enables `$count`, `$filter`, `$orderby`, `$select`, `$skip`, and `$top` (`$expand` and `$search` are not supported). All `$filter` and `$orderby` expressions must be translatable by the server's backing repository: if the repository throws `InvalidOperationException` or `NotSupportedException` (for example, an expression that cannot be translated to SQL, Cosmos DB, or MongoDB), the server responds with **`400 Bad Request`**.

### Supported `$filter` operators and functions

#### Comparison and logical operators

| Category | OData operator | Example |
| --- | --- | --- |
| Comparison | `eq`, `ne`, `gt`, `ge`, `lt`, `le` | `year ge 2000`, `rating ne 'R'`, `updatedAt gt cast(2026-04-15T00:00:00.000Z,Edm.DateTimeOffset)` |
| Logical | `and`, `or`, `not(...)` | `(isComplete eq false) and not(deleted eq true)` |
| Membership | `in` | `id in ('IT','GR','EG')` |
| Arithmetic | `add`, `sub`, `mul`, `div`, `mod` | `(year sub 1900) ge 80`, `(duration div 60.0) eq 2` |

#### Built-in functions

| Category | OData function | Signature / Example |
| --- | --- | --- |
| String | `length` | `length(title) gt 10` |
| String | `tolower`, `toupper` | `tolower(title) eq 'hello'` |
| String | `trim` | `trim(title) eq 'hello'` |
| String | `concat` | `concat(firstName,lastName) eq 'AdaLovelace'` |
| String | `startswith`, `endswith` | `startswith(title,'The')`, `endswith(tolower(title),'er')` |
| String | `contains` | `contains(title,'sync')` |
| String | `indexof` | `indexof(title,'sync') ge 0` |
| String | `substring` | `substring(title,0,3) eq 'The'` or `substring(title,4) eq 'End'` |
| Math | `floor`, `ceiling`, `round` | `floor(duration div 60.0) eq 2`, `round(price) eq 10` |
| Date / Time | `year`, `month`, `day` | `year(releaseDate) eq 1994`, `month(updatedAt) eq 4` |
| Date / Time | `hour`, `minute`, `second` | `hour(startTime) le 12`, `minute(updatedAt) eq 30` |
| Geospatial | `geo.distance` | `geo.distance(location, geography'POINT(-97 38)') lt 0.2` |

!!! warning "Geospatial and NoSQL limitations"
    * `DatasyncFilterBinder` registers **`geo.distance`** (spherical great-circle distance in **kilometers** using an Earth radius of 6,371 km) for `GeographyPoint` properties. **`geo.intersects` is not implemented** by `DatasyncFilterBinder`, and `SpatialGeoJsonConverter` only supports `Point` geometries.
    * Because `geo.distance` binds to an in-process static method (`GeospatialFunctions.GeoDistance`), database-backed providers (EF Core SQL/PostgreSQL/SQLite, Cosmos DB, MongoDB) cannot translate it server-side and will return `400 Bad Request` unless a custom provider/binder translates it.
    * NoSQL repositories (Cosmos DB, MongoDB) generally support a smaller subset of OData functions than relational SQL databases. Test your `$filter` queries against your target server database.

### OData literal formatting

Always format literals using **invariant culture** (`.` decimal separator, no thousands separators):

| Value type | OData literal format | Example |
| --- | --- | --- |
| `null` | `null` | `title ne null` |
| Boolean | `true` / `false` (lowercase) | `isComplete eq false` |
| String | Single-quoted; escape embedded `'` as `''` | `title eq 'O''Brien'` |
| Enum | Single-quoted enum member name | `rating eq 'PG13'` |
| Integer (16/32-bit) | Unquoted decimal digits | `year eq 1994` |
| Long (64-bit / unsigned int) | Decimal digits with `L` suffix | `ticks gt 100000L` |
| Double | Invariant decimal (append `.0` if no `.` or `E`) | `score ge 2.0`, `ratio eq 1.5` |
| Float (32-bit) | Invariant decimal with `f` suffix | `weight lt 3.5f` |
| Decimal | Invariant decimal with `M` suffix | `price eq 19.99M` |
| `DateTimeOffset` / `DateTime` | `cast(<yyyy-MM-dd'T'HH:mm:ss.fffZ>,Edm.DateTimeOffset)` (UTC) | `updatedAt gt cast(2026-04-15T14:30:00.123Z,Edm.DateTimeOffset)` |
| `DateOnly` | `cast(<yyyy-MM-dd>,Edm.Date)` | `releaseDate ge cast(1999-12-31,Edm.Date)` |
| `TimeOnly` | `cast(<HH:mm:ss.fff>,Edm.TimeOfDay)` | `startTime lt cast(07:14:00.000,Edm.TimeOfDay)` |
| `Guid` | `cast(<xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx>,Edm.Guid)` | `correlationId eq cast(550e8400-e29b-41d4-a716-446655440000,Edm.Guid)` |
| String list (for `in`) | Parenthesized comma-separated single-quoted strings | `id in ('IT','GR','EG')` |
| Geography point | `geography'POINT(<longitude> <latitude>)'` | `geo.distance(location, geography'POINT(-97 38)') lt 0.2` |

### Paged response format and `nextLink`

Every successful `GET /tables/{table}` returns `200 OK` with a JSON `PagedResult` object:

```json
{
  "items": [
    {
      "id": "item-001",
      "updatedAt": "2026-04-15T14:30:00.123Z",
      "version": "AAAAAAAAF9E=",
      "deleted": false,
      "title": "Buy groceries",
      "isComplete": false
    }
  ],
  "count": 245,
  "nextLink": "$count=true&$filter=isComplete%20eq%20false&$orderby=updatedAt&$skip=100"
}
```

| Field | Wire type | Description |
| --- | --- | --- |
| `items` | `array` | Array of entities (or projected dictionaries if `$select` was used) in this page. Empty array `[]` when no items match. |
| `count` | `integer` or `null` | Total number of items matching the filter across all pages when `$count=true` was requested; `null` otherwise. |
| `nextLink` | `string` or `null` | Query string for the next page, or `null` when this is the final page. |

#### Rules for following `nextLink`

!!! warning "`nextLink` is a query string, not a full URL"
    Unlike some OData services, a Datasync server returns `nextLink` as **only the query string without a leading `?`** (for example, `$count=true&$orderby=updatedAt&$skip=100`). It does **not** include the scheme, host, or `/tables/{table}` path.

To fetch the next page:

1. Check if `nextLink` is `null` or empty. If so, you have reached the final page.
2. Construct the next request URI by replacing the query string of your **table endpoint** with `nextLink`:

   ```text
   {tableEndpoint}?{nextLink}
   ```

   For example, if your table endpoint is `https://example.com/tables/todoitem`, the next request is:

   ```http
   GET /tables/todoitem?$count=true&$filter=isComplete%20eq%20false&$orderby=updatedAt&$skip=100 HTTP/1.1
   Host: example.com
   Authorization: Bearer eyJhbGciOiJSUzI1NiIs...
   ```

3. Do **not** append `nextLink` to the previous query string, and do **not** URL-encode `nextLink` a second time (it is already formatted as a valid query string by the server).

### Server paging limits

Server pagination is governed by `TableControllerOptions`:

| Option | Default | Allowed range | Effect |
| --- | --- | --- | --- |
| `PageSize` | `100` | `1` – `128,000` | Maximum items returned in a single HTTP response page. |
| `MaxTop` | `128,000` | `1` – `128,000` | Maximum value accepted for `$top`. Requests with `$top` greater than `MaxTop` fail with `400 Bad Request`. |

How `$skip`, `$top`, and `PageSize` interact on each request:

* The server returns at most `min($top ?? int.MaxValue, PageSize)` items in a single response.
* If you request `$top=125` against a server with `PageSize=100`:
  * Page 1 returns 100 items and `nextLink` contains `$skip=100&$top=25`.
  * Page 2 returns up to 25 items and `nextLink` is `null`.
* If you omit `$top`, each page returns up to `PageSize` items and `nextLink` advances `$skip` by the number of items returned until `skip >= count`, at which point `nextLink` is `null`.

### Efficient count-only queries

To count matching rows without downloading entity payloads (equivalent to `CountAsync()` / `LongCountAsync()` in the .NET client), request `$top=0&$count=true`:

```http
GET /tables/todoitem?$filter=isComplete%20eq%20false&$top=0&$count=true HTTP/1.1
Host: example.com
Authorization: Bearer eyJhbGciOiJSUzI1NiIs...
```

```http
HTTP/1.1 200 OK
Content-Type: application/json; charset=utf-8

{
  "items": [],
  "count": 42,
  "nextLink": null
}
```

## Next steps

* Continue to [Offline synchronization](offline-sync.md) to implement a local operations queue, push/conflict resolution, and incremental pull with delta tokens.
