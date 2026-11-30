/**
 * Состояние редактора: raw-сценарий (единый источник истины), layout (вне файла),
 * валидация с дебаунсом, сохранение (File System Access → download-fallback).
 */

import { nodesOf, parseScenario, serializeScenario, type NodeType, type Scenario } from "../core/model";
import { buildIndex } from "../core/graph";
import { validateScenario, type Issue, type ValidateResult } from "../core/validate";
import { autoLayout, renderCanvas, type Layout, type NodePos } from "./canvas";
import { newNodeDefaults, renderNodeForm, type FormCtx } from "./forms";
import { renderIssuePanel, renderStatusBadge } from "./panel";
import { downloadFile, hasFsAccess, pickScenarioFile, writeFileAtomic, type FsFileHandle } from "./fs";
import { ChatPanel } from "./chat";

export class EditorApp {
  scenario: Scenario | null = null;
  layout: Layout = new Map();
  selected: string | null = null;
  issues: Issue[] = [];
  fileHandle: FsFileHandle | null = null;
  fileName: string | null = null;
  dirty = false;
  saveState = "—";

  private canvas: HTMLElement;
  private formPanel: HTMLElement;
  private issuePanel: HTMLElement;
  private badge: HTMLElement;
  private statusLine: HTMLElement;
  private validationTimer: number | null = null;
  private chatPanel: ChatPanel | null = null;
  private chatOpen = false;
  private lastPreviewText: string | null = null;

  constructor(deps: {
    canvas: HTMLElement;
    formPanel: HTMLElement;
    issuePanel: HTMLElement;
    badge: HTMLElement;
    statusLine: HTMLElement;
  }) {
    this.canvas = deps.canvas;
    this.formPanel = deps.formPanel;
    this.issuePanel = deps.issuePanel;
    this.badge = deps.badge;
    this.statusLine = deps.statusLine;
  }

  // ------------------------------------------------------------------ open

  async openPicker(): Promise<void> {
    const res = await pickScenarioFile();
    if (res) {
      this.fileHandle = res.handle;
      this.fileName = res.handle.name;
      this.loadText(res.text);
      this.setSaveState(`файл: ${this.fileName}`);
    }
  }

  openLocalFile(file: File): void {
    this.fileHandle = null;
    this.fileName = file.name;
    void file.text().then((t) => {
      this.loadText(t);
      this.setSaveState(`файл: ${file.name} (сохранение — скачиванием)`);
    });
  }

  loadSample(raw: string): void {
    this.fileHandle = null;
    this.fileName = "scenario.json";
    this.loadText(raw);
    this.setSaveState("пример §11 (сохранение — скачиванием или через picker)");
  }

  private loadText(text: string): void {
    const { scenario, errors } = parseScenario(text);
    if (scenario === null) {
      this.scenario = null;
      this.selected = null;
      this.issues = errors.map((m) => ({ code: "E002", severity: "error", nodeId: null, fieldPath: null, message: m }));
      this.renderAll();
      return;
    }
    this.scenario = scenario;
    this.layout = autoLayout(scenario);
    this.selected = null;
    this.dirty = false;
    this.lastPreviewText = null; // новый файл → предпросмотр перезапустится
    this.scheduleValidation();
    this.renderAll();
  }

  // ---------------------------------------------------------------- save

  async save(): Promise<void> {
    if (!this.scenario) return;
    // R4: revision+1 при каждом сохранении
    this.scenario.revision = Number(this.scenario.revision ?? 0) + 1;
    const text = serializeScenario(this.scenario);
    if (this.fileHandle) {
      try {
        await writeFileAtomic(this.fileHandle, text);
        this.dirty = false;
        this.setSaveState(`сохранено в ${this.fileHandle.name} (tmp→rename, revision ${this.scenario.revision})`);
      } catch (e) {
        this.setSaveState(`ошибка записи: ${String(e)} — используйте скачивание`);
      }
    } else {
      downloadFile(this.fileName ?? "scenario.json", text);
      this.setSaveState(`выкачано как ${this.fileName ?? "scenario.json"} (revision ${this.scenario.revision})`);
    }
    this.scheduleValidation();
    this.renderAll();
  }

  private setSaveState(s: string): void {
    this.saveState = s;
    this.statusLine.textContent = s;
  }

  // ---------------------------------------------------------------- nodes

  addNode(type: NodeType): void {
    if (!this.scenario) return;
    if (!Array.isArray(this.scenario.nodes)) this.scenario.nodes = [];
    const nodes = this.scenario.nodes as any[];
    // авто-id: type-NN (R2: коллизии исключены циклом до уникальности)
    let n = nodes.filter((x) => typeof x?.type === "string" && x.type === type).length + 1;
    let id = `${type}-${String(n).padStart(2, "0")}`;
    const index = buildIndex(this.scenario);
    while (index.byId.has(id)) {
      n += 1;
      id = `${type}-${String(n).padStart(2, "0")}`;
    }
    const node: any = { id, type, ...newNodeDefaults(type) };
    nodes.push(node);
    const bounds = [...this.layout.values()].reduce(
      (m, p) => ({ x: Math.max(m.x, p.x), y: Math.max(m.y, p.y) }),
      { x: 0, y: 0 },
    );
    this.layout.set(id, { x: bounds.x + 40, y: bounds.y + 40 });
    this.selected = id;
    this.dirty = true;
    this.scheduleValidation();
    this.renderAll();
  }

  deleteNode(id: string | null): void {
    if (!this.scenario || !id) return;
    const nodes = nodesOf(this.scenario);
    const i = nodes.findIndex((n) => n?.id === id);
    if (i === -1) return;
    nodes.splice(i, 1);
    this.layout.delete(id);
    if (this.selected === id) this.selected = null;
    this.dirty = true;
    this.scheduleValidation();
    this.renderAll();
  }

  renameNode(oldId: string, newId: string): void {
    if (!this.scenario || oldId === newId) return;
    // layout переносим; ссылки НЕ трогаем — валидатор подсветит E111
    const pos = this.layout.get(oldId);
    this.layout.delete(oldId);
    if (newId) this.layout.set(newId, pos ?? { x: 40, y: 40 });
    if (this.selected === oldId) this.selected = newId;
  }

  // ---------------------------------------------------------------- validation

  scheduleValidation(): void {
    if (this.validationTimer !== null) window.clearTimeout(this.validationTimer);
    this.validationTimer = window.setTimeout(() => {
      this.validationTimer = null;
      this.runValidation();
    }, 200);
  }

  private runValidation(): void {
    if (!this.scenario) {
      this.issues = [];
      this.renderAll();
      return;
    }
    const res: ValidateResult = validateScenario(serializeScenario(this.scenario));
    this.issues = res.issues;
    this.dirty = true;
    this.renderAll();
  }

  // ---------------------------------------------------------------- render

  renderAll(): void {
    if (!this.scenario) {
      this.canvas.innerHTML = "";
      this.canvas.style.width = "800px";
      this.canvas.style.height = "600px";
      const hint = document.createElement("div");
      hint.className = "canvas-empty";
      hint.textContent = "Файл не читается как JSON — см. панель диагностики";
      this.canvas.appendChild(hint);
      this.formPanel.innerHTML = "";
      renderIssuePanel(this.issuePanel, this.issues, (id) => this.select(id));
      renderStatusBadge(this.badge, this.issues.length, 0, false);
      return;
    }
    renderCanvas(this.canvas, {
      scenario: this.scenario,
      layout: this.layout,
      issues: this.issues,
      selected: this.selected,
      onSelect: (id) => this.select(id),
      onDrag: (id, _pos) => {
        if (id) void id; // позиция уже в layout
      },
      onDragStart: () => {},
    });
    this.renderForm();
    renderIssuePanel(this.issuePanel, this.issues, (id) => this.select(id));
    const errors = this.issues.filter((i) => i.severity === "error").length;
    const warnings = this.issues.length - errors;
    renderStatusBadge(this.badge, errors, warnings, true);
  }

  select(id: string | null): void {
    this.selected = id;
    this.renderAll();
  }

  private renderForm(): void {
    this.formPanel.innerHTML = "";
    if (!this.selected || !this.scenario) {
      const hint = document.createElement("div");
      hint.className = "form-empty";
      hint.textContent = "Кликните узел — здесь появится форма его параметров.";
      this.formPanel.appendChild(hint);
      return;
    }
    this.refreshChatIfStale();
    const entry = buildIndex(this.scenario).byId.get(this.selected);
    if (!entry) {
      this.formPanel.textContent = `Узел «${this.selected}» не найден`;
      return;
    }
    const ctx: FormCtx = {
      scenario: this.scenario,
      node: entry.node,
      changed: () => {
        this.dirty = true;
        this.scheduleValidation();
      },
      refresh: () => this.renderForm(),
      onDelete: (id) => this.deleteNode(id),
      onRename: (oldId, newId) => this.renameNode(oldId, newId),
    };
    renderNodeForm(this.formPanel, ctx);
  }

  autoArrange(): void {
    if (!this.scenario) return;
    this.layout = autoLayout(this.scenario);
    this.renderAll();
  }

  // ---------------------------------------------------------------- preview (R5)

  /** Показать/скрыть панель предпросмотра; движок создаётся на первом открытии. */
  toggleChat(chatEl: HTMLElement): void {
    this.chatOpen = !this.chatOpen;
    chatEl.style.display = this.chatOpen ? "" : "none";
    if (this.chatOpen) {
      if (!this.chatPanel) {
        this.chatPanel = new ChatPanel(chatEl, {
          getScenarioText: () => (this.scenario ? serializeScenario(this.scenario) : ""),
        });
      }
      this.chatPanel.refresh();
    }
  }

  /** Автообновление предпросмотра: текст сценария изменился → движок заново. */
  refreshChatIfStale(): void {
    if (!this.chatOpen || !this.chatPanel || !this.scenario) return;
    const text = serializeScenario(this.scenario);
    if (text !== this.lastPreviewText) {
      this.lastPreviewText = text;
      this.chatPanel.refresh();
    }
  }
}

export type { NodePos };
