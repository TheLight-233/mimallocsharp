// C# translation of mimalloc/src/segment.c
// Segment and page allocation within segments
using System;
using System.Runtime.CompilerServices;
using System.Threading;

namespace Mimalloc
{
    /// <summary>
    /// Manages mimalloc segments – large OS allocations (4 MiB) divided into 64-KiB slices.
    /// Each page lives within a segment and maps to one or more contiguous slices.
    /// </summary>
    internal static unsafe partial class MiSegment
    {
        // -------------------------------------------------------
        // Slice / page helpers
        // -------------------------------------------------------

        // Get the first slice of the segment (these are embedded into the segment's allocation)
        // In our managed port, segment + 1 points past the fixed segment_t header.
        // The slice array occupies slices [0..MI_SLICES_PER_SEGMENT).
        // In C: segment->slices[i] is a mi_page_t (which doubles as mi_slice_t).
        // In C#: slices are laid out immediately after the segment struct.
        private static mi_page_t* segment_slices(mi_segment_t* seg)
        {
            // The slice array is allocated just after the segment header.
            // Caller must ensure segments are large enough.
            return (mi_page_t*)((byte*)seg + sizeof(mi_segment_t));
        }

        private static mi_page_t* segment_slice_at(mi_segment_t* seg, nuint idx)
            => segment_slices(seg) + idx;

        // Get the page (= slice) that contains a given pointer
        public static mi_page_t* _mi_segment_page_of(mi_segment_t* segment, void* p)
        {
            nuint diff = (nuint)p - (nuint)segment;
            nuint idx  = diff / MI.MI_SEGMENT_SLICE_SIZE;
            if (idx >= segment->segment_slices) return segment_slice_at(segment, 0);
            if (idx >= segment->slice_entries) idx = segment->slice_entries - 1;
            mi_page_t* slice = segment_slice_at(segment, idx);
            // Walk back using slice_offset to find the span/page head
            if (slice->slice_offset > 0)
            {
                nuint back = (nuint)(slice->slice_offset / (uint)sizeof(mi_page_t));
                slice -= (nint)back;
            }
            return slice;
        }

        // Get segment-start pointer from a page pointer  
        public static mi_segment_t* _mi_page_segment(mi_page_t* page)
            => MiOs._mi_ptr_segment(page);

        // Get start address of page's user memory
        public static byte* _mi_segment_page_start(mi_segment_t* segment, mi_page_t* page, nuint* page_size_out)
        {
            nuint slice_idx = (nuint)((byte*)page - (byte*)segment_slices(segment)) / (nuint)sizeof(mi_page_t);
            nuint psize = (nuint)page->slice_count * MI.MI_SEGMENT_SLICE_SIZE;
            byte* pstart = (byte*)segment + slice_idx * MI.MI_SEGMENT_SLICE_SIZE;

            // apply start offset for cache-friendly alignment (from segment.c)
            nuint start_offset = 0;
            nuint block_size = page->block_size;
            if (block_size > 0 && block_size <= MI.MI_MAX_ALIGN_GUARANTEE)
            {
                nuint adjust = block_size - ((nuint)pstart % block_size);
                if (adjust < block_size && psize >= block_size + adjust)
                    start_offset += adjust;
            }
            if (block_size >= (nuint)sizeof(void*))
            {
                if      (block_size <= 64)  start_offset += 3 * block_size;
                else if (block_size <= 512) start_offset += block_size;
            }
            start_offset = MiLibc._mi_align_up(start_offset, MI.MI_MAX_ALIGN_SIZE);

            if (page_size_out != null) *page_size_out = psize - start_offset;
            return pstart + start_offset;
        }

        // -------------------------------------------------------
        // Commit-mask helpers
        // -------------------------------------------------------
        // bits per commit-mask field = bits in nuint (32-bit: 32, 64-bit: 64)
        private static void mi_commit_mask_create_empty(mi_commit_mask_t* cm)
        {
            nuint* fields = &cm->mask0;
            for (int i = 0; i < 8; i++) fields[i] = 0;
        }

        private static void mi_commit_mask_create_full(mi_commit_mask_t* cm)
        {
            nuint* fields = &cm->mask0;
            for (int i = 0; i < 8; i++) fields[i] = 0;
            for (int i = 0; i < MI.MI_COMMIT_MASK_FIELD_COUNT; i++) fields[i] = MI.MI_NUINT_MAX;
        }

        private static bool mi_commit_mask_is_empty(mi_commit_mask_t* cm)
        {
            nuint* fields = &cm->mask0;
            for (int i = 0; i < MI.MI_COMMIT_MASK_FIELD_COUNT; i++)
                if (fields[i] != 0) return false;
            return true;
        }

        private static bool mi_commit_mask_is_full(mi_commit_mask_t* cm)
        {
            nuint* fields = &cm->mask0;
            for (int i = 0; i < MI.MI_COMMIT_MASK_FIELD_COUNT; i++)
                if (fields[i] != MI.MI_NUINT_MAX) return false;
            return true;
        }

        private static bool mi_commit_mask_all_set(mi_commit_mask_t* commit, mi_commit_mask_t* cm)
        {
            nuint* committed = &commit->mask0;
            nuint* mask = &cm->mask0;
            for (int i = 0; i < MI.MI_COMMIT_MASK_FIELD_COUNT; i++)
                if ((committed[i] & mask[i]) != mask[i]) return false;
            return true;
        }

        private static bool mi_commit_mask_any_set(mi_commit_mask_t* commit, mi_commit_mask_t* cm)
        {
            nuint* committed = &commit->mask0;
            nuint* mask = &cm->mask0;
            for (int i = 0; i < MI.MI_COMMIT_MASK_FIELD_COUNT; i++)
                if ((committed[i] & mask[i]) != 0) return true;
            return false;
        }

        private static void mi_commit_mask_create_intersect(mi_commit_mask_t* left,
            mi_commit_mask_t* right, mi_commit_mask_t* result)
        {
            nuint* l = &left->mask0;
            nuint* r = &right->mask0;
            nuint* dst = &result->mask0;
            for (int i = 0; i < MI.MI_COMMIT_MASK_FIELD_COUNT; i++) dst[i] = l[i] & r[i];
            for (int i = MI.MI_COMMIT_MASK_FIELD_COUNT; i < 8; i++) dst[i] = 0;
        }

        private static void mi_commit_mask_set(mi_commit_mask_t* res, mi_commit_mask_t* cm)
        {
            nuint* dst = &res->mask0;
            nuint* src = &cm->mask0;
            for (int i = 0; i < MI.MI_COMMIT_MASK_FIELD_COUNT; i++) dst[i] |= src[i];
        }

        private static void mi_commit_mask_clear(mi_commit_mask_t* res, mi_commit_mask_t* cm)
        {
            nuint* dst = &res->mask0;
            nuint* src = &cm->mask0;
            for (int i = 0; i < MI.MI_COMMIT_MASK_FIELD_COUNT; i++) dst[i] &= ~src[i];
        }

        private static void mi_commit_mask_create(nuint bitIndex, nuint bitCount, mi_commit_mask_t* cm)
        {
            mi_commit_mask_create_empty(cm);
            if (bitCount == 0) return;
            if (bitIndex == 0 && bitCount == (nuint)MI.MI_COMMIT_MASK_BITS)
            {
                mi_commit_mask_create_full(cm);
                return;
            }

            nuint* fields = &cm->mask0;
            nuint fieldBits = (nuint)MI.MI_BITMAP_FIELD_BITS;
            nuint field = bitIndex / fieldBits;
            nuint offset = bitIndex % fieldBits;
            while (bitCount > 0 && field < (nuint)MI.MI_COMMIT_MASK_FIELD_COUNT)
            {
                nuint available = fieldBits - offset;
                nuint count = bitCount < available ? bitCount : available;
                nuint bits = count == fieldBits
                    ? MI.MI_NUINT_MAX
                    : (((nuint)1 << (int)count) - 1) << (int)offset;
                fields[field] = bits;
                bitCount -= count;
                offset = 0;
                field++;
            }
        }

        private static nuint mi_commit_mask_committed_size(mi_commit_mask_t* cm, nuint total)
        {
            nuint count = 0;
            nuint* fields = &cm->mask0;
            for (int i = 0; i < MI.MI_COMMIT_MASK_FIELD_COUNT; i++)
            {
                nuint mask = fields[i];
                while (mask != 0)
                {
                    count += mask & 1;
                    mask >>= 1;
                }
            }
            return (total / (nuint)MI.MI_COMMIT_MASK_BITS) * count;
        }

        private static bool mi_commit_mask_bit_is_set(mi_commit_mask_t* cm, nuint bit)
        {
            nuint fieldBits = (nuint)MI.MI_BITMAP_FIELD_BITS;
            nuint* fields = &cm->mask0;
            return (fields[bit / fieldBits] & ((nuint)1 << (int)(bit % fieldBits))) != 0;
        }

        private static nuint mi_commit_mask_next_run(mi_commit_mask_t* cm, ref nuint index, out nuint start)
        {
            nuint limit = (nuint)MI.MI_COMMIT_MASK_BITS;
            while (index < limit && !mi_commit_mask_bit_is_set(cm, index)) index++;
            start = index;
            if (index >= limit) return 0;
            while (index < limit && mi_commit_mask_bit_is_set(cm, index)) index++;
            return index - start;
        }

        // -------------------------------------------------------
        // Span-queue helpers (free-slice doubly-linked list)
        // Access tld->span_queue_storage as array of mi_segment_span_queue_t
        // -------------------------------------------------------
        private static mi_segment_span_queue_t* tld_span_queue(mi_segments_tld_t* tld, nuint bin)
        {
            return (mi_segment_span_queue_t*)tld->span_queue_storage + bin;
        }

        // bin for a given slice count (mirrors mi_slice_bin in segment.c)
        private static nuint mi_slice_bin(nuint slice_count)
        {
            if (slice_count <= 1) return slice_count;
            if (slice_count > (nuint)MI.MI_SLICES_PER_SEGMENT) return (nuint)MI.MI_SEGMENT_BIN_MAX;
            nuint sc = slice_count - 1;
            int s = MI.MI_SIZE_BITS - 1 - MiLibc.mi_clz(sc);
            if (s <= 2) return sc + 1;
            nuint bin = (nuint)(uint)(((s << 2) | ((int)(sc >> (s - 2)) & 0x03)) - 4);
            return bin > (nuint)MI.MI_SEGMENT_BIN_MAX ? (nuint)MI.MI_SEGMENT_BIN_MAX : bin;
        }

        private static mi_segment_span_queue_t* mi_span_queue_for(nuint slice_count, mi_segments_tld_t* tld)
            => tld_span_queue(tld, mi_slice_bin(slice_count));

        private static void mi_span_queue_push(mi_segment_span_queue_t* sq, mi_page_t* slice)
        {
            slice->prev = null;
            slice->next = sq->first;
            sq->first = slice;
            if (slice->next != null) slice->next->prev = slice;
            else sq->last = slice;
            slice->block_size = 0; // mark free
        }

        private static void mi_span_queue_delete(mi_segment_span_queue_t* sq, mi_page_t* slice)
        {
            if (slice->prev != null) slice->prev->next = slice->next;
            if (slice == sq->first) sq->first = slice->next;
            if (slice->next != null) slice->next->prev = slice->prev;
            if (slice == sq->last)  sq->last = slice->prev;
            slice->prev = null; slice->next = null;
            slice->block_size = 1; // no longer free
        }

        // -------------------------------------------------------
        // Segment size calculation
        // -------------------------------------------------------
        private static nuint mi_segment_calculate_slices(nuint required, out nuint info_slices)
        {
            nuint page_size = MiOs._mi_os_page_size();
            // In C the fixed slice descriptor array is part of mi_segment_t.
            // This translation stores it immediately after the fixed header,
            // so include it explicitly in the metadata size calculation.
            nuint descriptorSize = (nuint)(MI.MI_SLICES_PER_SEGMENT + 1) * (nuint)sizeof(mi_page_t);
            nuint isize = MiLibc._mi_align_up((nuint)sizeof(mi_segment_t) + descriptorSize, page_size);
            isize = MiLibc._mi_align_up(isize, MI.MI_SEGMENT_SLICE_SIZE);
            info_slices = isize / MI.MI_SEGMENT_SLICE_SIZE;
            nuint segment_size = required == 0
                ? MI.MI_SEGMENT_SIZE
                : MiLibc._mi_align_up(required + isize, MI.MI_SEGMENT_SLICE_SIZE);
            return segment_size / MI.MI_SEGMENT_SLICE_SIZE;
        }

        private static void mi_segment_commit_mask(mi_segment_t* segment, bool conservative,
            byte* p, nuint size, out byte* start, out nuint fullSize, mi_commit_mask_t* cm)
        {
            start = p;
            fullSize = 0;
            mi_commit_mask_create_empty(cm);
            if (size == 0 || segment->kind == mi_segment_kind_t.MI_SEGMENT_HUGE) return;

            nuint segmentSize = segment->segment_size;
            nuint segmentAddress = (nuint)segment;
            nuint address = (nuint)p;
            if (address < segmentAddress || address >= segmentAddress + segmentSize) return;
            nuint requestedStart = address - segmentAddress;
            if (size > segmentSize - requestedStart) return;

            nuint rangeStart = conservative
                ? MiLibc._mi_align_up(requestedStart, MI.MI_COMMIT_SIZE)
                : MiLibc._mi_align_down(requestedStart, MI.MI_MINIMAL_COMMIT_SIZE);
            nuint requestedEnd = requestedStart + size;
            nuint rangeEnd = conservative
                ? MiLibc._mi_align_down(requestedEnd, MI.MI_COMMIT_SIZE)
                : MiLibc._mi_align_up(requestedEnd, MI.MI_MINIMAL_COMMIT_SIZE);
            nuint infoSize = segment->segment_info_slices * MI.MI_SEGMENT_SLICE_SIZE;
            if (requestedStart >= infoSize && rangeStart < infoSize) rangeStart = infoSize;
            if (rangeEnd > segmentSize) rangeEnd = segmentSize;
            if (rangeEnd <= rangeStart) return;

            start = (byte*)segment + rangeStart;
            fullSize = rangeEnd - rangeStart;
            nuint bitIndex = rangeStart / MI.MI_COMMIT_SIZE;
            nuint bitCount = fullSize / MI.MI_COMMIT_SIZE;
            if (bitIndex + bitCount > (nuint)MI.MI_COMMIT_MASK_BITS)
            {
                fullSize = 0;
                mi_commit_mask_create_empty(cm);
                return;
            }
            mi_commit_mask_create(bitIndex, bitCount, cm);
        }

        private static bool mi_segment_commit(mi_segment_t* segment, byte* p, nuint size)
        {
            mi_commit_mask_t mask;
            mi_segment_commit_mask(segment, false, p, size, out byte* start, out nuint fullSize, &mask);
            if (fullSize == 0 || mi_commit_mask_is_empty(&mask)) return true;

            if (!mi_commit_mask_all_set(&segment->commit_mask, &mask))
            {
                mi_commit_mask_t overlap;
                mi_commit_mask_create_intersect(&segment->commit_mask, &mask, &overlap);
                if (!MiOs._mi_os_commit(start, fullSize, null)) return false;
                nuint overlapSize = mi_commit_mask_committed_size(&overlap, segment->segment_size);
                if (overlapSize != 0)
                {
                    fixed (mi_stats_t* stats = &MiStats._mi_stats_main)
                        MiStats._mi_stat_decrease(&stats->committed, overlapSize);
                }
                mi_commit_mask_set(&segment->commit_mask, &mask);
            }

            if (mi_commit_mask_any_set(&segment->purge_mask, &mask))
                segment->purge_expire = mi_clock_add(MiPlatform.ClockNowMilliseconds(),
                    MiOptions.mi_option_get(mi_option_t.mi_option_purge_delay));
            mi_commit_mask_clear(&segment->purge_mask, &mask);
            return true;
        }

        private static bool mi_segment_ensure_committed(mi_segment_t* segment, byte* p, nuint size)
        {
            if (mi_commit_mask_is_full(&segment->commit_mask) &&
                mi_commit_mask_is_empty(&segment->purge_mask)) return true;
            if (segment->kind == mi_segment_kind_t.MI_SEGMENT_HUGE) return true;
            return mi_segment_commit(segment, p, size);
        }

        private static bool mi_segment_purge(mi_segment_t* segment, byte* p, nuint size)
        {
            if (segment->allow_purge == 0) return true;
            mi_commit_mask_t mask;
            mi_segment_commit_mask(segment, true, p, size, out byte* start, out nuint fullSize, &mask);
            if (fullSize == 0 || mi_commit_mask_is_empty(&mask)) return true;

            if (mi_commit_mask_any_set(&segment->commit_mask, &mask))
            {
                mi_commit_mask_t committed;
                mi_commit_mask_create_intersect(&segment->commit_mask, &mask, &committed);
                bool decommitted = MiOs._mi_os_purge(start, fullSize);
                if (decommitted)
                {
                    nuint committedSize = mi_commit_mask_committed_size(&committed, segment->segment_size);
                    if (committedSize < fullSize)
                    {
                        fixed (mi_stats_t* stats = &MiStats._mi_stats_main)
                            MiStats._mi_stat_increase(&stats->committed, fullSize - committedSize);
                    }
                    mi_commit_mask_clear(&segment->commit_mask, &mask);
                }
            }
            mi_commit_mask_clear(&segment->purge_mask, &mask);
            return true;
        }

        private static long mi_clock_add(long now, long delay)
        {
            if (delay <= 0) return now;
            return now > long.MaxValue - delay ? long.MaxValue : now + delay;
        }

        private static void mi_segment_schedule_purge(mi_segment_t* segment, byte* p, nuint size)
        {
            if (segment->allow_purge == 0) return;
            long delay = MiOptions.mi_option_get(mi_option_t.mi_option_purge_delay);
            if (delay < 0) return;
            if (delay == 0)
            {
                mi_segment_purge(segment, p, size);
                return;
            }

            mi_commit_mask_t mask;
            mi_segment_commit_mask(segment, true, p, size, out _, out nuint fullSize, &mask);
            if (fullSize == 0 || mi_commit_mask_is_empty(&mask)) return;
            mi_commit_mask_t committed;
            mi_commit_mask_create_intersect(&segment->commit_mask, &mask, &committed);
            mi_commit_mask_set(&segment->purge_mask, &committed);

            long now = MiPlatform.ClockNowMilliseconds();
            if (segment->purge_expire == 0)
                segment->purge_expire = mi_clock_add(now, delay);
            else if (segment->purge_expire <= now)
            {
                long extend = MiOptions.mi_option_purge_extend_delay();
                if (mi_clock_add(segment->purge_expire, extend) <= now)
                    mi_segment_try_purge(segment, true);
                else
                    segment->purge_expire = mi_clock_add(now, extend);
            }
            else
            {
                segment->purge_expire = mi_clock_add(segment->purge_expire,
                    MiOptions.mi_option_purge_extend_delay());
            }
        }

        private static void mi_segment_try_purge(mi_segment_t* segment, bool force)
        {
            if (segment->allow_purge == 0 || segment->purge_expire == 0 ||
                mi_commit_mask_is_empty(&segment->purge_mask)) return;
            if (!force && MiPlatform.ClockNowMilliseconds() < segment->purge_expire) return;

            mi_commit_mask_t mask = segment->purge_mask;
            segment->purge_expire = 0;
            mi_commit_mask_create_empty(&segment->purge_mask);
            nuint index = 0;
            while (index < (nuint)MI.MI_COMMIT_MASK_BITS)
            {
                nuint count = mi_commit_mask_next_run(&mask, ref index, out nuint runStart);
                if (count == 0) break;
                mi_segment_purge(segment,
                    (byte*)segment + runStart * MI.MI_COMMIT_SIZE,
                    count * MI.MI_COMMIT_SIZE);
            }
        }

        // -------------------------------------------------------
        // Segment allocation from OS
        // -------------------------------------------------------
        private static mi_segment_t* mi_segment_os_alloc(nuint slice_count, nuint* info_slices_out,
            bool eager_commit, mi_segments_tld_t* tld, nuint alignment = 0, nuint alignOffset = 0)
        {
            nuint info_slices;
            mi_segment_calculate_slices(0, out info_slices); // full segment
            nuint segment_size = slice_count * MI.MI_SEGMENT_SLICE_SIZE;

            bool commit = eager_commit || !MiPlatform.SupportsVirtualMemory;
            void* p;
            mi_memid_t memid;
            // v2.3.2 no longer has the old global segment cache. Reusing a raw
            // segment here also retained stale slice descriptors across thread
            // lifetimes. Allocate a fresh mapping and let arenas provide reuse
            // once their translation is complete.
            if (alignment > MI.MI_SEGMENT_ALIGN)
                p = MiOs._mi_os_alloc_aligned_at_offset(segment_size, alignment, alignOffset,
                    commit, false, &memid);
            else
                p = MiOs._mi_os_alloc_aligned(segment_size, MI.MI_SEGMENT_ALIGN,
                    commit, false, &memid);
            if (p == null) return null;

            mi_commit_mask_t commitMask;
            if (commit)
            {
                mi_commit_mask_create_full(&commitMask);
            }
            else
            {
                nuint commitNeeded = MiLibc._mi_divide_up(
                    info_slices * MI.MI_SEGMENT_SLICE_SIZE, MI.MI_COMMIT_SIZE);
                mi_commit_mask_create(0, commitNeeded, &commitMask);
                if (!MiOs._mi_os_commit(p, commitNeeded * MI.MI_COMMIT_SIZE, null))
                {
                    MiOs._mi_os_free_ex(p, segment_size, 0, memid);
                    return null;
                }
            }

            mi_segment_t* segment = (mi_segment_t*)p;
            segment->memid           = memid;
            segment->allow_decommit  = (byte)(MiPlatform.SupportsVirtualMemory && memid.is_pinned == 0 ? 1 : 0);
            segment->allow_purge     = (byte)(segment->allow_decommit != 0 &&
                MiOptions.mi_option_get(mi_option_t.mi_option_purge_delay) >= 0 ? 1 : 0);
            segment->segment_size    = segment_size;
            segment->subproc         = tld->subproc;
            segment->segment_slices  = slice_count;
            segment->segment_info_slices = info_slices;
            segment->kind            = mi_segment_kind_t.MI_SEGMENT_NORMAL;
            segment->slice_entries   = slice_count > (nuint)MI.MI_SLICES_PER_SEGMENT
                ? (nuint)MI.MI_SLICES_PER_SEGMENT : slice_count;
            segment->purge_expire    = 0;
            segment->free_is_zero    = memid.initially_zero;
            segment->cookie          = MiOs._mi_ptr_cookie(segment);
            MiAtomic.store_release(&segment->thread_id, MiPlatform.CurrentThreadId());

            segment->commit_mask = commitMask;
            mi_commit_mask_create_empty(&segment->purge_mask);

            // Track stats
            fixed (mi_stats_t* _ss = &MiStats._mi_stats_main) { MiStats._mi_stat_increase(&_ss->segments, 1); }
            tld->count++;
            if (tld->count > tld->peak_count) tld->peak_count = tld->count;
            tld->current_size += segment_size;
            if (tld->current_size > tld->peak_size) tld->peak_size = tld->current_size;

            if (info_slices_out != null) *info_slices_out = info_slices;

            // Register in segment map
            MiSegmentMap._mi_segment_map_allocated_at(segment);
            return segment;
        }


        // -------------------------------------------------------
        // Remove all free spans of a segment from the span queues.
        // MUST be called before freeing the segment's memory.
        // -------------------------------------------------------
        private static void mi_segment_remove_from_span_queues(mi_segment_t* segment, mi_segments_tld_t* tld)
        {
            nuint info = segment->segment_info_slices;
            nuint total = segment->segment_slices;
            nuint i = info;
            while (i < total)
            {
                mi_page_t* slice = segment_slices(segment) + (nint)i;
                if (slice->block_size == 0 && slice->slice_count > 0 && slice->slice_offset == 0)
                {
                    // This is a free span head — remove it from its queue
                    mi_segment_span_queue_t* sq = mi_span_queue_for(slice->slice_count, tld);
                    // Walk the queue to find and remove this exact entry
                    if (sq->first == slice || slice->prev != null || slice->next != null)
                    {
                        mi_span_queue_delete(sq, slice);
                    }
                    // Queue deletion uses block_size=1 as a transient marker;
                    // abandoned free spans must remain marked free.
                    slice->block_size = 0;
                    i += (nuint)slice->slice_count;
                }
                else if (slice->slice_count > 0)
                {
                    i += (nuint)slice->slice_count;
                }
                else
                {
                    i++; // intermediate slice; skip
                }
            }
        }

        // -------------------------------------------------------
        // Segment free
        // -------------------------------------------------------
        public static void mi_segment_os_free(mi_segment_t* segment, mi_segments_tld_t* tld)
        {
            nuint committedSize = mi_commit_mask_committed_size(
                &segment->commit_mask, segment->segment_size);
            MiAtomic.store_release(&segment->thread_id, 0);
            MiSegmentMap._mi_segment_map_freed_at(segment);
            nuint segment_size = segment->segment_size;
            fixed (mi_stats_t* s = &MiStats._mi_stats_main)
                MiStats._mi_stat_decrease(&s->segments, 1);
            tld->count--;
            tld->current_size -= segment_size;
            if (segment->was_reclaimed != 0)
            {
                if (tld->reclaim_count > 0) tld->reclaim_count--;
                segment->was_reclaimed = 0;
            }

            MiOs._mi_os_free_ex(segment, segment_size, committedSize, segment->memid);
        }

        // -------------------------------------------------------
        // Span free / allocate
        // -------------------------------------------------------
        private static void mi_segment_span_free(mi_segment_t* segment, nuint slice_index, nuint slice_count,
            bool allow_purge, mi_segments_tld_t* tld)
        {
            mi_page_t* slice = segment_slice_at(segment, slice_index);
            slice->slice_count  = (uint)slice_count;
            slice->slice_offset = 0;
            if (slice_count > 1)
            {
                // Set back-offsets for ALL intermediate slices so _mi_segment_page_of
                // can walk back from any slice to the span start.
                // Also clear next/prev to prevent stale queue traversal.
                for (nuint i = 1; i < slice_count; i++)
                {
                    mi_page_t* si = slice + (nint)i;
                    si->slice_count  = 0;
                    si->slice_offset = (uint)((nuint)sizeof(mi_page_t) * i);
                    si->block_size   = 0;
                    si->next         = null;
                    si->prev         = null;
                }
            }
            if (allow_purge)
            {
                mi_segment_schedule_purge(segment,
                    (byte*)segment + slice_index * MI.MI_SEGMENT_SLICE_SIZE,
                    slice_count * MI.MI_SEGMENT_SLICE_SIZE);
            }
            bool huge_or_abandoned = segment->kind == mi_segment_kind_t.MI_SEGMENT_HUGE
                                  || MiAtomic.load_relaxed(&segment->thread_id) == 0;
            if (!huge_or_abandoned)
            {
                mi_segment_span_queue_t* sq = mi_span_queue_for(slice_count, tld);
                mi_span_queue_push(sq, slice);
            }
            else
            {
                slice->block_size = 0;
            }
        }

        private static mi_page_t* mi_segment_span_allocate(mi_segment_t* segment, nuint slice_index, nuint slice_count)
        {
            byte* pageStart = (byte*)segment + slice_index * MI.MI_SEGMENT_SLICE_SIZE;
            if (!mi_segment_ensure_committed(segment, pageStart,
                slice_count * MI.MI_SEGMENT_SLICE_SIZE)) return null;

            mi_page_t* slice = segment_slice_at(segment, slice_index);
            slice->slice_offset = 0;
            slice->slice_count  = (uint)slice_count;
            nuint bsize = slice_count * MI.MI_SEGMENT_SLICE_SIZE;
            slice->block_size   = bsize;

            // set back-pointers for first few slices
            nuint extra = slice_count - 1;
            if (extra > 8) extra = 8; // MI_MAX_SLICE_OFFSET_COUNT
            if (slice_index + extra >= segment->slice_entries)
                extra = segment->slice_entries - slice_index - 1;
            for (nuint i = 1; i <= extra; i++)
            {
                mi_page_t* sn = slice + (nint)i;
                sn->slice_offset = (uint)((nuint)sizeof(mi_page_t) * i);
                sn->slice_count  = 0;
                sn->block_size   = 1;
            }
            // last slice back-pointer
            if (slice_count > 1)
            {
                nuint lastIndex = slice_index + slice_count - 1;
                if (lastIndex >= segment->slice_entries) lastIndex = segment->slice_entries - 1;
                mi_page_t* last = segment_slice_at(segment, lastIndex);
                last->slice_offset = (uint)((nuint)sizeof(mi_page_t) * (slice_count - 1));
                if (lastIndex != slice_index + slice_count - 1)
                    last->slice_offset = (uint)((nuint)sizeof(mi_page_t) * (lastIndex - slice_index));
                last->slice_count  = 0;
                last->block_size   = 1;
            }

            mi_page_t* page = slice;
            page->is_committed = true;
            page->is_zero_init = segment->free_is_zero != 0;
            page->is_huge      = segment->kind == mi_segment_kind_t.MI_SEGMENT_HUGE;
            segment->used++;
            return page;
        }

        private static void mi_segment_slice_split(mi_segment_t* segment, mi_page_t* slice, nuint slice_count, mi_segments_tld_t* tld)
        {
            if (slice->slice_count <= slice_count) return;
            nuint slice_idx = (nuint)((byte*)slice - (byte*)segment_slices(segment)) / (nuint)sizeof(mi_page_t);
            nuint next_index = slice_idx + slice_count;
            nuint next_count = (nuint)slice->slice_count - slice_count;
            mi_segment_span_free(segment, next_index, next_count, false, tld);
            slice->slice_count = (uint)slice_count;
        }

        // -------------------------------------------------------
        // Find a free span and allocate a page from it
        // -------------------------------------------------------
        private static mi_page_t* mi_segments_page_find_and_allocate(nuint slice_count, int req_arena_id, mi_segments_tld_t* tld)
        {
            mi_segment_span_queue_t* sq = mi_span_queue_for(slice_count, tld);
            for (nuint bin = mi_slice_bin(slice_count); bin <= (nuint)MI.MI_SEGMENT_BIN_MAX; bin++, sq++)
            {
                mi_page_t* slice = sq->first;
                mi_page_t* slice_next = null;
                while (slice != null)
                {
                    // Safely read next BEFORE any other dereference
                    try { slice_next = slice->next; } catch { break; }
                    
                    mi_segment_t* segment = MiOs._mi_ptr_segment(slice);
                    // Guard: segment must be 4MiB-aligned (our allocation guarantee)
                    if ((nuint)segment < MI.MI_SEGMENT_ALIGN)
                    { slice = slice_next; continue; }
                    // Guard: slice must be in segment's slice array region
                    if ((nuint)slice < (nuint)segment + (nuint)sizeof(mi_segment_t))
                    { slice = slice_next; continue; }
                    // Guard: slice must be a valid free span head
                    if (slice->block_size != 0 || slice->slice_offset != 0)
                    { slice = slice_next; continue; }
                    // Guard: segment must be in heap region (registered in our segment map)
                    if (!MiSegmentMap.mi_is_in_heap_region(slice))
                    { slice = slice_next; continue; }
                    // check arena id compatibility
                    try {
                        if (req_arena_id != 0 && segment->memid.memkind == MI.MI_MEM_ARENA
                            && segment->memid.mem.arena.id != req_arena_id)
                        { slice = slice_next; continue; }
                    } catch { slice = slice_next; continue; }

                    if (slice->slice_count >= slice_count)
                    {
                        // remove from free list
                        mi_span_queue_delete(sq, slice);
                        nuint slice_idx = (nuint)((byte*)slice - (byte*)segment_slices(segment)) / (nuint)sizeof(mi_page_t);
                        // split remainder
                        mi_segment_slice_split(segment, slice, slice_count, tld);
                        mi_page_t* page = mi_segment_span_allocate(segment, slice_idx, slice_count);
                        if (page == null)
                        {
                            mi_segment_span_free_coalesce(slice, tld);
                            return null;
                        }
                        return page;
                    }
                    slice = slice_next;
                }
            }
            return null;
        }

        // -------------------------------------------------------
        // Allocate a fresh segment and carve out a page
        // -------------------------------------------------------
        private static mi_page_t* mi_segment_alloc(nuint slice_count, nuint page_alignment, mi_segments_tld_t* tld)
        {
            long eagerDelay = MiOptions.mi_option_get(mi_option_t.mi_option_eager_commit_delay);
            bool eagerDelayed = MiInit.mi_current_thread_count() > 1 && eagerDelay > 0 &&
                tld->peak_count < (nuint)eagerDelay;
            bool eager_commit = !eagerDelayed &&
                MiOptions.mi_option_is_enabled(mi_option_t.mi_option_eager_commit);
            nuint info_slices;
            mi_segment_t* segment = mi_segment_os_alloc((nuint)MI.MI_SLICES_PER_SEGMENT, &info_slices, eager_commit, tld);
            if (segment == null) return null;

            // set up the info-slices as used
            segment->segment_info_slices = info_slices;
            // mark info slices as used so they are never allocated as pages
            for (nuint i = 0; i < info_slices; i++)
            {
                mi_page_t* s = segment_slice_at(segment, i);
                s->block_size   = 1;
                s->slice_count  = 1;
                s->slice_offset = 0;
            }

            // add the rest as one big free span
            nuint free_count = (nuint)MI.MI_SLICES_PER_SEGMENT - info_slices;
            mi_segment_span_free(segment, info_slices, free_count, false, tld);

            // Find the freshly-added free span by searching upward from target bin.
            // (The large free span is in a higher bin; search finds it automatically.)
            nuint page_slice_count = slice_count == 0 ? 1 : slice_count;
            return mi_segments_page_find_and_allocate(page_slice_count, 0, tld);
        }

        // -------------------------------------------------------
        // Public API: allocate a page inside a segment
        // -------------------------------------------------------
        public static mi_page_t* _mi_segment_page_alloc(mi_heap_t* heap, nuint block_size, nuint page_alignment, mi_segments_tld_t* tld)
        {
            nuint slice_count;
            if (page_alignment > MI.MI_BLOCK_ALIGNMENT_MAX || block_size > MI.MI_LARGE_OBJ_SIZE_MAX)
            {
                return mi_segment_huge_page_alloc(block_size, page_alignment, tld);
            }
            if (block_size <= MI.MI_SMALL_OBJ_SIZE_MAX)
                slice_count = 1;
            else if (block_size <= MI.MI_MEDIUM_OBJ_SIZE_MAX)
                slice_count = 8;
            else
                slice_count = MiLibc._mi_divide_up(block_size, MI.MI_SEGMENT_SLICE_SIZE);

            int arena_id = heap != null ? heap->arena_id : 0;
            mi_page_t* page_found = mi_segments_page_find_and_allocate(slice_count, arena_id, tld);
            if (page_found != null) return page_found;

            if (heap != null && mi_segment_try_reclaim_os(heap, block_size, tld,
                out bool rightPageReclaimed))
            {
                page_found = mi_segments_page_find_and_allocate(slice_count, arena_id, tld);
                if (page_found != null) return page_found;
                // Signal the page layer to retry its queue when reclaim made a
                // matching partially free page available.
                if (rightPageReclaimed) return null;
            }

            // no free span found: allocate a new segment
            return mi_segment_alloc(slice_count, page_alignment, tld);
        }

        // Huge page: dedicated segment
        private static mi_page_t* mi_segment_huge_page_alloc(nuint block_size, nuint page_alignment, mi_segments_tld_t* tld)
        {
            // size for segment = block_size + segment header, rounded up
            nuint info_slices;
            nuint total_slices = mi_segment_calculate_slices(block_size, out info_slices);

            nuint alignment = MI.MI_SEGMENT_ALIGN;
            nuint alignOffset = 0;
            if (page_alignment > MI.MI_SEGMENT_ALIGN)
            {
                alignment = page_alignment;
                nuint infoSize = info_slices * MI.MI_SEGMENT_SLICE_SIZE;
                alignOffset = MiLibc._mi_align_up(infoSize, MI.MI_SEGMENT_ALIGN);
                nuint extra = alignOffset - infoSize;
                total_slices = mi_segment_calculate_slices(block_size + extra, out info_slices);
            }

            mi_segment_t* segment = mi_segment_os_alloc(total_slices, null, true, tld,
                alignment, alignOffset);
            if (segment == null) return null;

            segment->kind = mi_segment_kind_t.MI_SEGMENT_HUGE;
            segment->segment_info_slices = info_slices;
            for (nuint i = 0; i < info_slices; i++)
            {
                mi_page_t* s = segment_slice_at(segment, i);
                s->block_size = 1; s->slice_count = 1; s->slice_offset = 0;
            }
            nuint page_slices = total_slices - info_slices;
            return mi_segment_span_allocate(segment, info_slices, page_slices);
        }

        // -------------------------------------------------------
        // Page free within segment
        // -------------------------------------------------------
        private static void mi_segment_page_clear(mi_page_t* page, mi_segments_tld_t* tld)
        {
            mi_segment_t* segment = _mi_page_segment(page);
            segment->used--;

            fixed (mi_stats_t* stats = &MiStats._mi_stats_main)
                MiStats._mi_stat_decrease(&stats->pages, 1);

            nuint slice_count = page->slice_count;
            // clear page
            page->block_size   = 0;
            page->slice_count  = (uint)slice_count;
            page->is_zero_init = false;

            // coalesce with neighbors and add back to free list
            mi_segment_span_free_coalesce(page, tld);
            segment->free_is_zero = 0;
        }

        public static void _mi_segment_page_free(mi_page_t* page, bool force, mi_segments_tld_t* tld)
        {
            mi_segment_t* segment = _mi_page_segment(page);
            mi_segment_page_clear(page, tld);

            // free segment if empty
            if (segment->used == 0)
            {
                // Remove all free spans from TLD queues BEFORE freeing the memory
                // to prevent dangling pointers in span queue traversal.
                mi_segment_remove_from_span_queues(segment, tld);
                mi_segment_os_free(segment, tld);
            }
            else if (segment->used == segment->abandoned)
            {
                mi_segment_abandon(segment, tld);
            }
            else
            {
                mi_segment_try_purge(segment, false);
            }
        }

        private static void mi_segment_span_free_coalesce(mi_page_t* slice, mi_segments_tld_t* tld)
        {
            mi_segment_t* segment = MiOs._mi_ptr_segment(slice);
            if (segment->kind == mi_segment_kind_t.MI_SEGMENT_HUGE)
            {
                slice->block_size = 0;
                return;
            }

            nuint slice_count = slice->slice_count;
            nuint slice_idx   = (nuint)((byte*)slice - (byte*)segment_slices(segment)) / (nuint)sizeof(mi_page_t);

            // coalesce with next
            mi_page_t* next_slice = segment_slice_at(segment, slice_idx + slice_count);
            if (slice_idx + slice_count < segment->segment_slices && next_slice->block_size == 0)
            {
                nuint next_sq_count = next_slice->slice_count;
                mi_segment_span_queue_t* next_sq = mi_span_queue_for(next_sq_count, tld);
                mi_span_queue_delete(next_sq, next_slice);
                slice_count += next_sq_count;
            }

            // coalesce with previous
            if (slice_idx > segment->segment_info_slices)
            {
                mi_page_t* prev_last = segment_slice_at(segment, slice_idx - 1);
                if (prev_last->slice_count == 0 && prev_last->slice_offset > 0 && prev_last->block_size == 0)
                {
                    nuint back = (nuint)(prev_last->slice_offset / (uint)sizeof(mi_page_t));
                    mi_page_t* prev_first = prev_last - (nint)back;
                    if (prev_first->block_size == 0)
                    {
                        mi_segment_span_queue_t* prev_sq = mi_span_queue_for(prev_first->slice_count, tld);
                        mi_span_queue_delete(prev_sq, prev_first);
                        slice_count += prev_first->slice_count;
                        slice = prev_first;
                        slice_idx -= prev_first->slice_count;
                    }
                }
            }

            // re-add merged span
            mi_segment_span_free(segment, slice_idx, slice_count, true, tld);
        }

        // -------------------------------------------------------
        // Page abandon (for thread-exit)
        // -------------------------------------------------------
        public static void _mi_segment_page_abandon(mi_page_t* page, mi_segments_tld_t* tld)
        {
            mi_segment_t* segment = _mi_page_segment(page);
            segment->abandoned++;
            fixed (mi_stats_t* stats = &MiStats._mi_stats_main)
                MiStats._mi_stat_increase(&stats->pages_abandoned, 1);
            if (segment->used == segment->abandoned)
                mi_segment_abandon(segment, tld);
        }

        // -------------------------------------------------------
        // Collect / purge expired decommit ranges in a segment
        // -------------------------------------------------------
        public static void _mi_segment_collect(mi_segment_t* segment, bool force)
        {
            mi_segment_try_purge(segment, force);
        }
    }
}
