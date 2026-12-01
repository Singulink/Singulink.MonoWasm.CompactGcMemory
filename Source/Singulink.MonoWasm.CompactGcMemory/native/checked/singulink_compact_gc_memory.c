// The package's checked mode (MonoWasmCompactGcMemoryChecked): the same allocator with guard checks that abort the app on the first inconsistency.
// It has the same file name as the normal one, so that the native library name, which the package's CompactGcMemory class imports, is the same.
#define SINGULINK_CGM_CHECKED 1
#include "../singulink_compact_gc_memory.c"
