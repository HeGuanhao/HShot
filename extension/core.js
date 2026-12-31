(() => {
  "use strict";
  const MAX_SIDE = 16384, MAX_PIXELS = 32000000;
  const clamp = (value, low, high) => Math.max(low, Math.min(high, value));
  function size(box, width) {
    const height = Math.max(1, Math.round(box.height * width / box.width));
    if (!Number.isInteger(width) || !Number.isFinite(height) || width < 1 ||
        width > MAX_SIDE || height > MAX_SIDE || width * height > MAX_PIXELS) {
      throw new Error("单边最多 16384 像素，总计最多 3200 万像素。请缩小尺寸。");
    }
    return { width, height };
  }
  function initialWidth(box, dpr) {
    const ratio = box.width / box.height;
    let width = Math.max(1, Math.floor(Math.min(Math.round(box.width * Math.max(2, dpr)),
      MAX_SIDE, MAX_SIDE * ratio, Math.sqrt(MAX_PIXELS * ratio))));
    while (width > 1 && width * Math.round(width / ratio) > MAX_PIXELS) width--;
    return width;
  }
  function pageWidth(cm, ppi) {
    if (!Number.isFinite(cm) || cm < 0.1 || cm > 100 || !Number.isInteger(ppi) || ppi < 1 || ppi > 2400) {
      throw new Error("请填写 0.1 至 100 厘米、1 至 2400 PPI。");
    }
    return Math.ceil(cm * ppi / 2.54 - 1e-9);
  }
  function rectangle(a, b) {
    return { x: Math.min(a.x, b.x), y: Math.min(a.y, b.y), width: Math.abs(a.x - b.x), height: Math.abs(a.y - b.y) };
  }
  function fit(rect, width, height, gap, viewport) {
    let x = clamp(rect.x + rect.width - width, 6, viewport.width - width - 6);
    let y = rect.y + rect.height + gap;
    if (y + height > viewport.height - 6) {
      y = rect.y - height - gap;
      if (y < 6) y = rect.y + rect.height - height - gap;
    }
    return { x: Math.round(x), y: Math.round(clamp(y, 6, viewport.height - height - 6)) };
  }
  function draw(ctx, item, base, source) {
    const { a, b, kind, ink, weight } = item;
    const { x, y, width: w, height: h } = rectangle(a, b);
    ctx.save();
    ctx.lineJoin = ctx.lineCap = "round";
    ctx.fillStyle = ctx.strokeStyle = ink;
    ctx.lineWidth = weight;
    switch (kind) {
      case "box": ctx.strokeRect(x, y, w, h); break;
      case "cover":
        ctx.fillStyle = "#000";
        ctx.fillRect(Math.floor(x), Math.floor(y), Math.ceil(x + w) - Math.floor(x), Math.ceil(y + h) - Math.floor(y));
        break;
      case "mosaic": {
        if (w < 1 || h < 1) break;
        const block = new OffscreenCanvas(Math.max(1, Math.floor(w / weight)), Math.max(1, Math.floor(h / weight)));
        const tiny = block.getContext("2d");
        const sx = base.width / source.width, sy = base.height / source.height;
        tiny.imageSmoothingQuality = "high";
        tiny.drawImage(base, x * sx, y * sy, w * sx, h * sy, 0, 0, block.width, block.height);
        ctx.imageSmoothingEnabled = false;
        ctx.drawImage(block, x, y, w, h);
        break;
      }
      case "text":
        ctx.textBaseline = "top";
        ctx.font = '600 ' + weight + 'px "Microsoft YaHei UI", "Segoe UI", sans-serif';
        (item.text || "").split("\n").forEach((line, i) => ctx.fillText(line, a.x, a.y + i * weight * 1.32));
        break;
      case "arrow": {
        const angle = Math.atan2(b.y - a.y, b.x - a.x);
        const length = Math.hypot(w, h);
        const head = Math.min(length * .7, weight * 5);
        ctx.translate(b.x, b.y); ctx.rotate(angle);
        ctx.beginPath(); ctx.moveTo(-length, 0); ctx.lineTo(-head * .75, 0); ctx.stroke();
        ctx.beginPath(); ctx.moveTo(0, 0); ctx.lineTo(-head, -head * .42); ctx.lineTo(-head, head * .42);
        ctx.closePath(); ctx.fill();
        break;
      }
      case "pen":
        ctx.beginPath(); ctx.moveTo(a.x, a.y);
        if (item.points.length < 2) { ctx.arc(a.x, a.y, weight / 2, 0, Math.PI * 2); ctx.fill(); }
        else { item.points.slice(1).forEach(p => ctx.lineTo(p.x, p.y)); ctx.stroke(); }
        break;
    }
    ctx.restore();
  }

  // Keep opaque covers on top in the preview and the final PNG, including after undo/redo.
  function paint(canvas, base, source, marks, background) {
    const ctx = canvas.getContext("2d");
    ctx.clearRect(0, 0, canvas.width, canvas.height);
    if (background) ctx.drawImage(base, 0, 0, canvas.width, canvas.height);
    ctx.save();
    ctx.scale(canvas.width / source.width, canvas.height / source.height);
    for (const item of marks) if (item.kind !== "cover") draw(ctx, item, base, source);
    for (const item of marks) if (item.kind === "cover") draw(ctx, item, base, source);
    ctx.restore();
  }

  // Canvas's default PNG density is 96 PPI. Replace pHYs (or add it before the first IDAT).
  // Never modify image data. The PNG checksum covers exactly the chunk type and payload.
  function physical(ppi) {
    const chunk = new Uint8Array(21);
    const view = new DataView(chunk.buffer);
    view.setUint32(0, 9);
    chunk.set([112, 72, 89, 115], 4);
    const meter = Math.round(ppi / .0254);
    view.setUint32(8, meter); view.setUint32(12, meter); chunk[16] = 1;
    let crc = 0xffffffff;
    for (let i = 4; i < 17; i++) {
      crc ^= chunk[i];
      for (let bit = 0; bit < 8; bit++) crc = (crc >>> 1) ^ (crc & 1 ? 0xedb88320 : 0);
    }
    view.setUint32(17, (crc ^ 0xffffffff) >>> 0);
    return chunk;
  }
  async function density(blob, ppi) {
    const bytes = new DataView(await blob.arrayBuffer());
    let at = 8;
    while (at + 12 <= bytes.byteLength) {
      const length = bytes.getUint32(at) + 12;
      const kind = bytes.getUint32(at + 4);
      if (kind === 0x70485973 || kind === 0x49444154) {
        const skip = kind === 0x70485973 ? length : 0;
        return new Blob([blob.slice(0, at), physical(ppi), blob.slice(at + skip)], { type: "image/png" });
      }
      at += length;
    }
    throw new Error("浏览器没有生成有效的 PNG。");
  }
  const api = Object.freeze({ clamp, size, initialWidth, pageWidth, rectangle, fit, paint, density });
  if (typeof module !== "undefined") module.exports = api;
  else globalThis.HShotCore = api;
})();
