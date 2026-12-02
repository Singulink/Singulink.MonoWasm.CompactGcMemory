// Browser runner: index.html?args=peak%20300. The app prints "APP DONE <exit code>" last.
const { dotnet } = await import('./_framework/dotnet.js');
const params = new URLSearchParams(location.search);
const args = (params.get('args') || 'hello').split(' ');
const t0 = performance.now();
try {
	const runtime = await dotnet.withApplicationArguments(...args).create();
	console.log(`APP STARTUP create_ms=${(performance.now() - t0).toFixed(1)} crossOriginIsolated=${self.crossOriginIsolated}`);
	const code = await runtime.runMain();
	console.log(`APP DONE ${code}`);
} catch (e) {
	console.log(`APP EXCEPTION ${e && e.stack || e}`);
	console.log('APP DONE 99');
}
