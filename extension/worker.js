"use strict";

// Only an action click (or its browser-managed shortcut) can start a session.
// A request is scoped to the top document that initiated it, never an arbitrary tab.
const sessions = new Map();
const source = tabId => ({ tabId });
const title = "HShot · 高清截图";
const sleep = ms => new Promise(resolve => setTimeout(resolve, ms));

async function indicator(tabId, text, message = title) {
  await Promise.allSettled([
    chrome.action.setBadgeText({ tabId, text }),
    chrome.action.setBadgeBackgroundColor({ tabId, color: text === "!" ? "#bf3838" : "#006e61" }),
    chrome.action.setTitle({ tabId, title: message })
  ]);
}

async function close(session, detached = false) {
  const { tabId, documentId, token } = session;
  if (sessions.get(tabId) !== session || session.closing) return;
  session.closing = true;
  clearTimeout(session.timer);
  if (documentId) {
    await chrome.tabs.sendMessage(tabId, { type: "stop", token }, { documentId }).catch(() => {});
  }
  if (session.attached && !detached) await chrome.debugger.detach(source(tabId)).catch(() => {});
  if (sessions.get(tabId) === session) sessions.delete(tabId);
  await indicator(tabId, "");
}

function keep(session) {
  clearTimeout(session.timer);
  session.timer = setTimeout(() => close(session), 5 * 60 * 1000);
}

async function explain(tabId, message) {
  await indicator(tabId, "!", message);
  try {
    await chrome.scripting.executeScript({
      target: { tabId },
      func: text => window.alert(text),
      args: [message]
    });
  } catch {
    // Browser-owned pages disallow script injection. Show the explanation in an action popup.
    try {
      await chrome.action.setPopup({ tabId, popup: "notice.html" });
      await chrome.action.openPopup();
    } catch { /* The action title and badge remain available. */ }
    finally { await chrome.action.setPopup({ tabId, popup: "" }).catch(() => {}); }
  }
}

async function start(tab) {
  const tabId = tab?.id;
  if (!Number.isInteger(tabId)) return;
  const previous = sessions.get(tabId);
  if (previous) return close(previous);
  if (!/^https?:\/\//i.test(tab.url || "")) {
    return explain(tabId, "请在普通的 HTTP 或 HTTPS 网页上使用 HShot。浏览器内部页面、PDF 查看器和扩展商店请用桌面版。");
  }
  const session = { tabId, token: crypto.randomUUID(), attached: false, closing: false };
  sessions.set(tabId, session);
  const isCurrent = () => sessions.get(tabId) === session && !session.closing;
  try {
    const [injected] = await chrome.scripting.executeScript({
      target: { tabId }, files: ["core.js", "view.js"]
    });
    if (!isCurrent()) return;
    session.documentId = injected.documentId;
    await chrome.debugger.attach(source(tabId), "1.3");
    if (!isCurrent()) {
      await chrome.debugger.detach(source(tabId)).catch(() => {});
      return;
    }
    session.attached = true;
    keep(session);
    // Let the browser's debugger notice take up space BEFORE measuring the selection.
    const [css] = await Promise.all([fetch(chrome.runtime.getURL("view.css")).then(r => r.text()), sleep(175)]);
    if (!isCurrent()) return;
    const ready = await chrome.tabs.sendMessage(tabId,
      { type: "start", token: session.token, css }, { documentId: session.documentId });
    if (!ready?.ready) throw new Error("页面没有准备好");
    if (isCurrent()) await indicator(tabId, "HD", "HShot · 再点一次结束截图");
  } catch (err) {
    if (!isCurrent()) return;
    await close(session);
    await explain(tabId, "HShot 无法开始网页截图。请关闭此标签页的开发者工具，或在普通网页刷新后重试。\n" +
      (err?.message || "浏览器限制了当前页面。"));
  }
}

async function render(session, request) {
  const { x, y, width, height, scale } = request.clip || {};
  if (![x, y, width, height, scale].every(Number.isFinite) || x < 0 || y < 0 ||
      width < 1 || height < 1 || width > 100000 || height > 100000 || scale <= 0 || scale > 100) {
    throw new Error("截图坐标或缩放比例超出范围。");
  }
  const { tabId } = session;
  const tab = await chrome.tabs.get(tabId);
  if (!tab.active || session.closing || session.busy) throw new Error("请回到正在截图的标签页。");
  session.busy = true;
  try {
    // No other CDP domain, URL, script or tab is accepted from content scripts.
    const { data } = await chrome.debugger.sendCommand(source(tabId), "Page.captureScreenshot", {
      format: "png", fromSurface: true, captureBeyondViewport: true,
      clip: { x, y, width, height, scale }
    });
    if (data.length > 56 * 1024 * 1024) throw new Error("图像数据过大，请缩小尺寸或分段截取。");
    return { data };
  } finally {
    session.busy = false;
  }
}

chrome.action.onClicked.addListener(start);
chrome.runtime.onMessage.addListener((message, sender, respond) => {
  const session = sessions.get(sender.tab?.id);
  if (!session || session.closing || message?.token !== session.token || sender.frameId !== 0 ||
      sender.id !== chrome.runtime.id || sender.documentId !== session.documentId) return false;
  keep(session);
  if (message.type === "stop") { respond({ ok: true }); close(session); return false; }
  if (message.type === "keep") { respond({ ok: true }); return false; }
  if (message.type !== "capture") return false;
  render(session, message).then(respond, err =>
    respond({ error: err?.message || "网页重绘失败，请降低尺寸重试。" }));
  return true;
});
function onDetach({ tabId }) {
  const session = sessions.get(tabId);
  if (session) return close(session, true);
}
chrome.debugger.onDetach.addListener(onDetach);
chrome.tabs.onRemoved.addListener(id => {
  const session = sessions.get(id);
  if (session) close(session);
});
chrome.tabs.onUpdated.addListener((id, changes) => {
  const session = sessions.get(id);
  if (session && changes.status === "loading") close(session);
});
