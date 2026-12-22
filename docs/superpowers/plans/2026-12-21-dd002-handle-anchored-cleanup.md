# DD-002 Handle-Anchored Cleanup Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Keep session and partial-file cleanup confined to directory objects pinned by handles on Linux and Windows, including during path and symlink/reparse substitution.

**Architecture:** Add one internal cross-platform anchored-directory abstraction. Linux resolves components without following links and uses descriptor-relative file operations; Windows resolves components with native relative opens, enumerates by directory handle, and marks exact opened entries for deletion. Integrate the abstraction into session creation/cleanup and partial-store operations, with fail-closed behavior and no recursive delete.

**Tech Stack:** C#, .NET 11, P/Invoke to libc on Linux and ntdll/kernel32 on Windows, xUnit.

**Spec:** [2026-12-21-dd002-handle-anchored-cleanup.md](docs/superpowers/specs/2026-12-21-dd002-handle-anchored-cleanup.md)

## Global Constraints

- Work only on `feature/cross-platform-core`; do not modify `main`.
- Preserve DD-001 Content-Length checks and cleanup behavior.
- Resume data stays limited to the current app session.
- Never recursively delete an unverified directory; unknown types or failed identity checks fail closed.
- Do not silently skip Windows link/reparse tests.
- Do not push or merge.

## Review Focus

- Link substitution after opening the private root: test that the pinned root’s outside symlink replacement target remains unchanged.
- Child directory replaced by a symlink/reparse point before open: test open fails closed and never reaches target.
- Entry replaced during cleanup: test operations use the opened entry/parent handles, not a re-resolved absolute path.
- Partial data or metadata link/reparse point: test reads/writes/deletes refuse or unlink the link without opening its target.
- Interrupted/unknown-entry cleanup: test no recursive traversal and retryable residue; test an identity/open failure leaves the entry untouched.

---

### Task 1: Anchored directory primitives

**Files:**
- Create: `src/DarkDownloader.Core/Storage/AnchoredDirectory.cs`
- Create: `src/DarkDownloader.Core/Properties/AssemblyInfo.cs` (`InternalsVisibleTo` for the test assembly)
- Create: `tests/DarkDownloader.Core.Tests/AnchoredDirectoryTests.cs`

**Interfaces:**
- Produces `internal sealed class AnchoredDirectory : IDisposable` with `Open(string path)`, `OpenDirectory(string name)`, `CreateDirectory(string name)`, `OpenFile(string name, FileMode mode, FileAccess access, FileShare share, FileOptions options)`, `EnumerateEntries()`, `DeleteFile(string name)`, `DeleteDirectory(string name)`, and `MoveFile(string sourceName, string destinationName, bool overwrite)`.
- Every name parameter must be one non-rooted path component; reject separators, `.` and `..`.
- Linux implementations use `openat(O_DIRECTORY|O_NOFOLLOW|O_CLOEXEC)`, `mkdirat`, `fdopendir/readdir`, `openat(O_NOFOLLOW)`, `unlinkat`, and `renameat` relative to retained handles.
- Windows implementations walk from the volume root with `NtCreateFile(RootDirectory, FILE_OPEN_REPARSE_POINT, OBJ_DONT_REPARSE)`, enumerate by directory handle, open each child relative to its handle, and delete the exact opened handle through `SetFileInformationByHandle(FileDispositionInfo)`; unsupported or unrecognized results throw without deleting.

- [ ] **Step 1: Write failing primitive tests** for symlink-to-file deletion preserving target, symlink child open rejection, parent path swapped after handle open, and unknown/unopenable entry fail-closed.
- [ ] **Step 2: Run the tests on Linux and confirm expected failures** before implementation.
- [ ] **Step 3: Implement `AnchoredDirectory`** and the platform-specific native operations; do not use path-string fallback for security-sensitive operations.
- [ ] **Step 4: Run primitive tests and confirm they pass**; run the full Core test project to catch regressions.
- [ ] **Step 5: Commit** the primitive and its tests as `Add handle-anchored filesystem operations`.

### Task 2: Session and partial-store integration

**Files:**
- Modify: `src/DarkDownloader.Core/Storage/SessionDirectoryLease.cs`
- Modify: `src/DarkDownloader.Core/Downloads/PartialDownloadStore.cs`
- Modify: `src/DarkDownloader.App/DownloadRuntime.cs`
- Modify: `tests/DarkDownloader.Core.Tests/SessionDirectoryLeaseTests.cs`
- Modify: `tests/DarkDownloader.Core.Tests/PartialDownloadStoreTests.cs`

**Interfaces:**
- Consumes `AnchoredDirectory` from Task 1.
- `SessionDirectoryLease` retains handles for sessions root and its own session; `Dispose` closes the marker lock and uses relative delete operations, removing only flat files/links and removing directories non-recursively.
- `PartialDownloadStore` retains/disposes its root handle; create/open/append/metadata temp-rename/delete operations are relative to that handle and no-follow. It implements `IDisposable`.
- `DownloadRuntime.Dispose()` disposes transport, then `PartialStore`, then the session lease.

- [ ] **Step 1: Add failing integration tests** for session-root symlink, nested link, `Dispose` with a link, session parent swapped to an outside symlink during cleanup, partial filename replaced by file and directory symlink, reparse-point behavior on Windows, interrupted cleanup, and an entry whose identity cannot be opened.
- [ ] **Step 2: Run targeted Linux tests and confirm they fail for the path-based implementation.** On Windows, tests must attempt actual symlink/junction creation and fail with an explicit permission/setup error rather than returning success without exercising the case.
- [ ] **Step 3: Migrate session lifecycle and partial-store filesystem operations** to anchored handles; preserve exclusive session/request locks and current-session resume lifecycle.
- [ ] **Step 4: Run targeted tests on Linux and verify expected outputs remain unchanged outside the authorized roots.**
- [ ] **Step 5: Run full solution tests and Release build on Linux; run the same tests/build on Windows CI when available.**
- [ ] **Step 6: Commit** integration and tests as `Harden cleanup against concurrent path replacement`.

### Closing verification

- Run `dotnet restore DarkDownloader.sln`.
- Run `dotnet test DarkDownloader.sln --configuration Release`.
- Run `dotnet build DarkDownloader.sln --configuration Release`.
- Inspect `git diff --check`, full diff, status, branch, and resulting commits.
- Do not claim DD-002 fully verified unless the Windows native path is executed on a Windows runner; report any unavailable platform validation explicitly.

## Execution status — Linux-first validation (2026-12-22)

- Linux is the active development and CI target. The latest Ubuntu run completed the Release build and passed all 143 Core tests and both App tests.
- Windows execution is intentionally deferred for productivity; Windows code and tests remain in the repository and have not been declared verified.
- The CI matrix is temporarily restricted to `ubuntu-latest`. Restore `windows-latest` when the dedicated Windows follow-up begins.
- DD-002 is validated on Linux only. Do not mark the overall plan complete until the Windows native implementation and link/reparse tests have been executed on a Windows runner.
