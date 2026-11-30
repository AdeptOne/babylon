/**
 * Валидатор сценариев MaxBotKit DSL v1 — коды и правила §8.3 спецификации
 * (docs/scenario-dsl.md). Каждая проблема — «узел → причина»:
 * { code, severity, nodeId, fieldPath, message, hint? } (§8.2).
 *
 * Статический (без рантайма) срез: всё, что редактор обязан показывать.
 * Runtim-коды (W221, W522/W531/W541, W5xx) движком, не редактором.
 */

import {
  BUILTIN_RECORD_TARGETS,
  ID_REGEX,
  MAX_BUTTONS_PER_ROW,
  MAX_FILE_BYTES,
  MAX_NODES,
  MAX_PAYLOAD_BYTES,
  MAX_ROWS,
  MAX_TEXT,
  NODE_TYPES,
  SCHEMA_VERSION_SUPPORTED,
  SYS_VARS,
  TOP_LEVEL_KEYS,
  isoDurationToMinutes,
  nodesOf,
  parseScenario,
  type ParseResult,
  type Scenario,
} from "./model";
import {
  buildIndex,
  createdVariables,
  deadEndCycles,
  hasProvider,
  interpolatedVars,
  knownVariables,
  outgoingRefs,
  reachableFrom,
  suggestClosest,
  worstPayloadBytes,
  type NodeIndex,
} from "./graph";

export interface Issue {
  code: string;
  severity: "error" | "warning";
  /** nodeId узла; null — file-level проблема. */
  nodeId: string | null;
  /** fieldPath внутри узла (или верхнего уровня) для точечной подсветки (R7). */
  fieldPath: string | null;
  /** Человекочитаемое «узел → причина». */
  message: string;
  hint?: string;
}

const err = (
  code: string,
  nodeId: string | null,
  fieldPath: string | null,
  message: string,
  hint?: string,
): Issue => ({ code, severity: "error", nodeId, fieldPath, message, hint });
const warn = (
  code: string,
  nodeId: string | null,
  fieldPath: string | null,
  message: string,
  hint?: string,
): Issue => ({ code, severity: "warning", nodeId, fieldPath, message, hint });

function nodeTitle(scenario: Scenario): string {
  return String(scenario.name ?? scenario.id ?? "сценарий");
}

/** Текстовые поля узла (для лимитов E321 и интерполяции E311/E312). */
function textFields(node: any): Array<{ path: string; value: unknown }> {
  const out: Array<{ path: string; value: unknown }> = [];
  const t = (path: string) => out.push({ path, value: node?.[path] });
  t("text");
  t("retryText");
  t("buttonText");
  if (node?.type === "menu") {
    for (const key of ["rows", "rowsTail"] as const) {
      const rows = node?.[key];
      if (!Array.isArray(rows)) continue;
      rows.forEach((row: any, r: number) => {
        if (!Array.isArray(row)) return;
        row.forEach((btn: any, c: number) => out.push({ path: `${key}[${r}][${c}].text`, value: btn?.text }));
      });
    }
    if (node?.source && typeof node.source === "object") {
      const args = node.source.args;
      if (args && typeof args === "object") {
        for (const [k, v] of Object.entries(args)) out.push({ path: `source.args.${k}`, value: v });
      }
    }
  }
  if (node?.type === "record" && node.fields && typeof node.fields === "object") {
    for (const [k, v] of Object.entries<any>(node.fields)) out.push({ path: `fields.${k}`, value: v });
  }
  if (node?.type === "condition" && Array.isArray(node.branches)) {
    node.branches.forEach((b: any, i: number) => {
      if (b?.when && typeof b.when.value === "string") {
        out.push({ path: `branches[${i}].when.value`, value: b.when.value });
      }
    });
  }
  return out;
}

export function validateParsed(scenario: Scenario): Issue[] {
  const issues: Issue[] = [];
  const nodes = nodesOf(scenario);
  const index = buildIndex(scenario);
  const ids = [...index.byId.keys()];

  // ---------- file-level ----------
  const sv = scenario.schemaVersion;
  if (sv === undefined || sv === null) {
    issues.push(err("E001", null, "schemaVersion", "нет поля schemaVersion"));
  } else if (typeof sv !== "number" || !Number.isInteger(sv) || sv < 1) {
    issues.push(err("E001", null, "schemaVersion", `schemaVersion должен быть целым ≥ 1, задано ${JSON.stringify(sv)}`));
  } else if (sv > SCHEMA_VERSION_SUPPORTED) {
    issues.push(
      err(
        "E001",
        null,
        "schemaVersion",
        `schemaVersion ${sv} выше возможностей движка (${SCHEMA_VERSION_SUPPORTED}) — сценарий не загрузится`,
        "Снизьте до " + SCHEMA_VERSION_SUPPORTED + " или дождитесь нового движка",
      ),
    );
  }

  if (nodes.length > MAX_NODES) {
    issues.push(err("E004", null, "nodes", `узлов ${nodes.length} — больше лимита ${MAX_NODES}`));
  }

  const scenarioId = typeof scenario.id === "string" ? scenario.id : "";
  if (!scenarioId) {
    issues.push(err("E020", null, "id", "нет id сценария"));
  } else if (!ID_REGEX.test(scenarioId)) {
    issues.push(
      err("E020", null, "id", `id сценария «${scenarioId}» нарушает формат ${ID_REGEX.source}`, "строчные латинские, цифры, _ и -, до 64 символов, без «:»"),
    );
  }

  for (const key of Object.keys(scenario)) {
    if (!TOP_LEVEL_KEYS.includes(key)) {
      issues.push(err("E010", null, key, `неизвестное поле верхнего уровня «${key}»`));
    }
  }

  // vars: только примитивы/null (E313)
  const vars = scenario.vars;
  if (vars !== undefined && vars !== null) {
    if (typeof vars !== "object" || Array.isArray(vars)) {
      issues.push(err("E022", null, "vars", "vars должен быть объектом map<string, примитив|null>"));
    } else {
      for (const [k, v] of Object.entries<any>(vars)) {
        if (v !== null && (typeof v === "object")) {
          issues.push(err("E313", null, `vars.${k}`, `в vars значение «${k}» — объект; допустимы только примитивы/null`));
        }
      }
    }
  }

  // entry / start
  const entry = typeof scenario.entry === "string" ? scenario.entry : null;
  if (!entry) {
    issues.push(err("E112", null, "entry", "нет entry (точки входа)"));
  } else if (!index.byId.has(entry)) {
    issues.push(err("E112", null, "entry", `entry указывает на несуществующий узел «${entry}»`, hintClosest(entry, ids)));
  } else if (index.byId.get(entry)!.node.type !== "start") {
    issues.push(
      err("E112", entry, "entry", `entry «${entry}» не является узлом type "start" (это ${index.byId.get(entry)!.node.type})`),
    );
  }
  const starts = nodes.filter((n) => n?.type === "start");
  if (starts.length !== 1) {
    issues.push(
      err("E113", null, "nodes", `узлов type "start": ${starts.length} (должен быть ровно 1)`),
    );
  }

  // ---------- per-node ----------
  const known = knownVariables(scenario);
  const created = createdVariables(scenario);

  nodes.forEach((node, i) => {
    if (node === null || typeof node !== "object" || Array.isArray(node)) {
      issues.push(err("E022", null, `nodes[${i}]`, `nodes[${i}] не объект`));
      return;
    }
    const nid = typeof node.id === "string" ? node.id : "";
    const np = (field: string): string | null => (nid ? `nodes[${i}].${field}` : null);
    const nidMsg = nid ? `узел «${nid}»` : `nodes[${i}] (нет id)`;

    if (!nid) {
      issues.push(err("E021", null, np("id"), `узел nodes[${i}] без id`));
    } else if (!ID_REGEX.test(nid)) {
      issues.push(err("E021", nid, np("id"), `${nidMsg}: id нарушает формат ${ID_REGEX.source}`, "строчные латинские, цифры, _ и -, до 64 символов, без «:»"));
    }
    if (index.counts.get(nid) !== undefined && index.counts.get(nid)! > 1) {
      issues.push(err("E021", nid || null, np("id"), `${nidMsg}: дубликат id (узлов с таким id: ${index.counts.get(nid)})`));
    }

    const type = node.type;
    const typeOk = typeof type === "string" && (NODE_TYPES as readonly string[]).includes(type);
    if (type === undefined || type === null) {
      issues.push(err("E101", nid || null, np("type"), `${nidMsg}: нет type`));
    } else if (!typeOk) {
      issues.push(
        err("E101", nid || null, np("type"), `${nidMsg}: неизвестный type «${type}»`, `допустимо: ${NODE_TYPES.join(", ")}`),
      );
    }
    if (!typeOk) return; // дальнейшие проверки осмысленны только для известного типа

    // ссылки в никуда (E111)
    for (const ref of outgoingRefs(node)) {
      if (!index.byId.has(ref.target)) {
        issues.push(
          err(
            "E111",
            nid || null,
            np(ref.path),
            `${nidMsg}: поле ${ref.path} ведёт на несуществующий узел «${ref.target}»`,
            hintClosest(ref.target, ids) ?? "добавьте узел или исправьте ссылку",
          ),
        );
      }
    }

    // end: без исходящих ссылок (E161)
    if (type === "end") {
      const refs = outgoingRefs(node).filter((r) => index.byId.has(r.target) || r.target);
      for (const ref of refs) {
        issues.push(err("E161", nid || null, np(ref.path), `${nidMsg}: у узла "end" не может быть исходящей ссылки ${ref.path} → «${ref.target}»`));
      }
    }

    // condition (E131/E132)
    if (type === "condition") {
      const branches = node.branches;
      if (!Array.isArray(branches) || branches.length === 0) {
        issues.push(err("E131", nid || null, np("branches"), `${nidMsg}: branches пуст — условие без веток`));
      } else {
        branches.forEach((b: any, bi: number) => {
          if (!b || typeof b !== "object") {
            issues.push(err("E022", nid || null, np(`branches[${bi}]`), `${nidMsg}: branches[${bi}] не объект`));
            return;
          }
          if (!b.when || typeof b.when.var !== "string" || typeof b.when.op !== "string") {
            issues.push(err("E022", nid || null, np(`branches[${bi}].when`), `${nidMsg}: branches[${bi}].when требует var и op`));
          }
          if (typeof b.goto !== "string" || !b.goto) {
            issues.push(err("E022", nid || null, np(`branches[${bi}].goto`), `${nidMsg}: branches[${bi}] без goto`));
          }
        });
      }
      if (typeof node.else !== "string" || !node.else) {
        issues.push(err("E132", nid || null, np("else"), `${nidMsg}: condition без else (обязателен — куда пойти, если ни одна ветка не сработала)`));
      }
    }

    // menu (E331, E171)
    if (type === "menu") {
      const rows = Array.isArray(node.rows) ? node.rows : [];
      if (rows.length > MAX_ROWS) {
        issues.push(err("E331", nid || null, np("rows"), `${nidMsg}: рядов ${rows.length} — больше лимита ${MAX_ROWS}`));
      }
      rows.forEach((row: any, r: number) => {
        if (Array.isArray(row) && row.length > MAX_BUTTONS_PER_ROW) {
          issues.push(err("E331", nid || null, np(`rows[${r}]`), `${nidMsg}: в ряду ${r + 1} кнопок ${row.length} — больше лимита ${MAX_BUTTONS_PER_ROW}`));
        }
      });
      if (node.source && (typeof node.source !== "object" || !node.source)) {
        issues.push(err("E022", nid || null, np("source"), `${nidMsg}: source должен быть объектом`));
      } else if (node.source && typeof node.source === "object") {
        if (typeof node.source.provider !== "string") {
          issues.push(err("E022", nid || null, np("source.provider"), `${nidMsg}: source без provider`));
        }
        if (!node.onSelect || typeof node.onSelect !== "string") {
          issues.push(err("E171", nid || null, np("onSelect"), `${nidMsg}: menu с source требует onSelect (куда идти с динамической кнопки)`));
        }
      }
      // кнопки: goto обязателен в v1 (§7.4), save.value — примитив (E313)
      for (const key of ["rows", "rowsTail"] as const) {
        const rowsK = node[key];
        if (!Array.isArray(rowsK)) continue;
        rowsK.forEach((row: any, r: number) => {
          if (!Array.isArray(row)) return;
          row.forEach((btn: any, c: number) => {
            if (btn && typeof btn === "object") {
              if (typeof btn.goto !== "string" || !btn.goto) {
                issues.push(err("E022", nid || null, np(`${key}[${r}][${c}].goto`), `${nidMsg}: кнопка «${btn?.text ?? `?`}» без goto — в v1 у кнопки menu обязателен переход`, "ссылки/geo-кнопки — отложено (§13)"));
              }
              const save = btn.save;
              if (save && typeof save === "object") {
                if (typeof save.value === "object" && save.value !== null) {
                  issues.push(err("E313", nid || null, np(`${key}[${r}][${c}].save.value`), `${nidMsg}: значение save в кнопке — объект; допустимы примитивы/null`));
                }
              }
            }
          });
        });
      }
    }

    // record (E141)
    if (type === "record") {
      const target = node.target;
      if (typeof target !== "string" || !target) {
        issues.push(err("E022", nid || null, np("target"), `${nidMsg}: record без target`));
      } else if (!(BUILTIN_RECORD_TARGETS as readonly string[]).includes(target)) {
        issues.push(
          err("E141", nid || null, np("target"), `${nidMsg}: record.target «${target}» не зарегистрирован`, `встроенные: ${BUILTIN_RECORD_TARGETS.join(", ")}`),
        );
      }
      const fields = node.fields;
      if (fields && typeof fields === "object" && !Array.isArray(fields)) {
        for (const [k, v] of Object.entries<any>(fields)) {
          if (v !== null && typeof v === "object") {
            issues.push(err("E313", nid || null, np(`fields.${k}`), `${nidMsg}: record.fields.${k} — объект; допустимы примитивы/null`));
          }
        }
      }
    }

    // reminder (E151/E152)
    if (type === "reminder") {
      const hasAt = node.at && typeof node.at === "object" && typeof node.at.var === "string" && node.at.var;
      const hasDelay = typeof node.delay === "string" && node.delay.length > 0;
      if (hasAt && hasDelay) {
        issues.push(err("E151", nid || null, np("at"), `${nidMsg}: заданы и at, и delay — источник времени ровно один`));
      } else if (!hasAt && !hasDelay) {
        issues.push(err("E151", nid || null, np("at"), `${nidMsg}: нет источника времени — укажите at {var} или delay (ISO-8601)`));
      }
      if (hasDelay) {
        const minutes = isoDurationToMinutes(node.delay);
        if (minutes === null) {
          issues.push(err("E152", nid || null, np("delay"), `${nidMsg}: delay «${node.delay}» — не ISO-8601 duration (P…D…T…H…M…S)`));
        } else if (minutes < 1 || minutes > 30 * 24 * 60) {
          issues.push(err("E152", nid || null, np("delay"), `${nidMsg}: delay ${node.delay} вне диапазона [1 минута; 30 суток]`));
        }
      }
    }

    // capture
    if (type === "capture" && node.kind !== undefined && node.kind !== "contact") {
      issues.push(err("E022", nid || null, np("kind"), `${nidMsg}: capture.kind v1 поддерживает только "contact"`));
    }

    // тексты: лимит (E321)
    for (const { path, value } of textFields(node)) {
      if (typeof value === "string" && value.length > MAX_TEXT) {
        issues.push(err("E321", nid || null, np(path), `${nidMsg}: ${path} — ${value.length} символов, лимит ${MAX_TEXT}`));
      }
    }
  });

  // ---------- безвыходные циклы (E122) ----------
  for (const cycle of deadEndCycles(scenario)) {
    const label = cycle.map((id) => `«${id}»`).join(" → ");
    const first = cycle[0];
    const node = index.byId.get(first)?.node;
    issues.push(
      err(
        "E122",
        first,
        null,
        `безвыходный цикл без участия пользователя: ${label} (типы: ${[...new Set(cycle.map((c) => index.byId.get(c)!.node.type))].join(", ")} — ни один узел не ждёт кнопки/ответа)`,
        "добавьте в цикл узел question/capture/menu или выход-ссылку",
      ),
    );
    void node;
  }

  // ---------- недостижимые (W121) ----------
  if (entry && index.byId.has(entry)) {
    const reachable = reachableFrom(scenario, entry);
    for (const id of ids) {
      if (id === entry) continue;
      if (!reachable.has(id)) {
        issues.push(
          warn("W121", id, null, `узел «${id}» недостижим от ${entryMsg(entry, scenario)} — нарисуйте вход или удалите`, "в движке strict-режим это E121 (ошибка)"),
        );
      }
    }
  }

  // ---------- переменные (E311/E312) ----------
  const isKnownVar = (name: string): boolean => {
    if (known.has(name)) return true;
    // «<createdVar>.<член>» — вычисляемые поля sink'ов (§7.7: {{recordId.remindAtUnix}})
    for (const c of created) if (name.startsWith(c + ".")) return true;
    return false;
  };
  for (const node of nodes) {
    if (!node || typeof node !== "object") continue;
    const nid = typeof node.id === "string" ? node.id : null;
    const nodesPath = (f: string): string | null => {
      const i2 = nodes.indexOf(node);
      return `nodes[${i2}].${f}`;
    };
    for (const { path, value } of textFields(node)) {
      for (const name of interpolatedVars(value)) {
        if (name.startsWith("sys.") && !SYS_VARS.includes(name)) {
          issues.push(err("E311", nid, nodesPath(path), `узел «${nid}»: системная переменная «${name}» не существует (v1: ${SYS_VARS.join(", ")})`));
          continue;
        }
        if (isKnownVar(name)) continue;
        const similar = suggestClosest(name, [...known], 3);
        issues.push(
          err(
            "E312",
            nid,
            nodesPath(path),
            `узел «${nid}»: переменная «${name}» в ${path} не создаётся ни одним saveTo/save/saveAs и не заявлена в vars`,
            similar ? `возможно, имелось в виду «${similar}»` : "добавьте saveTo/save/saveAs (question, menu-кнопки, record) или объявите в vars",
          ),
        );
      }
    }
  }

  // ---------- payload (E341) ----------
  if (scenarioId && ID_REGEX.test(scenarioId)) {
    for (const id of ids) {
      const bytes = worstPayloadBytes(scenarioId, id);
      if (bytes > MAX_PAYLOAD_BYTES) {
        issues.push(err("E341", id, null, `узел «${id}»: payload кнопки ${bytes} байт — больше лимита ${MAX_PAYLOAD_BYTES}`));
      }
    }
  }

  return issues;
}

function entryMsg(entry: string, scenario: Scenario): string {
  void scenario;
  return `start/entry «${entry}»`;
}

function hintClosest(id: string, ids: string[]): string | undefined {
  const s = suggestClosest(id, ids);
  return s ? `есть узел «${s}» — возможно, имелся в виду он` : undefined;
}

export interface ValidateResult {
  issues: Issue[];
  /** File-level ошибки парсинга (E002). */
  parseErrors: string[];
  scenario: Scenario | null;
  errors: number;
  warnings: number;
}

export function validateScenario(text: string): ValidateResult {
  const { scenario, errors: parseErrors }: ParseResult = parseScenario(text);
  let issues: Issue[] = [];
  if (scenario) {
    issues = validateParsed(scenario);
  } else if (parseErrors.length > 0) {
    issues = parseErrors.map((m) => err("E002", null, null, m));
  }
  return {
    issues,
    parseErrors,
    scenario,
    errors: issues.filter((i) => i.severity === "error").length,
    warnings: issues.filter((i) => i.severity === "warning").length,
  };
}

export { byteLength } from "./model";
