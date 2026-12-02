// index.html?args=delay
const { dotnet } = await import('./_framework/dotnet.js');
const args = (new URLSearchParams(location.search).get('args') || 'delay').split(' ');
await dotnet.withApplicationArguments(...args).run();
