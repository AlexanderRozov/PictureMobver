# Feature UI Architecture

## Decision

PictureMobver uses one UI architecture for desktop features: **Feature View + Feature Controller + Feature State**.

This is a presenter/controller architecture, not a mixture of controller-driven code-behind and command-driven MVVM. Avalonia views do not own workflows. Feature controllers are the only UI-facing event adapters. Application coordinators own product workflows and their lifecycle.

The rule applies to Gallery, Local Library, Retouch, Compression and future features.

## Responsibilities

### View (Avalonia)

- Declares controls, layout, styles and visual templates.
- Exposes controls through a feature view contract where required.
- Does not perform HTTP, filesystem/database persistence, retry, scheduling or business decisions.
- Does not keep a second copy of feature state in event handlers.

### Feature Controller (App)

- Subscribes to view events and translates user input into typed requests.
- Calls Application use cases/coordinators.
- Marshals immutable progress/state notifications onto the UI thread.
- Projects feature state into Avalonia controls and observable UI collections.
- Owns only view-lifetime resources: control subscriptions, dialogs, focus, selection/scroll/bitmap presentation, UI dispatch and cancellation of view-only work.
- Disposes subscriptions and view-scoped resources.

A controller may be split into small files for navigation, tags or rendering, but those files must not become independent owners of the same feature lifecycle. Prefer composed feature-specific adapters when a capability has its own lifecycle.

### Feature State (App-facing state projection)

- Is the single source of truth for values displayed by the feature: selected item, visible counters, status text, progress snapshot and enabled/visible state.
- Has no HTTP, filesystem, SQLite or provider dependencies.
- Does not execute workflows or own retry/scheduling.
- Is updated by controller commands and Application state/progress events.
- Is not a second mutable copy of Application workflow state. If a value is a product/workflow fact, it belongs to Application and is projected into Feature State.

Use the State suffix for this role. Do not add new ViewModel types that mix UI state with callbacks into controllers. Existing GalleryViewerViewModel and DownloadAllViewModel are migration targets: first separate their state from command execution, then rename/move only when call sites are migrated safely.

### Application

- Owns feature use cases, coordinators, workflow state machines, cancellation semantics, retries, concurrency, pagination, checkpoints, persistence contracts and immutable progress snapshots.
- Does not reference Avalonia, App, SkiaSharp, concrete Infrastructure types or UI controls.
- Exposes commands as methods and progress/state as events or snapshots. It never receives callbacks that directly manipulate controls.
- Does not know about dialogs, control names, focus, selection visuals or UI dispatch.

### Infrastructure

- Implements Application/Core ports for HTTP, providers, SQLite, filesystem, image codecs and caches.
- Does not own product workflow policy or UI state.

## State ownership test

For every mutable field, answer one question:

- Does it describe what the user currently sees or selected? **Feature State / App.**
- Does it describe progress or lifecycle of a product operation that must survive a view refresh or be resumed? **Application coordinator/session.**
- Is it a disposable Avalonia object or view-lifetime token? **Feature Controller / App.**
- Is it durable bytes/rows or an external-system detail? **Infrastructure.**

There must be exactly one authoritative owner. Do not mirror mutable workflow state in the controller and Application; the controller may keep only a transient projection/snapshot for rendering.

## Progress and cancellation

- Application emits immutable progress snapshots with operation/session identity.
- Controller ignores stale snapshots from superseded operations and dispatches accepted snapshots to the UI thread.
- User cancellation is sent to the Application operation/session. View-only cancellation (preview decode, thumbnail bitmap creation, selection debounce) remains in App.
- HTTP progress is measured/reported by the Application workflow through provider-neutral progress contracts. App formats and renders it; it does not own transfer counters or retry decisions.
- Persistence is performed through Application ports implemented by Infrastructure. Controllers never save workflow/session state directly.

## Naming and file organization

- Feature View: presentation contract and controls.
- Feature Controller: event wiring, request mapping, rendering and lifecycle.
- Feature State: view-facing state projection only.
- Application capability coordinator: product workflow.
- Application progress records: immutable progress contracts.
- Infrastructure: adapters and stores.

Do not create a partial controller file merely to move methods. Extract a composed object only when it has a cohesive responsibility, independent state/lifecycle and a testable contract. Avoid a generic base controller, generic event bus, MediatR or another DI framework.

## Migration order

1. **Gallery Download All:** remove command delegates from DownloadAllViewModel; keep it as state projection temporarily, route button events through GalleryController, and make the Application coordinator the only workflow owner.
2. **Gallery viewer:** retain GalleryViewerNavigator / Application media session as workflow owners; make viewer window/controller render state and forward user intent. Separate bitmap/presentation lifetime from sequential session state.
3. **Gallery browser/search:** move provider discovery, HTTP progress aggregation, pagination lifecycle, pause/resume and search cancellation ownership to Application. Controller keeps control event wiring and UI dispatch only.
4. **Gallery thumbnails and tags:** retain Application scheduler/acquisition/tag services; reduce controller fields to view-specific bitmap/collection state and cancellation.
5. **Local Library:** keep the completed loader/filter/sorting/state extraction. Audit tag/duplicate controllers and composition dependencies; do not rewrite already-extracted behavior.
6. Apply the same pattern to Retouch and Compression only after Gallery stabilizes.

## Acceptance criteria

- A feature has one authoritative owner for each mutable state value.
- App controllers contain no HTTP request policy, retry/backoff, workflow persistence or worker scheduling.
- Application workflows can be tested without Avalonia and can run without constructing a view.
- Progress is provider-neutral and delivered as immutable snapshots.
- View disposal cannot silently corrupt or cancel a resumable Application session.
- New feature work follows this document; no third UI style is introduced.
