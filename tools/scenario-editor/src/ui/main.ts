/** Точка входа: каркас SPA, тулбар, drag-and-drop файла, пример из §11. */

import "./style.css";
import sampleRaw from "./sample";
import { EditorApp } from "./app";
import { hasFsAccess } from "./fs";
import type { NodeType } from "../core/model";

const appEl = document.getElementById("app")!;

appEl.innerHTML = `
  <header class="toolbar">
    <span class="brand">MaxBotKit · редактор сценариев <small>DSL v1</small></span>
    <button id="btn-open" class="btn" type="button">📂 Открыть…</button>
    <button id="btn-sample" class="btn" type="button">✦ Пример §11</button>
    <span class="toolbar-sep"></span>
    <select id="sel-addtype" class="select-add" title="Добавить узел">
      <option value="">+ узел…</option>
      <option value="message">message</option>
      <option value="question">question</option>
      <option value="menu">menu</option>
      <option value="condition">condition</option>
      <option value="capture">capture</option>
      <option value="record">record</option>
      <option value="reminder">reminder</option>
      <option value="end">end</option>
    </select>
    <button id="btn-layout" class="btn" type="button">⌗ Авто-раскладка</button>
    <button id="btn-chat" class="btn" type="button" title="R5: поговорить с ботом на текущем сценарии (движок в памяти)">💬 Предпросмотр</button>
    <span class="toolbar-sep"></span>
    <button id="btn-save" class="btn btn-primary" type="button">💾 Сохранить</button>
    <span id="status-badge" class="status-badge status-idle">сценарий не открыт</span>
    <span id="save-state" class="save-state"></span>
  </header>
  <main class="workspace">
    <section id="canvas-wrap" class="canvas-wrap" title="Перетащите файл scenario.json сюда">
      <div id="canvas" class="canvas"></div>
    </section>
    <aside class="side">
      <div id="form-panel" class="form-panel"></div>
      <div id="issue-panel" class="issue-panel"></div>
    </aside>
    <aside id="chat-col" class="chat-col" style="display:none"></aside>
  </main>
  <input id="file-input" type="file" accept=".json,application/json" style="display:none" />
`;

const app = new EditorApp({
  canvas: document.getElementById("canvas")!,
  formPanel: document.getElementById("form-panel")!,
  issuePanel: document.getElementById("issue-panel")!,
  badge: document.getElementById("status-badge")!,
  statusLine: document.getElementById("save-state")!,
});

document.getElementById("btn-open")!.addEventListener("click", () => {
  if (hasFsAccess()) {
    void app.openPicker();
  } else {
    (document.getElementById("file-input") as HTMLInputElement).click();
  }
});
document.getElementById("file-input")!.addEventListener("change", (e) => {
  const f = (e.target as HTMLInputElement).files?.[0];
  if (f) app.openLocalFile(f);
});
document.getElementById("btn-sample")!.addEventListener("click", () => app.loadSample(sampleRaw));
document.getElementById("btn-save")!.addEventListener("click", () => void app.save());
document.getElementById("btn-chat")!.addEventListener("click", () => app.toggleChat(document.getElementById("chat-col")!));
document.getElementById("btn-layout")!.addEventListener("click", () => app.autoArrange());
document.getElementById("sel-addtype")!.addEventListener("change", (e) => {
  const sel = e.target as HTMLSelectElement;
  if (sel.value) app.addNode(sel.value as NodeType);
  sel.value = "";
});

// Drag-and-drop файла на окно (fallback без File System Access API)
let dragDepth = 0;
const overlay = document.createElement("div");
overlay.className = "dnd-overlay";
overlay.textContent = "Отпустите — scenario.json откроется";
document.body.appendChild(overlay);
document.addEventListener("dragenter", (e) => {
  if (e.dataTransfer?.types.includes("Files")) {
    dragDepth += 1;
    overlay.style.display = "flex";
  }
});
document.addEventListener("dragleave", () => {
  dragDepth = Math.max(0, dragDepth - 1);
  if (dragDepth === 0) overlay.style.display = "none";
});
document.addEventListener("dragover", (e) => e.preventDefault());
document.addEventListener("drop", (e) => {
  e.preventDefault();
  dragDepth = 0;
  overlay.style.display = "none";
  const f = e.dataTransfer?.files?.[0];
  if (f) app.openLocalFile(f);
});

// Клик по пустому месту канваса — снять выделение
document.getElementById("canvas-wrap")!.addEventListener("click", (e) => {
  if (e.target === e.currentTarget || (e.target as HTMLElement).id === "canvas") {
    app.select(null);
  }
});

// Старт: пример из спецификации §11 (офлайн, встроен в бандл)
app.loadSample(sampleRaw);
