using BlazorApp;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<Root>("#app");
var host = builder.Build();

// The workload runs once the app has started, then the page reports.
_ = Task.Run(async () =>
{
    await Task.Delay(500);
    Workload.Run("blazor");
});

await host.RunAsync();
