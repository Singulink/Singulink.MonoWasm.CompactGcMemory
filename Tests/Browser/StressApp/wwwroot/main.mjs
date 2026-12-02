// Node runner: node main.mjs <scenario> [arguments].
import { dotnet } from './_framework/dotnet.js';

const t0 = performance.now();
const runtime = await dotnet.withApplicationArguments(...process.argv.slice(2)).create();
console.log(`APP STARTUP create_ms=${(performance.now() - t0).toFixed(1)}`);
const code = await runtime.runMain();
console.log(`APP DONE ${code}`);
process.exit(code);
