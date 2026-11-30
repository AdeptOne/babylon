/**
 * Инлайн-формы параметров узлов (R3: панель свойств покрывает поля схемы;
 * недопустимые комбинации — недоступны UI, а не только валидацией).
 * Все изменения мутят raw-объект сценария → round-trip без потерь.
 */

import { NODE_TYPES, nodesOf, type NodeType, type Scenario } from "../core/model";

export interface FormCtx {
  scenario: Scenario;
  node: any;
  /** Вызывается после любой мутации (валидация + перерисовка). */
  changed: () => void;
  /** Перерисовать форму (структурные изменения). */
  refresh: () => void;
  /** Удалить узел. */
  onDelete: (id: string | null) => void;
  /** Изменить id узла (обновляет ссылки не трогая — валидатор подсветит). */
  onRename: (oldId: string, newId: string) => void;
}

function allNodeIds(scenario: Scenario): string[] {
  return nodesOf(scenario)
    .map((n) => (typeof n?.id === "string" ? n.id : null))
    .filter((x): x is string => x !== null);
}

function el<K extends keyof HTMLElementTagNameMap>(tag: K, cls?: string): HTMLElementTagNameMap[K] {
  const e = document.createElement(tag);
  if (cls) e.className = cls;
  return e;
}

function row(labelText: string, control: HTMLElement): HTMLDivElement {
  const d = el("div", "form-row");
  const l = el("label", "form-label");
  l.textContent = labelText;
  d.appendChild(l);
  d.appendChild(control);
  return d;
}

function textInput(value: unknown, onInput: (v: string) => void, opts?: { multiline?: boolean; placeholder?: string }): HTMLElement {
  if (opts?.multiline) {
    const t = el("textarea");
    t.value = typeof value === "string" ? value : "";
    if (opts.placeholder) t.placeholder = opts.placeholder;
    t.rows = 3;
    t.addEventListener("input", () => onInput(t.value));
    return t;
  }
  const i = el("input");
  i.type = "text";
  i.value = typeof value === "string" ? value : value === null || value === undefined ? "" : String(value);
  if (opts?.placeholder) i.placeholder = opts.placeholder;
  i.addEventListener("input", () => onInput(i.value));
  return i;
}

function numInput(value: unknown, onInput: (v: number | null) => void, opts?: { min?: number; max?: number; step?: number }): HTMLInputElement {
  const i = el("input");
  i.type = "number";
  if (typeof value === "number") i.value = String(value);
  if (opts?.min !== undefined) i.min = String(opts.min);
  if (opts?.max !== undefined) i.max = String(opts.max);
  if (opts?.step !== undefined) i.step = String(opts.step);
  i.addEventListener("input", () => onInput(i.value === "" ? null : Number(i.value)));
  return i;
}

function nodeSelect(value: unknown, ids: string[], onInput: (v: string) => void, opts?: { nullable?: boolean; placeholder?: string }): HTMLSelectElement {
  const s = el("select");
  const ph = el("option");
  ph.value = "";
  ph.textContent = opts?.nullable ? "— (нет) —" : "— выберите —";
  s.appendChild(ph);
  for (const id of ids) {
    const o = el("option");
    o.value = id;
    o.textContent = id;
    if (id === value) o.selected = true;
    s.appendChild(o);
  }
  s.addEventListener("change", () => onInput(s.value));
  return s;
}

function select(options: Array<{ value: string; label: string }>, value: unknown, onInput: (v: string) => void): HTMLSelectElement {
  const s = el("select");
  for (const o of options) {
    const opt = el("option");
    opt.value = o.value;
    opt.textContent = o.label;
    if (o.value === value) opt.selected = true;
    s.appendChild(opt);
  }
  s.addEventListener("change", () => onInput(s.value));
  return s;
}

function section(title: string, content: HTMLElement): HTMLFieldSetElement {
  const f = el("fieldset", "form-section");
  const legend = el("legend");
  legend.textContent = title;
  f.appendChild(legend);
  f.appendChild(content);
  return f;
}

function div(cls?: string): HTMLDivElement {
  return el("div", cls);
}

/** Универсальная кнопка «+ добавить». */
function addBtn(label: string, onClick: () => void): HTMLButtonElement {
  const b = el("button", "btn-mini");
  b.type = "button";
  b.textContent = label;
  b.addEventListener("click", onClick);
  return b;
}

function delBtn(onClick: () => void): HTMLButtonElement {
  const b = el("button", "btn-mini btn-danger");
  b.type = "button";
  b.textContent = "✕";
  b.title = "Удалить";
  b.addEventListener("click", onClick);
  return b;
}

// ---------------------------------------------------------------------------
// Формы per-узел

function formHeader(ctx: FormCtx, container: HTMLElement): void {
  const ids = allNodeIds(ctx.scenario);
  const header = div("form-node-header");

  const idWrap = div("form-row");
  const idInput = textInput(ctx.node.id, (v) => {
    const old = String(ctx.node.id ?? "");
    const clean = v.trim();
    if (clean === old) return;
    if (clean === "") return; // пустой id допустим на миг; валидатор подсветит
    ctx.node.id = clean;
    ctx.onRename(old, clean);
    ctx.changed();
  }, { placeholder: "id узла (a-z, 0-9, _ -)" });
  const idLabel = el("label", "form-label");
  idLabel.textContent = "id";
  idWrap.appendChild(idLabel);
  idWrap.appendChild(idInput);
  header.appendChild(idWrap);

  header.appendChild(row("type", select(
    NODE_TYPES.map((t) => ({ value: t, label: t })),
    ctx.node.type,
    (v) => {
      ctx.node.type = v;
      ctx.refresh();
      ctx.changed();
    },
  )));

  const actions = div("form-actions");
  const delNode = el("button", "btn-danger");
  delNode.type = "button";
  delNode.textContent = "Удалить узел";
  delNode.addEventListener("click", () => ctx.onDelete(typeof ctx.node.id === "string" ? ctx.node.id : null));
  actions.appendChild(delNode);
  header.appendChild(actions);

  container.appendChild(header);
}

function refRow(ctx: FormCtx, labelText: string, field: string, opts?: { nullable?: boolean }): HTMLDivElement {
  const s = nodeSelect(ctx.node[field], allNodeIds(ctx.scenario), (v) => {
    ctx.node[field] = v || null;
    ctx.changed();
  }, { nullable: opts?.nullable ?? true });
  return row(labelText, s);
}

function formStart(ctx: FormCtx, c: HTMLElement): void {
  c.appendChild(refRow(ctx, "next →", "next"));
}

function formMessage(ctx: FormCtx, c: HTMLElement): void {
  c.appendChild(row("text", textInput(ctx.node.text, (v) => { ctx.node.text = v; ctx.changed(); }, { multiline: true, placeholder: "Текст сообщения (≤4000, {{var}})" })));
  c.appendChild(refRow(ctx, "next →", "next"));
}

function formQuestion(ctx: FormCtx, c: HTMLElement): void {
  c.appendChild(row("text", textInput(ctx.node.text, (v) => { ctx.node.text = v; ctx.changed(); }, { multiline: true })));
  c.appendChild(row("saveTo (переменная)", textInput(ctx.node.saveTo, (v) => { ctx.node.saveTo = v || null; ctx.changed(); }, { placeholder: "customerName" })));

  const val = ctx.node.validate ?? {};
  const setVal = (k: string, v: unknown) => {
    ctx.node.validate = ctx.node.validate ?? {};
    ctx.node.validate[k] = v;
    ctx.changed();
  };
  const valBox = div("form-grid");
  valBox.appendChild(row("validate.type", select([
    { value: "text", label: "text" },
    { value: "number", label: "number" },
    { value: "phone", label: "phone (+7…)" },
  ], val.type ?? "text", (v) => setVal("type", v))));
  const minI = numInput(val.minLength, (v) => setVal("minLength", v), { min: 0 });
  valBox.appendChild(row("minLength", minI));
  const maxI = numInput(val.maxLength, (v) => setVal("maxLength", v), { min: 0 });
  valBox.appendChild(row("maxLength", maxI));
  valBox.appendChild(row("pattern (regex)", textInput(val.pattern, (v) => setVal("pattern", v), { placeholder: "^[^0-9]+$" })));
  c.appendChild(section("Валидация ответа", valBox));

  c.appendChild(row("retryText", textInput(ctx.node.retryText, (v) => { ctx.node.retryText = v || null; ctx.changed(); }, { multiline: true })));
  c.appendChild(row("maxRetries", numInput(ctx.node.maxRetries ?? 2, (v) => { ctx.node.maxRetries = v ?? 2; ctx.changed(); }, { min: 0, max: 10 })));
  c.appendChild(refRow(ctx, "onFail → (после исчерпания)", "onFail"));
  c.appendChild(refRow(ctx, "next → (если валидно)", "next"));
}

function buttonRowEditor(ctx: FormCtx, c: HTMLElement, key: "rows" | "rowsTail", label: string): void {
  if (!Array.isArray(ctx.node[key])) ctx.node[key] = key === "rows" ? [[{ text: "ОК", goto: null }]] : [];
  const rows = ctx.node[key] as any[];
  const box = div("rows-editor");

  const renderRows = () => {
    box.innerHTML = "";
    rows.forEach((r: any, ri: number) => {
      const rowDiv = div("row-editor");
      r.forEach((btn: any, ci: number) => {
        const b = div("btn-editor");
        const ti = textInput(btn?.text, (v) => {
          if (!btn) return;
          btn.text = v;
          ctx.changed();
        }, { placeholder: "текст кнопки" });
        const gs = nodeSelect(btn?.goto, allNodeIds(ctx.scenario), (v) => {
          if (!btn) return;
          btn.goto = v || null;
          ctx.changed();
        });
        const saveVar = textInput(btn?.save?.var, (v) => {
          if (!btn) return;
          if (v) {
            btn.save = { var: v, value: btn.save?.value ?? "" };
          } else if (btn.save) {
            delete btn.save;
          }
          ctx.changed();
        }, { placeholder: "save.var" });
        const saveVal = textInput(btn?.save?.value, (v) => {
          if (!btn) return;
          btn.save = { var: btn.save?.var ?? "", value: v };
          ctx.changed();
        }, { placeholder: "value" });
        b.appendChild(ti);
        b.appendChild(gs);
        const saveWrap = div("save-wrap");
        saveWrap.appendChild(saveVar);
        saveWrap.appendChild(saveVal);
        b.appendChild(saveWrap);
        b.appendChild(delBtn(() => {
          r.splice(ci, 1);
          if (r.length === 0) rows.splice(ri, 1);
          ctx.refresh();
          ctx.changed();
        }));
        rowDiv.appendChild(b);
      });
      box.appendChild(rowDiv);
    });
    const addWrap = div("form-actions");
    addWrap.appendChild(addBtn(`+ кнопка в ряд 1`, () => {
      if (!Array.isArray(rows[0])) rows[0] = [];
      (rows[0] as any[]).push({ text: "Новая", goto: null });
      ctx.refresh();
      ctx.changed();
    }));
    addWrap.appendChild(addBtn(`+ ряд`, () => {
      rows.push([{ text: "Новая", goto: null }]);
      ctx.refresh();
      ctx.changed();
    }));
    addWrap.appendChild(addBtn("− ряд", () => {
      if (rows.length > 1) rows.pop();
      ctx.refresh();
      ctx.changed();
    }));
    box.appendChild(addWrap);
  };
  renderRows();
  c.appendChild(section(label, box));
}

function formMenu(ctx: FormCtx, c: HTMLElement): void {
  c.appendChild(row("text", textInput(ctx.node.text, (v) => { ctx.node.text = v; ctx.changed(); }, { multiline: true })));
  buttonRowEditor(ctx, c, "rows", "Статические кнопки (rows)");

  // Динамический source (показываем секцию, если field уже есть или по кнопке)
  const hasSource = ctx.node.source && typeof ctx.node.source === "object";
  const srcBox = div("form-grid");
  const src = ctx.node.source ?? {};
  const setSrc = (k: string, v: unknown) => {
    ctx.node.source = ctx.node.source ?? {};
    ctx.node.source[k] = v;
    ctx.changed();
  };
  srcBox.appendChild(row("provider", select([
    { value: "booking", label: "booking (встроенный)" },
  ], src.provider ?? "booking", (v) => setSrc("provider", v))));
  srcBox.appendChild(row("action", select([
    { value: "masters", label: "masters" },
    { value: "dates", label: "dates" },
    { value: "slots", label: "slots" },
  ], src.action ?? "dates", (v) => setSrc("action", v))));
  const argsBox = div("kv-editor");
  const args = (src.args && typeof src.args === "object") ? src.args : {};
  Object.keys(args).forEach((k) => {
    const kv = div("kv-row");
    const ki = textInput(k, (v2) => {
      if (!v2 || v2 === k) return;
      const next: Record<string, unknown> = {};
      for (const [ak, av] of Object.entries<any>(args)) next[ak === k ? v2 : ak] = av;
      ctx.node.source = ctx.node.source ?? {};
      ctx.node.source.args = next;
      ctx.refresh();
      ctx.changed();
    });
    const vi = textInput(args[k], (v) => {
      ctx.node.source = ctx.node.source ?? {};
      ctx.node.source.args = ctx.node.source.args ?? {};
      ctx.node.source.args[k] = v;
      ctx.changed();
    });
    kv.appendChild(ki);
    kv.appendChild(vi);
    kv.appendChild(delBtn(() => {
      delete args[k];
      ctx.node.source.args = args;
      ctx.refresh();
      ctx.changed();
    }));
    argsBox.appendChild(kv);
  });
  srcBox.appendChild(row("args (var: значение)", argsBox));
  if (!hasSource) {
    const toggle = addBtn("+ включить source (динамические кнопки)", () => {
      ctx.node.source = { provider: "booking", action: "dates", args: {} };
      ctx.refresh();
      ctx.changed();
    });
    const wrap = div("form-actions");
    wrap.appendChild(toggle);
    c.appendChild(wrap);
  } else {
    c.appendChild(section("source (динамические кнопки)", srcBox));
    c.appendChild(refRow(ctx, "onSelect → (обязателен с source)", "onSelect"));
    c.appendChild(refRow(ctx, "onEmpty →", "onEmpty"));
    buttonRowEditor(ctx, c, "rowsTail", "rowsTail (ряды после сгенерированных)");
    const rm = addBtn("− убрать source", () => {
      delete ctx.node.source;
      delete ctx.node.onSelect;
      delete ctx.node.onEmpty;
      delete ctx.node.rowsTail;
      ctx.refresh();
      ctx.changed();
    });
    const wrap = div("form-actions");
    wrap.appendChild(rm);
    c.appendChild(wrap);
  }
}

function formCondition(ctx: FormCtx, c: HTMLElement): void {
  if (!Array.isArray(ctx.node.branches)) ctx.node.branches = [{ when: { var: "", op: "eq", value: "" }, goto: null }];
  const branches = ctx.node.branches as any[];
  const box = div("branches-editor");

  const render = () => {
    box.innerHTML = "";
    branches.forEach((b: any, i: number) => {
      const bDiv = div("branch-editor");
      const when = b.when ?? (b.when = {});
      const varI = textInput(when.var, (v) => { when.var = v; ctx.changed(); }, { placeholder: "var" });
      const opS = select([
        { value: "eq", label: "eq" },
        { value: "ne", label: "ne" },
        { value: "contains", label: "contains" },
        { value: "startsWith", label: "startsWith" },
        { value: "gt", label: "gt" },
        { value: "gte", label: "gte" },
        { value: "lt", label: "lt" },
        { value: "lte", label: "lte" },
        { value: "exists", label: "exists" },
        { value: "notExists", label: "notExists" },
        { value: "in", label: "in (массив)" },
      ], when.op ?? "eq", (v) => { when.op = v; ctx.changed(); });
      const valI = textInput(when.value, (v) => { when.value = v; ctx.changed(); }, { placeholder: "value (или {{otherVar}})" });
      const gotoS = nodeSelect(b.goto, allNodeIds(ctx.scenario), (v) => { b.goto = v || null; ctx.changed(); });
      const label = el("label", "form-label");
      label.textContent = `ветка ${i + 1}`;
      bDiv.appendChild(label);
      bDiv.appendChild(varI);
      bDiv.appendChild(opS);
      bDiv.appendChild(valI);
      bDiv.appendChild(gotoS);
      bDiv.appendChild(delBtn(() => {
        branches.splice(i, 1);
        ctx.refresh();
        ctx.changed();
      }));
      box.appendChild(bDiv);
    });
    box.appendChild(addBtn("+ ветка", () => {
      branches.push({ when: { var: "", op: "eq", value: "" }, goto: null });
      ctx.refresh();
      ctx.changed();
    }));
  };
  render();
  c.appendChild(section("branches (порядок значим, первая совпавшая)", box));
  c.appendChild(refRow(ctx, "else → (обязателен)", "else"));
}

function formCapture(ctx: FormCtx, c: HTMLElement): void {
  c.appendChild(row("kind", select([{ value: "contact", label: "contact (v1)" }], ctx.node.kind ?? "contact", (v) => { ctx.node.kind = v; ctx.changed(); })));
  c.appendChild(row("text", textInput(ctx.node.text, (v) => { ctx.node.text = v; ctx.changed(); }, { multiline: true })));
  c.appendChild(row("buttonText", textInput(ctx.node.buttonText, (v) => { ctx.node.buttonText = v; ctx.changed(); })));
  const st = ctx.node.saveTo && typeof ctx.node.saveTo === "object" ? ctx.node.saveTo : {};
  const setSt = (k: string, v: unknown) => {
    ctx.node.saveTo = ctx.node.saveTo ?? {};
    ctx.node.saveTo[k] = v;
    ctx.changed();
  };
  const stBox = div("form-grid");
  stBox.appendChild(row("saveTo.phone →", textInput(st.phone, (v) => setSt("phone", v), { placeholder: "phone" })));
  stBox.appendChild(row("saveTo.name →", textInput(st.name, (v) => setSt("name", v), { placeholder: "sysName (опц.)" })));
  c.appendChild(section("Сохранение контакта", stBox));
  c.appendChild(refRow(ctx, "next → (после контакта получен; алиас success, §7.6)", "next"));
  c.appendChild(refRow(ctx, "onSkip → (написал текст)", "onSkip"));
  c.appendChild(row("timeoutMinutes", numInput(ctx.node.timeoutMinutes ?? 10, (v) => { ctx.node.timeoutMinutes = v ?? 10; ctx.changed(); }, { min: 1, max: 1440 })));
  c.appendChild(refRow(ctx, "onTimeout →", "onTimeout"));
}

function formRecord(ctx: FormCtx, c: HTMLElement): void {
  c.appendChild(row("target", select(
    ["lead", "booking", "ticket"].map((t) => ({ value: t, label: t })),
    ctx.node.target ?? "lead",
    (v) => { ctx.node.target = v; ctx.changed(); },
  )));
  const fields = ctx.node.fields && typeof ctx.node.fields === "object" ? ctx.node.fields : (ctx.node.fields = {});
  const box = div("kv-editor");
  const renderFields = () => {
    box.innerHTML = "";
    for (const [k, v] of Object.entries<any>(fields)) {
      const kv = div("kv-row");
      const ki = textInput(k, (v2) => {
        if (v2 === k) return;
        const next: Record<string, unknown> = {};
        for (const [fk, fv] of Object.entries<any>(fields)) next[fk === k ? v2 : fk] = fv;
        Object.assign(ctx.node.fields, next);
        delete ctx.node.fields[k];
        if (v2 !== k) ctx.node.fields[v2] = v;
        ctx.refresh();
        ctx.changed();
      }, { placeholder: "ключ" });
      const vi = textInput(v, (v2) => { ctx.node.fields[k] = v2; ctx.changed(); }, { placeholder: 'значение, напр. "{{serviceId}}"' });
      kv.appendChild(ki);
      kv.appendChild(vi);
      kv.appendChild(delBtn(() => {
        delete ctx.node.fields[k];
        ctx.refresh();
        ctx.changed();
      }));
      box.appendChild(kv);
    }
    box.appendChild(addBtn("+ поле", () => {
      ctx.node.fields[`field${Object.keys(ctx.node.fields).length + 1}`] = "";
      ctx.refresh();
      ctx.changed();
    }));
  };
  renderFields();
  c.appendChild(section("fields (JSON полей заявки)", box));
  c.appendChild(row("saveAs (переменная с id записи)", textInput(ctx.node.saveAs, (v) => { ctx.node.saveAs = v || null; ctx.changed(); }, { placeholder: "recordId" })));
  c.appendChild(refRow(ctx, "next →", "next"));
}

function formReminder(ctx: FormCtx, c: HTMLElement): void {
  const hasDelay = typeof ctx.node.delay === "string" && ctx.node.delay;
  const hasAt = ctx.node.at && typeof ctx.node.at === "object" && ctx.node.at.var;
  const radioBox = div("form-grid");
  const delayRadio = el("input");
  delayRadio.type = "radio";
  delayRadio.name = "timeSource";
  delayRadio.value = "delay";
  delayRadio.checked = hasDelay;
  const atRadio = el("input");
  atRadio.type = "radio";
  atRadio.name = "timeSource";
  atRadio.value = "at";
  atRadio.checked = hasAt;
  delayRadio.addEventListener("change", () => {
    delete ctx.node.at;
    if (!ctx.node.delay) ctx.node.delay = "PT24H";
    ctx.refresh();
    ctx.changed();
  });
  atRadio.addEventListener("change", () => {
    delete ctx.node.delay;
    if (!ctx.node.at) ctx.node.at = { var: "" };
    ctx.refresh();
    ctx.changed();
  });
  const l1 = el("label");
  l1.appendChild(delayRadio);
  l1.appendChild(document.createTextNode(" delay (ISO-8601 от прохода узла)"));
  const l2 = el("label");
  l2.appendChild(atRadio);
  l2.appendChild(document.createTextNode(" at {var} (unix-переменная)"));
  radioBox.appendChild(l1);
  radioBox.appendChild(l2);
  c.appendChild(section("Источник времени (ровно один — UI не даёт оба)", radioBox));

  if (hasDelay) {
    c.appendChild(row("delay (1 мин … 30 суток)", textInput(ctx.node.delay, (v) => { ctx.node.delay = v; ctx.changed(); }, { placeholder: "PT24H" })));
  }
  if (hasAt) {
    const at = ctx.node.at;
    c.appendChild(row("at.var", textInput(at.var, (v) => { at.var = v; ctx.changed(); }, { placeholder: "recordId.remindAtUnix" })));
  }

  c.appendChild(row("text", textInput(ctx.node.text, (v) => { ctx.node.text = v; ctx.changed(); }, { multiline: true })));
  const thenSel = nodeSelect(ctx.node.then ?? "", allNodeIds(ctx.scenario), (v) => {
    ctx.node.then = v || null;
    ctx.changed();
  }, { nullable: true });
  c.appendChild(row("then → (после доставки, опц.)", thenSel));
  c.appendChild(refRow(ctx, "next → (после постановки)", "next"));
}

function formEnd(ctx: FormCtx, c: HTMLElement): void {
  c.appendChild(row("text (опц., тихое завершение — пусто)", textInput(ctx.node.text, (v) => { ctx.node.text = v; ctx.changed(); }, { multiline: true })));
  const info = el("p", "form-note");
  info.textContent = "У узла end нет исходящих ссылок (E161).";
  c.appendChild(info);
}

const FORMS: Record<string, (ctx: FormCtx, c: HTMLElement) => void> = {
  start: formStart,
  message: formMessage,
  question: formQuestion,
  menu: formMenu,
  condition: formCondition,
  capture: formCapture,
  record: formRecord,
  reminder: formReminder,
  end: formEnd,
};

export function renderNodeForm(container: HTMLElement, ctx: FormCtx): void {
  container.innerHTML = "";
  formHeader(ctx, container);
  const body = div("form-body");
  const fn = FORMS[ctx.node.type] ?? (() => {});
  fn(ctx, body);
  container.appendChild(body);
}

/** Дефолты нового узла по типу. */
export function newNodeDefaults(type: NodeType): any {
  switch (type) {
    case "start": return {};
    case "message": return { text: "Новое сообщение" };
    case "question": return { text: "Вопрос?", saveTo: "", validate: { type: "text", minLength: 1, maxLength: 100 } };
    case "menu": return { text: "Выберите:", rows: [[{ text: "ОК", goto: null }]] };
    case "condition": return { text: "", branches: [{ when: { var: "", op: "eq", value: "" }, goto: null }], else: null };
    case "capture": return { kind: "contact", text: "Нажмите кнопку", buttonText: "📱 Поделиться", saveTo: { phone: "" } };
    case "record": return { target: "lead", fields: {} };
    case "reminder": return { text: "Напоминание", delay: "PT24H" };
    case "end": return {};
    default: return {};
  }
}
