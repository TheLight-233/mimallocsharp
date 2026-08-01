using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Mimalloc;

internal static unsafe class Program
{
    private static int Main(string[] args)
    {
        try
        {
            Console.WriteLine($"PROCESS_BITS={IntPtr.Size * 8}");
            Mi.ProcessInit();
            if (args.Length == 0 || args[0] == nameof(VersionAndOptions)) Run(nameof(VersionAndOptions), VersionAndOptions);
            if (args.Length == 0 || args[0] == nameof(BasicAllocation)) Run(nameof(BasicAllocation), BasicAllocation);
            if (args.Length == 0 || args[0] == nameof(ZeroAllocation)) Run(nameof(ZeroAllocation), ZeroAllocation);
            if (args.Length == 0 || args[0] == nameof(Reallocation)) Run(nameof(Reallocation), Reallocation);
            if (args.Length == 0 || args[0] == nameof(Alignment)) Run(nameof(Alignment), Alignment);
            if (args.Length == 0 || args[0] == nameof(HugeDescriptorBounds)) Run(nameof(HugeDescriptorBounds), HugeDescriptorBounds);
            if (args.Length == 0 || args[0] == nameof(HeapApi)) Run(nameof(HeapApi), HeapApi);
            if (args.Length == 0 || args[0] == nameof(LazyCommitPurgeAndReuse)) Run(nameof(LazyCommitPurgeAndReuse), LazyCommitPurgeAndReuse);
            if (args.Length == 0 || args[0] == nameof(EagerCommitDelayOnSecondaryThread)) Run(nameof(EagerCommitDelayOnSecondaryThread), EagerCommitDelayOnSecondaryThread);
            if (args.Length == 0 || args[0] == nameof(CrossThreadFree)) Run(nameof(CrossThreadFree), CrossThreadFree);
            if (args.Length == 0 || args[0] == nameof(ThreadLifecycle)) Run(nameof(ThreadLifecycle), ThreadLifecycle);
            if (args.Length == 0 || args[0] == nameof(ThreadExitWithLiveAllocations)) Run(nameof(ThreadExitWithLiveAllocations), ThreadExitWithLiveAllocations);
            if (args.Length == 0 || args[0] == nameof(ReclaimAbandonedOnFree)) Run(nameof(ReclaimAbandonedOnFree), ReclaimAbandonedOnFree);
            if (args.Length == 0 || args[0] == nameof(RandomizedAllocationStress)) Run(nameof(RandomizedAllocationStress), RandomizedAllocationStress);
            if (args.Length == 0 || args[0] == nameof(HeapLifecycleDoesNotLeakMetadata)) Run(nameof(HeapLifecycleDoesNotLeakMetadata), HeapLifecycleDoesNotLeakMetadata);
            Console.WriteLine("All MiMallocSharp regression tests passed.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    private static void Run(string name, Action action)
    {
        Console.WriteLine($"START {name}");
        action();
        Console.WriteLine($"PASS  {name}");
    }

    private static void VersionAndOptions()
    {
        Equal(20302, Mi.Version(), "upstream version");
        _ = Mi.GetOption(MiOption.PurgeDelay);
        Throws<ArgumentException>(() => Mi.GetOption("not_an_option"), "invalid option name");
    }

    private static void BasicAllocation()
    {
        foreach (nuint size in new nuint[] { 0, 1, 7, 8, 15, 16, 31, 64, 1024, 65536, 1_000_000, 8_000_000, 20_000_000 })
        {
            IntPtr p = Mi.Malloc(size);
            True(p != IntPtr.Zero, $"malloc({size})");
            nuint writable = size == 0 ? 1u : size;
            new Span<byte>((void*)p, checked((int)writable)).Fill(0xA5);
            True(Mi.UsableSize(p) >= writable, $"usable size for {size}");
            Mi.Free(p);
        }

        Equal(IntPtr.Zero, Mi.Calloc(nuint.MaxValue, 2), "calloc overflow");
        Equal(IntPtr.Zero, Mi.MallocN(nuint.MaxValue, 2), "mallocn overflow");
    }

    private static void ZeroAllocation()
    {
        const int length = 32 * 1024;
        IntPtr p = Mi.Calloc(4096, 8);
        True(p != IntPtr.Zero, "calloc result");
        foreach (byte value in new ReadOnlySpan<byte>((void*)p, length))
            Equal((byte)0, value, "calloc content");
        Mi.Free(p);
    }

    private static void Reallocation()
    {
        IntPtr p = Mi.Malloc(128);
        True(p != IntPtr.Zero, "realloc source");
        new Span<byte>((void*)p, 128).Fill(0x5A);
        p = Mi.Realloc(p, 8192);
        True(p != IntPtr.Zero, "realloc result");
        foreach (byte value in new ReadOnlySpan<byte>((void*)p, 128))
            Equal((byte)0x5A, value, "realloc preservation");
        Mi.Free(p);
    }

    private static void Alignment()
    {
        foreach (nuint alignment in new nuint[] { 16, 64, 4096, 65536 })
        {
            IntPtr p = Mi.MallocAligned(12345, alignment);
            True(p != IntPtr.Zero, $"aligned allocation {alignment}");
            Equal((nuint)0, (nuint)p & (alignment - 1), $"alignment {alignment}");
            True(Mi.UsableSize(p) >= 12345, $"aligned usable size {alignment}");
            Mi.Free(p);

            const nuint offset = 13;
            p = Mi.MallocAlignedAt(12345, alignment, offset);
            True(p != IntPtr.Zero, $"offset aligned allocation {alignment}");
            Equal((nuint)0, ((nuint)p + offset) & (alignment - 1), $"offset alignment {alignment}");
            Mi.Free(p);
        }

        Equal(IntPtr.Zero, Mi.MallocAligned(32, 24), "non-power-of-two alignment");

        IntPtr resized = Mi.MallocAligned(12345, 4096);
        True(resized != IntPtr.Zero, "aligned realloc source");
        new Span<byte>((void*)resized, 12345).Fill(0x6D);
        resized = Mi.ReallocAligned(resized, 50000, 4096);
        True(resized != IntPtr.Zero, "aligned realloc result");
        Equal((nuint)0, (nuint)resized & 4095, "aligned realloc alignment");
        foreach (byte value in new ReadOnlySpan<byte>((void*)resized, 12345))
            Equal((byte)0x6D, value, "aligned realloc preservation");
        Mi.Free(resized);
    }

    private static void HugeDescriptorBounds()
    {
        const int size = 40_000_000;
        IntPtr block = Mi.Malloc(size);
        True(block != IntPtr.Zero, "huge descriptor allocation");
        *((byte*)block) = 0x51;
        *((byte*)block + size - 1) = 0x52;
        True(Mi.UsableSize(block) >= size, "huge descriptor usable size");
        Equal((byte)0x51, *((byte*)block), "huge first byte");
        Equal((byte)0x52, *((byte*)block + size - 1), "huge last byte");
        Mi.Free(block);

        nuint alignment = MI.MI_SEGMENT_ALIGN * 2;
        const nuint offset = 13;
        Equal(IntPtr.Zero, Mi.MallocAlignedAt(20_000_000, alignment, offset),
            "very large offset alignment is unsupported upstream");

        block = Mi.MallocAligned(1_000_000, alignment);
        True(block != IntPtr.Zero, "exact-boundary huge aligned allocation");
        Equal((nuint)0, (nuint)block & (alignment - 1), "exact huge alignment");
        True(Mi.UsableSize(block) >= 1_000_000, "exact-boundary huge usable size");
        new Span<byte>((void*)block, 1_000_000).Fill(0x73);
        Mi.Free(block);

        block = Mi.ZallocAligned(1_000_000, alignment);
        True(block != IntPtr.Zero, "zeroed huge aligned allocation");
        Equal((nuint)0, (nuint)block & (alignment - 1), "zeroed huge alignment");
        Equal((byte)0, *((byte*)block), "zeroed huge first byte");
        Equal((byte)0, *((byte*)block + 999_999), "zeroed huge last byte");
        Mi.Free(block);
    }

    private static void HeapApi()
    {
        IntPtr heap = Mi.HeapNew();
        True(heap != IntPtr.Zero, "heap new");
        IntPtr block = Mi.HeapMalloc(heap, 2048);
        True(block != IntPtr.Zero, "heap malloc");
        True(Mi.HeapContains(heap, block), "heap contains block");

        IntPtr previous = Mi.HeapSetDefault(heap);
        Equal(heap, Mi.HeapGetDefault(), "heap set default");
        _ = Mi.HeapSetDefault(previous);

        Mi.Free(block);
        Mi.HeapDelete(heap);

        heap = Mi.HeapNew();
        block = Mi.HeapMalloc(heap, 4096);
        True(heap != IntPtr.Zero && block != IntPtr.Zero, "heap delete with live block");
        new Span<byte>((void*)block, 4096).Fill(0x47);
        Mi.HeapDelete(heap); // live pages are absorbed into the backing heap
        Equal((byte)0x47, *((byte*)block), "absorbed heap block content");
        Mi.Free(block);
    }

    private static void LazyCommitPurgeAndReuse()
    {
        long previousEagerCommit = Mi.GetOption(MiOption.EagerCommit);
        long previousPurgeDelay = Mi.GetOption(MiOption.PurgeDelay);
        long previousPurgeDecommits = Mi.GetOption(MiOption.PurgeDecommits);
        const int blockSize = 1_000_000;
        var blocks = new IntPtr[6];

        try
        {
            Mi.Collect(true);
            Mi.SetOption(MiOption.EagerCommit, 0);
            Mi.SetOption(MiOption.PurgeDelay, 60_000);
            Mi.SetOption(MiOption.PurgeDecommits, 1);

            long before = CommittedBytes();
            blocks[0] = Mi.Malloc(blockSize);
            True(blocks[0] != IntPtr.Zero, "lazy-commit first allocation");
            long firstCommit = CommittedBytes() - before;
            True(firstCommit > 0 && firstCommit < (long)(MI.MI_SEGMENT_SIZE / 2),
                $"lazy segment committed {firstCommit} bytes");
            new Span<byte>((void*)blocks[0], blockSize).Fill(0xC7);

            for (int i = 1; i < blocks.Length; i++)
            {
                blocks[i] = Mi.Malloc(blockSize);
                True(blocks[i] != IntPtr.Zero, $"lazy-commit allocation {i}");
                new Span<byte>((void*)blocks[i], blockSize).Fill((byte)(0xC0 + i));
            }
            long afterBatch = CommittedBytes();

            for (int i = 1; i < blocks.Length; i++)
            {
                Mi.Free(blocks[i]);
                blocks[i] = IntPtr.Zero;
            }
            long beforeForcedPurge = CommittedBytes();
            Mi.Collect(true);
            long afterPurge = CommittedBytes();
            True(afterPurge + (long)(2 * MI.MI_COMMIT_SIZE) < beforeForcedPurge,
                $"forced purge did not reduce committed bytes ({beforeForcedPurge} -> {afterPurge}; batch {afterBatch})");

            for (int i = 1; i < blocks.Length; i++)
            {
                blocks[i] = Mi.Calloc(1, blockSize);
                True(blocks[i] != IntPtr.Zero, $"recommit allocation {i}");
                foreach (byte value in new ReadOnlySpan<byte>((void*)blocks[i], blockSize))
                    Equal((byte)0, value, $"recommitted zero content {i}");
            }
        }
        finally
        {
            foreach (IntPtr block in blocks)
                if (block != IntPtr.Zero) Mi.Free(block);
            Mi.Collect(true);
            Mi.SetOption(MiOption.EagerCommit, previousEagerCommit);
            Mi.SetOption(MiOption.PurgeDelay, previousPurgeDelay);
            Mi.SetOption(MiOption.PurgeDecommits, previousPurgeDecommits);
        }
    }

    private static long CommittedBytes()
        => Volatile.Read(ref MiStats._mi_stats_main.committed.current);

    private static void EagerCommitDelayOnSecondaryThread()
    {
        long previousEagerCommit = Mi.GetOption(MiOption.EagerCommit);
        long previousEagerDelay = Mi.GetOption(MiOption.EagerCommitDelay);
        Exception? failure = null;
        long firstCommit = long.MaxValue;

        try
        {
            Mi.Collect(true);
            Mi.SetOption(MiOption.EagerCommit, 1);
            Mi.SetOption(MiOption.EagerCommitDelay, 1);
            long before = CommittedBytes();
            var thread = new Thread(() =>
            {
                try
                {
                    IntPtr block = Mi.Malloc(1_000_000);
                    if (block == IntPtr.Zero) throw new OutOfMemoryException();
                    firstCommit = CommittedBytes() - before;
                    new Span<byte>((void*)block, 1_000_000).Fill(0x4D);
                    Mi.Free(block);
                    Mi.ThreadDone();
                }
                catch (Exception ex) { failure = ex; }
            }) { IsBackground = true };

            thread.Start();
            True(thread.Join(TimeSpan.FromSeconds(10)), "eager-delay worker timeout");
            if (failure != null) throw new InvalidOperationException("eager-delay worker failed", failure);
            True(firstCommit > 0 && firstCommit < (long)(MI.MI_SEGMENT_SIZE / 2),
                $"secondary thread eagerly committed {firstCommit} bytes");
        }
        finally
        {
            Mi.SetOption(MiOption.EagerCommit, previousEagerCommit);
            Mi.SetOption(MiOption.EagerCommitDelay, previousEagerDelay);
            Mi.Collect(true);
        }
    }

    private static void CrossThreadFree()
    {
        var blocks = new IntPtr[20_000];
        for (int i = 0; i < blocks.Length; i++)
        {
            blocks[i] = Mi.Malloc((nuint)(1 + i % 8192));
            True(blocks[i] != IntPtr.Zero, "cross-thread allocation");
        }

        Parallel.For(0, blocks.Length, i => Mi.Free(blocks[i]));
        Mi.Collect(true);
    }

    private static void ThreadLifecycle()
    {
        for (int worker = 0; worker < Math.Max(8, Environment.ProcessorCount * 2); worker++)
        {
            Exception? failure = null;
            int stage = 0;
            var thread = new Thread(() =>
            {
                try
                {
                    Volatile.Write(ref stage, 1);
                    for (int i = 0; i < 1000; i++)
                    {
                        IntPtr p = Mi.Malloc((nuint)(i % 2048 + 1));
                        if (p == IntPtr.Zero) throw new OutOfMemoryException();
                        Mi.Free(p);
                    }
                    IntPtr secondary = Mi.HeapNew();
                    IntPtr secondaryBlock = Mi.HeapMalloc(secondary, 1024);
                    if (secondary == IntPtr.Zero || secondaryBlock == IntPtr.Zero)
                        throw new OutOfMemoryException();
                    Mi.Free(secondaryBlock);
                    // ThreadDone must delete remaining secondary heaps.
                    Volatile.Write(ref stage, 2);
                    Mi.ThreadDone();
                    Volatile.Write(ref stage, 3);
                }
                catch (Exception ex) { failure = ex; }
            }) { IsBackground = true };

            thread.Start();
            True(thread.Join(TimeSpan.FromSeconds(10)),
                $"thread {worker} cleanup timeout at stage {Volatile.Read(ref stage)}");
            if (failure != null) throw new InvalidOperationException($"thread {worker} failed", failure);
        }
    }

    private static void ThreadExitWithLiveAllocations()
    {
        Mi.Collect(true);
        const int workerCount = 8;
        const int blocksPerWorker = 512;
        var blocks = new IntPtr[workerCount * blocksPerWorker + 1];
        var failures = new Exception?[workerCount];
        var threads = new Thread[workerCount];

        for (int worker = 0; worker < workerCount; worker++)
        {
            int workerIndex = worker;
            threads[worker] = new Thread(() =>
            {
                try
                {
                    int start = workerIndex * blocksPerWorker;
                    for (int i = 0; i < blocksPerWorker; i++)
                    {
                        int size = 32 + ((i * 131 + workerIndex * 17) % 16_000);
                        IntPtr block = Mi.Malloc((nuint)size);
                        if (block == IntPtr.Zero) throw new OutOfMemoryException();
                        blocks[start + i] = block;
                        new Span<byte>((void*)block, size).Fill((byte)(workerIndex + 1));
                    }
                    Mi.ThreadDone();
                }
                catch (Exception ex) { failures[workerIndex] = ex; }
            }) { IsBackground = true };
            threads[worker].Start();
        }

        for (int worker = 0; worker < workerCount; worker++)
        {
            True(threads[worker].Join(TimeSpan.FromSeconds(20)), $"live-allocation worker {worker} timeout");
            if (failures[worker] != null)
                throw new InvalidOperationException($"live-allocation worker {worker} failed", failures[worker]);
        }

        // Exercise a dedicated huge segment through the same abandonment path.
        Exception? hugeFailure = null;
        var hugeThread = new Thread(() =>
        {
            try
            {
                blocks[^1] = Mi.Malloc(20_000_000);
                if (blocks[^1] == IntPtr.Zero) throw new OutOfMemoryException();
                new Span<byte>((void*)blocks[^1], 20_000_000).Fill(0x6B);
                Mi.ThreadDone();
            }
            catch (Exception ex) { hugeFailure = ex; }
        }) { IsBackground = true };
        hugeThread.Start();
        True(hugeThread.Join(TimeSpan.FromSeconds(20)), "huge abandoned worker timeout");
        if (hugeFailure != null) throw new InvalidOperationException("huge abandoned worker failed", hugeFailure);

        mi_segment_t* firstSegment = MiOs._mi_ptr_segment((void*)blocks[0]);
        mi_subproc_t* subproc = firstSegment->subproc;
        True(MiAtomic.load_relaxed(&firstSegment->thread_id) == 0, "thread-exit segment owner");
        True(MiAtomic.load_relaxed(&subproc->abandoned_os_list_count) > 0, "abandoned OS list registration");

        for (int worker = 0; worker < workerCount; worker++)
        {
            int index = worker * blocksPerWorker + blocksPerWorker / 2;
            Equal((byte)(worker + 1), *((byte*)blocks[index]), $"abandoned block data {worker}");
        }
        Equal((byte)0x6B, *((byte*)blocks[^1]), "abandoned huge block data");

        Parallel.For(0, blocks.Length, i => Mi.Free(blocks[i]));
        Mi.Collect(true);
        Equal((nuint)0, MiAtomic.load_relaxed(&subproc->abandoned_os_list_count),
            "abandoned OS list drained");
    }

    private static void ReclaimAbandonedOnFree()
    {
        long previous = Mi.GetOption(MiOption.AbandonedReclaimOnFree);
        IntPtr block = IntPtr.Zero;
        try
        {
            Mi.Collect(true);
            Mi.SetOption(MiOption.AbandonedReclaimOnFree, 1);
            Exception? failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    block = Mi.MallocAlignedAt(123_456, 4096, 13);
                    if (block == IntPtr.Zero) throw new OutOfMemoryException();
                    new Span<byte>((void*)block, 123_456).Fill(0x39);
                    Mi.ThreadDone();
                }
                catch (Exception ex) { failure = ex; }
            }) { IsBackground = true };
            thread.Start();
            True(thread.Join(TimeSpan.FromSeconds(10)), "reclaim-on-free worker timeout");
            if (failure != null) throw new InvalidOperationException("reclaim-on-free worker failed", failure);

            mi_segment_t* segment = MiOs._mi_ptr_segment((void*)block);
            mi_subproc_t* subproc = segment->subproc;
            True(MiAtomic.load_relaxed(&segment->thread_id) == 0, "aligned segment abandoned");
            Mi.Free(block);
            block = IntPtr.Zero;
            Equal((nuint)0, MiAtomic.load_relaxed(&subproc->abandoned_os_list_count),
                "reclaim-on-free list removal");
        }
        finally
        {
            if (block != IntPtr.Zero) Mi.Free(block);
            Mi.SetOption(MiOption.AbandonedReclaimOnFree, previous);
            Mi.Collect(true);
        }
    }

    private static void RandomizedAllocationStress()
    {
        int workerCount = Math.Min(8, Math.Max(4, Environment.ProcessorCount));
        var failures = new Exception?[workerCount];
        var threads = new Thread[workerCount];
        for (int worker = 0; worker < workerCount; worker++)
        {
            int workerIndex = worker;
            threads[worker] = new Thread(() =>
            {
                const int slotCount = 64;
                var pointers = new IntPtr[slotCount];
                var sizes = new int[slotCount];
                var patterns = new byte[slotCount];
                uint state = 0x9E3779B9u ^ (uint)(workerIndex * 0x45D9F3B);
                try
                {
                    for (int operation = 0; operation < 20_000; operation++)
                    {
                        state = XorShift(state);
                        int slot = (int)(state % slotCount);
                        if (pointers[slot] == IntPtr.Zero)
                        {
                            state = XorShift(state);
                            int size = StressSize(state);
                            IntPtr pointer = Mi.Malloc((nuint)size);
                            if (pointer == IntPtr.Zero) throw new OutOfMemoryException();
                            byte pattern = unchecked((byte)(state | 1));
                            WritePattern(pointer, size, pattern);
                            pointers[slot] = pointer;
                            sizes[slot] = size;
                            patterns[slot] = pattern;
                            continue;
                        }

                        VerifyPattern(pointers[slot], sizes[slot], patterns[slot],
                            $"worker {workerIndex}, operation {operation}");
                        state = XorShift(state);
                        if ((state & 3) != 0)
                        {
                            Mi.Free(pointers[slot]);
                            pointers[slot] = IntPtr.Zero;
                            continue;
                        }

                        int newSize = StressSize(XorShift(state));
                        IntPtr resized = Mi.Realloc(pointers[slot], (nuint)newSize);
                        if (resized == IntPtr.Zero) continue; // realloc keeps the old block on failure
                        int preserved = Math.Min(sizes[slot], newSize);
                        VerifyPrefix(resized, preserved, patterns[slot],
                            $"realloc worker {workerIndex}, operation {operation}");
                        byte newPattern = unchecked((byte)((state >> 8) | 1));
                        WritePattern(resized, newSize, newPattern);
                        pointers[slot] = resized;
                        sizes[slot] = newSize;
                        patterns[slot] = newPattern;
                    }

                    for (int slot = 0; slot < slotCount; slot++)
                    {
                        if (pointers[slot] == IntPtr.Zero) continue;
                        VerifyPattern(pointers[slot], sizes[slot], patterns[slot],
                            $"worker {workerIndex}, final slot {slot}");
                        Mi.Free(pointers[slot]);
                    }
                    Mi.ThreadDone();
                }
                catch (Exception ex) { failures[workerIndex] = ex; }
            }) { IsBackground = true };
            threads[worker].Start();
        }

        for (int worker = 0; worker < workerCount; worker++)
        {
            True(threads[worker].Join(TimeSpan.FromSeconds(30)), $"stress worker {worker} timeout");
            if (failures[worker] != null)
                throw new InvalidOperationException($"stress worker {worker} failed", failures[worker]);
        }
        Mi.Collect(true);
    }

    private static uint XorShift(uint value)
    {
        value ^= value << 13;
        value ^= value >> 17;
        value ^= value << 5;
        return value;
    }

    private static int StressSize(uint value)
    {
        uint category = value % 100;
        if (category < 82) return 1 + (int)(value % 8_192);
        if (category < 98) return 8_193 + (int)(value % 1_000_000);
        return 1_000_001 + (int)(value % 7_000_000);
    }

    private static void WritePattern(IntPtr pointer, int size, byte pattern)
    {
        int prefix = Math.Min(size, 256);
        new Span<byte>((void*)pointer, prefix).Fill(pattern);
        *((byte*)pointer + size - 1) = pattern;
    }

    private static void VerifyPattern(IntPtr pointer, int size, byte pattern, string message)
    {
        VerifyPrefix(pointer, size, pattern, message);
        Equal(pattern, *((byte*)pointer + size - 1), message + " last byte");
    }

    private static void VerifyPrefix(IntPtr pointer, int size, byte pattern, string message)
    {
        int prefix = Math.Min(size, 256);
        foreach (byte value in new ReadOnlySpan<byte>((void*)pointer, prefix))
            Equal(pattern, value, message + " prefix");
    }

    private static void HeapLifecycleDoesNotLeakMetadata()
    {
        for (int i = 0; i < 100; i++)
        {
            IntPtr warmup = Mi.HeapNew();
            Mi.HeapDelete(warmup);
        }

        Process process = Process.GetCurrentProcess();
        process.Refresh();
        long before = process.PrivateMemorySize64;

        for (int i = 0; i < 20_000; i++)
        {
            IntPtr heap = Mi.HeapNew();
            True(heap != IntPtr.Zero, "heap creation");
            Mi.HeapDelete(heap);
        }

        process.Refresh();
        long growth = process.PrivateMemorySize64 - before;
        True(growth < 32L * 1024 * 1024, $"heap metadata growth was {growth} bytes");
    }

    private static void True(bool value, string message)
    {
        if (!value) throw new InvalidOperationException($"Assertion failed: {message}");
    }

    private static void Equal<T>(T expected, T actual, string message) where T : IEquatable<T>
    {
        if (!expected.Equals(actual))
            throw new InvalidOperationException($"Assertion failed: {message}; expected {expected}, actual {actual}");
    }

    private static void Throws<T>(Action action, string message) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException($"Assertion failed: {message}");
    }
}
