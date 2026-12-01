// Randomized stress test of the allocator against a model, with the Mono functions it wraps replaced by stubs that behave as Mono's do on
// WebAssembly (posix_memalign, g_free). Every allocation is filled with a pattern derived from its tag and checked before it is freed, so any overlap
// of two live allocations, any lost or doubly handed-out page, and any missing zeroing fails the test.
//
// Requests are shaped like the runtime's (HOW-IT-WORKS.md, "Who Calls It"): single 16 KB blocks, runs of up to 16 pages through mono_valloc and
// mono_valloc_aligned, larger page-aligned runs and 512-byte-aligned sizes that pass through, over-aligned requests (the nursery), frees with another
// length than the allocation's (memory-manager.c), and memory handed between threads (sgen sweeps blocks that other threads allocated).
//
// Usage: stress <iterations> [threads] [seed]. Prints PASS or FAIL and exits with 0 or 1.

#include "singulink_compact_gc_memory.c"

#ifdef __EMSCRIPTEN_PTHREADS__
#include <pthread.h>
#endif

static long long accounted;
static long long drift; // what Mono's accounting keeps when a free passes a shorter length than the allocation's
void mono_account_mem (int type, ssize_t size) { __atomic_fetch_add (&accounted, (long long)size, __ATOMIC_RELAXED); }

void *
__real_mono_valloc_aligned (size_t size, size_t alignment, int flags, int type)
{
	void *p = NULL;
	if (posix_memalign (&p, alignment < sizeof (void *) ? sizeof (void *) : alignment, size))
		return NULL;
	if (!(flags & CGM_MONO_MMAP_NOZERO))
		memset (p, 0, size);
	mono_account_mem (type, (ssize_t)size);
	return p;
}

void *
__real_mono_valloc (void *addr, size_t length, int flags, int type)
{
	return __real_mono_valloc_aligned (length, CGM_PAGE, flags, type);
}

int
__real_mono_vfree (void *addr, size_t length, int type)
{
	free (addr);
	mono_account_mem (type, -(ssize_t)length);
	return 0;
}

typedef struct
{
	char *p;
	size_t size;       // what was asked for
	size_t free_size;  // the length the free passes (another one for some, as memory-manager.c does)
	uint32_t tag;
	int served;
} live_t;

static uint32_t
rnd (uint32_t *s)
{
	*s ^= *s << 13;
	*s ^= *s >> 17;
	*s ^= *s << 5;
	return *s;
}

static void
fail (const char *what, live_t *l)
{
	printf ("FAIL: %s (address %p, size %zu, tag %u)\n", what, l ? (void *)l->p : NULL, l ? l->size : 0, l ? l->tag : 0);
	fflush (stdout);
	exit (1);
}

// Writes the pattern to every 64th word and the last word: enough to catch any overlap of whole pages, and fast.
static void
fill (live_t *l)
{
	uint32_t *w = (uint32_t *)l->p;
	size_t words = l->size / 4;
	for (size_t i = 0; i < words; i += 64)
		w [i] = l->tag ^ (uint32_t)i;
	w [words - 1] = ~l->tag;
}

static void
check (live_t *l)
{
	uint32_t *w = (uint32_t *)l->p;
	size_t words = l->size / 4;
	for (size_t i = 0; i < words; i += 64) {
		if (i != words - 1 && w [i] != (l->tag ^ (uint32_t)i))
			fail ("a live allocation was overwritten", l);
	}
	if (w [words - 1] != ~l->tag)
		fail ("the last word of a live allocation was overwritten", l);
}

static int
in_slabs (void *p)
{
	cgm_lock ();
	int r = cgm_find_slab ((uintptr_t)p) >= 0;
	cgm_unlock ();
	return r;
}

static void
check_table (void)
{
	cgm_lock ();
	uint32_t pages = 0;
	int empty = 0;
	for (int i = 0; i < slab_count; i++) {
		cgm_slab *s = &slabs [i];
		if (i > 0 && slabs [i - 1].base + CGM_SLAB_BYTES > s->base)
			fail ("slabs overlap or aren't sorted", NULL);
		if (s->base % CGM_PAGE)
			fail ("a slab isn't page-aligned", NULL);
		if (s->start & ~s->used)
			fail ("an allocation starts on a free page", NULL);
		if (i < first_maybe_free && s->used != (CGM_ALL >> (64 - CGM_SLAB_PAGES)))
			fail ("a slab below the search hint has free pages", NULL);
		pages += (uint32_t)__builtin_popcountll (s->used);
		empty += s->used == 0;
	}
	if (pages != stat_pages_in_use || empty != empty_slabs || empty_slabs > CGM_KEEP_EMPTY_SLABS)
		fail ("the counts don't add up", NULL);
	cgm_unlock ();
}

static live_t *
do_alloc (uint32_t *seed, uint32_t tag)
{
	uint32_t r = rnd (seed) % 1000;
	size_t size, alignment = CGM_PAGE;
	int via_valloc = 0;
	size_t free_size = 0;
	if (r < 700) {
		size = CGM_PAGE; // a GC block, or a page of sgen's internal allocator
		via_valloc = rnd (seed) & 1;
	} else if (r < 800) {
		size = CGM_PAGE * (2 + rnd (seed) % (CGM_MAX_SERVE_PAGES - 1)); // 2..16 pages: served
		via_valloc = rnd (seed) & 1;
		if (rnd (seed) % 4 == 0)
			free_size = CGM_PAGE; // memory-manager.c frees its chunks with mono_pagesize ()
	} else if (r < 850) {
		size = CGM_PAGE * (CGM_MAX_SERVE_PAGES + 1 + rnd (seed) % 100); // large page-aligned objects: passed through
	} else if (r < 950) {
		size = 512 * (1 + rnd (seed) % 2000); // the 512-byte-aligned large objects: passed through
		alignment = 512;
		free_size = size - 8 * (rnd (seed) % 32); // freed with another length (sgen-los.c)
		if (free_size == 0)
			free_size = size;
	} else if (r < 990) {
		size = CGM_PAGE * 4; // over-aligned, like the nursery: passed through
		alignment = CGM_PAGE * 4;
	} else {
		size = CGM_PAGE + 2048; // a size that isn't whole pages: passed through
	}
	int flags = rnd (seed) % 4 == 0 ? CGM_MONO_MMAP_NOZERO : 0;

	live_t *l = (live_t *)malloc (sizeof (live_t));
	l->size = size;
	l->free_size = free_size ? free_size : size;
	l->tag = tag;
	l->p = via_valloc ? (char *)__wrap_mono_valloc (NULL, size, flags, 6) : (char *)__wrap_mono_valloc_aligned (size, alignment, flags, 6);
	if (!l->p)
		fail ("an allocation returned NULL", l);
	if ((uintptr_t)l->p % alignment)
		fail ("an allocation isn't aligned", l);
	l->served = cgm_serves (size, alignment);
	if (l->served != in_slabs (l->p))
		fail ("an allocation was served or passed through against the rule", l);
	if (!(flags & CGM_MONO_MMAP_NOZERO)) {
		for (size_t i = 0; i < size; i += 4) {
			if (*(uint32_t *)(l->p + i))
				fail ("an allocation wasn't zeroed", l);
		}
	}
	fill (l);
	return l;
}

static void
do_free (live_t *l)
{
	check (l);
	__atomic_fetch_add (&drift, (long long)l->size - (long long)l->free_size, __ATOMIC_RELAXED);
	__wrap_mono_vfree (l->p, l->free_size, 6);
	free (l);
}

typedef struct { uint32_t seed; int iterations, live_max; long long ops; } worker_args;

#ifdef __EMSCRIPTEN_PTHREADS__
static live_t *exchange [256];
static pthread_mutex_t exchange_lock = PTHREAD_MUTEX_INITIALIZER;
#endif

static void *
worker (void *arg)
{
	worker_args *a = (worker_args *)arg;
	live_t **live = (live_t **)calloc ((size_t)a->live_max, sizeof (live_t *));
	int n = 0;
	uint32_t seed = a->seed, tag = a->seed * 2654435761u;
	for (int it = 0; it < a->iterations; it++) {
		// Grow to a peak, shrink to a few, grow again: slabs fill, empty, go back to malloc and come back.
		int target = (it / 20000) % 2 == 0 ? a->live_max - 10 : a->live_max / 30;
		int allocate = n < target ? rnd (&seed) % 100 < 75 : rnd (&seed) % 100 < 25;
		if (allocate && n < a->live_max) {
			live [n++] = do_alloc (&seed, ++tag);
		} else if (n > 0) {
			int k = (int)(rnd (&seed) % (uint32_t)n);
			live_t *l = live [k];
			live [k] = live [--n];
#ifdef __EMSCRIPTEN_PTHREADS__
			// Hand it to another thread, and free what another thread left.
			uint32_t slot = rnd (&seed) % 256;
			pthread_mutex_lock (&exchange_lock);
			live_t *other = exchange [slot];
			exchange [slot] = l;
			pthread_mutex_unlock (&exchange_lock);
			l = other;
			if (!l)
				continue;
#endif
			do_free (l);
		}
		a->ops++;
		if (it % 4096 == 0)
			check_table ();
	}
	for (int i = 0; i < n; i++)
		do_free (live [i]);
	free (live);
	return NULL;
}

int
main (int argc, char **argv)
{
	int iterations = argc > 1 ? atoi (argv [1]) : 400000;
	int threads = argc > 2 ? atoi (argv [2]) : 1;
	uint32_t seed = argc > 3 ? (uint32_t)strtoul (argv [3], NULL, 10) : 12345u;
	int live_max = 6000 / threads; // about 520 MB at the peak in all
	long long ops = 0;
#ifdef __EMSCRIPTEN_PTHREADS__
	pthread_t ids [32];
	worker_args args [32];
	if (threads > 32)
		threads = 32;
	for (int t = 0; t < threads; t++) {
		args [t] = (worker_args){ seed + 0x9E3779B9u * (uint32_t)(t + 1), iterations, live_max, 0 };
		pthread_create (&ids [t], NULL, worker, &args [t]);
	}
	for (int t = 0; t < threads; t++) {
		pthread_join (ids [t], NULL);
		ops += args [t].ops;
	}
	for (int i = 0; i < 256; i++) {
		if (exchange [i])
			do_free (exchange [i]);
	}
#else
	threads = 1;
	worker_args a = { seed, iterations, live_max, 0 };
	worker (&a);
	ops = a.ops;
#endif
	check_table ();
	int64_t s [CGM_STAT_COUNT];
	if (singulink_compact_gc_memory_stats (s, CGM_STAT_COUNT) != CGM_STAT_COUNT) {
		printf ("FAIL: the statistics are incomplete\n");
		return 1;
	}
	printf ("threads %d, ops %lld, checked %lld: served %lld allocations and %lld frees, passed through %lld and %lld, slabs acquired %lld, "
		"released %lld, peak %lld, left %lld (%lld empty), pages in use %lld (peak %lld), zeroed %lld, frees with another length %lld, "
		"accounted %lld (expected %lld)\n",
		threads, ops, s [CGM_STAT_CHECKED], s [CGM_STAT_SERVED_ALLOCATIONS], s [CGM_STAT_SERVED_FREES], s [CGM_STAT_PASSED_THROUGH_ALLOCATIONS],
		s [CGM_STAT_PASSED_THROUGH_FREES], s [CGM_STAT_SLABS_ACQUIRED], s [CGM_STAT_SLABS_RELEASED], s [CGM_STAT_PEAK_SLAB_COUNT],
		s [CGM_STAT_SLAB_COUNT], s [CGM_STAT_EMPTY_SLAB_COUNT], s [CGM_STAT_PAGES_IN_USE], s [CGM_STAT_PEAK_PAGES_IN_USE],
		s [CGM_STAT_PAGES_ZEROED], s [CGM_STAT_FREES_WITH_OTHER_LENGTH], accounted, drift);
	if (s [CGM_STAT_MAGIC] != CGM_STATS_MAGIC || s [CGM_STAT_PAGES_IN_USE] != 0 || s [CGM_STAT_SERVED_ALLOCATIONS] != s [CGM_STAT_SERVED_FREES] ||
		s [CGM_STAT_PASSED_THROUGH_ALLOCATIONS] != s [CGM_STAT_PASSED_THROUGH_FREES] || accounted != drift || s [CGM_STAT_SERVED_ALLOCATIONS] == 0 ||
		s [CGM_STAT_FREES_WITH_OTHER_LENGTH] == 0) {
		printf ("FAIL: the counts at the end are wrong\n");
		return 1;
	}
	printf ("PASS\n");
	return 0;
}
