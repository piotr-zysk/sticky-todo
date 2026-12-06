---
sessionId: session-261104-003754-9ioh
---

# Requirements

### Recommended approach
Build an **Android-only .NET MAUI client**, sharing portable C# logic with the existing Windows app. Keep Windows WPF; do not rewrite it or introduce a backend.

### First-release scope
- A standard, offline-capable Android app with ordered tasks, top/bottom insertion, priorities, optional due dates/times, overdue display, delayed completion with undo, and plain-text notes.
- Google Drive synchronization with Windows using the existing `StickyTodo/sticky-todo.json` schema.
- Mobile equivalents for appearance settings, text scaling, notes autosave, live details indicators, and copying the title plus current note text.
- Touch-friendly list, task editing, note editor, and settings screens. Use scrolling and navigation rather than desktop window sizing and separate floating windows.

Widgets, floating overlays, reminders/notifications, automatic background sync, and Google Play publication are outside the first release. Deliver a signed installable Android build; Play distribution can follow separately.

### Mobile lifecycle differences
Android has no dependable app-close event. Provide explicit foreground sync and visible last-success/error status; do not promise sync when the app is dismissed or killed. Save committed changes immediately, checkpoint editor drafts locally, and attempt forced note saves when leaving the editor or backgrounding. Network failures must never block offline task access.

Windows behavior and existing user data remain compatible. Android stores data in its private app-data directory, not beside the executable.

# Technical Design

### Existing implementation
`StickyTodo.csproj` is a WPF `net10.0-windows` application, currently version `1.6.0`. `MainWindow.xaml.cs` owns task workflows and sync orchestration. `TaskItem.cs` mixes reusable timestamp/due-date rules with WPF timers and editor flags. `Storage.cs` mixes DTOs, task mappings, executable-relative paths, YAML, and recoverable multi-file transactions.

Good extraction candidates are `SyncSnapshot.cs` (`TaskMerge`, `SyncEngine`, `IDriveTransport`) and `DetailsSaveSession.cs`. `GoogleConnection.cs` uses desktop OAuth and Windows DPAPI, so it must not be used directly on Android.

### Shared-core boundaries
- Create a plain `net10.0` core library. Move DTOs, snapshot validation/merge/retry logic, and `DetailsSaveSession` into it, retaining existing namespaces where practical.
- Extract due parsing/formatting, insertion-date inference, and monotonic timestamp rules into portable helpers; keep WPF timer and editing state in `TaskItem`.
- Extract DTO-based YAML/details/archive operations and the existing undo-journal machinery into an instance-based `TaskRepository` with an injected data-root path. Retain `Storage` as the Windows facade, including WPF mappings and existing executable-relative paths.
- Both clients use the same transaction and serialization rules. Save note text and its metadata timestamp together; only update in-memory timestamps after success. Retain completed records as sync tombstones.
- Share the current Drive transport through a separate Google integration library. Decouple its authenticated `DriveService` construction from desktop `UserCredential`; Android supplies an authorization-backed HTTP adapter.
- Android uses a small view-model/service layer for bindings, serialized repository operations, editor sessions, and lifecycle handling. Do not convert the existing WPF application to a new architecture.

### Google authorization: prove this first
Use Android Google authorization with `drive.file`, not desktop credentials import or the desktop browser-loopback flow. Register an Android OAuth client with package name and signing fingerprint in the existing Google Cloud project. Use Android-specific bindings/native interop for Google's `AuthorizationClient`; let Google manage grants and obtain short-lived access tokens when needed. Never embed desktop secrets or copy DPAPI tokens. Protect any sensitive app-managed material with Android Keystore-backed storage and exclude it from backups.

Before implementing the full UI, demonstrate that this Android authorization can read and conditionally update the **existing Windows-created file** under a test account. Shared project configuration alone is not proof of file visibility. If access differs, resolve explicit file authorization before continuing; do not silently create a second dataset or broaden scopes.

Preserve Drive v3 discovery/download and Drive v2 metadata ETags/conditional uploads. Missing ETags and ambiguous duplicates remain errors.

### Compatibility and lifecycle contracts
- Preserve schema version 1, camelCase fields, required-field validation, GUID identity, UTC modification timestamps, and local-wall-clock due values without timezone conversion.
- Later `UpdatedAt` wins the whole record; Google wins ties. Preserve local ordering and append remote-only records. Appearance and ordering remain local.
- Sync commits editors, force-saves notes, archives checked tasks, and loads a validated local snapshot. Block conflicting edits and pause completion timers; upload conditionally with at most three attempts, then apply locally transactionally and record success. Restore UI state in `finally`; keep the existing 30-second timeout.
- Persist pending completion state/deadlines so interruption does not lose a check action; reconcile on resume and finalize immediately during sync. Unchecking before archival cancels completion.
- Keep one notes session per task ID. Preserve autosave throttling, disabled-autosave behavior, retryable failures, clean-only sync replacement, and discard-on-completion. Separate crash-recovery drafts from committed notes so draft checkpoints do not advance `UpdatedAt` or leak into sync.
- Map background/text color, high-priority bolding, text scale, completion delay, and autosave interval to mobile controls. Desktop opacity and row-count/window-size settings remain Windows-only. Appearance preview and Cancel retain their established semantics.

### File layout
- Add `Shared/StickyTodo.Core/`: project, `TaskDto`, sync logic, `DetailsSaveSession`, task rules, and `TaskRepository`.
- Add `Shared/StickyTodo.GoogleDrive/`: shared transport project containing the extracted `GoogleDriveTransport`.
- Add `Mobile/StickyTodo.Android/`: Android-only MAUI project, task/notes/settings pages and view models, draft/lifecycle services, and `Platforms/Android/` authorization integration.
- Modify root `StickyTodo.csproj` to reference shared projects and exclude `Shared/**/*.cs` and `Mobile/**/*.cs` from its recursive compile glob, preserving the existing test exclusion. Remove duplicate root implementations after moving them.
- Modify root `Storage.cs`, `TaskItem.cs`, and `GoogleConnection.cs` only as needed for shared boundaries; retain WPF controls and workflows.
- Extend `Tests/RegressionRunner/` and add a lightweight `Tests/CoreRegressionRunner/` for portable checks without introducing a test framework.
- Update `AGENTS.md`, `GOOGLE-SYNC.md`, and `versionlog.md`; bump the Windows project to `1.7.0` for the compatible feature release and establish the Android display version from the same release version.

### Component flow
```mermaid
graph TD
 W[Windows WPF] --> C[Shared core]
 A[Android MAUI] --> C
 C --> R[Transactional task repository]
 W --> WP[Executable data directory]
 A --> AP[Private app data and drafts]
 R --> WP
 R --> AP
 W --> WA[Desktop Google authorization]
 A --> AA[Android Google authorization]
 WA --> T[Shared Drive transport]
 AA --> T
 C --> T
 T --> D[Google Drive snapshot v1]
```

### Reference documentation
- [Android Google authorization](https://developer.android.com/identity/authorization)
- [Drive per-file authorization](https://developers.google.com/workspace/drive/api/guides/api-specific-auth)

# Testing

### Automated verification
- Continue using the existing custom runner: `dotnet build StickyTodo.csproj` and `dotnet run --project Tests/RegressionRunner/RegressionRunner.csproj`.
- Preserve and extend coverage from `SyncChecks.cs` and `DetailsChecks.cs`: schema validation, timestamp ties, tombstones, transaction recovery, ETag conflicts, three-attempt retries, autosave, failed saves, and clean-session replacement.
- Run portable repository/rules checks against temporary directories. Test shared JSON fixtures, timezone-sensitive due values, insertion defaults, ordering, and drafts not affecting committed snapshots.
- Add Android lifecycle checks for interrupted editing, pending completion restoration, rotation/recreation, offline launch, expired authorization, account switching, and repeated sync taps.

### Device and interoperability checks
- Build the Android target with the .NET 10 MAUI/Android workload; use an emulator/device with Google Play services for authorization checks.
- Check keyboard/focus, touch reordering, scrolling, text scaling, appearance preview/Cancel, note copying, and settings persistence on Android. Recheck affected Windows desktop flows after extraction.
- With a disposable Google account/dataset, sync Windows → Android → Windows; test edits, notes, completion, offline work, and concurrent upload conflicts. Verify both clients address the same remote file and never resurrect completed tasks.

No builds, tests, device flows, or live Google operations were run while preparing this plan. Live checks require Google configuration, signing fingerprints, an authorized test account, and a suitable emulator/device.

# Delivery Steps

###   Step 1: Prove Android authorization against the existing Drive dataset
An Android MAUI shell can authorize a test account and safely exchange a fixture with the Windows-created sync file.
- Add the Android-only project under `Mobile/StickyTodo.Android/` and exclude its sources from root WPF compilation.
- Integrate Android `AuthorizationClient` through bindings/native interop and register debug/release signing identities in the existing Google project.
- Verify existing-file discovery, token renewal, metadata ETags, and conditional-write conflict handling using disposable data.
- Resolve cross-client file permissions before proceeding; never create a parallel dataset as a fallback.

###   Step 2: Extract portable rules, transactional storage, and Drive transport
Windows retains its current behavior while reusable logic builds without WPF dependencies.
- Add the core and Google integration projects under `Shared/`; move DTOs, sync logic, notes sessions, and transport into their appropriate projects.
- Extract portable task rules and a path-injected DTO-based `TaskRepository`, preserving journal recovery and YAML/details/archive formats.
- Keep root `Storage` and `TaskItem` as compatibility adapters; retain Windows paths and desktop authorization.
- Update project references and compile exclusions; run existing Windows regressions and new portable fixture/recovery checks.

###   Step 3: Implement offline Android task management
Android users can create, edit, order, and complete tasks without a Google connection.
- Add task-list and editor pages with mobile bindings to the shared repository and task rules.
- Implement top/bottom insertion defaults, priority, date/time editing, overdue presentation, and touch reordering.
- Implement undoable delayed completion with durable pending state and resume reconciliation.
- Verify restart recovery, local-save failures, due-date edge cases, and list/keyboard behavior on an emulator or device.

###   Step 4: Implement notes, draft recovery, and mobile settings
Android has a resilient notes editor and mobile appearance controls with familiar save semantics.
- Connect shared `DetailsSaveSession` instances to the notes page, autosave scheduling, forced saves, and completion disposal.
- Add private draft checkpoints for interrupted editing without changing committed timestamps or sync snapshots.
- Implement live details indicators and copy-title-plus-current-text behavior.
- Add appearance preview/Cancel, text scaling, priority styling, completion delay, and autosave settings; test rotation, backgrounding, restart, and failed saves.

###   Step 5: Complete cross-client sync and deliver the Android build
The Android client synchronizes real task workflows with Windows and is packaged for installation.
- Connect manual sync, account controls, last-success status, and retryable errors to the shared engine and proven Android authorization adapter.
- Implement editor flush, completion finalization, edit/timer guards, timeout/cancellation, transactional local apply, and success recording.
- Run fake-transport regressions and the Windows–Android interoperability checklist, including concurrent edits and offline recovery.
- Produce a signed installable build with signing secrets kept outside source control.
- Bump the compatible release version to `1.7.0`, append `versionlog.md`, and document Android build/install, authorization, lifecycle differences, and verification in `AGENTS.md` and `GOOGLE-SYNC.md`.