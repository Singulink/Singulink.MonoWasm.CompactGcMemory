// Singulink.MonoWasm.CompactGcMemory: a page allocator for the Mono WebAssembly runtime's GC memory.
// https://github.com/Singulink/Singulink.MonoWasm.CompactGcMemory (MIT license). HOW-IT-WORKS.md explains the design and lists every invariant
// this file relies on, with where the runtime guarantees it.
//
// On browser-wasm, Mono's mono_valloc_aligned is posix_memalign, and its GC asks for each 16 KB block of the managed heap on its own, aligned to
// 16 KB. dlmalloc leaves a free gap of almost 16 KB in front of each, so the heap costs about twice its size in linear memory, which never shrinks
// (dotnet/runtime#136152). This file is linked under mono_valloc, mono_valloc_aligned and mono_vfree with the linker's --wrap: page-aligned requests
// of whole 16 KB pages are carved out of slabs (one posix_memalign per slab), and every other request goes to Mono's own functions unchanged.
//
// Build with -DSINGULINK_CGM_CHECKED=1 (the package's checked mode) for guard checks that abort the app on the first inconsistency.

#include <stddef.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <unistd.h>
#include <sys/types.h>
#include <emscripten.h>

#ifndef SINGULINK_CGM_CHECKED
#define SINGULINK_CGM_CHECKED 0
#endif

// Mono's page size on WebAssembly (mono_pagesize () in mono-mmap-wasm.c), which is also its GC's block size.
#define CGM_PAGE ((size_t)16384)

// Pages per slab (2 to 64: one 64-bit bitmap each). A slab costs one posix_memalign, so at most one alignment gap of under 16 KB per slab;
// smaller slabs empty sooner after a peak (HOW-IT-WORKS.md, "Fragmentation"). The package's build files set it from the app's
// MonoWasmCompactGcMemorySlabBlocks (4, 8, 16, 32 or 64) in a small file that defines it and includes this one.
#ifndef CGM_SLAB_PAGES
#define CGM_SLAB_PAGES 16
#endif
#define CGM_SLAB_BYTES (CGM_PAGE * CGM_SLAB_PAGES)

// Larger requests pass through to Mono's own function: their single alignment gap is small next to them, and a request must fit in a slab.
#define CGM_MAX_SERVE_PAGES (CGM_SLAB_PAGES < 16 ? CGM_SLAB_PAGES : 16)

// Slabs that became entirely free are kept, up to this many, before the next one goes back to malloc.
#define CGM_KEEP_EMPTY_SLABS 2

#define CGM_ALL ((uint64_t)-1)

// mono-mmap.h: MONO_MMAP_NOZERO = 1 << 10. The caller doesn't need the memory zeroed.
#define CGM_MONO_MMAP_NOZERO (1 << 10)

// The statistics' first value, which tells a reader that the allocator is linked in, and the layout's version.
#define CGM_STATS_MAGIC 0x43474D32 // "CGM2": 64-bit values

#if CGM_SLAB_PAGES < 2 || CGM_SLAB_PAGES > 64
#error "CGM_SLAB_PAGES must be between 2 and 64"
#endif

// Mono's own functions, which --wrap renames.
void *__real_mono_valloc (void *addr, size_t length, int flags, int type);
void *__real_mono_valloc_aligned (size_t size, size_t alignment, int flags, int type);
int __real_mono_vfree (void *addr, size_t length, int type);

// mono-mmap.c. Mono's mono_valloc_aligned and mono_vfree account for the memory they hand out and take back: so do the pages served here.
void mono_account_mem (int type, ssize_t size);

typedef struct
{
	uintptr_t base;  // CGM_SLAB_BYTES from posix_memalign, aligned to CGM_PAGE
	uint64_t used;   // bit i: page i is handed out
	uint64_t start;  // bit i: page i is the first page of an allocation (a subset of used)
	uint64_t dirty;  // bit i: page i may hold non-zero bytes
	uint64_t freed;  // bit i: page i was freed here and not handed out since (checked mode fills such pages with a poison)
} cgm_slab;

// All state below is only touched with cgm_lock_word held, except the statistics marked atomic.
static cgm_slab *slabs;          // sorted by base address
static int slab_count, slab_capacity;
static int first_maybe_free;     // every slab below this index is full
static int empty_slabs;          // slabs with used == 0

// The statistics are 64-bit, so that the counts of a long-running app don't wrap.
static uint64_t stat_served_allocs, stat_served_frees, stat_pages_in_use, stat_peak_pages_in_use;
static uint64_t stat_slabs_acquired, stat_slabs_released, stat_peak_slabs, stat_other_length_frees;
static uint64_t stat_passed_allocs, stat_passed_frees, stat_pages_zeroed; // atomic

// Set while __wrap_mono_valloc passes a request through: Mono's mono_valloc calls mono_valloc_aligned, which --wrap may route to
// __wrap_mono_valloc_aligned, and that request is then counted once, by __wrap_mono_valloc.
static _Thread_local int cgm_in_valloc;

// A spin lock. It never waits in Atomics.wait, so it is allowed on the browser's main thread. In builds without threads, clang lowers these builtins
// to plain loads and stores; a build with threads that compiled this file without atomics fails its link (shared memory needs them).
static int cgm_lock_word;

static void cgm_fatal (const char *what, void *addr, size_t length);

#if SINGULINK_CGM_CHECKED
#include <pthread.h>
static pthread_t cgm_lock_owner;
static int cgm_lock_owned;
static uint32_t checked_operations;
#define CGM_POISON 0xDB
#endif

static inline void
cgm_lock (void)
{
#if SINGULINK_CGM_CHECKED
	// Reentering would spin forever: the only way would be a wrapped function called from inside this file.
	if (__atomic_load_n (&cgm_lock_owned, __ATOMIC_ACQUIRE) && pthread_equal (cgm_lock_owner, pthread_self ()))
		cgm_fatal ("the lock was taken again by the thread that holds it", NULL, 0);
#endif
	while (__atomic_exchange_n (&cgm_lock_word, 1, __ATOMIC_ACQUIRE))
		while (__atomic_load_n (&cgm_lock_word, __ATOMIC_RELAXED))
			;
#if SINGULINK_CGM_CHECKED
	cgm_lock_owner = pthread_self ();
	__atomic_store_n (&cgm_lock_owned, 1, __ATOMIC_RELEASE);
#endif
}

static inline void
cgm_unlock (void)
{
#if SINGULINK_CGM_CHECKED
	__atomic_store_n (&cgm_lock_owned, 0, __ATOMIC_RELEASE);
#endif
	__atomic_store_n (&cgm_lock_word, 0, __ATOMIC_RELEASE);
}

static void
cgm_fatal (const char *what, void *addr, size_t length)
{
	fprintf (stderr, "Singulink.MonoWasm.CompactGcMemory: %s (address %p, length %zu). The app is stopped to keep the managed heap from being "
		"corrupted. Please report it at https://github.com/Singulink/Singulink.MonoWasm.CompactGcMemory/issues.\n", what, addr, length);
	abort ();
}

static inline uint64_t
cgm_mask (int first, int count)
{
	return (count == 64 ? CGM_ALL : (((uint64_t)1 << count) - 1)) << first;
}

// The lowest page of a run of count free pages, or -1.
static int
cgm_find_run (uint64_t used, int count)
{
	uint64_t starts = ~used;
	for (int k = 1; k < count; k++)
		starts &= ~used >> k; // bit i stays set while pages i .. i + k are all free
	starts &= CGM_ALL >> (64 - CGM_SLAB_PAGES + count - 1); // a run must end inside the slab
	return starts ? __builtin_ctzll (starts) : -1;
}

// The index of the slab whose range holds addr, or -1.
static int
cgm_find_slab (uintptr_t addr)
{
	int lo = 0, hi = slab_count - 1, found = -1;
	while (lo <= hi) {
		int mid = lo + (hi - lo) / 2;
		if (slabs [mid].base <= addr) {
			found = mid;
			lo = mid + 1;
		} else {
			hi = mid - 1;
		}
	}
	if (found >= 0 && addr - slabs [found].base < CGM_SLAB_BYTES)
		return found;
	return -1;
}

#if SINGULINK_CGM_CHECKED
// Every structural invariant of the slab table. Called with the lock held.
static void
cgm_check_table (void)
{
	int empty = 0;
	uint64_t pages = 0;
	for (int i = 0; i < slab_count; i++) {
		cgm_slab *slab = &slabs [i];
		if (slab->base % CGM_PAGE != 0)
			cgm_fatal ("checked mode: a slab isn't page-aligned", (void *)slab->base, CGM_SLAB_BYTES);
		if (i > 0 && slabs [i - 1].base + CGM_SLAB_BYTES > slab->base)
			cgm_fatal ("checked mode: slabs overlap or aren't sorted", (void *)slab->base, CGM_SLAB_BYTES);
		if ((slab->freed & slab->used) != 0)
			cgm_fatal ("checked mode: a page is both in use and freed", (void *)slab->base, CGM_SLAB_BYTES);
		if ((slab->start & ~slab->used) != 0)
			cgm_fatal ("checked mode: an allocation starts on a free page", (void *)slab->base, CGM_SLAB_BYTES);
		if (slab->used != 0 && (slab->start & (slab->used & -slab->used)) == 0)
			cgm_fatal ("checked mode: the slab's first used page doesn't start an allocation", (void *)slab->base, CGM_SLAB_BYTES);
		if (i < first_maybe_free && slab->used != (CGM_ALL >> (64 - CGM_SLAB_PAGES)))
			cgm_fatal ("checked mode: a slab below the search hint has free pages", (void *)slab->base, CGM_SLAB_BYTES);
		if (slab->used == 0)
			empty++;
		pages += (uint64_t)__builtin_popcountll (slab->used);
	}
	if (empty != empty_slabs || empty > CGM_KEEP_EMPTY_SLABS || pages != stat_pages_in_use)
		cgm_fatal ("checked mode: the slab counts don't add up", NULL, (size_t)pages);
}

static void
cgm_check_some (void)
{
	if (++checked_operations % 64 == 0)
		cgm_check_table ();
}

// A page that was freed and not handed out since must still hold the poison it was filled with: anything else is a write after free.
static void
cgm_check_poison (const uint8_t *page)
{
	for (size_t i = 0; i < CGM_PAGE; i++) {
		if (page [i] != CGM_POISON)
			cgm_fatal ("checked mode: a freed GC page was written to after it was freed", (void *)(page + i), CGM_PAGE);
	}
}

// A page that never held data (fresh from sbrk) must be zero: the allocator hands it out without zeroing it.
static void
cgm_check_zero (const uint8_t *page)
{
	for (size_t i = 0; i < CGM_PAGE; i++) {
		if (page [i] != 0)
			cgm_fatal ("checked mode: a fresh page isn't zero", (void *)(page + i), CGM_PAGE);
	}
}
#endif

// Adds a slab and returns its index, or -1 when malloc can't provide one. Called with the lock held; dlmalloc takes its own lock inside it, and
// never calls back into this file, so the two locks are always taken in this order.
static int
cgm_add_slab (void)
{
	if (slab_count == slab_capacity) {
		int capacity = slab_capacity ? slab_capacity * 2 : 64;
		cgm_slab *grown = (cgm_slab *)realloc (slabs, sizeof (cgm_slab) * (size_t)capacity);
		if (!grown)
			return -1;
		slabs = grown;
		slab_capacity = capacity;
	}

#ifndef __EMSCRIPTEN_PTHREADS__
	// As mono_valloc_aligned does without threads: memory above the break before the call is fresh from sbrk, so it's still zero (Emscripten's
	// dlmalloc never gives memory back to sbrk: MORECORE_CANNOT_TRIM). With threads, another thread could allocate in between, so every page is
	// zeroed, as Mono does then.
	uintptr_t old_break = (uintptr_t)sbrk (0);
#endif
	void *memory = NULL;
	if (posix_memalign (&memory, CGM_PAGE, CGM_SLAB_BYTES) != 0 || !memory)
		return -1;

	cgm_slab slab = { (uintptr_t)memory, 0, 0, CGM_ALL, 0 };
#ifndef __EMSCRIPTEN_PTHREADS__
	if (slab.base >= old_break)
		slab.dirty = 0;
#endif

	int index = slab_count;
	while (index > 0 && slabs [index - 1].base > slab.base)
		index--;
	memmove (&slabs [index + 1], &slabs [index], sizeof (cgm_slab) * (size_t)(slab_count - index));
	slabs [index] = slab;
	slab_count++;
	empty_slabs++;
	if (index < first_maybe_free)
		first_maybe_free = index;
	stat_slabs_acquired++;
	if ((uint64_t)slab_count > stat_peak_slabs)
		stat_peak_slabs = (uint64_t)slab_count;
	return index;
}

// Gives an entirely free slab back to malloc. Called with the lock held.
static void
cgm_remove_slab (int index)
{
	free ((void *)slabs [index].base);
	memmove (&slabs [index], &slabs [index + 1], sizeof (cgm_slab) * (size_t)(slab_count - index - 1));
	slab_count--;
	empty_slabs--;
	if (index < first_maybe_free)
		first_maybe_free--;
	stat_slabs_released++;
}

// Whether a request is served here: aligned to exactly one page (mono_valloc's alignment, and the GC's blocks'), and whole pages, at most
// CGM_MAX_SERVE_PAGES. Requests with a smaller alignment, such as the 512-byte-aligned large objects, pass through: their gap is small, and their
// frees give another length than the allocation's.
static inline int
cgm_serves (size_t size, size_t alignment)
{
	return alignment == CGM_PAGE && size != 0 && size % CGM_PAGE == 0 && size / CGM_PAGE <= CGM_MAX_SERVE_PAGES;
}

// Returns the pages, or NULL when no slab could be had (the caller then passes the request through).
static void *
cgm_alloc (size_t size, int flags, int type)
{
	int count = (int)(size / CGM_PAGE);
	uint64_t to_zero = 0, fresh = 0, poisoned = 0;
	char *result = NULL;

	cgm_lock ();
	int index = first_maybe_free, first = -1;
	for (; index < slab_count; index++) {
		first = cgm_find_run (slabs [index].used, count);
		if (first >= 0)
			break;
	}
	if (first < 0) {
		index = cgm_add_slab ();
		first = index >= 0 ? 0 : -1;
	}
	if (first >= 0) {
		cgm_slab *slab = &slabs [index];
		uint64_t mask = cgm_mask (first, count);
		if (slab->used == 0)
			empty_slabs--;
		slab->used |= mask;
		slab->start |= (uint64_t)1 << first;
		fresh = (~slab->dirty & mask) >> first;
		poisoned = (slab->freed & mask) >> first;
		slab->freed &= ~mask;
		if (!(flags & CGM_MONO_MMAP_NOZERO)) {
			to_zero = (slab->dirty & mask) >> first;
			slab->dirty &= ~mask;
		}
		result = (char *)slab->base + (size_t)first * CGM_PAGE;
		while (first_maybe_free < slab_count && slabs [first_maybe_free].used == (CGM_ALL >> (64 - CGM_SLAB_PAGES)))
			first_maybe_free++;
		stat_served_allocs++;
		stat_pages_in_use += (uint64_t)count;
		if (stat_pages_in_use > stat_peak_pages_in_use)
			stat_peak_pages_in_use = stat_pages_in_use;
#if SINGULINK_CGM_CHECKED
		cgm_check_some ();
#endif
	}
#if SINGULINK_CGM_CHECKED
	int announce = result && stat_served_allocs == 1;
#endif
	cgm_unlock ();

	if (!result)
		return NULL;
#if SINGULINK_CGM_CHECKED
	if (announce)
		puts ("Singulink.MonoWasm.CompactGcMemory: checked mode is on (MonoWasmCompactGcMemoryChecked): the allocator aborts the app on the first inconsistency.");
#endif

	// The pages are this caller's now: check and zero them outside the lock.
	for (int i = 0; i < count; i++) {
		char *page = result + (size_t)i * CGM_PAGE;
#if SINGULINK_CGM_CHECKED
		// A page freed here still holds the poison it was filled with, unless something wrote to it after the free. A page that never held data
		// (fresh from sbrk) is zero, which is why it isn't zeroed.
		if ((poisoned >> i) & 1)
			cgm_check_poison ((const uint8_t *)page);
		else if ((fresh >> i) & 1)
			cgm_check_zero ((const uint8_t *)page);
#endif
		if ((to_zero >> i) & 1) {
			memset (page, 0, CGM_PAGE);
			__atomic_fetch_add (&stat_pages_zeroed, 1, __ATOMIC_RELAXED);
		}
	}
	(void)fresh;
	(void)poisoned;
	mono_account_mem (type, (ssize_t)size);
	return result;
}

// Frees the allocation that starts at addr and returns 1 when addr is in one of the slabs, or returns 0 when it isn't (the caller passes the free
// through). As Mono's mono_vfree (g_free (addr)) does, the whole allocation is freed and length is only used for accounting: memory-manager.c frees a
// chunk of several pages with mono_pagesize ().
static int
cgm_free (void *addr, size_t length, int type)
{
	uintptr_t address = (uintptr_t)addr;
	cgm_lock ();
	int index = cgm_find_slab (address);
	if (index < 0) {
		cgm_unlock ();
		return 0;
	}
	cgm_slab *slab = &slabs [index];
	uintptr_t offset = address - slab->base;
	int page = (int)(offset / CGM_PAGE);
	uint64_t bit = (uint64_t)1 << page;
	if (offset % CGM_PAGE != 0 || !(slab->start & bit)) {
		cgm_unlock ();
		// Mono's own mono_vfree would pass such a pointer to free (): a pointer malloc never returned.
		cgm_fatal ("mono_vfree of an address that this allocator didn't return, or a page that was already freed", addr, length);
	}
	int count = 1;
	while (page + count < CGM_SLAB_PAGES && (slab->used >> (page + count) & 1) && !(slab->start >> (page + count) & 1))
		count++;
	uint64_t mask = cgm_mask (page, count);
	if ((length + CGM_PAGE - 1) / CGM_PAGE != (size_t)count)
		stat_other_length_frees++;
#if SINGULINK_CGM_CHECKED
	memset (addr, CGM_POISON, (size_t)count * CGM_PAGE);
#endif
	slab->used &= ~mask;
	slab->start &= ~bit;
	slab->dirty |= mask;
	slab->freed |= mask;
	if (index < first_maybe_free)
		first_maybe_free = index;
	stat_served_frees++;
	stat_pages_in_use -= (uint64_t)count;
	if (slab->used == 0) {
		empty_slabs++;
		if (empty_slabs > CGM_KEEP_EMPTY_SLABS)
			cgm_remove_slab (index);
	}
#if SINGULINK_CGM_CHECKED
	cgm_check_some ();
#endif
	cgm_unlock ();
	mono_account_mem (type, -(ssize_t)length);
	return 1;
}

// The wrappers. They are exported (EMSCRIPTEN_KEEPALIVE) so that they stay in the link: if a runtime no longer defines one of the wrapped functions,
// the link fails on its undefined __real_ symbol instead of linking without the allocator.

EMSCRIPTEN_KEEPALIVE void *
__wrap_mono_valloc (void *addr, size_t length, int flags, int type)
{
	// mono_valloc aligns to mono_pagesize (). An address hint isn't supported on WebAssembly: Mono's own function asserts on it.
	if (addr == NULL && cgm_serves (length, CGM_PAGE)) {
		void *result = cgm_alloc (length, flags, type);
		if (result)
			return result;
	}
	__atomic_fetch_add (&stat_passed_allocs, 1, __ATOMIC_RELAXED);
	cgm_in_valloc = 1;
	void *result = __real_mono_valloc (addr, length, flags, type);
	cgm_in_valloc = 0;
	return result;
}

EMSCRIPTEN_KEEPALIVE void *
__wrap_mono_valloc_aligned (size_t size, size_t alignment, int flags, int type)
{
	if (cgm_serves (size, alignment)) {
		void *result = cgm_alloc (size, flags, type);
		if (result)
			return result;
	}
	if (!cgm_in_valloc)
		__atomic_fetch_add (&stat_passed_allocs, 1, __ATOMIC_RELAXED);
	return __real_mono_valloc_aligned (size, alignment, flags, type);
}

EMSCRIPTEN_KEEPALIVE int
__wrap_mono_vfree (void *addr, size_t length, int type)
{
	if (cgm_free (addr, length, type))
		return 0;
	__atomic_fetch_add (&stat_passed_frees, 1, __ATOMIC_RELAXED);
	return __real_mono_vfree (addr, length, type);
}

// The statistics, which the package's CompactGcMemory class reads (Singulink.MonoWasm.CompactGcMemoryStatistics, in this order; the package's
// tests check that the two agree). Writes up to capacity 64-bit values to out and returns how many it wrote.
enum {
	CGM_STAT_MAGIC,                // CGM_STATS_MAGIC: the allocator is linked, and the layout's version
	CGM_STAT_CHECKED,              // 1 in checked mode
	CGM_STAT_PAGE_SIZE,            // bytes
	CGM_STAT_SLAB_PAGES,
	CGM_STAT_SLAB_COUNT,
	CGM_STAT_EMPTY_SLAB_COUNT,
	CGM_STAT_PEAK_SLAB_COUNT,
	CGM_STAT_PAGES_IN_USE,
	CGM_STAT_PEAK_PAGES_IN_USE,
	CGM_STAT_SERVED_ALLOCATIONS,
	CGM_STAT_SERVED_FREES,
	CGM_STAT_PASSED_THROUGH_ALLOCATIONS,
	CGM_STAT_PASSED_THROUGH_FREES,
	CGM_STAT_SLABS_ACQUIRED,
	CGM_STAT_SLABS_RELEASED,
	CGM_STAT_PAGES_ZEROED,
	CGM_STAT_FREES_WITH_OTHER_LENGTH,
	CGM_STAT_NATIVE_HEAP_END,      // bytes
	CGM_STAT_COUNT
};

EMSCRIPTEN_KEEPALIVE int
singulink_compact_gc_memory_stats (int64_t *out, int capacity)
{
	int64_t values [CGM_STAT_COUNT];
	cgm_lock ();
#if SINGULINK_CGM_CHECKED
	cgm_check_table ();
#endif
	values [CGM_STAT_MAGIC] = CGM_STATS_MAGIC;
	values [CGM_STAT_CHECKED] = SINGULINK_CGM_CHECKED;
	values [CGM_STAT_PAGE_SIZE] = (int64_t)CGM_PAGE;
	values [CGM_STAT_SLAB_PAGES] = CGM_SLAB_PAGES;
	values [CGM_STAT_SLAB_COUNT] = slab_count;
	values [CGM_STAT_EMPTY_SLAB_COUNT] = empty_slabs;
	values [CGM_STAT_PEAK_SLAB_COUNT] = (int64_t)stat_peak_slabs;
	values [CGM_STAT_PAGES_IN_USE] = (int64_t)stat_pages_in_use;
	values [CGM_STAT_PEAK_PAGES_IN_USE] = (int64_t)stat_peak_pages_in_use;
	values [CGM_STAT_SERVED_ALLOCATIONS] = (int64_t)stat_served_allocs;
	values [CGM_STAT_SERVED_FREES] = (int64_t)stat_served_frees;
	values [CGM_STAT_PASSED_THROUGH_ALLOCATIONS] = (int64_t)__atomic_load_n (&stat_passed_allocs, __ATOMIC_RELAXED);
	values [CGM_STAT_PASSED_THROUGH_FREES] = (int64_t)__atomic_load_n (&stat_passed_frees, __ATOMIC_RELAXED);
	values [CGM_STAT_SLABS_ACQUIRED] = (int64_t)stat_slabs_acquired;
	values [CGM_STAT_SLABS_RELEASED] = (int64_t)stat_slabs_released;
	values [CGM_STAT_PAGES_ZEROED] = (int64_t)__atomic_load_n (&stat_pages_zeroed, __ATOMIC_RELAXED);
	values [CGM_STAT_FREES_WITH_OTHER_LENGTH] = (int64_t)stat_other_length_frees;
	void *end = sbrk (0);
	values [CGM_STAT_NATIVE_HEAP_END] = end == (void *)-1 ? 0 : (int64_t)(uintptr_t)end;
	cgm_unlock ();
	int count = capacity < CGM_STAT_COUNT ? capacity : CGM_STAT_COUNT;
	for (int i = 0; i < count; i++)
		out [i] = values [i];
	return count < 0 ? 0 : count;
}
