// Main awaits one kind of operation (the first argument) and prints when it resumes, with the managed thread it runs on.
string kind = args.Length > 0 ? args[0] : "delay";
Console.WriteLine($"REPRO {kind}: Main starts on managed thread {Environment.CurrentManagedThreadId}");

switch (kind)
{
    case "delay":
        await Task.Delay(500);
        break;
    case "yield":
        await Task.Yield();
        break;
    case "run":
        await Task.Run(() => Environment.CurrentManagedThreadId);
        break;
    case "thread":
        // A task on a thread of its own that sleeps, then completes.
        await Task.Factory.StartNew(() => Thread.Sleep(500), TaskCreationOptions.LongRunning);
        break;
    case "timer":
        var signal = new TaskCompletionSource();
        using (new Timer(_ => signal.TrySetResult(), null, 500, Timeout.Infinite))
            await signal.Task;
        break;
    case "none":
        break;
}

Console.WriteLine($"REPRO {kind}: Main resumed on managed thread {Environment.CurrentManagedThreadId}");
Console.WriteLine("APP DONE 0");
return 0;
