/**
 * Core-модель сценария MaxBotKit DSL v1.
 *
 * Ключевой инвариант round-trip: исходный JSON-объект (результат JSON.parse)
 * является единым источником истины. UI мутирует его напрямую, сериализация —
 * просто JSON.stringify. Незначимые/неизвестные поля не теряются никогда.
 *
 * Спецификация: docs/scenario-dsl.md (§3 — файл, §7 — узлы).
 */

export const SCHEMA_VERSION_SUPPORTED = 1;
export const MAX_FILE_BYTES = 512 * 1024;
export const MAX_NODES = 300;
export const MAX_TEXT = 4000;
export const MAX_ROWS = 30;
export const MAX_BUTTONS_PER_ROW = 7;
export const MAX_PAYLOAD_BYTES = 1024;

export const ID_REGEX = /^[a-z][a-z0-9_-]{0,63}$/;

export const NODE_TYPES = [
  "start",
  "message",
  "question",
  "menu",
  "condition",
  "capture",
  "record",
  "reminder",
  "end",
] as const;
export type NodeType = (typeof NODE_TYPES)[number];

/** Узлы, ожидающие действия пользователя (выход из цикла — за пользователем). */
export const INPUT_WAITING_TYPES: ReadonlySet<string> = new Set(["question", "capture", "menu"]);

export const BUILTIN_RECORD_TARGETS = ["lead", "booking", "ticket"] as const;
export const BUILTIN_MENU_PROVIDERS = ["booking"] as const;
/** Переменные, которые пишете встроенные menu-source провайдеры (§7.4). */
export const PROVIDER_VARS: Record<string, string[]> = { booking: ["date", "time", "slotUnix"] };

export const SYS_VARS = [
  "sys.user.name",
  "sys.user.id",
  "sys.chat.id",
  "sys.now.date",
  "sys.scenario.id",
];

/** Допустимые ключи верхнего уровня файла (§3.1). */
export const TOP_LEVEL_KEYS = [
  "$schema",
  "schemaVersion",
  "id",
  "name",
  "description",
  "locale",
  "entry",
  "limits",
  "vars",
  "nodes",
  "revision",
];

/** Сценарий — «сырой» объект: any-поля сохраняются как есть (round-trip). */
export interface Scenario {
  [key: string]: unknown;
}

export function byteLength(text: string): number {
  return new TextEncoder().encode(text).length;
}

export interface ParseResult {
  /** Парсенный объект (единый источник истины для редактора). */
  scenario: Scenario | null;
  /** File-level ошибки (E002). Пусто при успешном JSON.parse. */
  errors: string[];
}

export function parseScenario(text: string): ParseResult {
  const errors: string[] = [];
  if (byteLength(text) > MAX_FILE_BYTES) {
    return {
      scenario: null,
      errors: [
        `E002: файл ${byteLength(text)} байт — больше лимита ${MAX_FILE_BYTES} (512 КБ)`,
      ],
    };
  }
  let obj: unknown;
  try {
    obj = JSON.parse(text);
  } catch (e) {
    return { scenario: null, errors: [`E002: некорректный JSON — ${String(e)}`] };
  }
  if (typeof obj !== "object" || obj === null || Array.isArray(obj)) {
    return { scenario: null, errors: ["E002: верхний уровень должен быть JSON-объектом"] };
  }
  return { scenario: obj as Scenario, errors };
}

/** Сериализация: 2 пробела, UTF-8, завершающий newline. Данные не теряются. */
export function serializeScenario(scenario: Scenario): string {
  return JSON.stringify(scenario, null, 2) + "\n";
}

export function nodesOf(scenario: Scenario): any[] {
  const n = scenario.nodes;
  return Array.isArray(n) ? n : [];
}

export function nodeById(scenario: Scenario, id: string): { index: number; node: any } | null {
  const nodes = nodesOf(scenario);
  for (let i = 0; i < nodes.length; i++) {
    if (nodes[i] && typeof nodes[i].id === "string" && nodes[i].id === id) {
      return { index: i, node: nodes[i] };
    }
  }
  return null;
}

/** Задержка ISO-8601 duration в минутах (MVP: W/D/H/m/s; Y/Month не поддерживаются). */
export function isoDurationToMinutes(value: string): number | null {
  const m = value.match(/^P(?:(\d+)W)?(?:(\d+)D)?(?:T(?:(\d+)H)?(?:(\d+)M)?(?:(\d+)S)?)?$/);
  if (!m) return null;
  const [, w, d, h, mi, s] = m;
  if (!w && !d && !h && !mi && !s) return null; // «P» без компонентов
  const minutes =
    (w ? parseInt(w, 10) * 7 * 24 * 60 : 0) +
    (d ? parseInt(d, 10) * 24 * 60 : 0) +
    (h ? parseInt(h, 10) * 60 : 0) +
    (mi ? parseInt(mi, 10) : 0) +
    (s ? parseInt(s, 10) / 60 : 0);
  return Number.isFinite(minutes) ? minutes : null;
}
