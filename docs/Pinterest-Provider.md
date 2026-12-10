# Pinterest provider

The provider uses only the official Pinterest API v5.

## Current scope

- Load Pins from a Board using `GET /v5/boards/{board_id}/pins`.
- OAuth bearer access token is required.
- Board ID is entered in the gallery query as `board_id:123456789`.
- API bookmark pagination is consumed sequentially and mapped to the existing gallery page model.
- The largest image rendition returned by Pinterest is used as the original; a smaller rendition is used for previews.
- Image bytes are read from the Pinterest CDN without forwarding the API bearer token.

## Not implemented yet

Text search is intentionally disabled. Pinterest's `/search/partner/pins` endpoint has restricted/Beta access and must be enabled for the registered developer app before it can be used. The provider rejects a query without `board_id:` rather than silently substituting another search mode.

## OAuth

The configured access token must belong to a Pinterest OAuth application with `boards:read` and `pins:read` scopes and access to the requested board. Token refresh and interactive OAuth authorization are follow-up work; the first integration accepts an access token supplied through Gallery source settings.

## Example

```text
board_id:123456789
```
