# Gelbooru provider reliability

## Search

- The provider supports Gelbooru 0.2 DAPI JSON responses and the legacy XML representation.
- Public HTML search is used only when the DAPI response is unavailable, invalid, or requires authentication. HTTP 429, server errors, and transport failures are not fanned out to additional endpoints.
- HTML parsing distinguishes real `id`, `src`, and `title` attributes from similarly named attributes such as `data-id` and `data-src`. The actual `src` attribute is preferred over lazy-loading attributes when both are present.
- HTML pagination totals are estimates; DAPI JSON/XML totals are marked exact only when the response supplies count metadata.

## Media downloads

- Both ordinary and resumable downloads share the same 404 recovery sequence.
- After an indexed original returns 404, the provider inspects the post page for alternative media URLs, then tries the API-provided sample URL if it has not already been attempted.
- A fallback URL matching the post's sample URL is marked as a sample, so the output filename uses the sample suffix and is not misrepresented as the original.
- Candidate media URLs must be absolute HTTPS URLs without embedded credentials.
- The provider does not silently treat an HTML challenge or other non-image response as a successful media download; the shared media response validation remains in effect.

## Verification limits

- Parser and download fallback tests use deterministic HTML/JSON/XML fixtures and stub HTTP responses.
- They do not prove that every live Gelbooru CDN host or post layout currently behaves identically. Live-site checks remain environment-dependent.
