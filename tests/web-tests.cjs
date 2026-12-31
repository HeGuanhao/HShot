"use strict";
// Headless browsers cannot click their toolbar. Give only this disposable copy access
// to our loopback test page, then run the same action handler, CDP and UI as the release.
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const http = require("node:http");
const { chromium } = require("playwright");
const { PNG } = require("pngjs");
const core = require("../extension/core.js");
const build = path.resolve(__dirname, "../build");
const ext = path.join(build, "test-web");
const file = name => path.join(build, name);
let count = 0;

function check(ok, text) {
  assert.ok(ok, text);
  console.log("OK ", text);
  count++;
}
const read = p => PNG.sync.read(fs.readFileSync(p));
const pixel = (png, x, y) => png.data.subarray(4 * (y * png.width + x), 4 * (y * png.width + x) + 3).toString("hex");

async function run(dpr) {
  fs.mkdirSync(build, { recursive: true });
  fs.cpSync(path.resolve(__dirname, "../extension"), ext, { recursive: true });
  const manifestFile = path.join(ext, "manifest.json");
  const manifest = JSON.parse(fs.readFileSync(manifestFile, "utf8"));
  check(!manifest.host_permissions && !manifest.content_scripts, "shipping extension has no persistent site access");
  manifest.host_permissions = ["http://127.0.0.1/*"];
  fs.writeFileSync(manifestFile, JSON.stringify(manifest));
  check(core.pageWidth(15, 300) === 1772 && core.pageWidth(2.54, 300) === 300, "page units and inch boundary");
  assert.throws(() => core.size({ width: 300, height: 3900 }, 4000));
  check(core.initialWidth({ width: 900, height: 300 }, 1.25) === 1800, "2x CSS initial web render");
  const fixture = fs.readFileSync(path.join(__dirname, "web-page.html"));
  const server = http.createServer((req, res) => {
    res.setHeader("Content-Type", "text/html; charset=utf-8");
    res.setHeader("Content-Security-Policy", "default-src 'self'; style-src 'unsafe-inline'; object-src 'none'");
    res.end(fixture);
  });
  await new Promise(resolve => server.listen(0, "127.0.0.1", resolve));
  const channel = process.env.HSHOT_BROWSER || "msedge";
  let context, page;
  try {
    context = await chromium.launchPersistentContext("", {
      channel, headless: true, viewport: null, acceptDownloads: true,
      args: ["--window-size=1124,891", "--force-device-scale-factor=" + dpr, "--disable-extensions-except=" + ext, "--load-extension=" + ext, "--disable-background-networking"]
    });
    const worker = context.serviceWorkers()[0] || await context.waitForEvent("serviceworker", { timeout: 10000 });
    page = context.pages()[0];
    page.setDefaultTimeout(10000);
    page.on("console", msg => { if (msg.type() === "error") console.log("console:", msg.text().slice(0,180)); });
    page.on("download", d => console.log("file:",d.suggestedFilename()));
    const errors = [];
    page.on("pageerror", error => errors.push(error.message));
    page.on("dialog", async dialog => { errors.push(dialog.message()); await dialog.dismiss(); });
    const url = "http://127.0.0.1:" + server.address().port + "/";
    await page.goto(url);
    await page.bringToFront();
    const header = await worker.evaluate(async () => (await chrome.commands.getAll())[0].shortcut);
    check(header === "Alt+Shift+H", channel + " binds browser shortcut");
    const locator = page.locator("[data-hshot]");
    const wait = async (test, description, ms = 6000) => {
      const end = Date.now() + ms;
      while (Date.now() < end) {
        if (await test()) return;
        await page.waitForTimeout(60);
      }
      throw new Error("timeout: " + description + "; " + errors.join(" "));
    };
    const start = async () => {
      await worker.evaluate(async () => {
        const [tab] = await chrome.tabs.query({ active: true, lastFocusedWindow: true });
        await start(tab);
      });
      await locator.waitFor();
    };
    const detached = async () => {
      await locator.waitFor({ state: "detached" });
      await wait(() => worker.evaluate(() => sessions.size === 0), "debugger detaches");
    };
    const inspect = async id => worker.evaluate(async key => {
      const [tab] = await chrome.tabs.query({ active: true, lastFocusedWindow: true });
      const [result] = await chrome.scripting.executeScript({
        target: { tabId: tab.id }, args: [key],
        func: name => {
          const host = document.querySelector("[data-hshot]");
          if (!host) return null;
          const root = chrome.dom.openOrClosedShadowRoot(host);
          const el = root.getElementById(name);
          const note = root.getElementById("notice");
          if (!el) return null;
          const r = el.getBoundingClientRect();
          return { x: r.x, y: r.y, w: r.width, h: r.height, width: el.width, height: el.height,
            disabled: el.disabled, hidden: el.hidden, text: el.textContent, value: el.value,
            message: note.hidden ? "" : note.textContent, active: root.activeElement?.id };
        }
      });
      return result.result;
    }, id);
    const click = async id => {
      const el = await inspect(id);
      assert.ok(el && !el.disabled && el.w && el.h, "button " + id + ": " + JSON.stringify(el));
      await page.mouse.click(el.x + el.w / 2, el.y + el.h / 2);
    };
    const rendered = async (w, h) => {
      let last;
      try {
        await wait(async () => {
          last = await inspect("base");
          return last?.width === w && last?.height === h && last?.w > 0;
        }, "render " + w + " × " + h, 10000);
      } catch (err) { console.log(last); throw err; }
    };
    const download = async name => {
      const download = page.waitForEvent("download");
      await click("save");
      const path = file(name + ".png");
      await (await download).saveAs(path);
      await detached();
      return read(path);
    };
    const drag = async (x, y, x2, y2) => {
      await page.mouse.move(x, y); await page.mouse.down();
      await page.mouse.move(x2, y2, { steps: 7 }); await page.mouse.up();
    };
    const shot = async name => page.screenshot({ path: file(name + ".png"), scale: "css" });
    // A real browser window with a native scale factor. CDP device emulation on
    // another session can get reset by the capture session itself.
    const viewportWidth = await page.evaluate(() => innerWidth);
    const shift = (viewportWidth - 1100) / 2;
    const select = async () => {
      await start(); await page.mouse.click(838 + shift, 222); await rendered(1800, 600);
    };
    if (dpr === 1) await shot("web-sample");
    {
      const before = await page.locator("section").boundingBox();
      await select();
      const live = await page.locator("section").boundingBox();
      const bar = await inspect("bar");
      check(bar.y > 450 && bar.x >= 0 && bar.x + bar.w <= viewportWidth, "inline web toolbar below selected card, DPR " + dpr);
      await page.keyboard.press("Tab");
      check((await inspect("bar")).y < 150, "toolbar can move above the card, DPR " + dpr);
      await page.keyboard.press("Tab");
      await click("resize");
      await click("paper");
      check((await inspect("pixels")).value === "1772", "15 cm at 300 PPI, DPR " + dpr);
      await click("apply");
      await rendered(1772, 591);
      const finalLive = await page.locator("section").boundingBox();
      const png = await download("web-" + dpr);
      const encoded = fs.readFileSync(file("web-" + dpr + ".png"));
      const at = encoded.indexOf("pHYs");
      check(png.width === 1772 && png.height === 591 && at > 0 && encoded.readUInt32BE(at + 4) === 11811,
        "actual PNG size and density, DPR " + dpr);
      await page.waitForTimeout(250);
      const after = await page.locator("section").boundingBox();
      check(pixel(png, 5, 250) === "ffffff" && pixel(png, 1766, 250) === "ffffff",
        "both edges of the card retained, DPR " + dpr);
      assert.deepEqual(live, before);
      assert.deepEqual(finalLive, before);
      assert.deepEqual(after, before);
      check(await page.evaluate(() => devicePixelRatio) === dpr, "layout and DPR unchanged");
    }
    if (dpr !== 1) return;
    await select();
    const baseline = await download("web-clean");
    const browser = await chromium.launch({ channel, headless: true });
    let reference;
    try {
      const ref = await browser.newPage({ viewport: { width: viewportWidth, height: 752 }, deviceScaleFactor: 2 });
      await ref.goto(url);
      reference = PNG.sync.read(await ref.locator("section").screenshot({ scale: "device" }));
    } finally { await browser.close(); }
    let different = 0;
    for (let i = 0; i < baseline.data.length; i++) if (baseline.data[i] !== reference.data[i]) different++;
    check(baseline.width === reference.width && baseline.height === reference.height && different < 100,
      "render matches true 2x device pixels, byte differences " + different);
    await select();
    await click("box"); await drag(116 + shift, 218, 249 + shift, 312);
    await click("arrow"); await drag(419, 199, 254, 244);
    await click("text"); await page.mouse.click(432, 180);
    await page.keyboard.insertText("关注响应时间");
    await page.keyboard.press("Enter"); await click("arrow");
    await page.mouse.move(55, 620); await shot("web-inline");
    await click("pen"); await drag(305, 322, 348, 336);
    await click("cover"); await drag(798, 172, 955, 202);
    await click("mosaic"); await drag(790, 169, 959, 204);
    await click("undo"); await click("redo");
    const marks = await download("web-annotated");
    check(pixel(marks, 1450, 80) === "000000" && pixel(marks, 32, 156) === "e53c41",
      "annotations, history and opaque cover above mosaic");
    // Record ClipboardItem bytes in our isolated test page rather than modifying
    // the machine's real clipboard or asking it for any existing contents.
    await select();
    await worker.evaluate(async () => {
      const [tab] = await chrome.tabs.query({ active: true });
      await chrome.scripting.executeScript({ target: { tabId: tab.id }, func: () => {
        Object.defineProperty(navigator, "clipboard", { configurable: true, value: {
          async write(items) {
            const blob = await items[0].getType("image/png");
            const image = await createImageBitmap(blob);
            document.documentElement.dataset.hshotTest = image.width + "x" + image.height;
            image.close();
          }
        } });
      } });
    });
    await click("copy");
    await detached();
    check(await page.evaluate(() => document.documentElement.dataset.hshotTest) === "1800x600",
      "copy produces full-resolution ClipboardItem without touching the system clipboard");
    await start(); await drag(810, 440, 410, 240); await rendered(800, 400);
    const piece = await download("web-drag");
    check(piece.width === 800 && piece.height === 400, "reverse free selection");
    await start(); await click("full"); await rendered(viewportWidth * 2, 3600);
    const full = await download("web-full");
    check(pixel(full, 4, 4) === "122e41" && pixel(full, 240, 3560) === "086652", "full page starts and ends at expected pixels");
    await page.evaluate(() => { window.scrollTo(0, 740); document.getElementById("box").scrollTop = 125; });
    const panel = await page.locator("#box").boundingBox();
    await start(); await page.mouse.click(panel.x + 110, panel.y + 135);
    await wait(async () => (await inspect("bar"))?.w > 0, "nested selection");
    await click("nested"); await rendered(1440, 1776);
    const long = await download("web-nested");
    const samples = ["165384", "006e61", "8450a1", "c35123", "246db0", "258e75"];
    check(samples.every((color, i) => pixel(long, 1160, i * 296 + 6) === color &&
      pixel(long, 1160, (i + 1) * 296 - 6) === color), "all six sections of nested scroll panel, no missed seam");
    check(await page.evaluate(() => window.scrollY === 740 && document.getElementById("box").scrollTop === 125), "page and panel scroll positions restored");
    await start(); await click("full"); await rendered(viewportWidth * 2, 3600);
    const fromMiddle = await download("web-scrolled-full");
    check(pixel(fromMiddle, 4, 4) === "122e41" && pixel(fromMiddle, 240, 3560) === "086652" &&
      await page.evaluate(() => window.scrollY === 740), "full document from scrolled page retains position");
    await start();
    await page.keyboard.press("Escape"); await detached();
    await start(); await page.reload(); await detached();
    check(await locator.count() === 0, "navigation clears the capture session");
    await start();
    await worker.evaluate(async () => {
      const [tab] = await chrome.tabs.query({ active: true });
      // The API's own detach() does not fire the user-cancel event. Simulate the
      // browser notification separately, then verify its real cleanup path.
      await chrome.debugger.detach({ tabId: tab.id });
      await onDetach({ tabId: tab.id }, "canceled_by_user");
    });
    await detached();
    check(await locator.count() === 0, "browser detach event handler cleans up the overlay");
    await start();
    await worker.evaluate(async () => {
      const [tab] = await chrome.tabs.query({ active: true });
      await start(tab);
    });
    await detached();
    check(await locator.count() === 0, "pressing the action again toggles the overlay off");
    check(!errors.length, "clean cancellation and no page errors: " + errors.join("; "));
    console.log("Complete:", channel);
  } catch (err) {
    if (page && !page.isClosed()) await page.screenshot({ path: file("web-error.png") }).catch(() => {});
    throw err;
  } finally { if (context) await context.close(); server.close(); }
}
(async () => {
  for (const dpr of process.env.HSHOT_SCALE ? [Number(process.env.HSHOT_SCALE)] : [1, 1.25, 1.5, 2]) await run(dpr);
  console.log("PASS:", count);
})().catch(err => { console.error(err); process.exitCode = 1; });
