/**
 * Топология графа сценария: исходящие ссылки узлов, достижимость,
 * безвыходные циклы, анализ переменных, подсказки по похожим id.
 * Спецификация: docs/scenario-dsl.md (§4 переменные, §5 граф, §7 узлы).
 */

import {
  INPUT_WAITING_TYPES,
  PROVIDER_VARS,
  SYS_VARS,
  nodesOf,
  type Scenario,
} from "./model";

/** Одна исходящая ссылка узла: поле (fieldPath внутри узла) → целевой id. */
export interface OutgoingRef {
  /** Путь поля в узле: next | onFail | else | branches[0].goto | rows[1][2].goto | ... */
  path: string;
  target: string;
  /** Короткая подпись для рендера ребра (текст кнопки и т.п.). */
  label?: string;
}

function str(v: unknown): string | null {
  return typeof v === "string" && v.length > 0 ? v : null;
}

/** Все исходящие ссылки узла любого типа (§3.3: ссылки только в next/goto/else/onFail/onTimeout/onSkip
 * + редакторные onSelect/onEmpty/then из §7.4/§7.8; у capture успешный переход —
 * канон `next` с алиасом `success`, §7.6/т23). */
export function outgoingRefs(node: any): OutgoingRef[] {
  const refs: OutgoingRef[] = [];
  const push = (path: string, target: unknown, label?: string) => {
    const t = str(target);
    if (t !== null) refs.push({ path, target: t, label });
  };
  const t = node?.type;

  for (const field of ["next", "success", "onFail", "onTimeout", "onSkip", "onSelect", "onEmpty", "then"]) {
    push(field, node?.[field]);
  }
  if (t === "condition") {
    push("else", node?.else);
    const branches = Array.isArray(node?.branches) ? node.branches : [];
    branches.forEach((b: any, i: number) => push(`branches[${i}].goto`, b?.goto));
  }
  const buttonRows = (key: "rows" | "rowsTail"): any[] =>
    key === "rowsTail" ? node?.rowsTail ?? [] : node?.rows ?? [];
  if (t === "menu") {
    for (const key of ["rows", "rowsTail"] as const) {
      const rows = buttonRows(key);
      if (!Array.isArray(rows)) continue;
      rows.forEach((row: any, r: number) => {
        if (!Array.isArray(row)) return;
        row.forEach((btn: any, c: number) =>
          push(`${key}[${r}][${c}].goto`, btn?.goto, str(btn?.text) ?? undefined),
        );
      });
    }
  }
  return refs;
}

export interface NodeIndex {
  /** id → { index в nodes[], node }. При дубликатах — первый вхождение. */
  byId: Map<string, { index: number; node: any }>;
  /** id → количество узлов с таким id. */
  counts: Map<string, number>;
}

export function buildIndex(scenario: Scenario): NodeIndex {
  const byId = new Map<string, { index: number; node: any }>();
  const counts = new Map<string, number>();
  const nodes = nodesOf(scenario);
  nodes.forEach((node, index) => {
    const id = str(node?.id);
    if (id === null) return;
    counts.set(id, (counts.get(id) ?? 0) + 1);
    if (!byId.has(id)) byId.set(id, { index, node });
  });
  return { byId, counts };
}

/** Множество id, достижимых от entry по всем исходящим ссылкам (DFS). */
export function reachableFrom(scenario: Scenario, entryId: string): Set<string> {
  const index = buildIndex(scenario);
  const seen = new Set<string>();
  const stack = [entryId];
  while (stack.length > 0) {
    const id = stack.pop() as string;
    if (seen.has(id)) continue;
    seen.add(id);
    const entry = index.byId.get(id);
    if (!entry) continue;
    for (const ref of outgoingRefs(entry.node)) {
      if (!seen.has(ref.target)) stack.push(ref.target);
    }
  }
  return seen;
}

/**
 * Безвыходные циклы (§8.3 E122): strongly-связанные компоненты, где ни один
 * узел не ждёт действия пользователя (question/capture/menu) и нет end.
 * Возвращает списки id по одному на цикл.
 */
export function deadEndCycles(scenario: Scenario): string[][] {
  const index = buildIndex(scenario);
  const ids = [...index.byId.keys()];
  // adjacency: id → outgoing ids
  const adj = new Map<string, string[]>();
  for (const id of ids) {
    const node = index.byId.get(id)!.node;
    adj.set(id, outgoingRefs(node).map((r) => r.target).filter((t) => index.byId.has(t)));
  }

  // Итеративный Tarjan (SCC).
  const n = ids.length;
  const pos = new Map<string, number>();
  ids.forEach((id, i) => pos.set(id, i));
  const indices = new Map<string, number>();
  const low = new Map<string, number>();
  const onStack = new Set<string>();
  const stack: string[] = [];
  let counter = 0;
  const sccs: string[][] = [];

  const strongconnect = (root: string) => {
    const work: Array<[string, number]> = [[root, 0]];
    while (work.length > 0) {
      const frame = work[work.length - 1];
      const [v, ai] = frame;
      if (ai === 0) {
        indices.set(v, counter);
        low.set(v, counter);
        counter++;
        stack.push(v);
        onStack.add(v);
      }
      const neighbors = adj.get(v) ?? [];
      let descended = false;
      for (let i = ai; i < neighbors.length; i++) {
        const w = neighbors[i];
        frame[1] = i + 1;
        if (!indices.has(w)) {
          work.push([w, 0]);
          descended = true;
          break;
        }
        if (onStack.has(w) && (low.get(w) as number) < (low.get(v) as number)) {
          low.set(v, low.get(w) as number);
        }
      }
      if (descended) continue;
      // завершаем v
      work.pop();
      if (work.length > 0) {
        const parent = work[work.length - 1][0];
        if ((low.get(v) as number) < (low.get(parent) as number)) low.set(parent, low.get(v) as number);
      }
      if (low.get(v) === indices.get(v)) {
        const scc: string[] = [];
        let w: string;
        do {
          w = stack.pop() as string;
          onStack.delete(w);
          scc.push(w);
        } while (w !== v);
        sccs.push(scc);
      }
    }
  };

  for (const id of ids) {
    if (!indices.has(id)) strongconnect(id);
  }

  const result: string[][] = [];
  for (const scc of sccs) {
    const isCycle = scc.length > 1 || (adj.get(scc[0]) ?? []).includes(scc[0]);
    if (!isCycle) continue;
    const hasExit = scc.some((id) => {
      const node = index.byId.get(id)!.node;
      return INPUT_WAITING_TYPES.has(node.type) || node.type === "end";
    });
    if (!hasExit) result.push(scc);
  }
  return result;
}

/** Переменные, которые создаёт сценарий (§4): saveTo узлов, save кнопок, saveAs. */
export function createdVariables(scenario: Scenario): Set<string> {
  const created = new Set<string>();
  for (const node of nodesOf(scenario)) {
    if (!node || typeof node !== "object") continue;
    if (typeof node.saveTo === "string" && node.saveTo) created.add(node.saveTo);
    if (node.saveTo && typeof node.saveTo === "object") {
      for (const v of Object.values(node.saveTo)) if (typeof v === "string" && v) created.add(v);
    }
    if (typeof node.saveAs === "string" && node.saveAs) created.add(node.saveAs);
    if (node.type === "menu") {
      for (const key of ["rows", "rowsTail"] as const) {
        const rows = node[key];
        if (!Array.isArray(rows)) continue;
        for (const row of rows) {
          if (!Array.isArray(row)) continue;
          for (const btn of row) {
            if (btn?.save && typeof btn.save.var === "string" && btn.save.var) {
              created.add(btn.save.var);
            }
          }
        }
      }
    }
  }
  return created;
}

/** Есть ли в сценарии menu с source.provider = X (для provider-переменных). */
export function hasProvider(scenario: Scenario, provider: string): boolean {
  return nodesOf(scenario).some(
    (n) => n?.type === "menu" && n?.source && n.source.provider === provider,
  );
}

/** Известные переменные валидатора: vars сценария + sys.* + создаваемые + provider-переменные. */
export function knownVariables(scenario: Scenario): Set<string> {
  const known = new Set<string>(SYS_VARS);
  const vars = scenario.vars;
  if (vars && typeof vars === "object" && !Array.isArray(vars)) {
    for (const k of Object.keys(vars)) known.add(k);
  }
  for (const v of createdVariables(scenario)) known.add(v);
  for (const [provider, names] of Object.entries(PROVIDER_VARS)) {
    if (hasProvider(scenario, provider)) for (const name of names) known.add(name);
  }
  return known;
}

const VAR_RE = /\{\{\s*([A-Za-z_][\w.]*)\s*\}\}/g;

/** Все {{имена}} в строке (интерполяция §4). */
export function interpolatedVars(text: unknown): string[] {
  if (typeof text !== "string") return [];
  const out: string[] = [];
  for (const m of text.matchAll(VAR_RE)) out.push(m[1]);
  return out;
}

/** Levenshtein (классический, O(ab)). */
export function levenshtein(a: string, b: string): number {
  if (a === b) return 0;
  if (a.length === 0) return b.length;
  if (b.length === 0) return a.length;
  let prev = new Array(b.length + 1).fill(0).map((_, i) => i);
  for (let i = 1; i <= a.length; i++) {
    const cur = [i];
    for (let j = 1; j <= b.length; j++) {
      cur[j] = Math.min(
        prev[j] + 1,
        cur[j - 1] + 1,
        prev[j - 1] + (a[i - 1] === b[j - 1] ? 0 : 1),
      );
    }
    prev = cur;
  }
  return prev[b.length];
}

/**
 * Подсказка: наиболее похожий существующий id.
 * 1) глобальное расстояние Левенштейна ≤ maxDist;
 * 2) токен-уровень: id похоже на токен кандидата по «-»/»_» (≤ 2)
 *    или один содержит другой — ловит опечатки вида «slotz» → «choose-slot».
 */
export function suggestClosest(id: string, candidates: Iterable<string>, maxDist = 3): string | null {
  let best: string | null = null;
  let bestDist = maxDist + 1;
  for (const c of candidates) {
    if (c === id) continue;
    const d = levenshtein(id, c);
    if (d < bestDist) {
      bestDist = d;
      best = c;
    }
  }
  if (best !== null) return best;

  let bestTokDist = 3;
  let bestTok: string | null = null;
  for (const c of candidates) {
    if (c === id) continue;
    for (const tok of c.split(/[-_]/)) {
      if (tok.length < 3) continue;
      const d = levenshtein(id, tok);
      if (d <= 2 || tok.includes(id) || id.includes(tok)) {
        const score = d;
        if (score < bestTokDist || (score === bestTokDist && bestTok !== null && tok.length > id.length - 1 && bestTok.length < tok.length)) {
          bestTokDist = score;
          bestTok = c;
        }
      }
    }
  }
  return bestTok;
}

/**
 * Худший случай длины payload кнопки для узла (§6.1):
 * sb1:<scenarioId>:<hash8>:<nodeId>:r30c7
 */
export function worstPayloadBytes(scenarioId: string, nodeId: string): number {
  return `sb1:${scenarioId}:00000000:${nodeId}:r30c7`.length;
}
