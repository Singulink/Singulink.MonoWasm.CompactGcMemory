// The allocator's guards: each scenario makes one mistake that the runtime never makes, and the allocator must stop the app with its message rather
// than corrupt memory. Usage: guard <scenario>. Exits with 0 when the scenario ran to its end (no guard fired).
//
//   interior          frees the second page of a two-page allocation
//   misaligned        frees an address that isn't on a page boundary
//   double            frees the same page twice
//   write-after-free  writes to a freed page, then allocates it again (only checked mode notices)

#include "singulink_compact_gc_memory.c"

void mono_account_mem (int type, ssize_t size) { }
void *__real_mono_valloc_aligned (size_t size, size_t alignment, int flags, int type)
{
	void *p = NULL;
	return posix_memalign (&p, alignment, size) ? NULL : p;
}
void *__real_mono_valloc (void *addr, size_t length, int flags, int type) { return __real_mono_valloc_aligned (length, CGM_PAGE, flags, type); }
int __real_mono_vfree (void *addr, size_t length, int type) { free (addr); return 0; }

int
main (int argc, char **argv)
{
	const char *scenario = argc > 1 ? argv [1] : "";
	// Keeps the slab in use, so that it isn't given back to malloc in between.
	char *keep = (char *)__wrap_mono_valloc_aligned (CGM_PAGE, CGM_PAGE, 0, 6);
	char *p = (char *)__wrap_mono_valloc_aligned (2 * CGM_PAGE, CGM_PAGE, 0, 6);
	printf ("allocated %p and %p\n", (void *)keep, (void *)p);
	fflush (stdout);

	if (!strcmp (scenario, "interior")) {
		__wrap_mono_vfree (p + CGM_PAGE, CGM_PAGE, 6);
	} else if (!strcmp (scenario, "misaligned")) {
		__wrap_mono_vfree (p + 8, CGM_PAGE, 6);
	} else if (!strcmp (scenario, "double")) {
		__wrap_mono_vfree (p, 2 * CGM_PAGE, 6);
		__wrap_mono_vfree (p, 2 * CGM_PAGE, 6);
	} else if (!strcmp (scenario, "write-after-free")) {
		__wrap_mono_vfree (p, 2 * CGM_PAGE, 6);
		p [100] = 1;
		char *again = (char *)__wrap_mono_valloc_aligned (2 * CGM_PAGE, CGM_PAGE, 0, 6);
		printf ("allocated %p again\n", (void *)again);
	} else {
		printf ("unknown scenario\n");
		return 2;
	}
	printf ("no guard fired\n");
	return 0;
}
