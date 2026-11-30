/**
 * Движок предпросмотра (R5): ручной порт интерпретатора DSL v1
 * (src/MaxBotKit/Scenarios/ScenarioEngine.cs) в синхронный TS для браузера.
 *
 * Честные отклонения предпросмотра (зафиксированы в README):
 *  - без пиннинга снапшотов и hot-reload (один сценарий, всегда «то, что на экране»);
 *  - без per-сессионной персистентности (состояние только в памяти);
 *  - без протокола устаревших кнопок (sb1: payload, D4) — нет перезагрузки под сессией;
 *  - без 100 мс regex-timeout (§7.3) — в JS нет API таймаута сопоставления;
 *  - время — ручные часы: advanceClock() (таймауты capture, доставка reminder'ов).
 *
 * Семантика узлов — 1:1 со спекой §5–§8 и docs/scenario-engine.md (включая
 * capture.next/алиас success после t23, booking-sink c remindAtUnix, W221-бюджеты).
 */

import {
  MAX_BUTTONS_PER_ROW,
  MAX_TEXT,
  isoDurationToMinutes,
  parseScenario,
  type Scenario,
} from "../core/model";
import { validateScenario } from "../core/validate";
import type { MenuSourceProvider } from "./providers";
import { createBookingProvider } from "./providers";

// ---- события движка → UI (UI — только отражение, состояние в движке)

export interface ChatButton {
  text: string;
  row: number;
  col: number;
}

export interface BotMessageEvent {
  kind: "bot-message";
  text: string;
  keyboard?: ChatButton[][];
}
export interface RecordEvent {
  kind: "record";
  target: string;
  fields: Record<string, string | null>;
}
export interface ReminderEvent {
  kind: "reminder";
  dueUnix: number;
  nodeId: string;
  /** false = поставлено, true = доставлено по ручным часам. */
  delivered: boolean;
}
export interface ClosedEvent {
  kind: "closed";
  reason: "end" | "silent" | "budget" | "error" | "restarted";
}
/** Сервисная заметка движка (W-коды: W221/W531/W541; E-коды — только аварийные). */
export interface NoteEvent {
  kind: "note";
  code: string;
  message: string;
}
export type EngineEvent = BotMessageEvent | RecordEvent | ReminderEvent | ClosedEvent | NoteEvent;

interface SessionButton {
  text: string;
  goto?: string | null;
  saves?: Record<string, string | null> | null;
}

interface Session {
  vars: Record<string, string>;
  waitingOn: string | null;
  retries: number;
  skipRetries: number;
  steps: number;
  keyboard: SessionButton[][];
  captureDueUnix: number | null;
  closed: boolean;
  startedAt: number;
}

export interface PreviewEngineOptions {
  /** Текущее время (unix-сек) — для часов/таймаутов. По умолчанию Date.now()/1000. */
  nowUnix?: number;
  /** Имя «пользователя» в sys.* переменных. */
  userName?: string;
  /** Дополнительные провайдеры меню (встроенный booking уже зарегистрирован). */
  providers?: MenuSourceProvider[];
  /** Подхват событий. */
  onEvent?: (e: EngineEvent) => void;
}

const TOO_LONG_TEXT = "Сценарий слишком длинный, начнём заново 🙏 /start";
const START_HINT_TEXT = "Напишите /start, чтобы начать 🙂";
const FAIL_TEXT = "Не получилось, начнём заново 🙏 /start";
const CAPTURE_SKIP_TEXT = "Нужен именно контакт — нажмите кнопку 🙏";
const PROVIDER_ERROR_TEXT = "Не получилось загрузить варианты, попробуйте ещё раз /start.";
const DEFAULT_MAX_STEPS = 40;
const DEFAULT_MAX_HOPS = 10;
const MAX_QUESTION_RETRIES = 3;
const MAX_CAPTURE_TEXT_RETRIES = 2;

export class PreviewEngine {
  private scenario: Scenario;
  private byId = new Map<string, any>();
  private entry: string;
  private limits: { maxSteps: number; maxHops: number; ttlMinutes: number };
  private providers: Map<string, MenuSourceProvider>;
  private nowUnix: number;
  private userName: string;
  private onEvent: (e: EngineEvent) => void;
  private session: Session | null = null;

  constructor(scenarioText: string, opts: PreviewEngineOptions = {}) {
    const parsed = parseScenario(scenarioText);
    if (!parsed.scenario) throw new Error(parsed.errors.join("; "));
    this.scenario = parsed.scenario;
    const validation = validateScenario(scenarioText);
    const errors = validation.issues.filter((i) => i.severity === "error");
    if (errors.length > 0) {
      throw new Error(`Сценарий не валиден: ${errors.map((e) => `${e.code} ${e.nodeId ?? ""} ${e.message}`).join("; ")}`);
    }
    this.byId = new Map((this.scenario.nodes as any[]).map((n) => [String(n?.id), n]));
    this.entry = String((this.scenario as any).entry ?? "");
    const lim = (this.scenario as any).limits ?? {};
    this.limits = {
      maxSteps: num(lim.maxSteps) ?? DEFAULT_MAX_STEPS,
      maxHops: num(lim.maxHopsPerUpdate) ?? DEFAULT_MAX_HOPS,
      ttlMinutes: num(lim.sessionTtlMinutes) ?? 60,
    };
    this.providers = new Map();
    this.providers.set("booking", createBookingProvider());
    for (const p of opts.providers ?? []) this.providers.set(p.name, p);
    this.nowUnix = opts.nowUnix ?? Math.floor(Date.now() / 1000);
    this.userName = opts.userName ?? "Пользователь предпросмотра";
    this.onEvent = opts.onEvent ?? (() => {});
  }

  /** id сценария (для UI). */
  get id(): string {
    return String((this.scenario as any).id ?? "");
  }
  /** Открыта ли живая сессия. */
  get active(): boolean {
    return this.session !== null && !this.session.closed;
  }
  /** Узел, на котором сессия ждёт пользователя (для UI-подсказок). */
  get waitingOn(): string | null {
    return this.session && !this.session.closed ? this.session.waitingOn : null;
  }
  /** Ждём именно контакт (capture) — UI показывает кнопку «поделиться телефоном». */
  get waitingCapture(): boolean {
    const s = this.session;
    if (!s || s.closed || !s.waitingOn) return false;
    const node = this.byId.get(s.waitingOn);
    return node?.type === "capture";
  }

  // ================================================================ входы

  /** /start: (пере)запуск сценария с entry (§5.1.2). */
  start(): void {
    if (this.session && !this.session.closed) this.emit({ kind: "closed", reason: "restarted" });
    this.session = {
      vars: {},
      waitingOn: null,
      retries: 0,
      skipRetries: 0,
      steps: 0,
      keyboard: [],
      captureDueUnix: null,
      closed: false,
      startedAt: this.nowUnix,
    };
    this.run(this.entry);
  }

  /** Текстовое сообщение пользователя (ответ question / onSkip у capture / /start). */
  sendText(rawText: string): void {
    const text = rawText.trim();
    if (text.toLowerCase().startsWith("/start")) {
      this.start();
      return;
    }
    const s = this.session;
    if (!s || s.closed) {
      this.send(START_HINT_TEXT);
      return;
    }
    if (!s.waitingOn) {
      this.send(START_HINT_TEXT);
      return;
    }
    const node = this.byId.get(s.waitingOn);
    if (node?.type === "question") {
      this.handleQuestionAnswer(s, node, text);
    } else if (node?.type === "capture") {
      this.handleCaptureText(s, node);
    } else {
      this.send(START_HINT_TEXT);
    }
  }

  /** Contact-вложение (кнопка «поделиться телефоном»). */
  sendContact(contact: { name?: string; phone?: string }): void {
    const s = this.session;
    if (!s || s.closed) return;
    const node = s.waitingOn ? this.byId.get(s.waitingOn) : null;
    if (node?.type !== "capture") return;
    this.handleContact(s, node, contact);
  }

  /** Нажатие кнопки клавиатуры последней «живой» панели (row/col — позиции в ней). */
  pressButton(row: number, col: number): void {
    const s = this.session;
    if (!s || s.closed || !s.waitingOn) return;
    const node = this.byId.get(s.waitingOn);
    if (node?.type !== "menu") return;
    const btn = s.keyboard[row]?.[col];
    if (!btn) return;
    s.waitingOn = null;
    s.retries = 0;
    s.keyboard = [];
    if (btn.saves) {
      for (const [k, v] of Object.entries(btn.saves)) if (v !== null) s.vars[k] = v;
    }
    const target = btn.goto ?? str(node.onSelect) ?? this.entry;
    this.run(target);
  }

  /** Ручные часы: продвижение времени → capture-таймауты и доставка напоминаний (§7.8 скан-контракт). */
  advanceClock(unixSeconds: number): void {
    this.nowUnix = Math.max(this.nowUnix, unixSeconds);
    const s = this.session;
    if (s && !s.closed && s.waitingOn) {
      const node = this.byId.get(s.waitingOn);
      if (node?.type === "capture" && s.captureDueUnix !== null && this.nowUnix >= s.captureDueUnix) {
        s.waitingOn = null;
        s.captureDueUnix = null;
        const onTimeout = str(node.onTimeout);
        if (onTimeout === null) {
          this.close(s, "silent");
        } else {
          this.run(onTimeout);
        }
        return;
      }
    }
    // напоминания, наступившие к этому моменту (в предпросмотре одна сессия — свои)
    for (const r of this.reminders) {
      if (!r.sent && r.dueUnix <= this.nowUnix) {
        r.sent = true;
        this.send(r.text);
        this.emit({ kind: "reminder", dueUnix: r.dueUnix, nodeId: r.nodeId, delivered: true });
        if (r.then && s && !s.closed) {
          this.run(r.then); // бюджет шагов сессии продолжается честно (как в ките после resume)
        }
      }
    }
  }

  /** Продвинуть ручные часы на минуты (таймауты capture, доставка reminder'ов). */
  advanceMinutes(minutes: number): void {
    this.advanceClock(this.nowUnix + minutes * 60);
  }

  /** Поставленные напоминания (для UI/тестов). */
  get reminders(): { nodeId: string; text: string; dueUnix: number; then: string | null; sent: boolean }[] {
    return this._reminders;
  }
  private _reminders: { nodeId: string; text: string; dueUnix: number; then: string | null; sent: boolean }[] = [];

  /** Созданные записи (для UI/тестов). */
  get records(): { target: string; fields: Record<string, string | null> }[] {
    return this._records;
  }
  private _records: { target: string; fields: Record<string, string | null> }[] = [];

  // ================================================================ цикл узлов

  private run(startNodeId: string): void {
    const s = this.session;
    if (!s || s.closed) return;
    let nodeId = startNodeId;
    let hops = 0;

    while (true) {
      if (++hops > this.limits.maxHops || ++s.steps > this.limits.maxSteps) {
        this.emit({ kind: "note", code: "W221", message: "бюджет шагов/хопов исчерпан (§5.1.4)" });
        this.send(TOO_LONG_TEXT);
        this.close(s, "budget");
        return;
      }
      const node = this.byId.get(nodeId);
      if (!node) {
        // Валидатор не даёт таких сценариев, но движок не должен падать молча.
        this.emit({ kind: "note", code: "E111", message: `нет узла «${nodeId}»` });
        this.close(s, "error");
        return;
      }

      switch (node.type) {
        case "start":
        case "message": {
          const text = this.render(node.text);
          if (text.length > 0) this.send(text);
          nodeId = str(node.next) ?? this.entry;
          continue;
        }
        case "condition": {
          nodeId = this.chooseBranch(s, node) ?? this.entry;
          continue;
        }
        case "record": {
          this.executeRecord(s, node);
          nodeId = str(node.next) ?? this.entry;
          continue;
        }
        case "reminder": {
          this.scheduleReminder(s, node);
          nodeId = str(node.next) ?? this.entry;
          continue;
        }
        case "end": {
          const text = this.render(node.text);
          if (text.length > 0) this.send(text);
          this.close(s, "end");
          return;
        }
        case "question": {
          this.send(this.render(node.text ?? node.question));
          s.waitingOn = node.id;
          s.retries = 0;
          return;
        }
        case "menu": {
          if (!this.showMenu(s, node)) return;
          return;
        }
        case "capture": {
          this.send(this.render(node.text), [[{ text: str(node.buttonText) ?? "📱 Поделиться контактом", row: 0, col: 0 }]]);
          s.waitingOn = node.id;
          s.skipRetries = 0;
          const minutes = num(node.timeoutMinutes);
          s.captureDueUnix = minutes && minutes > 0 ? this.nowUnix + minutes * 60 : null;
          return;
        }
        default:
          this.emit({ kind: "note", code: "E101", message: `неизвестный тип узла «${node.type}»` });
          this.close(s, "error");
          return;
      }
    }
  }

  // ================================================================ ожидания

  private handleQuestionAnswer(s: Session, node: any, text: string): void {
    const maxRetries = num(node.maxRetries) ?? MAX_QUESTION_RETRIES;
    const [valid, reason] = this.validateAnswer(node, text);
    if (valid) {
      const saveTo = str(node.saveTo);
      if (saveTo) s.vars[saveTo] = this.normalizeForType(node, text);
      s.waitingOn = null;
      s.retries = 0;
      this.run(str(node.next) ?? this.entry);
      return;
    }
    s.retries++;
    if (s.retries > maxRetries) {
      const onFail = str(node.onFail);
      s.waitingOn = null;
      s.retries = 0;
      if (onFail === null) {
        this.send(FAIL_TEXT);
        this.close(s, "silent");
        return;
      }
      this.run(onFail);
      return;
    }
    let retry = this.render(node.retryText ?? "Не получилось, попробуйте ещё раз.");
    if (reason) retry += `\n(${reason})`;
    this.send(retry);
  }

  private handleCaptureText(s: Session, node: any): void {
    // Текст вместо контакта (§7.6): onSkip либо до 2 переспросов, затем закрытие.
    const onSkip = str(node.onSkip);
    if (onSkip !== null) {
      s.waitingOn = null;
      s.captureDueUnix = null;
      this.run(onSkip);
      return;
    }
    s.skipRetries++;
    if (s.skipRetries > MAX_CAPTURE_TEXT_RETRIES) {
      this.send("Не получилось получить контакт 🙏 /start");
      this.close(s, "silent");
      return;
    }
    this.send(CAPTURE_SKIP_TEXT);
  }

  private handleContact(s: Session, node: any, contact: { name?: string; phone?: string }): void {
    const fields: Record<string, string> = {};
    if (contact.name) fields.name = contact.name;
    if (contact.phone) fields.phone = contact.phone;
    const saveTo = node.saveTo && typeof node.saveTo === "object" ? node.saveTo : null;
    let savedAny = false;
    if (saveTo) {
      for (const [field, varName] of Object.entries(saveTo)) {
        if (typeof varName === "string" && fields[field] !== undefined) {
          s.vars[varName] = fields[field];
          savedAny = true;
        }
      }
    }
    if (!savedAny) {
      // W531: контакт без пригодных полей — ждём дальше до таймаута (§7.6).
      this.emit({ kind: "note", code: "W531", message: "contact без пригодных полей — ждём до таймаута" });
      return;
    }
    s.waitingOn = null;
    s.captureDueUnix = null;
    // Успешный исход (t23): канон `next`, алиас `success`; при двух — next.
    const next = str(node.next) ?? str(node.success);
    if (next === null) {
      this.close(s, "silent");
      return;
    }
    this.run(next);
  }

  // ================================================================ menu

  private showMenu(s: Session, node: any): boolean {
    s.keyboard = [];
    let buttons: SessionButton[][];

    if (node.source && typeof node.source === "object") {
      const providerName = str(node.source.provider);
      const provider = providerName ? this.providers.get(providerName) : undefined;
      if (!provider) {
        this.emit({ kind: "note", code: "E171", message: `провайдер «${providerName}» не зарегистрирован` });
        this.send("Бот временно не может показать варианты, попробуйте /start позже.");
        this.close(s, "error");
        return false;
      }
      const args: Record<string, string> = {};
      const rawArgs = node.source.args;
      if (rawArgs && typeof rawArgs === "object") {
        for (const [k, v] of Object.entries(rawArgs)) if (typeof v === "string") args[k] = this.render(v);
      }
      let resolved: { text: string; goto?: string | null; saves?: Record<string, string | null> | null }[];
      try {
        resolved = provider.resolve(str(node.source.action), args);
      } catch (ex: any) {
        this.emit({ kind: "note", code: "E171", message: `провайдер упал: ${ex?.message ?? ex}` });
        this.send(PROVIDER_ERROR_TEXT);
        this.close(s, "error");
        return false;
      }
      if (resolved.length === 0) {
        const onEmpty = str(node.onEmpty);
        if (onEmpty !== null) {
          this.run(onEmpty);
          return true;
        }
      }
      buttons = this.batch(resolved, MAX_BUTTONS_PER_ROW);
      buttons = buttons.concat(this.parseRows(node, "rowsTail"));
    } else {
      buttons = this.parseRows(node, "rows");
    }

    if (buttons.length === 0) {
      this.emit({ kind: "note", code: "E331", message: "menu без кнопок" });
      this.close(s, "error");
      return false;
    }
    this.send(this.render(node.text), buttons.map((row, r) => row.map((b, c) => ({ text: b.text, row: r, col: c }))));
    s.keyboard = buttons;
    s.waitingOn = node.id;
    return true;
  }

  private parseRows(node: any, field: "rows" | "rowsTail"): SessionButton[][] {
    const raw = node[field];
    if (!Array.isArray(raw)) return [];
    const out: SessionButton[][] = [];
    for (const row of raw) {
      if (!Array.isArray(row)) continue;
      out.push(
        row.map((b: any): SessionButton => ({
          text: typeof b?.text === "string" ? b.text : "…",
          goto: typeof b?.goto === "string" ? b.goto : null,
          saves: this.parseButtonSave(b?.save),
        })),
      );
    }
    return out;
  }

  private parseButtonSave(save: any): Record<string, string | null> | null {
    if (!save || typeof save !== "object" || typeof save.var !== "string") return null;
    let value: string | null = null;
    if (typeof save.value === "string") value = save.value;
    else if (typeof save.value === "number") value = String(save.value);
    else if (save.value === true) value = "true";
    else if (save.value === false) value = "false";
    return { [save.var]: value };
  }

  private batch<T>(items: T[], size: number): T[][] {
    const out: T[][] = [];
    let cur: T[] = [];
    for (const it of items) {
      cur.push(it);
      if (cur.length === size) {
        out.push(cur);
        cur = [];
      }
    }
    if (cur.length > 0) out.push(cur);
    return out;
  }

  // ================================================================ record / reminder

  private executeRecord(s: Session, node: any): void {
    const target = str(node.target) ?? "lead";
    const fields: Record<string, string | null> = {};
    const rawFields = node.fields;
    if (rawFields && typeof rawFields === "object") {
      for (const [k, v] of Object.entries(rawFields)) {
        if (typeof v === "string") fields[k] = this.render(v);
        else if (typeof v === "number") fields[k] = String(v);
        else if (v === true) fields[k] = "true";
        else if (v === false) fields[k] = "false";
        else fields[k] = null;
      }
    }
    let extra: Record<string, string> | null = null;
    if (target === "booking") {
      // Встроенный booking-sink (единственный «вычисляющий», §7.7): remindAt = start − offset.
      const startUnix = toLong(fields.startUnix);
      const offsetRaw = toLong(fields.remindOffsetHours);
      const offsetHours = offsetRaw > 0 ? offsetRaw : 24;
      if (startUnix > 0) extra = { remindAtUnix: String(startUnix - offsetHours * 3600) };
    }
    const saveAs = str(node.saveAs);
    const recordId = Math.random().toString(36).slice(2, 14);
    if (saveAs) {
      s.vars[saveAs] = recordId;
      if (extra) for (const [k, v] of Object.entries(extra)) s.vars[`${saveAs}.${k}`] = v;
    }
    this._records.push({ target, fields });
    this.emit({ kind: "record", target, fields });
  }

  private scheduleReminder(s: Session, node: any): void {
    let dueUnix = 0;
    if (typeof node.delay === "string") {
      const minutes = isoDurationToMinutes(node.delay);
      if (minutes !== null) dueUnix = this.nowUnix + minutes * 60;
    } else if (node.at && typeof node.at === "object" && typeof node.at.var === "string") {
      dueUnix = toLong(this.resolveVar(s, node.at.var));
    }
    if (dueUnix <= 0) {
      this.emit({ kind: "note", code: "W541", message: `reminder «${node.id}»: время не решилось, пропускаем` });
      return;
    }
    this._reminders.push({
      nodeId: String(node.id),
      text: this.render(node.text),
      dueUnix,
      then: str(node.then),
      sent: false,
    });
    this.emit({ kind: "reminder", dueUnix, nodeId: String(node.id), delivered: false });
  }

  // ================================================================ condition / validation

  private chooseBranch(s: Session, node: any): string | null {
    if (Array.isArray(node.branches)) {
      for (const branch of node.branches) {
        if (branch && typeof branch === "object" && this.matches(s, branch.when)) {
          return typeof branch.goto === "string" ? branch.goto : null;
        }
      }
    }
    return str(node.else);
  }

  private matches(s: Session, when: any): boolean {
    if (!when || typeof when !== "object") return false;
    const name = typeof when.var === "string" ? when.var : null;
    const op = typeof when.op === "string" ? when.op : "eq";
    const actual = name ? this.resolveVar(s, name) : null;

    if (op === "exists") return actual !== null && actual.length > 0;
    if (op === "notExists") return actual === null || actual.length === 0;

    // §7.5 + t29 fix (C# ScenarioEngine): `in` takes a JSON array in `value` and must be
    // resolved BEFORE the scalar `expected` below, so the null guard cannot swallow array matches.
    if (op === "in" && Array.isArray(when.value)) {
      return (
        actual !== null &&
        when.value.map((v: any) => (typeof v === "string" ? v : String(v))).includes(actual)
      );
    }

    let expected: string | null = null;
    if (typeof when.value === "string") expected = this.render(when.value);
    else if (typeof when.value === "number") expected = String(when.value);
    else if (when.value === true) expected = "true";
    else if (when.value === false) expected = "false";

    if (actual === null || expected === null) return false;
    switch (op) {
      case "eq":
        return actual === expected;
      case "ne":
        return actual !== expected;
      case "contains":
        return actual.includes(expected);
      case "startsWith":
        return actual.startsWith(expected);
      case "in":
        // Scalar `in` never loads (validator E132 requires an array); defensive eq only.
        return actual === expected;
      case "gt":
      case "gte":
      case "lt":
      case "lte": {
        const a = Number(actual);
        const b = Number(expected);
        if (!Number.isFinite(a) || !Number.isFinite(b) || actual.trim() === "" || expected.trim() === "") return false;
        if (op === "gt") return a > b;
        if (op === "gte") return a >= b;
        if (op === "lt") return a < b;
        return a <= b;
      }
      default:
        return false;
    }
  }

  private validateAnswer(node: any, rawText: string): [boolean, string | null] {
    const validate = node.validate && typeof node.validate === "object" ? node.validate : null;
    const text = rawText.trim();
    if (!validate) return [text.length > 0, "пустой ответ"];

    const type = typeof validate.type === "string" ? validate.type : "text";
    let typedOk: boolean;
    let typedReason: string;
    if (type === "number") {
      typedOk = text.length > 0 && Number.isFinite(Number(text.replace(",", ".")));
      typedReason = "нужно число";
    } else if (type === "phone") {
      typedOk = normalizePhone(text) !== null;
      typedReason = "нужен телефон в формате +7…";
    } else {
      typedOk = text.length > 0;
      typedReason = "пустой ответ";
    }
    if (!typedOk) return [false, typedReason];

    const min = typeof validate.minLength === "number" ? validate.minLength : 0;
    const max = typeof validate.maxLength === "number" ? validate.maxLength : Number.MAX_SAFE_INTEGER;
    if (text.length < min || text.length > max) {
      return [false, `длина должна быть ${min}–${max} символов`];
    }
    if (typeof validate.pattern === "string") {
      try {
        if (!new RegExp(validate.pattern).test(text)) return [false, "не соответствует формату"];
      } catch {
        return [false, "некорректный шаблон"];
      }
    }
    return [true, null];
  }

  private normalizeForType(node: any, text: string): string {
    const type = node.validate && typeof node.validate === "object" ? node.validate.type : null;
    if (type === "phone") return normalizePhone(text.trim()) ?? text.trim();
    return text.trim();
  }

  // ================================================================ тексты / переменные

  private render(template: unknown): string {
    if (typeof template !== "string" || template.length === 0) return "";
    const rendered = template.replace(/\{\{\s*([A-Za-z_][\w.]*)\s*\}\}/g, (_, name: string) => {
      const v = this.resolveVar(this.session!, name);
      return v ?? "";
    });
    return rendered.length > MAX_TEXT ? rendered.slice(0, MAX_TEXT) : rendered;
  }

  private resolveVar(s: Session, name: string): string | null {
    if (s.vars[name] !== undefined) return s.vars[name];
    if (name.startsWith("sys.")) {
      const date = new Date(this.nowUnix * 1000).toISOString().slice(0, 10);
      const sys: Record<string, string> = {
        "sys.user.id": "preview",
        "sys.user.name": this.userName,
        "sys.chat.id": "preview",
        "sys.now.date": date,
        "sys.scenario.id": this.id,
      };
      return sys[name] ?? null;
    }
    const vars = this.scenario.vars;
    if (vars && typeof vars === "object") {
      const v = (vars as any)[name];
      if (typeof v === "string") return v;
      if (typeof v === "number") return String(v);
      if (v === true) return "true";
      if (v === false) return "false";
    }
    return null;
  }

  // ================================================================ служебное

  private send(text: string, keyboard?: ChatButton[][]): void {
    this.emit({ kind: "bot-message", text, keyboard: keyboard && keyboard.length > 0 ? keyboard : undefined });
  }

  private close(s: Session, reason: ClosedEvent["reason"]): void {
    s.closed = true;
    s.waitingOn = null;
    s.keyboard = [];
    s.captureDueUnix = null;
    this.emit({ kind: "closed", reason });
  }

  private emit(e: EngineEvent): void {
    this.onEvent(e);
  }
}

// ---- helpers

function str(v: unknown): string | null {
  return typeof v === "string" && v.length > 0 ? v : null;
}
function num(v: unknown): number | null {
  return typeof v === "number" && Number.isFinite(v) ? v : null;
}
function toLong(v: string | null | undefined): number {
  const n = Number(v);
  return v && Number.isFinite(n) ? n : 0;
}
/** Нормализация 8/+7/7 → +7XXXXXXXXXX (§7.3). */
function normalizePhone(raw: string): string | null {
  const digits = raw.replace(/\D/g, "");
  if (digits.length === 11 && (digits[0] === "7" || digits[0] === "8")) return "+7" + digits.slice(1);
  return null;
}
