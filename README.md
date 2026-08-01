# MiMallocSharp

> A community-maintained C# translation of [mimalloc](https://github.com/microsoft/mimalloc).

MiMallocSharp brings the mimalloc 2.x allocation paths to managed .NET through
an unsafe, low-level C# implementation. The current synchronization baseline is
official mimalloc `v2.3.2` (`MI_MALLOC_VERSION == 20302`); see
[UPSTREAM.md](UPSTREAM.md) for the exact commit and remaining translation work.

> **Important attribution**  
> This is an independent C# translation/port of the upstream mimalloc project.
> It is not the official mimalloc repository and is not affiliated with or
> endorsed by Microsoft. See [NOTICE.md](NOTICE.md) and the
> [upstream repository](https://github.com/microsoft/mimalloc).

## 项目简介

MiMallocSharp 是 mimalloc 的 C# 翻译/移植项目，目标是在 .NET 中提供
接近原始实现思路的底层内存分配能力。原始 mimalloc 项目地址为：
<https://github.com/microsoft/mimalloc>。

## Features

- C# translation targeting mimalloc v2.3.2 allocation, free, heap, page, segment,
  and OS paths.
- Multi-targeting for `netstandard2.1`, `net8.0`, `net9.0`, and `net10.0`.
- Windows and Unix virtual-memory backends with real reserve, commit, decommit,
  protection, and purge operations.
- Per-slice lazy commit, delayed purge, forced collection, and recommit paths.
- Runtime-correct 32-bit and 64-bit segment/page constants.
- Basic, zeroed, aligned/offset-aligned, reallocated, and heap-scoped APIs.
- Cross-thread free paths.
- Explicit process and thread lifecycle APIs, with automatic process-exit cleanup.
- Unsafe implementation designed for low overhead and predictable allocation behavior.

## Project structure

```text
MiMallocSharp/
├─ src/
│  └─ MiMallocSharp/              # Allocator library source
├─ Directory.Build.props          # Shared compiler settings
├─ MiMallocSharp.sln
├─ LICENSE
├─ NOTICE.md
└─ README.md
```

## Requirements

- .NET SDK 10.0 or later.
- Windows, Linux, or macOS for the full virtual-memory backend. Other .NET
  platforms use the allocation fallback and do not advertise virtual reserve.
- Both 32-bit and 64-bit processes are supported; CI includes a Windows x86 job.
- Unsafe code enabled by the project; callers should treat returned pointers and
  `IntPtr` values as unmanaged resources.

## Build

```powershell
dotnet restore MiMallocSharp.sln
dotnet build MiMallocSharp.sln -c Release
```

## Basic usage

```csharp
using System;
using Mimalloc;

Mi.ProcessInit();

try
{
    IntPtr memory = Mi.Malloc(1024);
    if (memory == IntPtr.Zero)
        throw new OutOfMemoryException();

    try
    {
        // Use the unmanaged block here.
        Console.WriteLine($"Usable size: {Mi.UsableSize(memory)} bytes");
    }
    finally
    {
        Mi.Free(memory);
    }
}
finally
{
    Mi.ProcessDone();
}
```

Available API groups include:

| Group | Examples |
| --- | --- |
| Process and thread lifecycle | `ProcessInit`, `ProcessDone`, `ThreadInit`, `ThreadDone` |
| Allocation | `Malloc`, `MallocN`, `Zalloc`, `Calloc`, `Realloc`, `ReallocN`, `ReZalloc` |
| Alignment | `MallocAligned`, `MallocAlignedAt`, `CallocAligned`, `ReallocAligned` |
| Introspection | `UsableSize`, `GoodSize`, `IsInHeapRegion`, `Version` |
| Heap-scoped allocation | `HeapNew`, `HeapMalloc`, `HeapContains`, `HeapSetDefault`, `HeapDelete` |
| Options | Strongly typed `MiOption` plus compatible string overloads |

Always release memory with the matching `Mi.Free`/heap API and do not use a
pointer after it has been freed.

## Validation

The repository includes executable regression tests for zeroing, overflow,
alignment, aligned realloc, huge descriptor bounds, heap ownership and deletion,
lazy commit/purge and recommit, cross-thread free, thread shutdown with live
allocations, abandoned-segment reclaim, randomized concurrent allocation, and
metadata leaks.

```powershell
dotnet run --project tests/MiMallocSharp.Tests/MiMallocSharp.Tests.csproj -c Release -f net10.0
```

GitHub Actions builds and tests Windows, Linux, and macOS. It also runs a
dedicated Windows x86 job; the library build always compiles the
`netstandard2.1` target.

## Compatibility and scope

The v2.3.2 synchronization is ongoing. Arenas and arena-backed abandoned
transfer, NUMA/huge-OS-page policy, guarded allocations, and the complete
upstream C API are not yet fully translated. Unsupported features remain
disabled or return failure rather than reporting a successful OS operation.

Call `ThreadDone` before an explicitly created native/managed thread exits when
it has used MiMallocSharp. Live pages are detached safely into the subprocess
abandoned OS-segment list and can be reclaimed by allocation, forced collection,
or the optional reclaim-on-free path. Arena-backed abandoned segments remain
part of the pending arena translation.

## Contributing

Issues and pull requests are welcome. When changing allocator internals:

1. Keep the corresponding upstream mimalloc source file in the code comment.
2. Add a reproducible validation case for observable behavior.
3. Run the Release build on every target that is available locally.
4. Include runtime, platform, and configuration context when reporting performance changes.

## License

MiMallocSharp is released under the [MIT License](LICENSE). The project is a
C# translation/port of the upstream [mimalloc](https://github.com/microsoft/mimalloc)
project; see [NOTICE.md](NOTICE.md) for attribution and project-status details.
