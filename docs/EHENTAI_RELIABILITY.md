# E-Hentai reliability work

This document tracks the reliability changes for the E-Hentai provider.

## Implemented

- Treat gallery download as resumable: previously completed numbered files are reused only when their contents have a recognized image signature.
- Validate downloaded single-image and gallery-image temporary files before publishing them to their final paths. HTML error pages returned with HTTP 200 are rejected instead of being stored as images.
- Replace an invalid existing single-image file atomically through the normal temporary-file flow.
- Re-download corrupt existing archive entries rather than skipping them during resume.
- Report archive completion only when the manifest is complete and the numbered image set is contiguous and contains recognized image payloads.
- Synchronize viewer page-cache initialization per gallery instead of holding one global cache lock during network requests for every gallery.
- Parse search pagination anchors regardless of whether the `id` or `href` attribute appears first.
- Added regression tests for invalid archive entries, corrupt-file recovery, single-image replacement, and reordered pagination attributes.

## Scope and limitations

- E-Hentai public galleries are supported; login-only ExHentai galleries remain unsupported.
- The archive operation downloads individual original images into a gallery directory; it does not claim to create an official ZIP archive.
- Image validation checks known file signatures (JPEG, PNG, GIF, WebP, BMP, TIFF). It is a format/header validation, not a full decode or cryptographic integrity check.
- Resume is based on verified numbered files and re-enumeration of the gallery. The manifest remains a completion/checkpoint record; it is not used as the sole source of truth for file validity.

## Verification

- Full Release build, Native AOT publish, and test suite are run by the repository's .NET CI workflow for this branch.
- Do not mark this work complete until the CI run finishes successfully.
