// The pass-through counts: each of the runtime's allocations that the allocator doesn't serve is counted once, also when Mono's mono_valloc calls
// mono_valloc_aligned and the linker routes that call to __wrap_mono_valloc_aligned (as --wrap does for calls between objects). Prints PASS or FAIL.

#include "singulink_compact_gc_memory.c"

void mono_account_mem (int type, ssize_t size) { }
void *__real_mono_valloc_aligned (size_t size, size_t alignment, int flags, int type)
{
	void *p = NULL;
	return posix_memalign (&p, alignment, size) ? NULL : p;
}
// Mono's mono_valloc, with its call to mono_valloc_aligned routed to the wrapper.
void *__real_mono_valloc (void *addr, size_t length, int flags, int type) { return __wrap_mono_valloc_aligned (length, CGM_PAGE, flags, type); }
int __real_mono_vfree (void *addr, size_t length, int type) { free (addr); return 0; }

int
main (void)
{
	// 17 pages: more than the allocator serves, so both go through to the runtime's own allocation.
	void *a = __wrap_mono_valloc (NULL, 17 * CGM_PAGE, 0, 6);
	void *b = __wrap_mono_valloc_aligned (17 * CGM_PAGE, CGM_PAGE, 0, 6);
	// One page through mono_valloc: served.
	void *c = __wrap_mono_valloc (NULL, CGM_PAGE, 0, 6);
	__wrap_mono_vfree (a, 17 * CGM_PAGE, 6);
	__wrap_mono_vfree (b, 17 * CGM_PAGE, 6);
	__wrap_mono_vfree (c, CGM_PAGE, 6);

	int64_t s [CGM_STAT_COUNT];
	singulink_compact_gc_memory_stats (s, CGM_STAT_COUNT);
	printf ("passed through %lld allocations and %lld frees, served %lld and %lld\n", s [CGM_STAT_PASSED_THROUGH_ALLOCATIONS],
		s [CGM_STAT_PASSED_THROUGH_FREES], s [CGM_STAT_SERVED_ALLOCATIONS], s [CGM_STAT_SERVED_FREES]);
	int ok = s [CGM_STAT_PASSED_THROUGH_ALLOCATIONS] == 2 && s [CGM_STAT_PASSED_THROUGH_FREES] == 2 && s [CGM_STAT_SERVED_ALLOCATIONS] == 1 &&
		s [CGM_STAT_SERVED_FREES] == 1;
	printf (ok ? "PASS\n" : "FAIL\n");
	return ok ? 0 : 1;
}
