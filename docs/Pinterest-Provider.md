# Pinterest provider

The provider uses only the official Pinterest API v5.

## Current scope

- Load image Pins from a Board using `GET /v5/boards/{board_id}/pins`.
- OAuth bearer access token is required.
- Board ID is entered in the gallery query as `board_id:123456789`.
- API bookmark pagination is consumed sequentially and mapped to the existing gallery page model.
- The largest image rendition returned by Pinterest is used as the original; a smaller rendition is used for previews.
- Video Pins are skipped.
- Image bytes are read from the Pinterest CDN without forwarding the API bearer token.
- Results use the existing gallery, viewer, persistent queue, resumable transfer and Download All pipelines.

## Authentication

Paste an OAuth access token in Gallery source settings. The token is encrypted with Windows DPAPI for the current Windows user. Required scopes are `boards:read` and `pins:read`. The token must belong to a connected Pinterest Developer App and the authenticated account must have access to the requested board.

This first integration does not yet implement the interactive OAuth authorization-code flow or automatic refresh-token rotation. Pinterest access tokens expire; when a token expires, generate/refresh it through the official Pinterest developer flow and replace it in settings. Never put tokens in source control, logs or issue comments.

Official setup: [Pinterest authentication and authorization](https://developers.pinterest.com/docs/getting-started/set-up-authentication-and-authorization/) and [Make an API call](https://developers.pinterest.com/docs/getting-started/make-an-api-call/).

## Text search prototype

Text search is intentionally disabled. Pinterest's `/search/partner/pins` endpoint is currently Beta and not available to all apps. It requires a supported `country_code` (`AU`, `CA`, `GB`, `IE`, `NZ`, `US`) and returns up to 50 Pins per request. `PinterestTextSearchPrototype` contains only a validated URI builder for the future endpoint; it is not called by the provider until the app has the required Pinterest approval. See [Search Pins API](https://developers.pinterest.com/docs/api/v5/search_partner_pins/).

## Example

```text
board_id:123456789
```

Pagination reference: [Pinterest API pagination](https://developers.pinterest.com/docs/reference/pagination/).
