(() => {
  "use strict";
  if (globalThis.hshotInstalled) return;
  globalThis.hshotInstalled = true;
  const core = globalThis.HShotCore;
  const ui = (tag, id, text) => {
    const el = document.createElement(tag);
    if (id) el.id = id;
    if (text) el.textContent = text;
    return el;
  };
  const svg = path => {
    const icon = document.createElementNS("http://www.w3.org/2000/svg", "svg");
    icon.setAttribute("viewBox", "0 0 20 20");
    icon.setAttribute("fill", "none");
    icon.setAttribute("stroke", "currentColor");
    icon.setAttribute("stroke-width", "1.8");
    icon.setAttribute("stroke-linecap", "round");
    icon.setAttribute("stroke-linejoin", "round");
    const shape = document.createElementNS(icon.namespaceURI, "path");
    shape.setAttribute("d", path);
    icon.append(shape);
    return icon;
  };
  const icons = {
    box: "M2 3H18V17H2Z", arrow: "M3 17L17 3M7 3H17V13",
    pen: "M3 13L14 2L18 6L7 17L2 18ZM12 4L16 8",
    text: "M2 6V3H18V6M10 3V17M6 17H14",
    mosaic: "M2 2H8V8H2ZM12 2H18V8H12ZM2 12H8V18H2ZM12 12H18V18H12Z",
    cover: "M2 4H18V16H2ZM2 9L7 4M2 15L13 4M7 16L18 5M13 16L18 11",
    undo: "M8 3L2 9L8 15M2 9H12A6 6 0 0 1 18 15V17",
    redo: "M12 3L18 9L12 15M18 9H8A6 6 0 0 0 2 15V17",
    save: "M10 2V13M5 8L10 13L15 8M2 13V18H18V13",
    close: "M4 4L16 16M4 16L16 4", copy: "M2 10L8 16L18 4",
    full: "M2 6V2H7M13 2H18V6M2 14V18H7M13 18H18V14M10 4V16M6 12L10 16L14 12"
  };
  const tools = [
    ["box", "矩形", "R"], ["arrow", "箭头", "A"], ["pen", "画笔", "P"],
    ["text", "文字", "T"], ["mosaic", "马赛克", "M"], ["cover", "实色遮盖", "B"]
  ];
  const palette = ["#e53c41", "#e78111", "#008569", "#156ad9", "#8550c7", "#192f3f", "#ffffff"];
  const pixels = n => Math.round(n) + "px";
  const move = (el, x, y, w, h) => {
    el.style.left = pixels(x); el.style.top = pixels(y);
    if (w !== undefined) { el.style.width = pixels(w); el.style.height = pixels(h); }
  };
  const frame = () => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve)));
  const sleep = ms => new Promise(resolve => setTimeout(resolve, ms));
  const viewStamp = () => [innerWidth, innerHeight, devicePixelRatio, scrollX, scrollY].join("/");
  const viewport = () => ({ width: document.documentElement.clientWidth || innerWidth,
    height: document.documentElement.clientHeight || innerHeight });
  const visible = () => ({ x: 0, y: 0, ...viewport(), type: "visible", label: "可见区域" });
  const full = () => {
    const root = document.scrollingElement || document.documentElement;
    return { x: 0, y: 0, width: Math.max(root.clientWidth, root.scrollWidth),
      height: Math.max(root.clientHeight, root.scrollHeight), type: "full", label: "整页长图" };
  };

  const point = event => ({ x: event.clientX, y: event.clientY });
  const separator = row => { const part = ui("span"); part.className = "sep"; row.append(part); };
  const divider = line => { const part = ui("span", null, line); part.style.margin = "0 5px"; return part; };
  function button(row, id, text, tip, action, icon, style) {
    const control = ui("button", id);
    control.type = "button";
    control.title = tip; control.setAttribute("aria-label", tip);
    if (icon) control.append(svg(icons[icon]));
    if (text) control.append(document.createTextNode(text));
    if (style) control.className = style;
    control.addEventListener("click", e => { e.preventDefault(); e.stopPropagation(); action(); });
    row.append(control);
    return control;
  }

  function targetsAt(x, y, host) {
    const view = viewport();
    let element = document.elementsFromPoint(x, y).find(item => item !== host);
    const targets = [];
    const seen = new Set();
    let panel = null;
    while (element && element !== document.body && element !== document.documentElement && !seen.has(element)) {
      seen.add(element);
      const r = element.getBoundingClientRect();
      const css = getComputedStyle(element);
      if (!panel && /^(auto|scroll|overlay)$/.test(css.overflowY) &&
          element.scrollHeight - element.clientHeight > 4 && element.clientWidth > 80 && element.clientHeight > 64) panel = element;
      const x0 = Math.max(0, Math.round(r.left)), y0 = Math.max(0, Math.round(r.top));
      const width = Math.min(Math.round(r.right), view.width) - x0;
      const height = Math.min(Math.round(r.bottom), view.height) - y0;
      const meaningful = width >= 96 && height >= 22 &&
        (width * height >= 10000 || element.matches("img,canvas,button,pre,input,select,textarea,[role]"));
      if (meaningful && !targets.some(t => Math.abs(t.x - x0) + Math.abs(t.y - y0) +
        Math.abs(t.width - width) + Math.abs(t.height - height) < 5)) {
        targets.push({ x: x0, y: y0, width, height, label: "网页区块", type: "area" });
      }
      element = element.parentElement || element.getRootNode().host;
    }
    if (!targets.length || targets.at(-1).width !== view.width || targets.at(-1).height !== view.height) targets.push(visible());
    return { targets, panel };
  }

  class Capture {
    constructor(token, css) {
      this.token = token;
      this.abort = new AbortController();
      this.originalFocus = document.activeElement;
      this.marks = []; this.redo = [];
      this.color = palette[0];
      this.sizes = { text: 24, mosaic: 16, line: 4 };
      this.density = 96;
      this.host = ui("div");
      this.host.setAttribute("data-hshot", "active");
      const root = this.host.attachShadow({ mode: "closed" });
      const sheet = new CSSStyleSheet();
      sheet.replaceSync(css);
      root.adoptedStyleSheets = [sheet];
      const stage = this.stage = ui("div", "stage");
      stage.tabIndex = -1;
      this.frame = ui("div", "frame");
      this.size = ui("div", "size");
      this.notice = ui("div", "notice");
      this.preview = ui("div", "preview");
      this.sheet = ui("div", "sheet");
      this.base = ui("canvas", "base");
      this.ink = ui("canvas", "ink");
      this.sheet.append(this.base, this.ink);
      this.preview.append(this.sheet);
      this.entry = ui("textarea", "entry");
      this.entry.maxLength = 2048;
      this.entry.placeholder = "输入文字，Enter 确认";
      this.guide = ui("div", "guide");
      this.bar = ui("div", "bar");
      this.more = ui("div", "options");
      for (const card of [this.guide, this.bar, this.more]) card.className = "card";
      for (const box of [this.notice, this.frame, this.size, this.preview, this.entry, this.bar, this.more]) box.hidden = true;
      this.build();
      stage.append(this.frame, this.preview, this.size, this.bar, this.more, this.entry, this.guide, this.notice);
      root.append(stage);
      this.host.popover = "manual";
      document.documentElement.append(this.host);
      try { this.host.showPopover(); } catch { /* fall back to fixed positioning */ }
      this.bind();
      this.alive();
      stage.focus({ preventScroll: true });
    }

    build() {
      this.guide.style.top = "auto";
      this.guide.style.bottom = "16px";
      this.guide.append(ui("strong", null, "HShot"), ui("span", null, "单击选区块 · 拖动框选 · Tab 换层 · Esc 退出"));
      button(this.guide, "visible", "可见区域", "截取可见区域 W", () => this.lock(visible()));
      button(this.guide, "full", "整页长图", "截取整页 F", () => this.lock(full()), "full", "primary");
      button(this.guide, "dock", "⇅", "把提示条移到另一侧", () => {
        const atTop = this.guide.style.top === "16px";
        this.guide.style.top = atTop ? "auto" : "16px";
        this.guide.style.bottom = atTop ? "16px" : "auto";
      });
      button(this.guide, "exit", "", "取消 Esc", () => this.stop(), "close");
      this.toolButtons = {};
      for (const [kind, name, key] of tools) {
        this.toolButtons[kind] = button(this.bar, kind, "", name + " " + key, () => this.choose(kind), kind);
      }
      separator(this.bar);
      this.back = button(this.bar, "undo", "", "撤销 Ctrl + Z", () => this.history(false), "undo");
      this.next = button(this.bar, "redo", "", "重做 Ctrl + Y", () => this.history(true), "redo");
      separator(this.bar);
      this.whole = button(this.bar, "whole", "整页", "截取整页长图", () => this.lock(full()), "full");
      this.nested = button(this.bar, "nested", "面板长图", "截取独立滚动区域", () => this.panelShot());
      this.resize = button(this.bar, "resize", "尺寸", "按像素或文档版宽重绘", () => this.dimensions());
      button(this.bar, "reselect", "重选", "重新框选", () => this.reset());
      separator(this.bar);
      button(this.bar, "save", "", "保存 PNG  Ctrl + S", () => this.export(false), "save");
      button(this.bar, "close", "", "取消 Esc", () => this.stop(), "close");
      button(this.bar, "copy", "复制", "复制并完成  Enter", () => this.export(true), "copy", "primary");
    }

    listen(target, name, handler, options = {}) {
      target.addEventListener(name, handler, { ...options, signal: this.abort.signal });
    }

    bind() {
      const stage = this.stage;
      this.listen(stage, "pointerdown", event => {
        this.alive();
        if (this.busy || event.target === this.entry) return;
        this.finishText(true);
        if (event.target.closest(".card")) return;
        if (event.button !== 0) return;
        if (this.box) {
          if (event.target === this.ink && this.tool) this.markStart(event);
          return;
        }
        if (!this.hovered) this.hover(event.clientX, event.clientY);
        this.anchor = point(event);
        this.dragged = false;
        stage.setPointerCapture(event.pointerId);
        event.preventDefault();
      });
      this.listen(stage, "pointermove", event => {
        if (this.busy) return;
        if (this.active) { this.markMove(event); return; }
        if (this.box) return;
        if (this.anchor) {
          const r = core.rectangle(this.anchor, point(event));
          if (this.dragged || r.width + r.height > 4) {
            this.dragged = true;
            this.highlight({ ...r, type: "area", label: "框选" });
          }
        } else if (!event.target.closest(".card")) this.hover(event.clientX, event.clientY);
      });
      this.listen(stage, "pointerup", event => {
        if (this.active) { this.markEnd(event); return; }
        if (event.button !== 0 || !this.anchor) return;
        this.anchor = null;
        if (this.hovered?.width >= 2 && this.hovered?.height >= 2) this.lock(this.hovered);
      });
      this.listen(stage, "pointercancel", () => { this.anchor = this.active = null; this.paint(); });
      this.listen(stage, "wheel", event => {
        if (!this.preview.contains(event.target) || !this.preview.classList.contains("scroll")) event.preventDefault();
        event.stopPropagation();
      }, { passive: false });
      this.listen(stage, "contextmenu", event => { event.preventDefault(); this.stop(); });
      this.listen(stage, "keydown", event => this.key(event));
      this.listen(window, "pagehide", () => this.stop(), { once: true });
      this.listen(window, "resize", () => {
        if (this.busy) return;
        if (this.box) this.layout();
        else { this.frame.hidden = this.size.hidden = true; this.hovered = null; }
      });
      this.listen(window, "scroll", () => {
        if (!this.busy && !this.box) { this.hovered = null; this.frame.hidden = this.size.hidden = true; }
      }, { passive: true });
      this.observer = new MutationObserver(() => { if (!this.host.isConnected) this.stop(); });
      this.observer.observe(document.documentElement, { childList: true });
    }

    alive() {
      if (Date.now() - (this.lastKeep || 0) < 20000) return;
      this.lastKeep = Date.now();
      clearTimeout(this.warning);
      this.warning = setTimeout(() => this.say("截图闲置即将结束。点击工具栏可继续编辑。", true), 268000);
      this.send("keep").catch(() => this.stop(false));
    }
    send(type, data = {}) { return chrome.runtime.sendMessage({ type, token: this.token, ...data }); }
    stop(notify = true) {
      if (this.dead) return;
      this.dead = true;
      this.abort.abort();
      this.observer.disconnect();
      this.restorePanel?.();
      this.host.remove();
      if (this.originalFocus?.isConnected) this.originalFocus.focus?.({ preventScroll: true });
      if (notify) this.send("stop").catch(() => {});
      clearTimeout(this.messageTimer);
      clearTimeout(this.warning);
      this.base.width = this.ink.width = 1;
      if (current === this) current = null;
    }
    say(text, error = false) {
      clearTimeout(this.messageTimer);
      this.notice.textContent = text;
      this.notice.className = error ? "error" : "";
      this.notice.hidden = !text;
      if (error) this.messageTimer = setTimeout(() => { this.notice.hidden = true; }, 5800);
    }
    reset() {
      if (this.busy) return;
      if (this.marks.length && !confirm("重新选择会丢弃当前标注，继续吗？")) return;
      this.box = this.hovered = this.tool = this.active = this.editing = null;
      this.marks = []; this.redo = [];
      this.guide.hidden = false;
      for (const part of [this.bar, this.more, this.entry, this.frame, this.size, this.preview]) part.hidden = true;
      this.stage.style.cursor = "crosshair";
      this.stage.focus({ preventScroll: true });
    }
    hover(x, y) {
      const result = targetsAt(x, y, this.host);
      this.targets = result.targets; this.panel = result.panel;
      this.index = 0;
      this.highlight(this.targets[0]);
    }
    highlight(box) {
      this.hovered = box;
      this.frame.hidden = this.size.hidden = false;
      move(this.frame, box.x, box.y, box.width, box.height);
      this.size.textContent = box.label + "    " + box.width + " × " + box.height + " CSS px";
      this.badge(box);
    }
    badge(box) {
      const max = viewport();
      const h = this.size.offsetHeight;
      move(this.size, core.clamp(box.x, 6, max.width - this.size.offsetWidth - 6),
        core.clamp(box.y > h + 12 ? box.y - h - 9 : box.y + 9, 6, max.height - h - 6));
    }

    async lock(choice) {
      if (this.busy || this.dead) return;
      if (this.marks.length && !confirm("切换截图范围会清除当前标注，继续吗？")) return;
      const box = { ...choice };
      if (box.type !== "full" && box.type !== "panel") {
        box.x = core.clamp(box.x, 0, viewport().width - 1);
        box.y = core.clamp(box.y, 0, viewport().height - 1);
        box.width = Math.min(box.width, viewport().width - box.x);
        box.height = Math.min(box.height, viewport().height - box.y);
        box.docX = box.x + scrollX;
        box.docY = box.y + scrollY;
      }
      const width = core.initialWidth(box, devicePixelRatio);
      await this.rebuild(box, width, 96, true);
    }

    panelShot() {
      const el = this.panel;
      if (!el?.isConnected) return this.say("滚动面板已改变，请重新选择。", true);
      this.lock({ x: 0, y: 0, width: el.clientWidth, height: el.scrollHeight, panel: el, type: "panel", label: "面板长图" });
    }

    async tile(canvas, rect, width, height, skip = 0, destination = 0) {
      if (this.dead) throw new Error("截图已取消。");
      const stamp = viewStamp();
      const scale = width / (rect.width * devicePixelRatio);
      const message = await this.send("capture", {
        clip: { x: Math.max(0, rect.x), y: Math.max(0, rect.y), width: rect.width, height: rect.height, scale }
      });
      if (this.dead) throw new Error("截图已取消。");
      if (!message?.data) throw new Error(message?.error || "浏览器已停止截图，请重试。");
      if (viewStamp() !== stamp) throw new Error("页面尺寸或滚动位置发生了变化，请重新框选。");
      const png = typeof Uint8Array.fromBase64 === "function" ? Uint8Array.fromBase64(message.data) :
        Uint8Array.from(atob(message.data), c => c.charCodeAt(0));
      const bitmap = await createImageBitmap(new Blob([png], { type: "image/png" }));
      try {
        if (Math.abs(bitmap.width - width) > 2 || Math.abs(bitmap.height - height) > 2) {
          throw new Error("浏览器的实际像素与目标尺寸不一致，请恢复页面缩放后再试。");
        }
        const context = canvas.getContext("2d", { alpha: false });
        context.imageSmoothingQuality = "high";
        if (height > skip) context.drawImage(bitmap, 0, bitmap.height * skip / height, bitmap.width,
          bitmap.height * (height - skip) / height, 0, destination, width, height - skip);
      } finally { bitmap.close(); }
    }

    async panelTiles(box, canvas) {
      const el = box.panel;
      const height = el.clientHeight;
      if (!height || !el.isConnected || !el.getClientRects().length || Math.ceil(box.height / height) > 60) {
        throw new Error("面板不可见或超过 60 屏，请分段截取。");
      }
      const before = { x: el.scrollLeft, y: el.scrollTop };
      this.restorePanel = () => {
        el.scrollTo({ left: before.x, top: before.y, behavior: "instant" });
        this.restorePanel = null;
      };
      try {
        let next = 0;
        const scale = canvas.height / box.height;
        while (next < canvas.height) {
          if (this.dead) return;
          el.scrollTo({ top: Math.min(Math.round(next / scale), box.height - height), behavior: "instant" });
          await sleep(70); await frame();
          if (this.dead) return;
          const rect = el.getBoundingClientRect();
          const clip = { x: rect.x + el.clientLeft, y: rect.y + el.clientTop, width: el.clientWidth, height };
          const view = viewport();
          if (clip.x < -.5 || clip.y < -.5 || clip.x + clip.width > view.width + .5 ||
              clip.y + height > view.height + .5) throw new Error("请先让滚动面板完整显示在浏览器里。");
          if (box.width !== clip.width || box.height !== el.scrollHeight || height !== el.clientHeight ||
              Math.abs(rect.width - el.offsetWidth) > 1 || Math.abs(rect.height - el.offsetHeight) > 1) {
            throw new Error("面板在滚动时改变了尺寸或使用了变换，请用桌面版分段截取。");
          }
          const from = Math.round(el.scrollTop * scale);
          const until = Math.min(canvas.height, Math.round((el.scrollTop + height) * scale));
          if (from > next + 1 || until <= next) throw new Error("页面限制了滚动，未能无缝拼接。请改用桌面版。");
          await this.tile(canvas, { ...clip, x: clip.x + scrollX, y: clip.y + scrollY },
            canvas.width, until - from, Math.max(0, next - from), next);
          next = until;
        }
      } finally { this.restorePanel?.(); }
    }

    async rebuild(box, width, ppi, reset = false) {
      if (this.busy || this.dead) return;
      this.busy = true;
      const canvas = ui("canvas", "base");
      try {
        const target = core.size(box, width);
        canvas.width = width; canvas.height = target.height;
        this.stage.style.opacity = "0";
        await Promise.race([document.fonts.ready, sleep(900)]);
        await frame();
        if (box.type === "panel") await this.panelTiles(box, canvas);
        else {
          await this.tile(canvas, { x: box.docX || 0, y: box.docY || 0, width: box.width, height: box.height }, width, target.height);
        }
        if (this.dead) return;
        if (reset) {
          this.marks = []; this.redo = [];
          this.opposite = false;
          this.tool = null;
          this.preview.scrollTop = 0;
        }
        this.box = box;
        this.base.replaceWith(canvas);
        this.base.width = 1;
        this.base = canvas;
        this.density = ppi;
        const previewWidth = Math.min(width, Math.max(1, Math.round(box.width * devicePixelRatio)));
        this.ink.width = previewWidth;
        this.ink.height = Math.min(canvas.height, Math.round(canvas.height * previewWidth / width));
        this.guide.hidden = this.more.hidden = true;
        this.frame.hidden = this.size.hidden = this.preview.hidden = this.bar.hidden = false;
        this.stage.style.cursor = "default";
        this.sizing = false;
        this.resize.textContent = canvas.width + " px ▾";
        this.whole.hidden = box.type === "full";
        this.nested.hidden = !this.panel?.isConnected || box.type === "panel" || box.type === "full";
        this.say("");
        this.appearance();
        this.layout();
        this.paint();
        this.stage.focus({ preventScroll: true });
      } catch (err) {
        if (!this.dead) this.say(err?.message || "高清重绘失败，请重新选择。", true);
      } finally {
        this.busy = false;
        this.stage.style.opacity = "";
      }
    }

    layout() {
      if (!this.box) return;
      const view = viewport();
      const box = this.box;
      let r = { x: box.x, y: box.y, width: box.width, height: box.height };
      const extended = box.type === "full" || box.type === "panel" || box.width > view.width || box.height > view.height;
      const width = extended ? Math.max(1, Math.min(view.width - 40, box.width)) : box.width;
      const contentHeight = Math.ceil(box.height * width / box.width);
      if (extended) {
        const height = Math.min(contentHeight, Math.max(64, view.height - 184));
        r = { x: Math.round((view.width - width) / 2), y: 44, width, height };
      } else {
        r.x = core.clamp(r.x, 0, view.width - r.width);
        r.y = core.clamp(r.y, 0, view.height - r.height);
      }
      this.preview.classList.toggle("scroll", contentHeight > r.height);
      move(this.frame, r.x, r.y, r.width, r.height);
      move(this.preview, r.x, r.y, r.width, r.height);
      const sheetWidth = this.preview.clientWidth;
      this.sheet.style.width = pixels(sheetWidth);
      this.sheet.style.height = pixels(box.height * sheetWidth / box.width);
      this.size.textContent = "HShot  ·  " + this.base.width + " × " + this.base.height + " px" +
        (this.density !== 96 ? "  ·  " + this.density + " PPI" : "") + (extended ? "    滚动预览" : "");
      this.size.hidden = false;
      this.badge(r);
      const pos = core.fit(r, this.bar.offsetWidth, this.bar.offsetHeight, 10, view);
      if (this.opposite) {
        const h = this.bar.offsetHeight;
        let y = pos.y + h / 2 > r.y + r.height / 2 ? r.y - h - 10 : r.y + r.height + 10;
        if (y < 6) y = r.y + 10;
        else if (y + h > view.height - 6) y = r.y + r.height - h - 10;
        pos.y = core.clamp(y, 6, view.height - h - 6);
      }
      move(this.bar, pos.x, pos.y);
      if (!this.more.hidden) {
        const x = core.clamp(pos.x + this.bar.offsetWidth - this.more.offsetWidth, 6, view.width - this.more.offsetWidth - 6);
        const below = pos.y + this.bar.offsetHeight + 6;
        const above = pos.y - this.more.offsetHeight - 6;
        const up = (pos.y < r.y + r.height && above >= 6) || below + this.more.offsetHeight + 6 > view.height;
        move(this.more, x, core.clamp(up ? above : below, 6, view.height - this.more.offsetHeight - 6));
      }
      const badge = this.size.getBoundingClientRect();
      this.size.hidden = [this.bar, this.more].some(card => {
        if (card.hidden) return false;
        const rect = card.getBoundingClientRect();
        return badge.left < rect.right && badge.right > rect.left && badge.top < rect.bottom && badge.bottom > rect.top;
      });
    }

    appearance() {
      for (const [id, el] of Object.entries(this.toolButtons)) el.classList.toggle("active", this.tool === id);
      this.ink.style.cursor = !this.tool ? "default" : this.tool === "text" ? "text" : "crosshair";
      this.back.disabled = !this.marks.length;
      this.next.disabled = !this.redo.length;
    }
    get group() { return this.tool === "text" || this.tool === "mosaic" ? this.tool : "line"; }
    choose(kind) {
      if (this.busy) return;
      this.finishText(true);
      this.sizing = false;
      this.tool = kind === this.tool ? null : kind;
      this.appearance();
      this.palette();
      this.stage.focus({ preventScroll: true });
    }
    palette() {
      const row = this.more;
      row.replaceChildren();
      if (!this.tool || this.tool === "cover") { row.hidden = true; this.layout(); return; }
      if (this.tool !== "mosaic") {
        for (const value of palette) {
          const swatch = button(row, "", "", value, () => { this.color = value; this.palette(); }, null,
            "swatch" + (this.color === value ? " active" : ""));
          const dot = ui("span");
          dot.className = "dot"; dot.style.backgroundColor = value;
          swatch.append(dot);
        }
        separator(row);
      }
      const text = this.tool === "text", mosaic = this.tool === "mosaic";
      row.append(divider(text ? "字号" : mosaic ? "色块" : "线宽"));
      const sizes = text ? [14, 18, 24, 32, 48, 64] : mosaic ? [6, 10, 16, 24, 36, 48] : [2, 4, 6, 9, 14];
      for (const n of sizes) {
        button(row, "", n + "", n + " px", () => { this.sizes[this.group] = n; this.palette(); },
          null, this.sizes[this.group] === n ? "active" : "");
      }
      if (text) row.append(divider("Enter 确认 · Shift 换行"));
      row.hidden = false;
      this.layout();
    }

    dimensions() {
      if (this.busy) return;
      const row = this.more;
      if (this.sizing) { this.sizing = false; row.hidden = true; this.stage.focus(); return; }
      this.choose(null);
      this.sizing = true;
      row.replaceChildren();
      const field = (id, unit, value) => {
        const label = ui("label");
        const input = ui("input", id);
        input.type = "text"; input.inputMode = "decimal"; input.maxLength = 8;
        input.value = value;
        label.append(input, document.createTextNode(unit));
        row.append(label);
        return input;
      };
      const px = field("pixels", "px", this.base.width);
      for (const factor of [1, 2, 3]) {
        button(row, "", factor + "×", factor + " 倍 CSS 像素", () => {
          px.value = Math.round(this.box.width * factor);
          update(false);
        });
      }
      separator(row);
      const cm = field("cm", "cm", this.cm || "15");
      const ppi = field("ppi", "PPI", this.density === 96 ? 300 : this.density);
      button(row, "paper", "按版宽", "按版宽和 PPI 计算像素", () => update(true));
      const apply = button(row, "apply", "应用", "按目标尺寸重新绘制", () => {
        if (apply.disabled) return;
        this.cm = cm.value;
        this.rebuild(this.box, Number(px.value), density);
      }, null, "primary");
      const hint = ui("small"); row.append(hint);
      let density = this.density;
      const update = useCm => {
        try {
          if (useCm) px.value = core.pageWidth(Number(cm.value), Number(ppi.value));
          density = useCm === null ? this.density : useCm ? Number(ppi.value) : 96;
          const output = core.size(this.box, Number(px.value));
          hint.textContent = output.width + " × " + output.height + " px   ·   " + density +
            " PPI　按网页重绘文字和矢量图，位图受原始像素限制";
          hint.style.color = "#006e61";
          apply.disabled = false;
        } catch (err) {
          apply.disabled = true;
          hint.style.color = "#ad3434";
          hint.textContent = err.message;
        }
        this.layout();
      };
      for (const el of [px, cm, ppi]) {
        el.addEventListener("input", () => update(el !== px));
        el.addEventListener("keydown", e => { if (e.key === "Enter") { e.preventDefault(); apply.click(); } });
      }
      row.hidden = false;
      update(null);
      px.focus({ preventScroll: true }); px.select();
    }

    local(event) {
      const r = this.ink.getBoundingClientRect();
      return {
        x: core.clamp((event.clientX - r.x) / r.width, 0, 1) * this.box.width,
        y: core.clamp((event.clientY - r.y) / r.height, 0, 1) * this.box.height
      };
    }
    markStart(event) {
      const a = this.local(event);
      const item = { a, b: a, kind: this.tool, ink: this.color, weight: this.sizes[this.group] };
      if (this.tool === "text") {
        this.editing = item;
        this.entry.hidden = false;
        this.entry.value = "";
        this.entry.style.color = this.color;
        this.entry.style.backgroundColor = this.color === "#ffffff" ? "#263f50" : "#f9fcff";
        this.entry.style.fontSize = pixels(core.clamp(item.weight * this.ink.clientWidth / this.box.width, 13, 64));
        const view = viewport();
        move(this.entry, core.clamp(event.clientX - 5, 5, view.width - this.entry.offsetWidth - 5),
          core.clamp(event.clientY - 5, 5, view.height - this.entry.offsetHeight - 5));
        this.entry.focus({ preventScroll: true });
      } else {
        item.points = [a]; this.active = item;
        this.ink.setPointerCapture(event.pointerId);
        this.stage.focus({ preventScroll: true });
      }
      event.preventDefault();
    }
    markMove(event) {
      const item = this.active;
      const p = this.local(event);
      if (item.kind === "pen" && Math.hypot(p.x - item.b.x, p.y - item.b.y) > .5) item.points.push(p);
      if (item.kind === "arrow" && event.shiftKey) {
        if (Math.abs(p.x - item.a.x) > Math.abs(p.y - item.a.y)) p.y = item.a.y;
        else p.x = item.a.x;
      }
      item.b = p;
      if (!this.redrawing) {
        this.redrawing = true;
        requestAnimationFrame(() => { this.redrawing = false; this.paint(); });
      }
    }
    markEnd(event) {
      this.markMove(event);
      const item = this.active;
      this.active = null;
      if (item.kind === "pen" || Math.hypot(item.b.x - item.a.x, item.b.y - item.a.y) > 1) this.add(item);
      else this.paint();
    }
    finishText(commit) {
      if (!this.editing) return;
      const item = this.editing;
      this.editing = null;
      item.text = this.entry.value;
      this.entry.hidden = true;
      if (commit && item.text.trim()) this.add(item);
      this.stage.focus({ preventScroll: true });
    }
    add(mark) {
      this.marks.push(mark); this.redo = [];
      this.appearance(); this.paint();
    }
    history(forward) {
      const src = forward ? this.redo : this.marks;
      if (src.length) (forward ? this.marks : this.redo).push(src.pop());
      this.appearance(); this.paint();
    }
    paint() {
      if (!this.box || this.dead) return;
      core.paint(this.ink, this.base, this.box, this.active ? [...this.marks, this.active] : this.marks, false);
    }

    async png() {
      const output = ui("canvas");
      output.width = this.base.width;
      output.height = this.base.height;
      core.paint(output, this.base, this.box, this.marks, true);
      const png = await new Promise(resolve => output.toBlob(resolve, "image/png"));
      output.width = 1;
      if (!png) throw new Error("内存不足，请减小截图尺寸。");
      return core.density(png, this.density);
    }

    async export(copy) {
      if (this.busy || this.dead || !this.box) return;
      if (this.sizing) {
        const proposed = this.more.querySelector("#pixels");
        if (Number(proposed.value) !== this.base.width) {
          this.say("请先点「应用」重新绘制，再导出。", true);
          return;
        }
      }
      this.finishText(true);
      this.busy = true;
      try {
        if (copy) {
          if (!navigator.clipboard?.write || typeof ClipboardItem === "undefined")
            throw new Error("当前网页不允许写入剪贴板。请点击下载图标保存 PNG。");
          await navigator.clipboard.write([new ClipboardItem({ "image/png": this.png() })]);
        } else {
          const blob = await this.png();
          if (this.dead) return;
          const link = ui("a");
          const url = URL.createObjectURL(blob);
          link.href = url;
          link.download = "HShot-" + new Date().toISOString().replace(/[T:]/g, "-").slice(0, 19) + ".png";
          link.click();
          // Give the browser a turn to claim the Blob URL before tearing down the session.
          await sleep(250);
          setTimeout(() => URL.revokeObjectURL(url), 30000);
        }
        this.stop();
      } catch (err) { this.say((copy ? "复制未完成，可改用下载。" : "") + err.message, true); }
      finally { this.busy = false; }
    }

    key(event) {
      event.stopPropagation();
      this.alive();
      if (event.isComposing) return;
      const key = event.key.toLowerCase();
      if (key === "escape") {
        event.preventDefault();
        if (this.editing) this.finishText(false);
        else if (this.sizing) this.dimensions();
        else if (this.active) { this.active = null; this.paint(); }
        else this.stop();
        return;
      }
      if (this.busy || this.anchor || this.active) return;
      if (this.editing) {
        if (key === "enter" && !event.shiftKey) { event.preventDefault(); this.finishText(true); }
        return;
      }
      if (event.target.tagName === "INPUT") return;
      if (!this.box) {
        if (key === "tab" && this.targets?.length) {
          this.index = (this.index + (event.shiftKey ? -1 : 1) + this.targets.length) % this.targets.length;
          this.highlight(this.targets[this.index]);
        } else if (key === "f") this.lock(full());
        else if (key === "w") this.lock(visible());
        else if (key === "enter" && this.hovered) this.lock(this.hovered);
        else return;
      } else if (event.ctrlKey || event.metaKey) {
        if (key === "z") this.history(event.shiftKey);
        else if (key === "y") this.history(true);
        else if (key === "c") this.export(true);
        else if (key === "s") this.export(false);
        else return;
      } else {
        const tool = tools.find(([, , shortcut]) => shortcut.toLowerCase() === key);
        if (tool) this.choose(tool[0]);
        else if (key === "tab") { this.opposite = !this.opposite; this.layout(); }
        else if (key === "enter") this.export(true);
        else return;
      }
      event.preventDefault();
    }
  }

  let current;
  chrome.runtime.onMessage.addListener((msg, sender, respond) => {
    if (sender.id !== chrome.runtime.id) return false;
    if (msg.type === "start") {
      current?.stop(false);
      current = new Capture(msg.token, msg.css);
      respond({ ready: true });
    } else if (msg.type === "stop" && current?.token === msg.token) {
      current.stop(false); respond({ ok: true });
    }
    return false;
  });
})();
