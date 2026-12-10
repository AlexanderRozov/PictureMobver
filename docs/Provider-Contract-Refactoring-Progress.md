# Provider Contract Refactoring — Progress

> План зафиксирован. Пункты, их порядок и критерии не меняются в ходе работы. Здесь разрешено менять только отметки выполнения, дату/ссылки на коммиты и фактические примечания о результате.

## Scope

Устранить раздвоение контракта gallery provider: `ProviderCapabilities` должен быть единым источником сведений о возможностях провайдера, а Application/Infrastructure не должны определять возможности через runtime-cast к дополнительным интерфейсам. Сохранить provider-specific поведение (включая E-Hentai archive/single-image flow), текущую семантику загрузки и обратную совместимость до завершения миграции.

## Progress

**Выполнено: 5 / 5 этапов (100%).**

- [x] Подготовка: создана ветка `refactor/provider-contract` от `main`.
- [x] Этап 1. Зафиксировать текущие контракты и матрицу возможностей всех провайдеров.
- [x] Этап 2. Расширить Core-контракт и `ProviderCapabilities` для полного описания поддерживаемых операций (resumable transfer, single-image download, archive completion); определить безопасные значения по умолчанию.
- [x] Этап 3. Перевести реализации провайдеров на единый контракт, явно и корректно объявить возможности каждого провайдера, не меняя provider-specific алгоритмы.
- [x] Этап 4. Перевести адаптер загрузки, sequential downloader и resumable transfer pipeline на единый контракт; убрать runtime-cast проверки возможностей.
- [x] Этап 5. Удалить устаревшие дополнительные интерфейсы после переноса всех потребителей; обновить/добавить offline-тесты и выполнить итоговую проверку решения.

## Provider capability inventory (Stage 1)

The inventory below records the current implementation as found on the branch before contract changes. "Legacy" means the provider currently inherits/uses the default `ProviderCapabilities.Legacy`; it does not mean the provider has no functionality.

| Provider / implementation | Current capability declaration | Download behavior / notes |
|---|---|---|
| `BooruGalleryProviderBase` | Implements `IResumableGalleryDownloadProvider`; `SupportsResumableTransfer => true`; does not override `Capabilities` | Shared resumable HTTP transfer implementation. Its default capabilities currently under-report resumable support. |
| `SimpleBooruGalleryProviderBase` | Inherits Booru base | Inherits resumable transfer; confirm concrete descendants during migration. |
| `GelbooruGalleryProvider` | Inherits Booru base | Resumable override plus provider-specific download/progress behavior. |
| `E621GalleryProvider` | Inherits Booru base | Inherits resumable transfer. |
| `YandereGalleryProvider` | Inherits Booru base | Inherits resumable transfer. |
| `EHentaiGalleryProvider` | Inherits Booru base; overrides resumable support to false; implements single-image and archive-completion interfaces | Must preserve single representative image and archive manifest/completion semantics. Its inherited default capabilities currently do not describe these features. |
| `DanbooruGalleryProvider` | Implements `IResumableGalleryDownloadProvider`; resumable support true; no matching capabilities override found in inventory | Provider-specific file naming and resumable transfer. |
| `PixivGalleryProvider` | Explicit capabilities; resumable true | Multi-media/authenticated provider; uses shared resumable transfer. |
| `ZerochanGalleryProvider` | Explicit capabilities; resumable true | Uses shared resumable transfer. |
| `WallhavenGalleryProvider` | Explicit capabilities; resumable true | Uses shared resumable transfer. |
| `XWebViewGalleryProvider` | Implements only `IGallerySourceProvider` (plus viewer contract) | Legacy direct download; no resumable contract. |
| `XBrowserGalleryProvider` | Implements only `IGallerySourceProvider` (plus viewer contract) | Legacy direct download; no resumable contract. |

### Runtime capability detection found

- `GalleryDownloadProviderAdapter`: casts to `IResumableGalleryDownloadProvider` and chooses resumable vs legacy download.
- `SequentialPostDownloader`: casts to `IGallerySingleImageProvider` and chooses representative-image vs ordinary download.
- `GalleryDownloadQueue.FindExistingDownloadedPath`: casts to `IResumableGalleryDownloadProvider` for provider filename and `IGalleryArchiveCompletionProvider` for archive completeness.

### Stage 1 conclusion

The inventory confirmed the mismatch that motivated this work: capability metadata was not authoritative. Booru descendants could perform resumable transfers while exposing legacy capability metadata; E-Hentai had two additional operations not represented in metadata. The inventory is historical and records the pre-migration state.

### Stage 2 implementation notes

- Added `SupportsSingleImageDownload` and `SupportsArchiveCompletion` to `ProviderCapabilities`; both default to `false`, preserving existing constructor call sites.
- Moved optional operation signatures onto `IGallerySourceProvider`: resumable file naming/open/download, single-image download and archive-completion check.
- Default implementations fail safely for unsupported download operations; archive-completion defaults to `false`.

### Stage 3 implementation notes

- `BooruGalleryProviderBase.Capabilities` reports resumable support from the provider's actual resumable setting; Booru descendants inherit the correct value.
- E-Hentai explicitly advertises single-image download and archive-completion verification while continuing to report resumable downloads as unsupported.
- Danbooru explicitly advertises resumable support.
- Pixiv, Zerochan and Wallhaven retain their explicit resumable capability metadata.
- X WebView/browser providers retain conservative legacy capabilities because they do not implement the optional transfer operations.
- Provider-specific HTTP, authentication, naming and archive algorithms were preserved.

### Stage 4 implementation notes

- `GalleryDownloadProviderAdapter` selects resumable transfer through `Capabilities` and calls the unified provider method.
- `SequentialPostDownloader` selects representative-image download through `SupportsSingleImageDownload`.
- `ResumableMediaTransferService` accepts `IGallerySourceProvider`, not the optional resumable interface, and guards its capability before transfer.
- `GalleryDownloadQueue` uses capability metadata for provider-specific file naming and archive completion.
- Production call sites no longer use the three optional-interface runtime casts to determine capabilities.

### Stage 5 implementation notes

- Removed the three split capability interfaces from Core and their implementation declarations from provider classes; optional operations now belong to `IGallerySourceProvider`.
- Updated test fakes to advertise resumable/single-image behavior through `ProviderCapabilities`.
- Added an offline test asserting E-Hentai reports: resumable=false, single-image=true, archive-completion=true.
- Fixed regressions found during final verification: explicit test-provider interface declaration, local-library partial tag filtering, SQLite connection pooling/file-lock behavior, duplicate-label precedence and invariant byte formatting.
- Final verification was run by the user after these fixes; the user confirmed that the full verification passed.

## Acceptance criteria

1. `ProviderCapabilities` — единственный источник feature metadata для выбора операций провайдера.
2. В production-коде нет проверок `provider is IResumableGalleryDownloadProvider`, `provider is IGallerySingleImageProvider` и `provider is IGalleryArchiveCompletionProvider` для определения возможностей.
3. Все провайдеры объявляют фактические возможности без регрессии, в том числе Booru-наследники, Pixiv, Zerochan, Wallhaven и E-Hentai.
4. E-Hentai сохраняет отдельную семантику скачивания одиночного изображения и завершения архива.
5. Legacy `DownloadAsync` сохраняет совместимость и семантику.
6. Итоговая проверка выполняется один раз после завершения этапов, а не после каждого малого изменения.

## Working rules

- Базовая ветка: `main`; рабочая ветка: `refactor/provider-contract`.
- План не переписывать и не переставлять. Дополнительную работу фиксировать в примечаниях, не подменяя ею пункты плана.
- Не запускать CI/тесты после каждого небольшого изменения. Проверки — на заключительном этапе.
- Коммиты группировать по логическим этапам, ориентир — 10–12 коммитов на всю серию работ.
- Отмечать этап выполненным только после проверки его критериев и фактического изменения кода.

## Change log

| Date | Progress | Change |
|---|---:|---|
| 2026-12-10 | 5/5 (100%) | Завершён единый provider contract; финальная проверка пользователя прошла. Последние исправления: `9fa88ee`, `c4fd8e5`. |
