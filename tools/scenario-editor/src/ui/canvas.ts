/**
 * Рендеринг графа: карточки узлов (div) + рёбра (SVG), drag-and-drop.
 * Позиции — в Layout (вне файла; §3.3 «узлы не хранят позицию»).
 */

import { nodesOf, type Scenario } from "../core/model";
import { buildIndex, outgoingRefs, type NodeIndex } from "../core/graph";
import type { Issue } from "../core/validate";

export interface NodePos {
  x: number;
  y: number;
}
export type Layout = Map<string, NodePos>;

export const NODE_W = 224;
export const NODE_H = 96;
const PAD = 40;

const TYPE_COLORS: Record<string, string> = {
  start: "#2e7d32",
  message: "#1565c0",
  question: "#ef6c00",
  menu: "#6a1b9a",
  condition: "#c62828",
  capture: "#00838f",
  record: "#4e342e",
  reminder: "#f9a825",
  end: "#546e7a",
};

export const TYPE_ICONS: Record<string, string> = {
  start: "▶",
  message: "💬",
  question: "❓",
  menu: "🎛",
  condition: "⑂",
  capture: "📱",
  record: "🗂",
  reminder: "⏰",
  end: "⏹",
};

/** Авто-раскладка: слои BFS от entry, хвост — недостижимые узлы. */
export function autoLayout(scenario: Scenario): Layout {
  const nodes = nodesOf(scenario);
  const layout = new Map<string, NodePos>();
  const entry = typeof scenario.entry === "string" ? scenario.entry : null;
  const index = buildIndex(scenario);

  const layer = new Map<string, number>();
  if (entry && index.byId.has(entry)) {
    const queue: Array<[string, number]> = [[entry, 0]];
    while (queue.length > 0) {
      const [id, l] = queue.shift() as [string, number];
      if (layer.has(id)) continue;
      layer.set(id, l);
      const node = index.byId.get(id)!.node;
      for (const ref of outgoingRefs(node)) {
        if (index.byId.has(ref.target) && !layer.has(ref.target)) queue.push([ref.target, l + 1]);
      }
    }
  }
  const maxLayer = [...layer.values()].reduce((m, v) => Math.max(m, v), 0);
  let tail = maxLayer + 1;
  for (const node of nodes) {
    const id = typeof node?.id === "string" ? node.id : null;
    if (id && !layer.has(id)) {
      layer.set(id, tail);
      tail += 1;
    }
  }

  const byLayer = new Map<number, string[]>();
  for (const [id, l] of layer) {
    if (!byLayer.has(l)) byLayer.set(l, []);
    byLayer.get(l)!.push(id);
  }
  for (const [l, ids] of byLayer) {
    ids.forEach((id, i) => layout.set(id, { x: PAD + l * (NODE_W + 120), y: PAD + i * (NODE_H + 48) }));
  }
  // узлы без id (битый файл) — в конец
  nodes.forEach((node, i) => {
    if (typeof node?.id !== "string") layout.set(`__node_${i}`, { x: PAD, y: PAD + i * (NODE_H + 48) });
  });
  return layout;
}

export function layoutBounds(layout: Layout): { w: number; h: number } {
  let w = 800;
  let h = 600;
  for (const p of layout.values()) {
    w = Math.max(w, p.x + NODE_W + PAD * 2);
    h = Math.max(h, p.y + NODE_H + PAD * 2);
  }
  return { w, h };
}

function nodeKey(node: any, i: number): string {
  return typeof node?.id === "string" && node.id ? node.id : `__node_${i}`;
}

function cardTitle(node: any): string {
  const t = typeof node?.text === "string" ? node.text.replace(/\n/g, " ").trim() : "";
  if (t) return t.length > 28 ? t.slice(0, 28) + "…" : t;
  if (node?.type === "menu") {
    const rows = Array.isArray(node?.rows) ? node.rows : [];
    const n = rows.reduce((s: number, r: any) => s + (Array.isArray(r) ? r.length : 0), 0);
    return `${n} кнопок`;
  }
  if (node?.type === "condition") {
    const branches = Array.isArray(node?.branches) ? node.branches.length : 0;
    return `${branches} ветв`;
  }
  if (node?.type === "record") return `→ ${String(node?.target ?? "?")}`;
  if (node?.type === "reminder") return node?.delay ? String(node.delay) : node?.at?.var ? `@ ${String(node.at.var)}` : "";
  return "";
}

interface RenderCtx {
  scenario: Scenario;
  layout: Layout;
  issues: Issue[];
  selected: string | null;
  onSelect: (id: string | null) => void;
  onDrag: (id: string, pos: NodePos) => void;
  onDragStart: (id: string) => void;
}

/** Полная перерисовка канваса (карточки + рёбра). */
export function renderCanvas(canvas: HTMLElement, ctx: RenderCtx): void {
  const { scenario, layout, issues, selected, onSelect, onDrag, onDragStart } = ctx;
  const nodes = nodesOf(scenario);
  const bounds = layoutBounds(layout);
  canvas.style.width = `${bounds.w}px`;
  canvas.style.height = `${bounds.h}px`;
  canvas.innerHTML = "";

  const svgNS = "http://www.w3.org/2000/svg";
  const svg = document.createElementNS(svgNS, "svg");
  svg.setAttribute("width", String(bounds.w));
  svg.setAttribute("height", String(bounds.h));
  svg.style.position = "absolute";
  svg.style.inset = "0";
  svg.style.pointerEvents = "none";
  canvas.appendChild(svg);

  const issuesByNode = new Map<string, Issue[]>();
  for (const iss of issues) {
    const key = iss.nodeId ?? "";
    if (!issuesByNode.has(key)) issuesByNode.set(key, []);
    issuesByNode.get(key)!.push(iss);
  }

  // рёбра
  const edges: Array<{ x1: number; y1: number; x2: number; y2: number; label?: string; error: boolean }> = [];
  nodes.forEach((node, i) => {
    const key = nodeKey(node, i);
    const from = layout.get(key);
    if (!from) return;
    for (const ref of outgoingRefs(node)) {
      const to = layout.get(ref.target);
      if (!to) continue;
      edges.push({
        x1: from.x + NODE_W,
        y1: from.y + NODE_H / 2,
        x2: to.x,
        y2: to.y + NODE_H / 2,
        label: ref.label,
        error: false,
      });
    }
  });

  for (const e of edges) {
    const dx = Math.max(40, (e.x2 - e.x1) / 2);
    const d = `M ${e.x1} ${e.y1} C ${e.x1 + dx} ${e.y1}, ${e.x2 - dx} ${e.y2}, ${e.x2} ${e.y2}`;
    const path = document.createElementNS(svgNS, "path");
    path.setAttribute("d", d);
    path.setAttribute("fill", "none");
    path.setAttribute("stroke", "#94a3b8");
    path.setAttribute("stroke-width", "1.6");
    svg.appendChild(path);
  }
  // стрелки-маркеры
  const defs = document.createElementNS(svgNS, "defs");
  const marker = document.createElementNS(svgNS, "marker");
  marker.setAttribute("id", "arrow");
  marker.setAttribute("viewBox", "0 0 10 10");
  marker.setAttribute("refX", "9");
  marker.setAttribute("refY", "5");
  marker.setAttribute("markerWidth", "7");
  marker.setAttribute("markerHeight", "7");
  marker.setAttribute("orient", "auto-start-reverse");
  const mp = document.createElementNS(svgNS, "path");
  mp.setAttribute("d", "M 0 0 L 10 5 L 0 10 z");
  mp.setAttribute("fill", "#94a3b8");
  marker.appendChild(mp);
  defs.appendChild(marker);
  svg.appendChild(defs);
  svg.querySelectorAll("path").forEach((p) => p.setAttribute("marker-end", "url(#arrow)"));

  // подписи рёбр (кнопки меню, ветки condition)
  for (const e of edges) {
    if (!e.label) continue;
    const midX = (e.x1 + e.x2) / 2;
    const midY = (e.y1 + e.y2) / 2 - 4;
    const text = document.createElementNS(svgNS, "text");
    text.setAttribute("x", String(midX));
    text.setAttribute("y", String(midY));
    text.setAttribute("text-anchor", "middle");
    text.setAttribute("font-size", "10");
    text.setAttribute("fill", "#64748b");
    text.textContent = e.label.length > 18 ? e.label.slice(0, 18) + "…" : e.label;
    svg.appendChild(text);
  }

  // карточки
  nodes.forEach((node, i) => {
    const key = nodeKey(node, i);
    const pos = layout.get(key);
    if (!pos) return;
    const nid = typeof node?.id === "string" ? node.id : null;
    const iss = nid ? issuesByNode.get(nid) ?? [] : [];
    const hasError = iss.some((x) => x.severity === "error");
    const hasWarn = iss.some((x) => x.severity === "warning");

    const card = document.createElement("div");
    card.className = "node-card" + (hasError ? " has-error" : "") + (hasWarn ? " has-warn" : "") + (selected === key ? " selected" : "");
    card.style.left = `${pos.x}px`;
    card.style.top = `${pos.y}px`;
    card.style.width = `${NODE_W}px`;
    card.style.height = `${NODE_H}px`;
    card.style.borderColor = TYPE_COLORS[node?.type] ?? "#64748b";
    card.dataset.nodeKey = key;

    const head = document.createElement("div");
    head.className = "node-head";
    head.style.background = TYPE_COLORS[node?.type] ?? "#64748b";
    const title = document.createElement("span");
    title.textContent = `${TYPE_ICONS[node?.type] ?? "?"} ${String(node?.type ?? "?")}`;
    const idEl = document.createElement("span");
    idEl.className = "node-id";
    idEl.textContent = nid ?? `nodes[${i}]`;
    head.appendChild(title);
    head.appendChild(idEl);
    card.appendChild(head);

    const body = document.createElement("div");
    body.className = "node-body";
    body.textContent = cardTitle(node);
    card.appendChild(body);

    if (iss.length > 0) {
      const badge = document.createElement("div");
      badge.className = "node-issue-badge";
      const nErr = iss.filter((x) => x.severity === "error").length;
      const nWarn = iss.length - nErr;
      badge.textContent =
        [nErr > 0 ? `${nErr}⛔` : "", nWarn > 0 ? `${nWarn}⚠️` : ""].filter(Boolean).join(" ");
      card.appendChild(badge);
    }

    card.addEventListener("click", (ev) => {
      ev.stopPropagation();
      onSelect(nid ?? null);
    });

    // drag-and-drop
    let dragging = false;
    let startX = 0;
    let startY = 0;
    let baseX = 0;
    let baseY = 0;
    card.addEventListener("pointerdown", (ev) => {
      if (ev.button !== 0) return;
      dragging = true;
      startX = ev.clientX;
      startY = ev.clientY;
      baseX = pos.x;
      baseY = pos.y;
      card.setPointerCapture(ev.pointerId);
      onDragStart(nid ?? null);
    });
    card.addEventListener("pointermove", (ev) => {
      if (!dragging) return;
      const nx = baseX + (ev.clientX - startX);
      const ny = baseY + (ev.clientY - startY);
      layout.set(key, { x: nx, y: ny });
      card.style.left = `${nx}px`;
      card.style.top = `${ny}px`;
      redrawEdges(svg, bounds.w, bounds.h, nodes, layout);
    });
    card.addEventListener("pointerup", (ev) => {
      if (!dragging) return;
      dragging = false;
      card.releasePointerCapture(ev.pointerId);
      onDrag(nid ?? null, { x: parseInt(card.style.left, 10), y: parseInt(card.style.top, 10) });
    });
    canvas.appendChild(card);
  });
}

/** Перерисовать только рёбра во время drag (карточки не трогаем). */
function redrawEdges(
  svg: SVGSVGElement,
  w: number,
  h: number,
  nodes: any[],
  layout: Layout,
): void {
  const svgNS = "http://www.w3.org/2000/svg";
  // чистим всё, кроме <defs>
  for (const child of [...svg.children]) {
    if (child.tagName !== "defs") child.remove();
  }
  const bounds = layoutBounds(layout);
  svg.setAttribute("width", String(Math.max(w, bounds.w)));
  svg.setAttribute("height", String(Math.max(h, bounds.h)));
  const edges: Array<{ x1: number; y1: number; x2: number; y2: number; label?: string }> = [];
  nodes.forEach((node, i) => {
    const key = nodeKey(node, i);
    const from = layout.get(key);
    if (!from) return;
    for (const ref of outgoingRefs(node)) {
      const to = layout.get(ref.target);
      if (!to) continue;
      edges.push({ x1: from.x + NODE_W, y1: from.y + NODE_H / 2, x2: to.x, y2: to.y + NODE_H / 2, label: ref.label });
    }
  });
  for (const e of edges) {
    const dx = Math.max(40, (e.x2 - e.x1) / 2);
    const path = document.createElementNS(svgNS, "path");
    path.setAttribute("d", `M ${e.x1} ${e.y1} C ${e.x1 + dx} ${e.y1}, ${e.x2 - dx} ${e.y2}, ${e.x2} ${e.y2}`);
    path.setAttribute("fill", "none");
    path.setAttribute("stroke", "#94a3b8");
    path.setAttribute("stroke-width", "1.6");
    path.setAttribute("marker-end", "url(#arrow)");
    svg.appendChild(path);
    if (e.label) {
      const text = document.createElementNS(svgNS, "text");
      text.setAttribute("x", String((e.x1 + e.x2) / 2));
      text.setAttribute("y", String((e.y1 + e.y2) / 2 - 4));
      text.setAttribute("text-anchor", "middle");
      text.setAttribute("font-size", "10");
      text.setAttribute("fill", "#64748b");
      text.textContent = e.label.length > 18 ? e.label.slice(0, 18) + "…" : e.label;
      svg.appendChild(text);
    }
  }
}

export type { NodeIndex };
