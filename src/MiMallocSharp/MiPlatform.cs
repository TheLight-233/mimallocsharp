// Platform abstraction layer for mimalloc C# port.
// Cross-platform: Windows + Linux + macOS + Unity (IL2CPP / Mono).
//
// ── Memory allocation ──────────────────────────────────────────────────────
//   .NET 6+ :  NativeMemory.AlignedAlloc  (zero overhead, cache-line aligned)
//   older   :  Marshal.AllocHGlobal + manual alignment header
//
// ── Platform detection ─────────────────────────────────────────────────────
//   NO #if _WINDOWS / _UNIX  — those are NOT valid C# preprocessor symbols.
//   We use RuntimeInformation.IsOSPlatform() at runtime for everything
//   that is truly platform-specific (P/Invoke into kernel32 / libc).
//
using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Mimalloc
{
    internal static unsafe class MiPlatform
    {
        // ===================================================================
        // Platform detection (evaluated once at static init, then cached)
        // ===================================================================
        private static readonly bool _isWindows =
            RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
        private static readonly bool _isLinux =
            RuntimeInformation.IsOSPlatform(OSPlatform.Linux);
        private static readonly bool _isMacOS =
            RuntimeInformation.IsOSPlatform(OSPlatform.OSX);

        // ===================================================================
        // P/Invoke declarations
        //   Windows  → kernel32.dll
        //   Unix     → libc  (Linux: libc.so.6 / macOS: libSystem.dylib)
        //
        // IMPORTANT: DllImport only kicks in when the method is actually called.
        // On Windows the Unix symbols are never resolved and vice-versa,
        // so having both sets declared in one class is perfectly safe.
        // ===================================================================

        // --- Windows kernel32 --------------------------------------------
        [DllImport("kernel32", SetLastError = true)]
        private static extern void* VirtualAlloc(
            void* lpAddress, nuint dwSize,
            uint flAllocationType, uint flProtect);

        [DllImport("kernel32", SetLastError = true)]
        private static extern bool VirtualProtect(
            void* lpAddress, nuint dwSize,
            uint  flNewProtect, out uint lpflOldProtect);

        [DllImport("kernel32", SetLastError = true)]
        private static extern bool VirtualFree(
            void* lpAddress, nuint dwSize, uint dwFreeType);

        [DllImport("kernel32")]
        private static extern void GetSystemInfo(out SYSTEM_INFO lpSystemInfo);

        [StructLayout(LayoutKind.Sequential)]
        private struct SYSTEM_INFO
        {
            public uint   dwOemId;
            public uint   dwPageSize;
            public void*  lpMinimumApplicationAddress;
            public void*  lpMaximumApplicationAddress;
            public nuint  dwActiveProcessorMask;
            public uint   dwNumberOfProcessors;
            public uint   dwProcessorType;
            public uint   dwAllocationGranularity;
            public ushort wProcessorLevel;
            public ushort wProcessorRevision;
        }

        private const uint PAGE_NOACCESS  = 0x01;
        private const uint PAGE_READWRITE = 0x04;
        private const uint MEM_COMMIT     = 0x1000;
        private const uint MEM_RESERVE    = 0x2000;
        private const uint MEM_DECOMMIT   = 0x4000;
        private const uint MEM_RELEASE    = 0x8000;

        // --- Unix libc ---------------------------------------------------
        // "libc" resolves to libc.so.6 on Linux and libSystem.dylib on macOS
        // via .NET's built-in DLL name mapping.  No separate entries needed.
        [DllImport("libc", SetLastError = true)]
        private static extern int mprotect(void* addr, nuint len, int prot);

        [DllImport("libc", SetLastError = true)]
        private static extern int madvise(void* addr, nuint length, int advice);

        [DllImport("libc", SetLastError = true)]
        private static extern void* mmap(void* addr, nuint length, int prot, int flags, int fd, nint offset);

        [DllImport("libc", SetLastError = true)]
        private static extern int munmap(void* addr, nuint length);

        private const int PROT_NONE     = 0x00;
        private const int PROT_READ     = 0x01;
        private const int PROT_WRITE    = 0x02;
        private const int MADV_DONTNEED = 4;

        internal static bool SupportsVirtualMemory => _isWindows || _isLinux || _isMacOS;

        private static int MapAnonymous => _isLinux ? 0x20 : 0x1000;
        private static int MadviseFree => _isMacOS ? 5 : 8;

        // ===================================================================
        // Aligned allocation
        // ===================================================================

        /// <summary>
        /// Allocate <paramref name="size"/> bytes with at least
        /// <paramref name="alignment"/> alignment (must be power-of-two).
        /// Returns null on OOM.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void* AlignedAlloc(nuint size, nuint alignment)
        {
            if (size == 0) return null;
            if (alignment < (nuint)sizeof(void*))
                alignment = (nuint)sizeof(void*);

#if NET6_0_OR_GREATER
            try   { return NativeMemory.AlignedAlloc(size, alignment); }
            catch { return null; }
#else
            // netstandard2.1 / older Unity Mono:
            // Over-allocate, then align manually and stash the raw pointer
            // 8 bytes before the returned aligned address.
            nuint extra = alignment + (nuint)sizeof(void*);
            nuint total = checked(size + extra);
            IntPtr raw  = Marshal.AllocHGlobal((IntPtr)(long)total);
            if (raw == IntPtr.Zero) return null;
            nuint addr    = (nuint)(ulong)raw + (nuint)sizeof(void*);
            nuint mask    = alignment - 1;
            nuint aligned = (addr + mask) & ~mask;
            *((IntPtr*)((byte*)aligned - sizeof(IntPtr))) = raw;
            return (void*)aligned;
#endif
        }

        /// <summary>Free memory from <see cref="AlignedAlloc"/>.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void AlignedFree(void* p)
        {
            if (p == null) return;
#if NET6_0_OR_GREATER
            NativeMemory.AlignedFree(p);
#else
            IntPtr raw = *((IntPtr*)((byte*)p - sizeof(IntPtr)));
            Marshal.FreeHGlobal(raw);
#endif
        }

        /// <summary>Allocate and zero-initialise with alignment.</summary>
        public static void* AlignedZalloc(nuint size, nuint alignment)
        {
            void* p = AlignedAlloc(size, alignment);
            if (p != null) MiLibc.mi_memzero(p, size);
            return p;
        }

        // ===================================================================
        // Unaligned alloc (for small metadata structures)
        // ===================================================================
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void* Alloc(nuint size)
        {
            if (size == 0) return null;
#if NET6_0_OR_GREATER
            try   { return NativeMemory.Alloc(size); }
            catch { return null; }
#else
            IntPtr p = Marshal.AllocHGlobal((IntPtr)(long)size);
            return p == IntPtr.Zero ? null : (void*)p;
#endif
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Free(void* p)
        {
            if (p == null) return;
#if NET6_0_OR_GREATER
            NativeMemory.Free(p);
#else
            Marshal.FreeHGlobal((IntPtr)p);
#endif
        }

        public static void* Zalloc(nuint size)
        {
            void* p = Alloc(size);
            if (p != null) MiLibc.mi_memzero(p, size);
            return p;
        }

        // ===================================================================
        // OS virtual memory. Unlike NativeMemory.AlignedAlloc, these mappings
        // support reserve/commit/decommit and can therefore implement the v2
        // segment contract without calling VirtualFree on CRT heap memory.
        // ===================================================================

        public static void* OsAllocAligned(nuint size, nuint alignment, bool commit,
            out void* allocationBase, out nuint allocationSize, out bool isZero)
            => OsAllocAlignedAtOffset(size, alignment, 0, commit,
                out allocationBase, out allocationSize, out isZero);

        public static void* OsAllocAlignedAtOffset(nuint size, nuint alignment, nuint offset,
            bool commit, out void* allocationBase, out nuint allocationSize, out bool isZero)
        {
            allocationBase = null;
            allocationSize = 0;
            isZero = false;
            if (size == 0 || alignment == 0 || (alignment & (alignment - 1)) != 0) return null;

            nuint pageSize = GetPageSize();
            if (alignment < pageSize) alignment = pageSize;
            nuint total;
            try
            {
                nuint naturalAlignment = GetAllocGranularity();
                nuint extra = offset == 0 && alignment <= naturalAlignment ? 0 : alignment - 1;
                total = checked(size + extra);
                total = (total + pageSize - 1) & ~(pageSize - 1);
            }
            catch (OverflowException)
            {
                return null;
            }

            void* raw;
            if (_isWindows)
            {
                raw = VirtualAlloc(null, total, MEM_RESERVE, PAGE_NOACCESS);
            }
            else if (_isLinux || _isMacOS)
            {
                raw = mmap(null, total, PROT_NONE, 0x02 | MapAnonymous, -1, 0);
                if ((nint)raw == -1) raw = null;
            }
            else
            {
                if (!commit) return null;
                raw = AlignedAlloc(size, alignment);
                total = size;
            }

            if (raw == null) return null;
            nuint aligned = (((nuint)raw + offset + alignment - 1) & ~(alignment - 1)) - offset;
            if (_isLinux || _isMacOS)
            {
                nuint prefix = aligned - (nuint)raw;
                nuint suffix = total - prefix - size;
                if (prefix != 0 && munmap(raw, prefix) != 0)
                {
                    munmap(raw, total);
                    return null;
                }
                if (suffix != 0 && munmap((byte*)aligned + size, suffix) != 0)
                {
                    munmap((void*)aligned, total - prefix);
                    return null;
                }
                allocationBase = (void*)aligned;
                allocationSize = size;
            }
            else
            {
                allocationBase = raw;
                allocationSize = total;
            }

            if (commit && !Commit((void*)aligned, size))
            {
                OsFree(allocationBase, allocationSize);
                allocationBase = null;
                allocationSize = 0;
                return null;
            }
            isZero = true;
            return (void*)aligned;
        }

        public static bool OsFree(void* allocationBase, nuint allocationSize)
        {
            if (allocationBase == null) return true;
            if (_isWindows) return VirtualFree(allocationBase, 0, MEM_RELEASE);
            if (_isLinux || _isMacOS) return munmap(allocationBase, allocationSize) == 0;
            AlignedFree(allocationBase);
            return true;
        }

        // ===================================================================
        // OS page size & allocation granularity
        // Queried once via P/Invoke; cached thereafter.
        //   Windows: queried with GetSystemInfo.
        //   Unix: queried from Environment.SystemPageSize.
        // ===================================================================
        private static nuint _pageSize;
        private static nuint _allocGranularity;

        private static void InitPageInfo()
        {
            if (_pageSize != 0) return;
            if (_isWindows)
            {
                GetSystemInfo(out SYSTEM_INFO si);
                _pageSize         = si.dwPageSize;
                _allocGranularity = si.dwAllocationGranularity;
            }
            else
            {
                _pageSize = (nuint)Environment.SystemPageSize;
                _allocGranularity = _pageSize;
            }
        }

        public static nuint GetPageSize()
        {
            if (_pageSize == 0) InitPageInfo();
            return _pageSize;
        }

        public static nuint GetAllocGranularity()
        {
            if (_allocGranularity == 0) InitPageInfo();
            return _allocGranularity;
        }

        // ===================================================================
        // Memory protection  (used by MI_GUARDED guard-page feature)
        //
        // Both platforms wired up with correct P/Invoke.
        // The runtime only loads the DLL / resolves the symbol the first time
        // the method is actually called — so having both Windows and Unix
        // declarations in one class is safe.
        // ===================================================================

        /// <summary>Mark an address range NOACCESS (guard page).</summary>
        public static bool Protect(void* addr, nuint size)
        {
            if (_isWindows)
            {
                try { return VirtualProtect(addr, size, PAGE_NOACCESS, out _); }
                catch { return false; }
            }
            if (_isLinux || _isMacOS)
            {
                try { return mprotect(addr, size, PROT_NONE) == 0; }
                catch { return false; }
            }
            return false; // unsupported platform (e.g. WebGL)
        }

        /// <summary>Restore READ+WRITE access.</summary>
        public static bool Unprotect(void* addr, nuint size)
        {
            if (_isWindows)
            {
                try { return VirtualProtect(addr, size, PAGE_READWRITE, out _); }
                catch { return false; }
            }
            if (_isLinux || _isMacOS)
            {
                try { return mprotect(addr, size, PROT_READ | PROT_WRITE) == 0; }
                catch { return false; }
            }
            return false;
        }

        // ===================================================================
        // Memory decommit / purge  (reduces RSS without freeing virtual address)
        // ===================================================================
        public static bool Commit(void* addr, nuint size)
        {
            if (_isWindows)
                return VirtualAlloc(addr, size, MEM_COMMIT, PAGE_READWRITE) != null;
            if (_isLinux || _isMacOS)
                return mprotect(addr, size, PROT_READ | PROT_WRITE) == 0;
            return true;
        }

        public static bool Decommit(void* addr, nuint size)
        {
            if (_isWindows)
            {
                // VirtualFree(MEM_DECOMMIT): releases physical pages, keeps VA.
                try { return VirtualFree(addr, size, MEM_DECOMMIT); }
                catch { return false; }
            }
            if (_isLinux)
            {
                try
                {
                    if (madvise(addr, size, MADV_DONTNEED) != 0) return false;
                    return mprotect(addr, size, PROT_NONE) == 0;
                }
                catch { return false; }
            }
            if (_isMacOS)
            {
                try
                {
                    if (madvise(addr, size, MADV_DONTNEED) != 0) return false;
                    return mprotect(addr, size, PROT_NONE) == 0;
                }
                catch { return false; }
            }
            return true; // no-op on other platforms (WebGL, etc.)
        }

        public static bool Purge(void* addr, nuint size, bool allow_reset)
        {
            if (!allow_reset) return false;
            if (_isWindows) return Decommit(addr, size);
            if (_isLinux || _isMacOS)
            {
                int advice = MadviseFree;
                if (madvise(addr, size, advice) == 0) return true;
                return madvise(addr, size, MADV_DONTNEED) == 0;
            }
            return false;
        }

        // ===================================================================
        // Thread ID
        // ===================================================================
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static nuint CurrentThreadId()
        {
#if NET6_0_OR_GREATER
            return (nuint)(ulong)Environment.CurrentManagedThreadId;
#else
            return (nuint)(ulong)System.Threading.Thread.CurrentThread.ManagedThreadId;
#endif
        }

        // ===================================================================
        // High-resolution clock  (used for PRNG seed)
        // ===================================================================
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static ulong ClockNow()
            => (ulong)System.Diagnostics.Stopwatch.GetTimestamp();

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static long ClockNowMilliseconds()
        {
            long ticks = System.Diagnostics.Stopwatch.GetTimestamp();
            long frequency = System.Diagnostics.Stopwatch.Frequency;
            return unchecked((ticks / frequency) * 1000 +
                ((ticks % frequency) * 1000) / frequency);
        }

        // ===================================================================
        // Cryptographic random bytes
        // ===================================================================
        public static bool RandomBytes(byte* buf, nuint size)
        {
            try
            {
                var span = new Span<byte>(buf, (int)size);
                System.Security.Cryptography.RandomNumberGenerator.Fill(span);
                return true;
            }
            catch { return false; }
        }

        // ===================================================================
        // Environment variable
        // ===================================================================
        public static bool GetEnv(string name, byte* result, nuint result_size)
        {
            string? val = Environment.GetEnvironmentVariable("mimalloc_" + name)
                       ?? Environment.GetEnvironmentVariable("MIMALLOC_" + name.ToUpperInvariant());
            if (val == null) return false;
            nuint i = 0;
            foreach (char c in val)
            {
                if (i + 1 >= result_size) break;
                result[i++] = (byte)c;
            }
            result[i] = 0;
            return true;
        }

        // ===================================================================
        // Stderr output
        // ===================================================================
        public static void OutStderr(string? msg)
        {
            if (msg != null) MiLog.Warning(msg);
        }
    }
}
