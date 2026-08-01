# Upstream synchronization

MiMallocSharp targets the stable mimalloc 2.x line.

- Upstream release: `v2.3.2`
- Upstream commit: `02a2f5df9d7d46d30263b83832eebeeab62dc5fe`
- Upstream release date: 2026-04-29
- Version encoding: `20302`

The allocator is a managed translation, not a binary binding. Every behavioral
change should be compared with the corresponding file under the upstream
`include/mimalloc` or `src` directory and covered by a regression test.

## Current synchronization status

- Public allocation, zeroing, reallocation, alignment, heap and option paths:
  synchronization in progress.
- Windows and Unix virtual-memory primitives: translated.
- Pointer-width-dependent v2 constants: translated.
- Per-slice commit/purge masks, delayed purge, forced collection and recommit:
  translated and covered on Windows x64/x86.
- Thread-exit transfer and reclamation for OS-backed abandoned segments:
  translated; arena-backed abandoned bitmaps remain pending.
- Arenas: not yet fully synchronized with v2.3.2.
- Guarded allocation, huge pages and NUMA policy: not yet fully synchronized.

Unsupported features must return a failure result or remain disabled; they
must not report success without performing the requested OS operation.
