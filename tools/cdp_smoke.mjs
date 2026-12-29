import { spawn } from "node:child_process";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";

function parseArg(name, fallback) {
  const idx = process.argv.indexOf(name);
  if (idx >= 0 && idx + 1 < process.argv.length) return process.argv[idx + 1];
  return fallback;
}

const exePath = path.resolve(parseArg("--exe", "bin/codex/N.exe"));
const port = Number(parseArg("--port", "9333"));
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

const tempDir = fs.mkdtempSync(path.join(os.tmpdir(), "ct_cdp_"));
const settingsPath = path.join(tempDir, "ayarlar.json");
const udfDir = path.join(tempDir, "wv2_profile");
fs.mkdirSync(udfDir, { recursive: true });

let child = null;
let ws = null;
const runtimeErrors = [];
let passed = 0;
let failed = 0;

function check(ok, msg) {
  if (!ok) throw new Error(msg);
}

async function runCase(name, fn) {
  try {
    await fn();
    passed++;
    console.log("PASS " + name);
  } catch (err) {
    failed++;
    console.log("FAIL " + name + ": " + (err instanceof Error ? err.message : String(err)));
  }
}

async function waitForCdpTarget(timeoutMs = 15000) {
  const start = Date.now();
  while (Date.now() - start < timeoutMs) {
    try {
      const res = await fetch(`http://127.0.0.1:${port}/json`);
      if (res.ok) {
        const list = await res.json();
        const hit = list.find(
          (t) =>
            t.type === "page" &&
            typeof t.url === "string" &&
            t.url.includes("app.customtouchpad.local") &&
            t.webSocketDebuggerUrl
        );
        if (hit) return hit.webSocketDebuggerUrl;
      }
    } catch {
      // keep polling
    }
    await sleep(200);
  }
  throw new Error(`Timed out waiting for WebView2 CDP page target on port ${port}`);
}

function createCdpClient(socket) {
  let seq = 0;
  const pending = new Map();

  socket.addEventListener("message", (ev) => {
    const msg = JSON.parse(String(ev.data));
    if (msg.id && pending.has(msg.id)) {
      const entry = pending.get(msg.id);
      pending.delete(msg.id);
      if (msg.error) entry.reject(new Error(msg.error.message || JSON.stringify(msg.error)));
      else entry.resolve(msg.result);
      return;
    }
    if (msg.method === "Runtime.consoleAPICalled" && msg.params?.type === "error") {
      const text = (msg.params.args || []).map((a) => a.value ?? a.description ?? "").join(" ");
      runtimeErrors.push("console.error: " + text);
    } else if (msg.method === "Runtime.exceptionThrown") {
      const ex = msg.params?.exceptionDetails;
      runtimeErrors.push("pageerror: " + (ex?.exception?.description || ex?.text || "unknown"));
    }
  });

  function send(method, params = {}) {
    const id = ++seq;
    return new Promise((resolve, reject) => {
      const timer = setTimeout(() => {
        if (pending.delete(id)) reject(new Error(`CDP timeout: ${method}`));
      }, 10000);
      pending.set(id, {
        resolve: (v) => {
          clearTimeout(timer);
          resolve(v);
        },
        reject: (e) => {
          clearTimeout(timer);
          reject(e);
        },
      });
      socket.send(JSON.stringify({ id, method, params }));
    });
  }

  async function evalJson(expression) {
    const res = await send("Runtime.evaluate", {
      expression,
      returnByValue: true,
      awaitPromise: true,
    });
    if (res?.exceptionDetails) {
      throw new Error(res.exceptionDetails.text || "JS eval exception");
    }
    return res?.result?.value;
  }

  async function waitFor(expression, timeoutMs = 8000, pollMs = 120) {
    const start = Date.now();
    while (Date.now() - start < timeoutMs) {
      try {
        const val = await evalJson(expression);
        if (val) return val;
      } catch {
        // retry
      }
      await sleep(pollMs);
    }
    return false;
  }

  return { send, evalJson, waitFor };
}

try {
  if (!fs.existsSync(exePath)) {
    throw new Error("Executable not found: " + exePath);
  }

  child = spawn(
    exePath,
    ["--ui-cdp-host", String(port), "--settings", settingsPath, "--user-data-dir", udfDir],
    { stdio: ["ignore", "pipe", "pipe"] }
  );

  let hostStderr = "";
  child.stderr?.on("data", (chunk) => {
    hostStderr += String(chunk);
  });

  const wsUrl = await waitForCdpTarget(15000);
  ws = new WebSocket(wsUrl);
  await new Promise((resolve, reject) => {
    ws.addEventListener("open", resolve, { once: true });
    ws.addEventListener("error", () => reject(new Error("WebSocket connect failed")), { once: true });
  });

  const cdp = createCdpClient(ws);
  await cdp.send("Runtime.enable");
  await cdp.send("Log.enable");
  await cdp.send("Page.enable");

  await runCase("cdp_bridge_bootstrap_loaded", async () => {
    const ready = await cdp.waitFor(
      "Boolean(window.chrome && window.chrome.webview && document.querySelectorAll('nav button, aside button').length >= 4 && document.body.innerText.trim().length > 40)",
      10000
    );
    check(ready, "WebView2 bridge or main navigation did not render in time.");
    const info = await cdp.evalJson(`({
      hasBridge: Boolean(window.chrome && window.chrome.webview),
      navCount: document.querySelectorAll('nav button, aside button').length,
      textLen: document.body.innerText.trim().length
    })`);
    check(info.hasBridge && info.navCount >= 4 && info.textLen > 40, JSON.stringify(info));
  });

  await runCase("cdp_all_main_tabs_zero_errors_no_overflow", async () => {
    const labels = await cdp.evalJson(`
      Array.from(document.querySelectorAll('aside nav button, nav button'))
        .filter((b) => b.offsetParent !== null && b.innerText.trim().length > 0)
        .map((b) => b.innerText.trim())
    `);
    check(Array.isArray(labels) && labels.length >= 4, "Could not enumerate main nav buttons.");

    for (const label of labels) {
      await cdp.evalJson(`
        (() => {
          const btn = Array.from(document.querySelectorAll('aside nav button, nav button'))
            .find((b) => b.offsetParent !== null && b.innerText.trim() === ${JSON.stringify(label)});
          if (btn) btn.click();
        })()
      `);
      await sleep(220);

      const checkRes = await cdp.evalJson(`
        (() => {
          const overflow = document.documentElement.scrollWidth - document.documentElement.clientWidth;
          const zeroSvgs = Array.from(document.querySelectorAll('svg')).filter((svg) => {
            const st = getComputedStyle(svg);
            if (st.display === 'none' || st.visibility === 'hidden' || st.opacity === '0') return false;
            const r = svg.getBoundingClientRect();
            return r.width === 0 || r.height === 0;
          }).length;
          return { overflow, zeroSvgs };
        })()
      `);
      check(
        checkRes.overflow <= 2,
        `Horizontal overflow on tab '${label}': ${checkRes.overflow}px`
      );
      check(
        checkRes.zeroSvgs === 0,
        `Found ${checkRes.zeroSvgs} collapsed 0x0 visible SVG(s) on tab '${label}'`
      );
    }
  });

  await runCase("cdp_examples_crosshair_geometric_invariants", async () => {
    // Open Macros tab
    const openedMacros = await cdp.evalJson(`
      (() => {
        const btn = Array.from(document.querySelectorAll('button'))
          .find((b) => b.offsetParent !== null && /^Macros/i.test(b.innerText.trim()));
        if (!btn) return false;
        btn.click();
        return true;
      })()
    `);
    check(openedMacros, "Could not find 'Macros' tab button.");
    await sleep(250);

    // Open Examples subtab
    const openedExamples = await cdp.evalJson(`
      (() => {
        const btn = Array.from(document.querySelectorAll('button'))
          .find((b) => b.offsetParent !== null && /Example/i.test(b.innerText.trim()));
        if (!btn) return false;
        btn.click();
        return true;
      })()
    `);
    check(openedExamples, "Could not find 'Examples' subtab button.");

    const hasCard = await cdp.waitFor("document.querySelectorAll('.ex-card').length > 0", 5000);
    check(hasCard, "No .ex-card example gallery cards found.");

    await cdp.evalJson("document.querySelector('.ex-card').click()");
    await cdp.waitFor("Boolean(document.querySelector('.ex-inspector'))", 5000);
    await sleep(250);

    // Pause autoplay and advance steps until crosshair & target action are both visible
    await cdp.evalJson(`
      (() => {
        const playBtn = document.querySelector('.ex-play-btn');
        if (playBtn && /Pause/i.test(playBtn.innerText)) playBtn.click();
      })()
    `);

    let foundCrosshair = false;
    for (let i = 0; i < 16; i++) {
      foundCrosshair = await cdp.evalJson(
        "Boolean(document.querySelector('.ex-wf-action') && document.querySelector('.ex-action-crosshair'))"
      );
      if (foundCrosshair) break;
      await cdp.evalJson(`
        (() => {
          const nextBtn = document.querySelector('button[title*="Next"]');
          if (nextBtn && !nextBtn.disabled) nextBtn.click();
        })()
      `);
      await sleep(160);
    }
    check(foundCrosshair, "Could not reach an example step displaying .ex-wf-action and .ex-action-crosshair.");

    for (const vp of [
      { width: 1280, height: 800 },
      { width: 1024, height: 680 },
    ]) {
      await cdp.send("Emulation.setDeviceMetricsOverride", {
        width: vp.width,
        height: vp.height,
        deviceScaleFactor: 1,
        mobile: false,
      });
      await sleep(220);

      const geom = await cdp.evalJson(`
        (() => {
          const action = document.querySelector('.ex-wf-action');
          const cross = document.querySelector('.ex-action-crosshair');
          if (!action || !cross) return { missing: true };
          const a = action.getBoundingClientRect();
          const c = cross.getBoundingClientRect();
          const dx = Math.abs((a.left + a.width / 2) - (c.left + c.width / 2));
          const dy = Math.abs((a.top + a.height / 2) - (c.top + c.height / 2));
          const overflow = document.documentElement.scrollWidth - document.documentElement.clientWidth;
          return { missing: false, dx, dy, cw: c.width, ch: c.height, overflow };
        })()
      `);
      check(!geom.missing, `Crosshair/action disappeared at ${vp.width}x${vp.height}.`);
      check(
        geom.cw > 0 && geom.ch > 0 && geom.dx <= 4 && geom.dy <= 4,
        `Crosshair drift at ${vp.width}x${vp.height}: dx=${geom.dx.toFixed(1)} dy=${geom.dy.toFixed(1)} size=${geom.cw.toFixed(0)}x${geom.ch.toFixed(0)}`
      );
      check(
        geom.overflow <= 2,
        `Horizontal overflow in example inspector at ${vp.width}x${vp.height}: ${geom.overflow}px`
      );
    }

    await cdp.send("Emulation.clearDeviceMetricsOverride");
  });

  await runCase("cdp_zero_console_and_page_errors", async () => {
    if (hostStderr.trim()) {
      runtimeErrors.push("hostStderr: " + hostStderr.trim());
    }
    check(runtimeErrors.length === 0, runtimeErrors.join(" | "));
  });
} catch (err) {
  failed++;
  console.log("FAIL cdp_setup: " + (err instanceof Error ? err.message : String(err)));
} finally {
  try {
    ws?.close();
  } catch {}
  try {
    child?.kill();
  } catch {}
  await sleep(300);
  try {
    fs.rmSync(tempDir, { recursive: true, force: true });
  } catch {}
}

console.log(`SUMMARY ${passed}/${passed + failed} PASS`);
process.exit(failed === 0 ? 0 : 1);
