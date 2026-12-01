// Linear memory growth for the GC's allocation pattern (16 KB blocks, each aligned to 16 KB and allocated on its own), with Mono's own behavior
// (posix_memalign each) and with the allocator. Prints one line per step: "STEP <name> <growth of the C library's break in KB>" and the totals.
//
// Usage: fragmentation <posix|pages> <scenario> [MB]
//   worst      a peak, then every other block freed and native allocations of half the peak: no slab is entirely free, so native code can't reuse
//              the freed blocks. A second peak follows.
//   app        a peak where 1 block in 16, scattered, outlives it (as long-lived objects do in an app's heap), then native allocations of half
//              the peak, then a second peak.

#include "singulink_compact_gc_memory.c"
#include <emscripten/heap.h>

void mono_account_mem (int type, ssize_t size) { }
void *__real_mono_valloc_aligned (size_t size, size_t alignment, int flags, int type)
{
	void *p = NULL;
	return posix_memalign (&p, alignment, size) ? NULL : p;
}
void *__real_mono_valloc (void *addr, size_t length, int flags, int type) { return __real_mono_valloc_aligned (length, CGM_PAGE, flags, type); }
int __real_mono_vfree (void *addr, size_t length, int type) { free (addr); return 0; }

static int use_pages;
static size_t last;

static void *
block_alloc (void)
{
	if (use_pages)
		return __wrap_mono_valloc_aligned (CGM_PAGE, CGM_PAGE, CGM_MONO_MMAP_NOZERO, 6);
	void *p = NULL;
	return posix_memalign (&p, CGM_PAGE, CGM_PAGE) ? NULL : p;
}

static void
block_free (void *p)
{
	if (use_pages)
		__wrap_mono_vfree (p, CGM_PAGE, 6);
	else
		free (p);
}

// The C library's break: the high-water mark of the heap, exact to the byte, where the linear memory's size grows in large steps.
static size_t
heap (void)
{
	return (size_t)sbrk (0);
}

static void
step (const char *name)
{
	size_t now = heap ();
	printf ("STEP %s %zu\n", name, (now - last) / 1024);
	last = now;
}

int
main (int argc, char **argv)
{
	use_pages = argc > 1 && !strcmp (argv [1], "pages");
	const char *scenario = argc > 2 ? argv [2] : "worst";
	int mb = argc > 3 ? atoi (argv [3]) : 256;
	int count = mb * 64;
	size_t start = heap ();
	void **blocks = (void **)malloc (sizeof (void *) * (size_t)count);
	void **native = (void **)malloc (sizeof (void *) * (size_t)count * 16);
	uint32_t seed = 7;
	last = heap ();

	for (int i = 0; i < count; i++) {
		blocks [i] = block_alloc ();
		if (!blocks [i]) {
			printf ("out of memory\n");
			return 1;
		}
		*(int *)blocks [i] = i;
	}
	step ("peak1");

	if (!strcmp (scenario, "worst")) {
		for (int i = 0; i < count; i += 2) {
			block_free (blocks [i]);
			blocks [i] = NULL;
		}
	} else {
		for (int i = 0; i < count; i++) {
			seed = seed * 1103515245u + 12345u;
			if ((seed >> 16) % 16 != 0) {
				block_free (blocks [i]);
				blocks [i] = NULL;
			}
		}
	}
	step ("freed");

	int n = 0;
	for (size_t total = 0; total < (size_t)count * CGM_PAGE / 2; total += 4096)
		native [n++] = malloc (4096 - 16);
	step ("native-half");
	for (int i = 0; i < n; i++)
		free (native [i]);

	for (int i = 0; i < count; i++) {
		if (!blocks [i])
			blocks [i] = block_alloc ();
	}
	step ("peak2");

	printf ("TOTAL %zu KB for %d MB of blocks\n", (heap () - start) / 1024, mb);
	return 0;
}
