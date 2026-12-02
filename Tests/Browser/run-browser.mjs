// Runs a published WebAssembly app in headless Chrome and prints the console output of the page and of every worker (the runtime's threads), which
// it gets through the Chrome DevTools Protocol. It serves the app with the cross-origin isolation headers that threads need, and ends when a line
// starts with "APP DONE", when the page crashes, or at the time limit.
//
// Usage: node run-browser.mjs <wwwroot> [query string] [seconds] [page]
//   CHROME_PATH must point to Chrome (Chrome for Testing works). The exit code is 0 when "APP DONE 0" was seen, 1 when the app reported a failure or
//   crashed, 2 at the time limit.

import http from 'node:http';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { spawn } from 'node:child_process';

const [root, query = '', secondsArg = '600', page = 'index.html'] = process.argv.slice(2);
const seconds = parseInt(secondsArg, 10);
const types = {
	'.html': 'text/html', '.js': 'text/javascript', '.mjs': 'text/javascript', '.wasm': 'application/wasm', '.json': 'application/json',
	'.css': 'text/css', '.dat': 'application/octet-stream', '.dll': 'application/octet-stream', '.webcil': 'application/octet-stream',
	'.pdb': 'application/octet-stream', '.svg': 'image/svg+xml', '.png': 'image/png', '.woff2': 'font/woff2', '.ttf': 'font/ttf',
};

const started = Date.now();
const stamp = () => ((Date.now() - started) / 1000).toFixed(1).padStart(6);
let chrome, finished = false, exitCode = 2;

function finish(code, why) {
	if (finished)
		return;
	finished = true;
	console.log(`[${stamp()}] BROWSER ${why} rc=${code}`);
	try { chrome && chrome.kill(); } catch { }
	server.close();
	setTimeout(() => process.exit(code), 500);
}

const server = http.createServer((req, res) => {
	const url = new URL(req.url, 'http://x');
	let file = path.join(root, decodeURIComponent(url.pathname));
	if (url.pathname === '/' || !fs.existsSync(file) || fs.statSync(file).isDirectory())
		file = fs.existsSync(file) && fs.statSync(file).isDirectory() ? path.join(file, 'index.html') : path.join(root, url.pathname === '/' ? page : url.pathname);
	fs.readFile(file, (err, data) => {
		res.setHeader('Cross-Origin-Opener-Policy', 'same-origin');
		res.setHeader('Cross-Origin-Embedder-Policy', 'require-corp');
		res.setHeader('Cache-Control', 'no-store');
		if (err) {
			res.statusCode = 404;
			res.end();
			return;
		}
		res.setHeader('Content-Type', types[path.extname(file)] || 'application/octet-stream');
		res.end(data);
	});
});

server.listen(0, '127.0.0.1', async () => {
	const port = server.address().port;
	const profile = fs.mkdtempSync(path.join(os.tmpdir(), 'cgm-chrome-'));
	chrome = spawn(process.env.CHROME_PATH, [
		'--headless=new', '--no-sandbox', '--no-first-run', '--no-default-browser-check', '--disable-extensions', '--enable-unsafe-swiftshader',
		'--remote-debugging-port=0', `--user-data-dir=${profile}`, 'about:blank',
	], { stdio: 'ignore' });
	chrome.on('exit', c => finish(finished ? exitCode : 1, `chrome exited (${c})`));

	// Chrome writes its DevTools port to the profile.
	const portFile = path.join(profile, 'DevToolsActivePort');
	for (let i = 0; i < 100 && !fs.existsSync(portFile); i++)
		await new Promise(r => setTimeout(r, 100));
	const [devToolsPort, browserPath] = fs.readFileSync(portFile, 'utf8').split('\n');
	const socket = new WebSocket(`ws://127.0.0.1:${devToolsPort}${browserPath.trim()}`);
	let nextId = 1;
	const send = (method, params = {}, sessionId) => socket.send(JSON.stringify({ id: nextId++, method, params, sessionId }));
	const kinds = new Map();
	let navigated = false;

	socket.onmessage = event => {
		const message = JSON.parse(event.data);
		const kind = kinds.get(message.sessionId) || 'browser';
		switch (message.method) {
			case 'Target.attachedToTarget': {
				const { sessionId, targetInfo } = message.params;
				kinds.set(sessionId, targetInfo.type === 'page' ? 'page' : 'worker');
				send('Runtime.enable', {}, sessionId);
				send('Target.setAutoAttach', { autoAttach: true, waitForDebuggerOnStart: false, flatten: true }, sessionId);
				send('Runtime.runIfWaitingForDebugger', {}, sessionId);
				if (targetInfo.type === 'page' && !navigated && (navigated = true))
					send('Page.navigate', { url: `http://127.0.0.1:${port}/${page}${query ? '?' + query : ''}` }, sessionId);
				break;
			}
			case 'Runtime.consoleAPICalled': {
				const text = message.params.args.map(a => a.value !== undefined ? String(a.value) : (a.description || a.type)).join(' ');
				for (const line of text.split('\n')) {
					console.log(`[${stamp()}] ${kind.padEnd(6)} ${line}`);
					const done = /^APP DONE (\d+)/.exec(line);
					if (done) {
						exitCode = parseInt(done[1], 10) === 0 ? 0 : 1;
						finish(exitCode, 'done');
					}
				}
				break;
			}
			case 'Runtime.exceptionThrown':
				console.log(`[${stamp()}] ${kind.padEnd(6)} EXCEPTION ${message.params.exceptionDetails.exception?.description || message.params.exceptionDetails.text}`);
				break;
			case 'Target.targetCrashed':
				finish(1, 'page crashed');
				break;
		}
	};

	socket.onopen = () => {
		send('Target.setAutoAttach', { autoAttach: true, waitForDebuggerOnStart: false, flatten: true });
		send('Target.setDiscoverTargets', { discover: true });
		send('Target.createTarget', { url: 'about:blank' });
	};
});

setTimeout(() => finish(2, 'time limit'), seconds * 1000);
