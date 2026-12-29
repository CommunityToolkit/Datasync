# Client-server wire protocol

This guide documents the HTTP/JSON wire protocol used between a Datasync Community Toolkit server and its clients. It is intended for authors building third-party clients (for example, in Dart/Flutter, Swift, Kotlin, or TypeScript) that interoperate with a Datasync server for both online CRUD/querying and offline synchronization.

The guide is split into three pages:

1. **Overview & wire format** *(this page)* — Endpoint conventions, entity model, JSON serialization, HTTP headers, authentication, and `ETag` / conditional request rules.
2. **[CRUD operations & querying](operations.md)** — `POST`, `GET`, `PUT`, `DELETE` wire examples, status codes, OData v4 querying, and pagination.
3. **[Offline synchronization](offline-sync.md)** — Client-side operations queue, coalescing rules, push and conflict resolution, incremental pull with delta tokens, and failure recovery.

!!! note "Protocol scope"
    This specification documents the current table-based REST + OData v4 subset protocol implemented by `TableController<TEntity>` in Datasync 11.x (and compatible with Datasync 8.x–10.x). Any future batch or `/$sync` endpoint is out of scope for this guide.

## Endpoint conventions

A Datasync server exposes one RESTful controller per synchronized table (`TableController<TEntity>`). By convention, table routes live under `/tables/{tableName}` (for example, `/tables/todoitem`), though a server can mount controllers at any route path using ASP.NET Core's `[Route(...)]` attribute.

| Endpoint | HTTP Verb | Operation |
| --- | --- | --- |
| `/tables/{table}` | `GET` | Query entities (OData v4 subset, paged) |
| `/tables/{table}` | `POST` | Create a new entity |
| `/tables/{table}/{id}` | `GET` | Read a single entity by ID |
| `/tables/{table}/{id}` | `PUT` | Replace an existing entity |
| `/tables/{table}/{id}` | `DELETE` | Delete (or soft-delete) an existing entity |

Key transport conventions:

* **Media type:** Request bodies for `POST` and `PUT` must be UTF-8 JSON with `Content-Type: application/json` (requests without a JSON media type are rejected with `415 Unsupported Media Type`). Responses with bodies are serialized as `application/json`.
* **Supported HTTP verbs:** Only `GET`, `POST`, `PUT`, and `DELETE` are supported. **`PATCH` is not used** — updates are always full-entity replacements via `PUT`.
* **HTTPS:** Production endpoints should always use `https://`. The reference .NET client rejects plain `http://` URIs unless the host is a loopback address (`localhost` / `127.0.0.1` / `::1`).
* **Flat entities:** Entity relationships and nested/embedded domain objects are not supported across the wire (with the sole exception of GeoJSON `Point` objects for spatial properties).

## Entity model

Every synchronized entity implements the server `ITableData` contract, which defines four system metadata properties alongside your application's domain properties:

| JSON property | Wire type | Managed by | Required on client | Description |
| --- | --- | --- | --- | --- |
| `id` | `string` | Client or server | Always | Globally unique primary key. On `POST`, the client may supply a valid `id` or omit it so the server generates one (default: 32-character lowercase hex UUID without hyphens). Offline clients **must** assign a valid `id` locally before queuing an add. |
| `updatedAt` | `string` (ISO-8601 UTC) or `null` | Server | Required for offline sync; optional for online-only | Timestamp of the last write on the server, with millisecond precision. Used for incremental pull ordering/filtering and `Last-Modified` / `If-Modified-Since` / `If-Unmodified-Since` conditional headers. |
| `version` | `string` (Base64) | Server | Required for offline sync and optimistic concurrency | Opaque concurrency token that changes on every write. Stored as `byte[]` on the server and serialized as a Base64 string in JSON. Maps directly to the HTTP `ETag` header. |
| `deleted` | `boolean` | Server (via `DELETE` / `PUT`) | Required if server enables soft delete | `true` when the entity has been soft-deleted on the server, `false` otherwise. |

!!! warning "Server-managed metadata"
    Clients should never fabricate or manually mutate `updatedAt` or `version`. On `POST` (create), send `updatedAt` as `null` (or omit it) and `version` as `null` or empty (or omit it) — the reference .NET client validates this before sending, and server repositories overwrite both fields with server-generated values on every write. Always store the `updatedAt` and `version` returned by the server in `201 Created`, `200 OK`, and query responses.

### ID validation rules

Entity IDs should be globally unique strings matching the regular expression enforced by the reference client (`EntityResolver.EntityIdIsValid`):

```regex
^[a-zA-Z0-9][a-zA-Z0-9_.|:-]{0,126}$
```

In plain terms:

* Length between **1 and 127 characters** inclusive.
* First character must be an ASCII letter or digit (`a-z`, `A-Z`, `0-9`).
* Remaining characters may be ASCII letters, digits, or any of `_`, `.`, `|`, `:`, `-`.
* Whitespace, slashes (`/`), query characters (`?`, `&`, `#`), and non-ASCII characters are **not** allowed.

Following this format ensures IDs work safely as URL path segments (`/tables/{table}/{id}`), match the reference client's validation rules, and stay within key constraints of supported server databases (servers may additionally enforce model-level `DataAnnotations` validation rules). Standard UUIDs (with or without hyphens, e.g., `550e8400-e29b-41d4-a716-446655440000` or `550e8400e29b41d4a716446655440000`) and ULIDs satisfy this rule.

## JSON serialization rules

Both the server (`DatasyncServiceOptions`) and reference client (`DatasyncSerializer`) configure `System.Text.Json` with the following wire format:

### Naming and parsing

* **Property names:** `camelCase` (`PropertyNamingPolicy = JsonNamingPolicy.CamelCase`, `DictionaryKeyPolicy = JsonNamingPolicy.CamelCase`).
* **Case-insensitive deserialization:** The server parses incoming JSON property names case-insensitively (`PropertyNameCaseInsensitive = true`), skips JSON comments, allows trailing commas, and accepts numbers encoded as JSON strings (`AllowReadingFromString`). Clients should emit standard camelCase JSON.
* **Enums:** Serialized and deserialized as **strings** (`JsonStringEnumConverter`), using the enum member name (for example, `"PG13"`, not `2`).

### Date and time formats

| .NET type | JSON wire format | Example | Notes |
| --- | --- | --- | --- |
| `DateTimeOffset` | `yyyy-MM-dd'T'HH:mm:ss.fffZ` | `"2026-04-15T14:30:00.123Z"` | Always serialized in UTC (`Z`) with 3-digit millisecond precision. Deserializers accept any standard ISO-8601 timestamp with offset or `Z`. |
| `DateTime` | `yyyy-MM-dd'T'HH:mm:ss.fffZ` | `"2026-04-15T14:30:00.123Z"` | Serialized in UTC with millisecond precision. |
| `DateOnly` | `yyyy-MM-dd` | `"2026-04-15"` | Standard ISO-8601 calendar date. |
| `TimeOnly` | `HH:mm:ss.fff` | `"09:15:30.000"` | 24-hour clock with 3-digit millisecond precision. |

!!! tip "Local storage precision for `updatedAt`"
    Incremental pull compares `updatedAt` at **millisecond** precision. Ensure your local database preserves millisecond precision for timestamps (for example, SQLite text columns or integer Unix milliseconds rather than second-precision timestamps).

### `version` encoding

On the server, `ITableData.Version` is a `byte[]` (for example, a SQL Server `rowversion` or a random 16-byte token). `System.Text.Json` serializes `byte[]` as a standard **Base64-encoded JSON string**:

```json
{
  "id": "b1a7c2e4-8d3f-4e1a-9b2c-1d2e3f4a5b6c",
  "updatedAt": "2026-04-15T14:30:00.123Z",
  "version": "AAAAAAAAF9E=",
  "deleted": false,
  "title": "Buy groceries",
  "isComplete": false
}
```

Third-party clients can store `version` directly as an opaque string (the exact Base64 string received from the server) or as raw bytes Base64-encoded when writing JSON or `If-Match` headers. Do not interpret, modify, or URL-encode the Base64 value inside JSON.

### GeoJSON spatial types

Spatial properties (`Microsoft.Spatial.GeographyPoint`) are serialized as [GeoJSON](https://www.rfc-editor.org/rfc/rfc7946) `Point` objects using **longitude first, latitude second**:

```json
{
  "type": "Point",
  "coordinates": [-97.0, 38.0]
}
```

* `type` must be `"Point"` (case-sensitive).
* `coordinates` must be a JSON array whose first two numbers are `[longitude, latitude]` (additional array elements such as altitude are skipped on read).
* A `null` spatial property serializes as JSON `null`.
* Only `GeographyPoint` (`"Point"`) is handled by `SpatialGeoJsonConverter`; other GeoJSON geometry types (`LineString`, `Polygon`, etc.) are not supported.

### Null and default value handling

* **Server responses:** The server sets `DefaultIgnoreCondition = JsonIgnoreCondition.Never`, so response payloads explicitly include `null` and default-valued properties (for example, `"deleted": false`, `"count": null`, `"nextLink": null`).
* **Client requests:** The reference .NET client uses `DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault`, omitting properties equal to their default value (`null`, `false`, `0`) in outgoing request bodies. Because `PUT` is a **full-entity replacement**, any property omitted from a `PUT` request body is deserialized on the server as its default value (`null`, `false`, `0`, etc.) and **overwrites** the stored value. Always serialize all domain properties (or explicitly rely on omitted fields resetting to default) on `PUT`.

### Preserving client-only local properties

If your local client model contains properties that do not exist on the server (equivalent to `[JsonIgnore]` in .NET):

1. **Do not serialize** those properties in outgoing `POST` or `PUT` JSON bodies.
2. **Preserve** their existing local values whenever you apply a server response to an existing local row (after a successful `POST`/`PUT` push, a server-wins conflict resolution, or an incoming pull update). The reference .NET client does this in both `OperationsQueueManager.ReplaceDatabaseValue` and `PullOperationManager`.

## HTTP headers & authentication

### Request headers

| Header | Required | Used on | Description |
| --- | --- | --- | --- |
| `Content-Type` | Required for `POST`, `PUT` | `POST`, `PUT` | Must be a JSON media type (`application/json`). Missing or non-JSON media types return `415 Unsupported Media Type`. |
| `Authorization` | Optional (server-configured) | All | Standard ASP.NET Core authentication header, typically `Authorization: Bearer <jwt>` (or `Basic <credentials>`). |
| `X-ZUMO-AUTH` | Optional (legacy/App Service Auth) | All | Alternative auth token header used when hosting behind Azure App Service Authentication (Easy Auth). The server's Datasync library itself does not inspect auth headers directly — ASP.NET Core authentication middleware validates whichever header your server configures. |
| `If-Match` | Recommended for updates/deletes | `PUT`, `DELETE`, `GET` | Quoted strong `ETag` (e.g., `If-Match: "AAAAAAAAF9E="`) or `*` for optimistic concurrency control. |
| `If-None-Match` | Optional | `GET`, `PUT`, `DELETE` | Quoted strong `ETag` or `*`. Returns `304 Not Modified` on `GET` (or `412 Precondition Failed` on writes) if the server entity matches. |
| `If-Unmodified-Since` | Optional | `PUT`, `DELETE`, `GET` | RFC 1123 HTTP-date (e.g., `Wed, 15 Apr 2026 14:30:00 GMT`). Evaluated only when `If-Match` is absent. |
| `If-Modified-Since` | Optional | `GET`, `PUT`, `DELETE` | RFC 1123 HTTP-date. Evaluated only when `If-None-Match` is absent. |
| `User-Agent` | Optional | All | Client identifier. The .NET client sends `Datasync/<version> (lang=Managed;os=...;arch=...;version=...)`. Third-party clients may send any descriptive `User-Agent`. |
| `ZUMO-API-VERSION` | **Obsolete** (not required) | — | Legacy Azure Mobile Apps compatibility header (`3.0.0`). Marked `[Obsolete]` in the .NET client and **not checked** by Datasync Community Toolkit servers. Third-party clients targeting Datasync Community Toolkit do **not** need to send it. |
| `X-ZUMO-INSTALLATION-ID` | **Obsolete** (not required) | — | Legacy Azure Mobile Apps installation ID header. Marked `[Obsolete]` in the .NET client and **not checked** by Datasync Community Toolkit servers. |

### Response headers

| Header | Returned on | Format & semantics |
| --- | --- | --- |
| `Content-Type` | `200`, `201`, error responses with JSON body | `application/json; charset=utf-8` |
| `ETag` | `200` (single-item `GET`, `PUT`), `201` (`POST`), and `409`/`412` error responses that include a server entity body | Strong quoted ETag containing the Base64-encoded `version`: `"<base64>"` (for example, `ETag: "AAAAAAAAF9E="`). Omitted if `version` is empty. Not returned on collection queries (`GET /tables/{table}`) or `204 No Content`. |
| `Last-Modified` | Same responses as `ETag` | RFC 1123 GMT timestamp derived from `entity.UpdatedAt` (for example, `Last-Modified: Wed, 15 Apr 2026 14:30:00 GMT`). Omitted if `updatedAt` is `null` or default. Note: HTTP-dates have **second** precision, whereas `updatedAt` in JSON has **millisecond** precision. |
| `Location` | `201 Created` (`POST`) | Full URI of the newly created entity, constructed as `{requestDisplayUrl}/{entity.Id}` (for example, `https://example.com/tables/todoitem/b1a7c2e4-...`). |

### `ETag` formatting and `version` mapping

The server maps `ITableData.Version` (`byte[]`) directly to and from the HTTP `ETag` header:

1. **Server response (`SetConditionalHeaders`):**
   * Base64-encodes `entity.Version` and wraps it in ASCII double quotes: `"{base64}"`.
   * Example: if JSON contains `"version": "AAAAAAAAF9E="`, the HTTP header is `ETag: "AAAAAAAAF9E="`.
2. **Client `If-Match` / `If-None-Match` request header:**
   * Take the entity's `version` Base64 string and wrap it in ASCII double quotes: `If-Match: "AAAAAAAAF9E="`.
   * Validate that the unquoted value contains only valid HTTP `etagc` characters (`0x21`, `0x23`–`0x7E`, up to 126 characters; standard Base64 characters `A-Z`, `a-z`, `0-9`, `+`, `/`, `=` always satisfy this).
   * **Weak ETags (`W/"..."`) are rejected** — the server's `Matches()` check requires `!etag.IsWeak` and `entity.Version.Length > 0`.
   * Wildcard `*` matches any entity whose `version` is non-empty and passes an empty version to the repository (unconditional match when the entity exists).
3. **Conditional request evaluation order (`ParseConditionalRequest`):**

   On single-entity `GET`, `PUT`, and `DELETE`, the server evaluates conditional headers in RFC 7232 / RFC 9110 precedence order:

   1. If `If-Match` is present and no listed strong ETag matches `entity.Version` (and none is `*`) → **`412 Precondition Failed`** (body = current server entity JSON, plus `ETag` and `Last-Modified`).
   2. Else if `If-Match` is absent and `If-Unmodified-Since` is present and `entity.UpdatedAt` is `null` or `If-Unmodified-Since <= entity.UpdatedAt` → **`412 Precondition Failed`** (body = current server entity JSON).
   3. If `If-None-Match` is present and any listed strong ETag matches `entity.Version` (or is `*`):
      * On `GET` → **`304 Not Modified`** (empty body).
      * On `PUT` / `DELETE` → **`412 Precondition Failed`** (body = current server entity JSON).
   4. Else if `If-None-Match` is absent and `If-Modified-Since` is present and `entity.UpdatedAt` is `null` or `If-Modified-Since > entity.UpdatedAt`:
      * On `GET` → **`304 Not Modified`** (empty body).
      * On `PUT` / `DELETE` → **`412 Precondition Failed`** (body = current server entity JSON).

!!! tip "Prefer `If-Match` over `If-Unmodified-Since`"
    Because `Last-Modified` and `If-Unmodified-Since` only have 1-second resolution whereas `ETag` / `version` changes on every write, clients should always use `If-Match: "<version>"` for optimistic concurrency control.

### Authentication

The Datasync server delegates authentication to standard ASP.NET Core middleware (`[Authorize]` on controllers) and per-entity authorization to `IAccessControlProvider<TEntity>`.

* Clients should attach credentials (such as `Authorization: Bearer <token>`) via an HTTP request interceptor/pipeline and refresh tokens proactively before expiry (the reference `GenericAuthenticationProvider` refreshes 2 minutes before expiry by default).
* When authentication middleware rejects a request, ASP.NET Core returns `401 Unauthorized` (or `403 Forbidden` if authenticated but failing an ASP.NET Core authorization policy).
* When `IAccessControlProvider<TEntity>.IsAuthorizedAsync` denies an operation, the controller returns `TableControllerOptions.UnauthorizedStatusCode` (default `401 Unauthorized`, configurable by the server to any `4xx` status code such as `403 Forbidden`).
* When an entity exists in the database but is excluded by `IAccessControlProvider<TEntity>.GetDataView()`, single-item `GET`, `PUT`, and `DELETE` return `404 Not Found` (and `POST` with a colliding ID returns `400 Bad Request` without a payload) so the server does not disclose records belonging to other users.

## Next steps

* Continue to [CRUD operations & querying](operations.md) for raw HTTP/JSON examples and the complete OData v4 query specification.
* Continue to [Offline synchronization](offline-sync.md) for the operations queue, conflict resolution, and incremental pull algorithms.
