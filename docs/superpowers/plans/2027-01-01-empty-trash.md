# Empty Trash Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Add a protected, cross-platform command that empties the current user's system recycle bin/trash and reports completion, partial failure, or cancellation.

**Architecture:** Add a `TrashCleaner` facade with a Windows Shell backend and a Unix directory backend. The Unix backend resolves only standard current-user trash roots and deletes their contents without following links; Windows delegates to `SHEmptyRecycleBin` for all volumes. A dedicated confirmation dialog and `MainViewModel` command gate the operation and surface its result.

**Tech Stack:** .NET 10, Avalonia 12, AtomUI 6.2.12, xUnit, Windows Shell P/Invoke.

## Global Constraints

- Windows 清空所有磁盘卷的回收站。
- macOS/Linux 清理当前用户在主目录及当前可访问挂载卷上的标准废纸篓；不触及其他用户的废纸篓。
- 不在确认前遍历废纸篓或统计条目/体积，避免对数千万条目进行预扫描。
- 必须输入“清空回收站”才能解锁执行。
- 遍历和删除不得跟随符号链接，也不得删除废纸篓根目录、其他用户内容或普通目录。
- Windows Shell 清空不可取消；macOS/Linux 可在条目之间取消，取消会保留已经完成的删除并报告部分清理。
- 不按条目记录海量日志；部分失败显示可读原因，运行日志只记录汇总和有限错误明细。
- 不改变现有扫描保护规则、普通文件清理模式或“打开回收站”的行为。

---

## File Structure

- Create `Models/TrashCleanupReport.cs`: immutable failure details and operation outcome.
- Create `Services/TrashCleaner.cs`: public entry point and platform-backend selection.
- Create `Services/TrashLocationResolver.cs`: resolve current-user trash roots for home and mounted volumes.
- Create `Services/DirectoryTrashBackend.cs`: enumerate/delete Unix trash contents, preserving roots and not following links.
- Create `Services/WindowsTrashBackend.cs`: wrap `SHEmptyRecycleBinW` and report its HRESULT.
- Create `Properties/AssemblyInfo.cs`: expose internals to the focused test assembly.
- Create `DiskClean.Tests/DiskClean.Tests.csproj` and focused service/view-model tests.
- Modify `DiskClean.slnx`: include the test project.
- Modify `DiskClean.csproj`: exclude nested test sources from the app's default compile glob.
- Create `Views/ConfirmTrashCleanupViewModel.cs`, `Views/ConfirmTrashCleanupWindow.axaml`, and `Views/ConfirmTrashCleanupWindow.axaml.cs`: the explicit irreversible-operation confirmation.
- Modify `ViewModels/MainViewModel.cs`: add the async command, status/log handling, confirmation callback, and platform-aware cancellation.
- Modify `MainWindow.axaml`: add a distinct clear-trash button beside the existing open-trash action.
- Modify `MainWindow.axaml.cs`: inject the confirmation-window callback.
- Modify `README.md`: document scope, irreversibility, and platform-specific cancellation.

## Task 1: Establish Test Project and Backend Contracts

**Files:**
- Create: `DiskClean.Tests/DiskClean.Tests.csproj`
- Create: `DiskClean.Tests/Services/DirectoryTrashBackendTests.cs`
- Create: `Properties/AssemblyInfo.cs`
- Modify: `DiskClean.slnx`
- Modify: `DiskClean.csproj`
- Create: `Models/TrashCleanupReport.cs`
- Create: `Services/TrashCleaner.cs`

**Interfaces:**
- `TrashCleanupFailure(string Location, string Reason)` identifies a failed trash root or entry without requiring successful-path logging.
- `TrashCleanupReport(int LocationCount, bool Cancelled, IReadOnlyList<TrashCleanupFailure> Failures)` exposes `Succeeded`, `HasLocations`, `CompletedLocationCount`, `DeletedEntryCount`, `HasPartialSuccess`, and `FailedCompletely` so the UI distinguishes total from partial failure.
- `ITrashBackend.SupportsCancellation` tells the UI whether the current platform can cancel; `EmptyAsync(CancellationToken)` returns a `TrashCleanupReport`.
- `TrashCleaner.EmptyAsync(CancellationToken)` delegates to the platform backend; `TrashCleaner.SupportsCancellation` forwards the backend capability.
- `Properties/AssemblyInfo.cs` grants `InternalsVisibleTo("DiskClean.Tests")` for testing internal platform adapters without exposing them as application APIs.

- [ ] **Step 1: Create the test project and solution reference**

Run:

```powershell
dotnet new xunit -n DiskClean.Tests -f net10.0
dotnet sln DiskClean.slnx add DiskClean.Tests\DiskClean.Tests.csproj
dotnet add DiskClean.Tests\DiskClean.Tests.csproj reference DiskClean.csproj
```

Remove the generated `DiskClean.Tests\UnitTest1.cs` template file before adding the focused tests. Expected: `DiskClean.Tests` targets `net10.0`, references `DiskClean.csproj`, and appears in `DiskClean.slnx`.
The application project must not compile test sources; add this item group to `DiskClean.csproj`:

```xml
<ItemGroup>
  <Compile Remove="DiskClean.Tests\**\*.cs" />
</ItemGroup>
```

- [ ] **Step 2: Add focused failing contract tests**

Add this report test to `DiskClean.Tests/Services/DirectoryTrashBackendTests.cs`:

```csharp
using DiskClean.Models;

namespace DiskClean.Tests.Services;

public sealed class DirectoryTrashBackendTests
{
    [Fact]
    public void ReportWithFailuresIsNotSuccessful()
    {
        var report = new TrashCleanupReport(
            1,
            false,
            [new TrashCleanupFailure("trash-root", "access denied")]);

        Assert.False(report.Succeeded);
        Assert.True(report.HasLocations);
    }
}
```

- [ ] **Step 3: Run tests and verify they fail for missing contracts**

Run: `dotnet test DiskClean.Tests\DiskClean.Tests.csproj -c Release`

Expected: compilation fails because `TrashCleanupReport` and `TrashCleanupFailure` are not implemented yet. Do not weaken the tests to make the empty project pass.

- [ ] **Step 4: Add the report model, backend interface, facade, and test visibility**

Create `Models/TrashCleanupReport.cs`:

```csharp
namespace DiskClean.Models;

public sealed record TrashCleanupFailure(string Location, string Reason);

public sealed record TrashCleanupReport(
    int LocationCount,
    bool Cancelled,
    IReadOnlyList<TrashCleanupFailure> Failures)
{
    public bool Succeeded => !Cancelled && Failures.Count == 0;
    public bool HasLocations => LocationCount > 0;
    public int CompletedLocationCount { get; init; }
    public long DeletedEntryCount { get; init; }
    public bool HasPartialSuccess =>
        Failures.Count > 0 && (CompletedLocationCount > 0 || DeletedEntryCount > 0);
    public bool FailedCompletely => Failures.Count > 0 && !HasPartialSuccess;
}
```

Create `Services/TrashCleaner.cs` with the internal backend contract and a public facade:

```csharp
internal interface ITrashBackend
{
    bool SupportsCancellation { get; }
    Task<TrashCleanupReport> EmptyAsync(CancellationToken cancellationToken);
}

public sealed class TrashCleaner
{
    private readonly ITrashBackend _backend;

    internal TrashCleaner(ITrashBackend backend) => _backend = backend;

    public bool SupportsCancellation => _backend.SupportsCancellation;

    public Task<TrashCleanupReport> EmptyAsync(CancellationToken cancellationToken) =>
        _backend.EmptyAsync(cancellationToken);
}
```

Create `Properties/AssemblyInfo.cs` containing:

```csharp
using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("DiskClean.Tests")]
```

- [ ] **Step 5: Re-run the contract tests**

Run: `dotnet test DiskClean.Tests\DiskClean.Tests.csproj -c Release --filter FullyQualifiedName~ReportWithFailuresIsNotSuccessful`

Expected: the report contract test passes. The confirmation test is intentionally not run until its view model is implemented in Task 4.

- [ ] **Step 6: Commit the test foundation and contracts**

```powershell
git add DiskClean.Tests DiskClean.slnx DiskClean.csproj Properties/AssemblyInfo.cs Models/TrashCleanupReport.cs Services/TrashCleaner.cs
git commit -m "test: establish empty-trash contracts" -m "Co-authored-by: Copilot <223556219+Copilot@users.noreply.github.com>"
```

## Task 2: Resolve and Empty Unix Trash Roots

**Files:**
- Create: `Services/TrashLocationResolver.cs`
- Create: `Services/DirectoryTrashBackend.cs`
- Create: `DiskClean.Tests/Services/TrashLocationResolverTests.cs`
- Modify: `DiskClean.Tests/Services/DirectoryTrashBackendTests.cs`
- Modify: `Services/TrashCleaner.cs`

**Interfaces:**
- `TrashLocationResolver.ResolveUnix(bool isMac, string homeDirectory, string? xdgDataHome, uint userId, IEnumerable<string> mountedRoots)` returns distinct standard trash roots for the current user.
- macOS roots are `~/.Trash` and `<mounted-root>/.Trashes/<uid>`.
- Linux candidate roots are `$XDG_DATA_HOME/Trash` (or `~/.local/share/Trash`) and each mounted root's `.Trash/<uid>` and `.Trash-<uid>`; the backend ignores missing candidates and reports access errors for existing ones.
- `DirectoryTrashBackend` implements `ITrashBackend`, reports `SupportsCancellation == true`, and returns per-location failures rather than hiding access/deletion errors.
- `DirectoryTrashBackend(IReadOnlyList<string> roots, ITrashFileSystem fileSystem)` receives only resolved trash roots.
- `ITrashFileSystem` exposes `IEnumerable<string> EnumerateEntries(string directory)`, `FileAttributes GetAttributes(string path)`, `void DeleteFile(string path)`, and `void DeleteDirectory(string path)`; tests can force a deletion failure and deterministic cancellation without touching the host trash.
- The Unix report counts completed roots and successfully deleted entries during the same pass; it never performs a pre-scan.

- [ ] **Step 1: Write resolver tests for home and mounted-volume scope**

Add to `DiskClean.Tests/Services/TrashLocationResolverTests.cs`:

```csharp
using DiskClean.Services;

namespace DiskClean.Tests.Services;

public sealed class TrashLocationResolverTests
{
    [Fact]
    public void ResolveMacIncludesOnlyTheCurrentUserTrashRoots()
    {
        var roots = TrashLocationResolver.ResolveUnix(
            isMac: true,
            homeDirectory: Path.Combine(Path.GetTempPath(), "home", "test"),
            xdgDataHome: null,
            userId: 501,
            mountedRoots:
            [
                Path.Combine(Path.GetTempPath(), "volume-d"),
                Path.Combine(Path.GetTempPath(), "volume-e")
            ]);

        Assert.Contains(Path.Combine(Path.GetTempPath(), "home", "test", ".Trash"), roots);
        Assert.Contains(Path.Combine(Path.GetTempPath(), "volume-d", ".Trashes", "501"), roots);
        Assert.Contains(Path.Combine(Path.GetTempPath(), "volume-e", ".Trashes", "501"), roots);
        Assert.DoesNotContain(roots, path => path.Contains("502", StringComparison.Ordinal));
    }

    [Fact]
    public void ResolveLinuxUsesXdgHomeAndCurrentUserVolumeTrash()
    {
        var roots = TrashLocationResolver.ResolveUnix(
            isMac: false,
            homeDirectory: "/home/test",
            xdgDataHome: "/data/test",
            userId: 1000,
            mountedRoots: ["/mnt/disk"]);

        Assert.Contains(Path.Combine("/data/test", "Trash"), roots);
        Assert.Contains(Path.Combine("/mnt/disk", ".Trash", "1000"), roots);
        Assert.Contains(Path.Combine("/mnt/disk", ".Trash-1000"), roots);
    }
}
```

- [ ] **Step 2: Run the resolver tests and confirm the missing resolver**

Run: `dotnet test DiskClean.Tests\DiskClean.Tests.csproj -c Release --filter FullyQualifiedName~TrashLocationResolverTests`

Expected: FAIL because `TrashLocationResolver` does not exist.

- [ ] **Step 3: Implement Unix trash-root resolution**

Implement `TrashLocationResolver.ResolveUnix` with the signature above. Use `DriveInfo.GetDrives()` in production to obtain mounted roots, filter roots that are not currently ready, and obtain the Unix effective user ID through a small `libc` P/Invoke. Use `XDG_DATA_HOME` only when non-empty; otherwise use `Path.Combine(homeDirectory, ".local", "share")`. Normalize and de-duplicate paths using the platform-appropriate comparer. Keep this resolver internal and never infer a trash root from scan results.

- [ ] **Step 4: Re-run resolver tests**

Run: `dotnet test DiskClean.Tests\DiskClean.Tests.csproj -c Release --filter FullyQualifiedName~TrashLocationResolverTests`

Expected: PASS for both home-trash and mounted-volume user scoping.

- [ ] **Step 5: Add filesystem-backend tests**

Add this real-filesystem test to `DirectoryTrashBackendTests`; the backend receives only the test trash root, never the machine's actual trash:

```csharp
[Fact]
public async Task EmptyAsync_RemovesContentsAndPreservesTrashRoot()
{
    var sandbox = Directory.CreateTempSubdirectory("DiskClean.Tests-");
    try
    {
        var root = Path.Combine(sandbox.FullName, "trash");
        var nested = Path.Combine(root, "files", "nested");
        Directory.CreateDirectory(nested);
        await File.WriteAllTextAsync(Path.Combine(nested, "item.txt"), "data");
        await File.WriteAllTextAsync(Path.Combine(root, "sibling.txt"), "sibling");

        var backend = new DirectoryTrashBackend([root], new SystemTrashFileSystem());
        var report = await backend.EmptyAsync(CancellationToken.None);

        Assert.True(report.Succeeded);
        Assert.True(Directory.Exists(root));
        Assert.Empty(Directory.EnumerateFileSystemEntries(root));
    }
    finally
    {
        Directory.Delete(sandbox.FullName, recursive: true);
    }
}
```
- Inject an `ITrashFileSystem` that throws `UnauthorizedAccessException` for one file; assert the report is not successful and identifies that path while the backend continues to another sibling.
- Inject an enumerator that cancels the supplied `CancellationTokenSource` after one successful delete; assert `Cancelled` is true and `Succeeded` is false.
- Represent a directory reparse point in the fake filesystem; assert the backend deletes the link itself and never enumerates its target.

- [ ] **Step 6: Run backend tests and confirm they fail before implementation**

Run: `dotnet test DiskClean.Tests\DiskClean.Tests.csproj -c Release --filter FullyQualifiedName~DirectoryTrashBackendTests`

Expected: FAIL because `DirectoryTrashBackend` and its filesystem contract are not implemented.

- [ ] **Step 7: Implement safe, streaming directory cleanup**

Implement an `ITrashFileSystem` adapter over `Directory.EnumerateFileSystemEntries`, `File.GetAttributes`, `File.Delete`, and non-recursive `Directory.Delete`. `DirectoryTrashBackend` must:

1. Process only resolved trash roots and preserve every root directory. Inspect each root's attributes before enumeration; report and skip a root that is itself a reparse point.
2. Stream entries rather than materializing all children, checking cancellation between entries.
3. Inspect `FileAttributes.ReparsePoint`; delete a link itself and never recurse through it.
4. Remove ordinary directories only after their children are removed.
5. Catch `IOException`, `UnauthorizedAccessException`, and `NotSupportedException` per location/entry, add a `TrashCleanupFailure`, and continue with independent siblings.
6. Return `Cancelled=true` with accumulated failures when cancellation is requested; do not convert cancellation into success.
7. Run filesystem traversal off the UI thread.
8. Populate `CompletedLocationCount` and `DeletedEntryCount` as entries/roots succeed, allowing a failed operation with no progress to be distinguished from a partial clear.

- [ ] **Step 8: Run Unix backend tests**

Run: `dotnet test DiskClean.Tests\DiskClean.Tests.csproj -c Release --filter FullyQualifiedName~DirectoryTrashBackendTests`

Expected: PASS for root preservation, recursive deletion, no-follow links, failure continuation, and partial cancellation.

- [ ] **Step 9: Commit the Unix backend**

```powershell
git add Services/TrashLocationResolver.cs Services/DirectoryTrashBackend.cs Services/TrashCleaner.cs DiskClean.Tests
git commit -m "feat: clear current-user Unix trash" -m "Co-authored-by: Copilot <223556219+Copilot@users.noreply.github.com>"
```

## Task 3: Add the Windows Shell Backend

**Files:**
- Create: `Services/WindowsTrashBackend.cs`
- Modify: `Services/TrashCleaner.cs`
- Create: `DiskClean.Tests/Services/WindowsTrashBackendTests.cs`

**Interfaces:**
- `IWindowsRecycleBinApi.EmptyAll(string? rootPath, uint flags)` returns the Shell HRESULT; passing `null` for `rootPath` addresses every volume.
- `WindowsTrashBackend(IWindowsRecycleBinApi api)` accepts the native adapter; production construction supplies the P/Invoke implementation and tests supply a fake.
- `WindowsTrashBackend` implements `ITrashBackend`, reports `SupportsCancellation == false`, and runs the synchronous Shell call on a worker thread.
- The production adapter calls `SHEmptyRecycleBinW`; tests inject a fake adapter and never purge the developer's real recycle bin.

- [ ] **Step 1: Write Windows adapter contract tests**

Add this success-path test with a recording fake `IWindowsRecycleBinApi`; add a second test with `Result = unchecked((int)0x80070005)` that asserts a failure detail contains `0x80070005`:

```csharp
[Fact]
public async Task EmptyAsync_UsesShellForEveryVolumeWithoutPromptOrSound()
{
    var api = new RecordingRecycleBinApi(result: 0);
    var backend = new WindowsTrashBackend(api);

    var report = await backend.EmptyAsync(CancellationToken.None);

    Assert.True(report.Succeeded);
    Assert.Equal(1, api.Calls);
    Assert.Null(api.RootPath);
    Assert.Equal(
        WindowsTrashBackend.SherbNoConfirmation | WindowsTrashBackend.SherbNoSound,
        api.Flags);
}
```

`RecordingRecycleBinApi` implements `IWindowsRecycleBinApi`, stores `Calls`, `RootPath`, and `Flags`, and returns its constructor-supplied `Result`. Also assert:

- A successful HRESULT invokes `EmptyAll(null, SHERB_NOCONFIRMATION | SHERB_NOSOUND)` exactly once.
- A failing HRESULT produces a `TrashCleanupFailure` containing the hexadecimal HRESULT and returns `Succeeded == false`.
- A failing HRESULT with no successful locations/entries returns `FailedCompletely == true`.
- `SupportsCancellation` is false and no actual P/Invoke is made.

- [ ] **Step 2: Run the Windows backend tests and confirm failure**

Run: `dotnet test DiskClean.Tests\DiskClean.Tests.csproj -c Release --filter FullyQualifiedName~WindowsTrashBackendTests`

Expected: FAIL because `WindowsTrashBackend` and `IWindowsRecycleBinApi` do not exist.

- [ ] **Step 3: Implement Shell API wrapper and backend**

Declare `SHEmptyRecycleBinW` in `WindowsTrashBackend.cs` with Unicode marshalling and the signature `int SHEmptyRecycleBinW(IntPtr hwnd, string? rootPath, uint flags)`. Define `SherbNoConfirmation = 0x1` and `SherbNoSound = 0x4`; pass `IntPtr.Zero`, `null`, and their bitwise OR so Shell handles every volume without a second confirmation or sound. Treat non-negative HRESULTs as success. Preserve a negative HRESULT in readable error details; do not silently treat a failure as success.

Implement the backend so the synchronous P/Invoke runs via `Task.Run` and returns one location result representing the all-volumes operation. Do not inspect `$RECYCLE.BIN`, enumerate file counts, or claim Windows cancellation.

- [ ] **Step 4: Select the backend in `TrashCleaner`**

Add a production constructor that chooses `WindowsTrashBackend` on Windows and the Unix directory backend on macOS/Linux. Keep the internal constructor accepting `ITrashBackend` for tests. Reject unsupported operating systems with an explicit exception that the UI can log and display.

- [ ] **Step 5: Run Windows backend tests**

Run: `dotnet test DiskClean.Tests\DiskClean.Tests.csproj -c Release --filter FullyQualifiedName~WindowsTrashBackendTests`

Expected: PASS; the test fake records a null root and the required flags, with no Shell call on the host.

- [ ] **Step 6: Commit the Windows backend**

```powershell
git add Services/WindowsTrashBackend.cs Services/TrashCleaner.cs DiskClean.Tests/Services/WindowsTrashBackendTests.cs
git commit -m "feat: clear all Windows recycle-bin volumes" -m "Co-authored-by: Copilot <223556219+Copilot@users.noreply.github.com>"
```

## Task 4: Add Confirmation UI and Main-Window Command

**Files:**
- Create: `Views/ConfirmTrashCleanupViewModel.cs`
- Create: `Views/ConfirmTrashCleanupWindow.axaml`
- Create: `Views/ConfirmTrashCleanupWindow.axaml.cs`
- Modify: `ViewModels/MainViewModel.cs`
- Modify: `MainWindow.axaml`
- Modify: `MainWindow.axaml.cs`
- Create: `DiskClean.Tests/Views/ConfirmTrashCleanupViewModelTests.cs`
- Modify: `Models/TrashCleanupReport.cs`
- Modify: `Services/DirectoryTrashBackend.cs`
- Modify: `DiskClean.Tests/Services/DirectoryTrashBackendTests.cs`
- Modify: `DiskClean.Tests/Services/WindowsTrashBackendTests.cs`

**Interfaces:**
- `ConfirmTrashCleanupViewModel(bool isWindows)` exposes `RequiredWord == "清空回收站"`, `ConfirmText`, `CanConfirm`, and warning text naming all Windows volumes or current-user Unix trash locations.
- `MainViewModel.EmptyTrashCommand` is enabled only while the app is otherwise idle.
- `MainViewModel.ConfirmTrashCleanupAsync` is injected by `MainWindow` and returns false on dialog cancel/close.
- `CancelCommand` retains scan cancellation and additionally cancels Unix trash cleanup only; it is disabled during Windows Shell cleanup.

- [ ] **Step 1: Write the confirmation-view-model contract test**

Create `ConfirmTrashCleanupViewModelTests.cs` with this test:

```csharp
[Fact]
public void ConfirmationRequiresExactPhrase()
{
    var viewModel = new ConfirmTrashCleanupViewModel(isWindows: true);

    Assert.False(viewModel.CanConfirm);
    viewModel.ConfirmText = "清空";
    Assert.False(viewModel.CanConfirm);
    viewModel.ConfirmText = "清空回收站 ";
    Assert.True(viewModel.CanConfirm);
    Assert.Equal("清空回收站", viewModel.RequiredWord);
}
```

- [ ] **Step 2: Run confirmation tests to verify they fail**

Run: `dotnet test DiskClean.Tests\DiskClean.Tests.csproj -c Release --filter FullyQualifiedName~ConfirmTrashCleanupViewModelTests`

Expected: FAIL because the confirmation view model is not implemented.

- [ ] **Step 3: Implement the dedicated confirmation view model and dialog**

Create a view model following `Views/ConfirmViewModel.cs`: derive from `ViewModelBase`, expose `RequiredWord`, notify `CanConfirm` and status text when `ConfirmText` changes, and keep the destructive action disabled until the trimmed text equals `清空回收站`. The dialog must describe irreversibility and exact platform scope, with separate cancel and destructive confirm actions. Follow `ConfirmCleanupWindow.axaml.cs` by setting the confirm button's enabled state directly and updating it on `PropertyChanged` for AOT reliability.

- [ ] **Step 4: Re-run confirmation tests**

Run: `dotnet test DiskClean.Tests\DiskClean.Tests.csproj -c Release --filter FullyQualifiedName~ConfirmTrashCleanupViewModelTests`

Expected: PASS for empty, incorrect, and exact confirmation input.

- [ ] **Step 5: Add command, platform-aware cancellation, and feedback**

In `MainViewModel`, add `EmptyTrashCommand`, `ConfirmTrashCleanupAsync`, and a dedicated cancellation token source for the Unix operation. After confirmation, set `IsBusy`, update `StatusText`/`ProgressText`, and invoke `new TrashCleaner().EmptyAsync(token)`; always dispose/reset the token source and restore `IsBusy` in `finally`.

Handle outcomes distinctly: no locations found, complete success, partial failures (`HasPartialSuccess`), total failure (`FailedCompletely`), user cancellation, and thrown exception. Write one summary log and at most the first 20 failure details. Do not log successful per-entry paths. Update `CancelCommand` so scan behavior is unchanged, Unix trash cleanup can cancel between entries, and Windows cleanup cannot be canceled. Keep the Windows UI responsive while the Shell call runs.

- [ ] **Step 6: Wire the confirmation callback and add the separate action**

In `MainWindow.axaml.cs`, inject `ConfirmTrashCleanupAsync` using `ConfirmTrashCleanupWindow.ShowDialog<bool>(this)` and log/display an explicit failure if dialog creation throws. Add a distinct “清空回收站” button in the existing bottom action bar, separate from `OpenRecycleBinCommand`, and bind it to `EmptyTrashCommand`. Bind command availability to `!IsBusy`; do not alter the existing open-trash button.

- [ ] **Step 7: Build the app and tests**

Run:

```powershell
dotnet build DiskClean.slnx -c Release
dotnet test DiskClean.slnx -c Release
```

Expected: both commands exit 0; the app build compiles the new XAML, and the test run executes a non-zero number of tests.

- [ ] **Step 8: Commit the confirmation and UI**

```powershell
git add Views/ConfirmTrashCleanupViewModel.cs Views/ConfirmTrashCleanupWindow.axaml Views/ConfirmTrashCleanupWindow.axaml.cs ViewModels/MainViewModel.cs MainWindow.axaml MainWindow.axaml.cs Models/TrashCleanupReport.cs Services/DirectoryTrashBackend.cs DiskClean.Tests
git commit -m "feat: add confirmed empty-trash action" -m "Co-authored-by: Copilot <223556219+Copilot@users.noreply.github.com>"
```

## Task 5: Document the Feature and Run Final Validation

**Files:**
- Modify: `README.md`

- [ ] **Step 1: Document behavior and safety**

Add a feature bullet explaining that emptying the trash is irreversible and distinct from moving selected files into the recycle bin. Document Windows all-volume scope, current-user Unix trash scope, confirmation phrase, platform cancellation difference, and that no pre-clear size/count scan is performed.

- [ ] **Step 2: Run focused tests and release build**

Run:

```powershell
dotnet test DiskClean.slnx -c Release
dotnet build DiskClean.slnx -c Release
```

Expected: both commands exit 0, the test count is non-zero, and XAML compilation succeeds.

- [ ] **Step 3: Commit documentation**

```powershell
git add README.md
git commit -m "docs: document empty-trash behavior" -m "Co-authored-by: Copilot <223556219+Copilot@users.noreply.github.com>"
```
