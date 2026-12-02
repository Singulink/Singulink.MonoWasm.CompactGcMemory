# Browser Runs

The runs in headless Chrome and Node that the test projects don't cover: memory, fragmentation, timing and threads with the stress app, a Blazor app and an Uno Platform app with the package, and the minimal reproduction of a .NET 11 issue. The package's README and HOW-IT-WORKS.md give their results.

They run on Windows with the .NET 10 and 11 SDKs, the `wasm-tools`, `wasm-tools-net10`, `wasm-experimental` and `wasm-experimental-net10` workloads (the last two for the multithreaded runtime packs), Node on the `PATH`, and `CHROME_PATH` set to Chrome (Chrome for Testing works).

## Running Them

`run.cmd` packs the package into `artifacts/browser-feed`, publishes an app of this folder with it into `artifacts/browser/<name>`, and runs it:

```
run.cmd pack
run.cmd publish <name> <app> <net10.0|net11.0> ["Property=value" ...]
run.cmd node <name> <scenario> [arguments]
run.cmd browser <name> <seconds> "args=<scenario> [arguments]"
```

Quote each property: cmd.exe splits arguments at `=`. Packages restore into `artifacts/browser-packages`, not into the machine's NuGet cache. Each publish has `obj` and `bin` folders of its own, so that builds with other settings never share files.

`run-browser.mjs` serves the app with the cross-origin isolation headers that threads need, runs headless Chrome, and prints the console of the page and of every worker (the runtime's threads), which it reads through the Chrome DevTools Protocol. A run ends when the app prints `APP DONE <exit code>`, or at the time limit.

`jobs/` has the command files of the runs that the package's measurements come from.

`run-timing.ps1` is the timing comparison of HOW-IT-WORKS.md, "Timing": it runs the 16 builds that `jobs/timing-builds.cmd` publishes (.NET 10 and 11, interpreted and AOT, without the package and with slabs of 16, 8 and 4 blocks), alternating, for a number of rounds, and writes the raw results and the table:

```
powershell -File run-timing.ps1 -AppsDirectory <the builds' folder> -OutDirectory <results folder> -Rounds 20
```

## The Apps

- **StressApp:** the scenarios that its `Program.cs` lists (`peak`, `peaksmall`, `app`, `bench-alloc`, `bench-gc`, `mtstress`, `threads`). It prints `MEM` lines: the managed heap (`GC.GetTotalMemory`, `GC.GetGCMemoryInfo().HeapSizeBytes`), the linear memory (`emscripten_get_heap_size`), the end of the native heap (`sbrk (0)`), the free memory in dlmalloc's arena (`mallinfo`), and the package's statistics. `probe.c` reads the native values.
- **BlazorApp** and **UnoApp** (Uno.Sdk 7.0.22, Skia): after start-up, they run the workload of `Shared/Workload.cs`, which builds and checks object graphs, then print the package's statistics.
- **AwaitRepro:** the minimal reproduction of ".NET 11 Timers".

## .NET 11 Timers

With threads (`WasmEnableThreads`), .NET 11.0.0's runtime never fires timers: in `AwaitRepro`, `Main` awaits `Task.Delay (500)` or a `System.Threading.Timer`, and never resumes. Awaiting `Task.Yield`, `Task.Run` or a task completed by another thread works. The same app with .NET 10.0.15, or without threads, resumes after 500 ms. No package or native code is involved.

```
run.cmd publish repro-11 AwaitRepro net11.0 "WasmEnableThreads=true"
run.cmd browser repro-11 30 "args=delay"     (never prints "Main resumed")
run.cmd browser repro-11 30 "args=yield"     (prints it)
```

On .NET 11 with threads, the runtime also stopped on a GC assertion (`sgen-scan-object.h:93`, "should not be reached") in some of the stress runs, with and without the package, and its stress runs didn't finish. .NET 11 doesn't support threads on WebAssembly, so the package doesn't apply to threaded .NET 11 apps (the package's README, "Threads"); these runs are kept as the record of what was found.
