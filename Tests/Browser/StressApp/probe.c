// Measurement helpers: linear memory, the native heap's end, and dlmalloc's own counters.
#include <stdint.h>
#include <malloc.h>
#include <unistd.h>
#include <emscripten.h>
#include <emscripten/heap.h>

EMSCRIPTEN_KEEPALIVE uint32_t probe_heap_size (void) { return (uint32_t)emscripten_get_heap_size (); }
EMSCRIPTEN_KEEPALIVE uint32_t probe_sbrk (void) { return (uint32_t)(uintptr_t)sbrk (0); }

// out: arena (bytes from sbrk), in use, free inside the arena
EMSCRIPTEN_KEEPALIVE void
probe_mallinfo (uint32_t *out)
{
	struct mallinfo m = mallinfo ();
	out [0] = (uint32_t)m.arena;
	out [1] = (uint32_t)m.uordblks;
	out [2] = (uint32_t)m.fordblks;
}
