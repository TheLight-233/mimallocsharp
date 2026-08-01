// C# translation of the OS-segment portions of arena-abandon.c and segment.c.
// MiMallocSharp does not allocate segments from arenas yet, so abandoned
// segments use the upstream locked per-subprocess OS list.
using System;

namespace Mimalloc
{
    internal static unsafe partial class MiSegment
    {
        private static void mi_abandoned_os_mark(mi_segment_t* segment)
        {
            mi_subproc_t* subproc = segment->subproc;
            MiAtomic.store_release(&segment->thread_id, 0);
            MiLock.acquire(&subproc->abandoned_os_lock);
            try
            {
                mi_segment_t* previous = subproc->abandoned_os_list_tail;
                if (previous != null) previous->abandoned_os_next = segment;
                else subproc->abandoned_os_list = segment;
                subproc->abandoned_os_list_tail = segment;
                segment->abandoned_os_prev = previous;
                segment->abandoned_os_next = null;
                MiAtomic.increment_relaxed(&subproc->abandoned_os_list_count);
                MiAtomic.increment_relaxed(&subproc->abandoned_count);
            }
            finally
            {
                MiLock.release(&subproc->abandoned_os_lock);
            }
        }

        private static bool mi_abandoned_os_remove_locked(mi_subproc_t* subproc,
            mi_segment_t* segment, bool setOwner)
        {
            mi_segment_t* next = segment->abandoned_os_next;
            mi_segment_t* previous = segment->abandoned_os_prev;
            if (next == null && previous == null && subproc->abandoned_os_list != segment)
                return false;

            if (previous != null) previous->abandoned_os_next = next;
            else subproc->abandoned_os_list = next;
            if (next != null) next->abandoned_os_prev = previous;
            else subproc->abandoned_os_list_tail = previous;
            segment->abandoned_os_next = null;
            segment->abandoned_os_prev = null;
            MiAtomic.decrement_relaxed(&subproc->abandoned_count);
            MiAtomic.decrement_relaxed(&subproc->abandoned_os_list_count);
            if (setOwner)
                MiAtomic.store_release(&segment->thread_id, MiPlatform.CurrentThreadId());
            return true;
        }

        private static bool mi_abandoned_os_clear(mi_segment_t* segment)
        {
            if (segment->memid.memkind == MI.MI_MEM_ARENA) return false;
            mi_subproc_t* subproc = segment->subproc;
            if (!MiLock.try_acquire(&subproc->abandoned_os_lock)) return false;
            try
            {
                return mi_abandoned_os_remove_locked(subproc, segment, true);
            }
            finally
            {
                MiLock.release(&subproc->abandoned_os_lock);
            }
        }

        private static mi_segment_t* mi_abandoned_os_pop(mi_subproc_t* subproc)
        {
            MiLock.acquire(&subproc->abandoned_os_lock);
            try
            {
                mi_segment_t* segment = subproc->abandoned_os_list;
                if (segment == null) return null;
                if (!mi_abandoned_os_remove_locked(subproc, segment, true)) return null;
                return segment;
            }
            finally
            {
                MiLock.release(&subproc->abandoned_os_lock);
            }
        }

        private static void mi_segment_abandon(mi_segment_t* segment, mi_segments_tld_t* tld)
        {
            if (segment->used == 0 || segment->used != segment->abandoned) return;

            mi_segment_remove_from_span_queues(segment, tld);
            mi_segment_try_purge(segment,
                segment->memid.memkind != MI.MI_MEM_ARENA ||
                MiOptions.mi_option_is_enabled(mi_option_t.mi_option_abandoned_page_purge));

            fixed (mi_stats_t* stats = &MiStats._mi_stats_main)
            {
                MiStats._mi_stat_increase(&stats->segments_abandoned, 1);
                MiStats._mi_stat_decrease(&stats->segments, 1);
            }
            if (tld->count > 0) tld->count--;
            if (tld->current_size >= segment->segment_size)
                tld->current_size -= segment->segment_size;
            segment->abandoned_visits = 1;
            if (segment->was_reclaimed != 0)
            {
                if (tld->reclaim_count > 0) tld->reclaim_count--;
                segment->was_reclaimed = 0;
            }
            mi_abandoned_os_mark(segment);
        }

        private static bool mi_span_queue_contains(mi_segment_span_queue_t* queue, mi_page_t* slice)
        {
            for (mi_page_t* current = queue->first; current != null; current = current->next)
                if (current == slice) return true;
            return false;
        }

        private static void mi_segment_add_free_spans(mi_segment_t* segment, mi_segments_tld_t* tld)
        {
            if (segment->kind == mi_segment_kind_t.MI_SEGMENT_HUGE) return;
            nuint index = segment->segment_info_slices;
            while (index < segment->slice_entries)
            {
                mi_page_t* slice = segment_slice_at(segment, index);
                nuint count = slice->slice_count;
                if (count == 0) break;
                if (slice->block_size == 0)
                {
                    mi_segment_span_queue_t* queue = mi_span_queue_for(count, tld);
                    if (!mi_span_queue_contains(queue, slice)) mi_span_queue_push(queue, slice);
                }
                index += count;
            }
        }

        private static mi_segment_t* mi_segment_reclaim(mi_segment_t* segment, mi_heap_t* heap,
            nuint requestedBlockSize, out bool rightPageReclaimed, mi_segments_tld_t* tld)
        {
            rightPageReclaimed = false;
            MiAtomic.store_release(&segment->thread_id, MiPlatform.CurrentThreadId());
            segment->abandoned_visits = 0;
            segment->was_reclaimed = 1;
            tld->reclaim_count++;
            tld->count++;
            tld->current_size += segment->segment_size;
            if (tld->count > tld->peak_count) tld->peak_count = tld->count;
            if (tld->current_size > tld->peak_size) tld->peak_size = tld->current_size;
            fixed (mi_stats_t* stats = &MiStats._mi_stats_main)
            {
                MiStats._mi_stat_decrease(&stats->segments_abandoned, 1);
                MiStats._mi_stat_increase(&stats->segments, 1);
            }

            mi_page_t** pages = stackalloc mi_page_t*[MI.MI_SLICES_PER_SEGMENT];
            nuint pageCount = 0;
            nuint index = segment->segment_info_slices;
            while (index < segment->slice_entries)
            {
                mi_page_t* slice = segment_slice_at(segment, index);
                nuint count = slice->slice_count;
                if (count == 0) break;
                if (slice->block_size > 0) pages[pageCount++] = slice;
                index += count;
            }

            for (nuint i = 0; i < pageCount; i++)
            {
                mi_page_t* page = pages[i];
                if (segment->abandoned > 0) segment->abandoned--;
                fixed (mi_stats_t* stats = &MiStats._mi_stats_main)
                    MiStats._mi_stat_decrease(&stats->pages_abandoned, 1);

                MiPage.mi_page_set_heap(page, heap);
                MiPage._mi_page_use_delayed_free(page, mi_delayed_t.MI_USE_DELAYED_FREE, true);
                MiPage._mi_page_free_collect(page, false);
                if (MiPage.mi_page_all_free(page))
                {
                    MiPage.mi_page_set_heap(page, null);
                    mi_segment_page_clear(page, tld);
                }
                else
                {
                    MiPage._mi_page_reclaim(heap, page);
                    if (requestedBlockSize != 0 && page->block_size == requestedBlockSize &&
                        MiPage.mi_page_immediate_available(page))
                        rightPageReclaimed = true;
                }
            }

            segment->abandoned = 0;
            if (segment->used == 0)
            {
                mi_segment_remove_from_span_queues(segment, tld);
                mi_segment_os_free(segment, tld);
                rightPageReclaimed = false;
                return null;
            }

            mi_segment_add_free_spans(segment, tld);
            return segment;
        }

        private static bool mi_segment_try_reclaim_os(mi_heap_t* heap, nuint requestedBlockSize,
            mi_segments_tld_t* tld, out bool rightPageReclaimed)
        {
            rightPageReclaimed = false;
            if (heap == null || heap->no_reclaim != 0) return false;
            mi_segment_t* segment = mi_abandoned_os_pop(tld->subproc);
            if (segment == null) return false;
            mi_segment_reclaim(segment, heap, requestedBlockSize, out rightPageReclaimed, tld);
            return true;
        }

        public static bool _mi_segment_attempt_reclaim(mi_heap_t* heap, mi_segment_t* segment)
        {
            if (heap == null || heap->no_reclaim != 0 ||
                MiAtomic.load_relaxed(&segment->thread_id) != 0 ||
                segment->subproc != heap->tld->segments.subproc) return false;
            if (!mi_abandoned_os_clear(segment)) return false;
            return mi_segment_reclaim(segment, heap, 0, out _, &heap->tld->segments) != null;
        }

        public static void _mi_abandoned_collect(mi_heap_t* heap, bool force, mi_segments_tld_t* tld)
        {
            if (!force || heap == null || heap->no_reclaim != 0) return;
            nuint count = MiAtomic.load_relaxed(&tld->subproc->abandoned_os_list_count);
            for (nuint i = 0; i < count; i++)
            {
                mi_segment_t* segment = mi_abandoned_os_pop(tld->subproc);
                if (segment == null) break;
                mi_segment_reclaim(segment, heap, 0, out _, tld);
            }
        }
    }
}
