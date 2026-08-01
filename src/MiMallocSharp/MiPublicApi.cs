// mimalloc C# public API wrapper
// Provides a safe, managed interface over the unsafe core.
// All sizes are in bytes. Returns IntPtr for pointer handles.
using System;
using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;

namespace Mimalloc
{
    /// <summary>
    /// mimalloc - a compact, fast, general-purpose allocator.
    /// C# translation of Microsoft Research's mimalloc v2.
    ///
    /// .NET 6+      : uses NativeMemory.AlignedAlloc / AlignedFree
    /// netstandard2.1: uses Marshal.AllocHGlobal with manual alignment
    /// </summary>
    public static unsafe class Mi
    {
        static Mi()
        {
            AppDomain.CurrentDomain.ProcessExit += static (_, _) => MiInit.mi_process_done();
        }

        // -------------------------------------------------------
        // Initialization (call once before first use, or let
        // the allocator auto-initialize on first allocation)
        // -------------------------------------------------------
        public static void ProcessInit() => MiInit.mi_process_init();
        public static void ProcessDone() => MiInit.mi_process_done();
        public static void ThreadInit()  => MiInit.mi_thread_init();
        public static void ThreadDone()  => MiInit.mi_thread_done();
        public static void Collect(bool force = false) => MiInit.mi_collect(force);
        public static int  Version()     => MiInit.mi_version();

        // -------------------------------------------------------
        // Core allocation
        // -------------------------------------------------------
        /// <summary>Allocate <paramref name="size"/> bytes. Returns IntPtr.Zero on failure.</summary>
        public static IntPtr Malloc(nuint size)
        {
            MiInit.mi_thread_init();
            return (IntPtr)MiAlloc.mi_malloc(size);
        }

        public static IntPtr MallocSmall(nuint size)
        {
            MiInit.mi_thread_init();
            return (IntPtr)MiAlloc.mi_malloc_small(size);
        }

        public static IntPtr MallocN(nuint count, nuint elemSize)
        {
            MiInit.mi_thread_init();
            return (IntPtr)MiAlloc.mi_mallocn(count, elemSize);
        }

        /// <summary>Allocate <paramref name="size"/> zero-initialized bytes.</summary>
        public static IntPtr Zalloc(nuint size)
        {
            MiInit.mi_thread_init();
            return (IntPtr)MiAlloc.mi_zalloc(size);
        }

        /// <summary>Allocate <paramref name="count"/> × <paramref name="elemSize"/> zero-initialized bytes.</summary>
        public static IntPtr Calloc(nuint count, nuint elemSize)
        {
            MiInit.mi_thread_init();
            return (IntPtr)MiAlloc.mi_calloc(count, elemSize);
        }

        /// <summary>Reallocate <paramref name="ptr"/> to <paramref name="newSize"/> bytes.</summary>
        public static IntPtr Realloc(IntPtr ptr, nuint newSize)
        {
            MiInit.mi_thread_init();
            return (IntPtr)MiAlloc.mi_realloc((void*)ptr, newSize);
        }

        public static IntPtr ReallocN(IntPtr ptr, nuint count, nuint elemSize)
        {
            MiInit.mi_thread_init();
            return (IntPtr)MiAlloc.mi_reallocn((void*)ptr, count, elemSize);
        }

        public static IntPtr ReallocF(IntPtr ptr, nuint newSize)
        {
            MiInit.mi_thread_init();
            return (IntPtr)MiAlloc.mi_reallocf((void*)ptr, newSize);
        }

        public static IntPtr ReZalloc(IntPtr ptr, nuint newSize)
        {
            MiInit.mi_thread_init();
            return (IntPtr)MiAlloc.mi_rezalloc((void*)ptr, newSize);
        }

        public static IntPtr ReCalloc(IntPtr ptr, nuint count, nuint elemSize)
        {
            MiInit.mi_thread_init();
            return (IntPtr)MiAlloc.mi_recalloc((void*)ptr, count, elemSize);
        }

        /// <summary>Free a pointer allocated by Mi.*.</summary>
        public static void Free(IntPtr ptr)
        {
            MiFree.mi_free((void*)ptr);
        }

        public static void FreeSize(IntPtr ptr, nuint size) => MiFree.mi_free((void*)ptr);
        public static void FreeAligned(IntPtr ptr, nuint alignment) => MiFree.mi_free((void*)ptr);
        public static void FreeSizeAligned(IntPtr ptr, nuint size, nuint alignment) => MiFree.mi_free((void*)ptr);

        // -------------------------------------------------------
        // Aligned allocation
        // -------------------------------------------------------
        /// <summary>Allocate with at least <paramref name="alignment"/> byte alignment (must be power-of-two).</summary>
        public static IntPtr MallocAligned(nuint size, nuint alignment)
        {
            MiInit.mi_thread_init();
            return (IntPtr)MiAlloc.mi_malloc_aligned(size, alignment);
        }

        /// <summary>Aligned, zero-initialized allocation.</summary>
        public static IntPtr ZallocAligned(nuint size, nuint alignment)
        {
            MiInit.mi_thread_init();
            return (IntPtr)MiAlloc.mi_zalloc_aligned(size, alignment);
        }

        public static IntPtr MallocAlignedAt(nuint size, nuint alignment, nuint offset)
        {
            MiInit.mi_thread_init();
            return (IntPtr)MiAlloc.mi_malloc_aligned_at(size, alignment, offset);
        }

        public static IntPtr ZallocAlignedAt(nuint size, nuint alignment, nuint offset)
        {
            MiInit.mi_thread_init();
            return (IntPtr)MiAlloc.mi_zalloc_aligned_at(size, alignment, offset);
        }

        public static IntPtr CallocAligned(nuint count, nuint elemSize, nuint alignment)
        {
            MiInit.mi_thread_init();
            return (IntPtr)MiAlloc.mi_calloc_aligned(count, elemSize, alignment);
        }

        public static IntPtr CallocAlignedAt(nuint count, nuint elemSize, nuint alignment, nuint offset)
        {
            MiInit.mi_thread_init();
            return (IntPtr)MiAlloc.mi_calloc_aligned_at(count, elemSize, alignment, offset);
        }

        public static IntPtr ReallocAligned(IntPtr ptr, nuint newSize, nuint alignment)
        {
            MiInit.mi_thread_init();
            return (IntPtr)MiAlloc.mi_realloc_aligned((void*)ptr, newSize, alignment);
        }

        public static IntPtr ReallocAlignedAt(IntPtr ptr, nuint newSize, nuint alignment, nuint offset)
        {
            MiInit.mi_thread_init();
            return (IntPtr)MiAlloc.mi_realloc_aligned_at((void*)ptr, newSize, alignment, offset);
        }

        public static IntPtr ReallocNAligned(IntPtr ptr, nuint count, nuint elemSize, nuint alignment)
        {
            MiInit.mi_thread_init();
            return (IntPtr)MiAlloc.mi_reallocn_aligned((void*)ptr, count, elemSize, alignment);
        }

        public static IntPtr ReZallocAligned(IntPtr ptr, nuint newSize, nuint alignment)
        {
            MiInit.mi_thread_init();
            return (IntPtr)MiAlloc.mi_rezalloc_aligned((void*)ptr, newSize, alignment);
        }

        public static IntPtr ReCallocAligned(IntPtr ptr, nuint count, nuint elemSize, nuint alignment)
        {
            MiInit.mi_thread_init();
            return (IntPtr)MiAlloc.mi_recalloc_aligned((void*)ptr, count, elemSize, alignment);
        }

        // -------------------------------------------------------
        // Usable size
        // -------------------------------------------------------
        /// <summary>Returns the usable size of the block at <paramref name="ptr"/> (≥ requested size).</summary>
        public static nuint UsableSize(IntPtr ptr) => MiAlloc.mi_usable_size((void*)ptr);

        /// <summary>Returns a good allocation size for <paramref name="size"/> bytes (rounded up to bin).</summary>
        public static nuint GoodSize(nuint size) => MiHeap.mi_good_size(size);

        // -------------------------------------------------------
        // Statistics
        // -------------------------------------------------------
        public static void PrintStats() => MiStats.mi_stats_print(null);
        public static void ResetStats() => MiStats.mi_stats_reset();

        // -------------------------------------------------------
        // Options
        // -------------------------------------------------------
        public static long GetOption(MiOption option) => MiOptions.mi_option_get(ToInternal(option));
        public static void SetOption(MiOption option, long value) => MiOptions.mi_option_set(ToInternal(option), value);
        public static void SetOptionDefault(MiOption option, long value) => MiOptions.mi_option_set_default(ToInternal(option), value);
        public static bool IsEnabled(MiOption option) => MiOptions.mi_option_is_enabled(ToInternal(option));
        public static void EnableOption(MiOption option) => MiOptions.mi_option_enable(ToInternal(option));
        public static void DisableOption(MiOption option) => MiOptions.mi_option_disable(ToInternal(option));

        public static long GetOption(string name) => MiOptions.mi_option_get(ParseOption(name));
        public static void SetOption(string name, long value) => MiOptions.mi_option_set(ParseOption(name), value);
        public static bool IsEnabled(string name) => MiOptions.mi_option_is_enabled(ParseOption(name));

        private static mi_option_t ToInternal(MiOption option)
        {
            int value = (int)option;
            if ((uint)value >= (uint)mi_option_t._mi_option_last)
                throw new ArgumentOutOfRangeException(nameof(option));
            return (mi_option_t)value;
        }

        private static mi_option_t ParseOption(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Option name is required.", nameof(name));
            if (Enum.TryParse<mi_option_t>("mi_option_" + name, true, out var v) && v < mi_option_t._mi_option_last)
                return v;
            throw new ArgumentException($"Unknown mimalloc option '{name}'.", nameof(name));
        }

        // -------------------------------------------------------
        // Heap API
        // -------------------------------------------------------
        public static IntPtr HeapNew()    => (IntPtr)MiInit.mi_heap_new();
        public static IntPtr HeapGetDefault() => (IntPtr)MiInit.mi_heap_get_default();
        public static IntPtr HeapGetBacking() => (IntPtr)MiInit.mi_heap_get_backing();
        public static IntPtr HeapSetDefault(IntPtr heap)
            => (IntPtr)MiInit.mi_heap_set_default((mi_heap_t*)(void*)heap);
        public static void HeapDelete(IntPtr heap)  => MiInit.mi_heap_delete((mi_heap_t*)(void*)heap);
        public static void HeapDestroy(IntPtr heap) => MiInit.mi_heap_destroy((mi_heap_t*)(void*)heap);
        public static void HeapCollect(IntPtr heap, bool force)
            => MiInit.mi_heap_collect((mi_heap_t*)(void*)heap, force);

        public static IntPtr HeapMalloc(IntPtr heap, nuint size)
        {
            mi_heap_t* h = heap == IntPtr.Zero ? MiInit.mi_prim_get_default_heap() : (mi_heap_t*)(void*)heap;
            return (IntPtr)MiAlloc.mi_heap_malloc(h, size);
        }

        public static IntPtr HeapZalloc(IntPtr heap, nuint size)
        {
            mi_heap_t* h = heap == IntPtr.Zero ? MiInit.mi_prim_get_default_heap() : (mi_heap_t*)(void*)heap;
            return (IntPtr)MiAlloc.mi_heap_zalloc(h, size);
        }

        public static IntPtr HeapCalloc(IntPtr heap, nuint count, nuint size)
        {
            mi_heap_t* h = heap == IntPtr.Zero ? MiInit.mi_prim_get_default_heap() : (mi_heap_t*)(void*)heap;
            return (IntPtr)MiAlloc.mi_heap_calloc(h, count, size);
        }

        public static IntPtr HeapRealloc(IntPtr heap, IntPtr p, nuint newSize)
        {
            mi_heap_t* h = heap == IntPtr.Zero ? MiInit.mi_prim_get_default_heap() : (mi_heap_t*)(void*)heap;
            return (IntPtr)MiAlloc.mi_heap_realloc(h, (void*)p, newSize);
        }

        public static IntPtr HeapMallocN(IntPtr heap, nuint count, nuint elemSize)
        {
            mi_heap_t* h = heap == IntPtr.Zero ? MiInit.mi_prim_get_default_heap() : (mi_heap_t*)(void*)heap;
            return (IntPtr)MiAlloc.mi_heap_mallocn(h, count, elemSize);
        }

        public static IntPtr HeapReallocN(IntPtr heap, IntPtr p, nuint count, nuint elemSize)
        {
            mi_heap_t* h = heap == IntPtr.Zero ? MiInit.mi_prim_get_default_heap() : (mi_heap_t*)(void*)heap;
            return (IntPtr)MiAlloc.mi_heap_reallocn(h, (void*)p, count, elemSize);
        }

        public static IntPtr HeapReZalloc(IntPtr heap, IntPtr p, nuint newSize)
        {
            mi_heap_t* h = heap == IntPtr.Zero ? MiInit.mi_prim_get_default_heap() : (mi_heap_t*)(void*)heap;
            return (IntPtr)MiAlloc.mi_heap_rezalloc(h, (void*)p, newSize);
        }

        public static IntPtr HeapReCalloc(IntPtr heap, IntPtr p, nuint count, nuint elemSize)
        {
            mi_heap_t* h = heap == IntPtr.Zero ? MiInit.mi_prim_get_default_heap() : (mi_heap_t*)(void*)heap;
            return (IntPtr)MiAlloc.mi_heap_recalloc(h, (void*)p, count, elemSize);
        }

        public static IntPtr HeapMallocAligned(IntPtr heap, nuint size, nuint alignment)
        {
            mi_heap_t* h = heap == IntPtr.Zero ? MiInit.mi_prim_get_default_heap() : (mi_heap_t*)(void*)heap;
            return (IntPtr)MiAlloc.mi_heap_malloc_aligned(h, size, alignment);
        }

        public static IntPtr HeapMallocAlignedAt(IntPtr heap, nuint size, nuint alignment, nuint offset)
        {
            mi_heap_t* h = heap == IntPtr.Zero ? MiInit.mi_prim_get_default_heap() : (mi_heap_t*)(void*)heap;
            return (IntPtr)MiAlloc.mi_heap_malloc_aligned_at(h, size, alignment, offset);
        }

        public static IntPtr HeapZallocAligned(IntPtr heap, nuint size, nuint alignment)
        {
            mi_heap_t* h = heap == IntPtr.Zero ? MiInit.mi_prim_get_default_heap() : (mi_heap_t*)(void*)heap;
            return (IntPtr)MiAlloc.mi_heap_zalloc_aligned(h, size, alignment);
        }

        public static IntPtr HeapCallocAligned(IntPtr heap, nuint count, nuint elemSize, nuint alignment)
        {
            mi_heap_t* h = heap == IntPtr.Zero ? MiInit.mi_prim_get_default_heap() : (mi_heap_t*)(void*)heap;
            return (IntPtr)MiAlloc.mi_heap_calloc_aligned(h, count, elemSize, alignment);
        }

        public static IntPtr HeapReallocAligned(IntPtr heap, IntPtr ptr, nuint newSize, nuint alignment)
        {
            mi_heap_t* h = heap == IntPtr.Zero ? MiInit.mi_prim_get_default_heap() : (mi_heap_t*)(void*)heap;
            return (IntPtr)MiAlloc.mi_heap_realloc_aligned(h, (void*)ptr, newSize, alignment);
        }

        public static IntPtr HeapReZallocAligned(IntPtr heap, IntPtr ptr, nuint newSize, nuint alignment)
        {
            mi_heap_t* h = heap == IntPtr.Zero ? MiInit.mi_prim_get_default_heap() : (mi_heap_t*)(void*)heap;
            return (IntPtr)MiAlloc.mi_heap_rezalloc_aligned(h, (void*)ptr, newSize, alignment);
        }

        public static bool HeapContains(IntPtr heap, IntPtr ptr)
        {
            mi_heap_t* h = heap == IntPtr.Zero ? MiInit.mi_prim_get_default_heap() : (mi_heap_t*)(void*)heap;
            return MiHeap.mi_heap_contains_block(h, (void*)ptr);
        }

        // -------------------------------------------------------
        // Validation helpers
        // -------------------------------------------------------
        public static bool IsInHeapRegion(IntPtr p) => MiSegmentMap.mi_is_in_heap_region((void*)p);
    }
}
