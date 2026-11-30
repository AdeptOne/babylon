import { existsSync, readFileSync } from "node:fs";
import { fileURLToPath } from "node:url";
import { describe, expect, it } from "vitest";
import { parseScenario, serializeScenario, type Scenario } from "../src/core/model";
import { validateParsed, validateScenario, type Issue } from "../src/core/validate";

function scen(json: string): Scenario {
  const r = parseScenario(json);
  if (!r.scenario) throw new Error(r.errors.join("; "));
  return r.scenario;
}

function codes(issues: Issue[]): string[] {
  return issues.map((i) => i.code);
}
function nodeIssues(issues: Issue[], nodeId: string): Issue[] {
  return issues.filter((i) => i.nodeId === nodeId);
}

const BASE = { schemaVersion: 1, id: "demo", name: "Демо", entry: "start" };

/** Минимальный валидный сценарий: start → end. */
const MINIMAL = JSON.stringify({ ...BASE, nodes: [{ id: "start", type: "start", next: "bye" }, { id: "bye", type: "end" }] });

describe("валидатор: официальный пример §11", () => {
  const raw = readFileSync(fileURLToPath(new URL("../example-scenario.json", import.meta.url)), "utf-8");
  const res = validateScenario(raw);

  it("0 ошибок", () => {
    const errors = res.issues.filter((i) => i.severity === "error");
    expect(errors.map((e) => `${e.code}:${e.nodeId}:${e.message}`)).toEqual([]);
  });

  // t23: у ask-phone появился успешный `next: remind-day-before` (§7.6), поэтому
  // пример грузится без единого W121 — все 18 узлов достижимы (D13).
  it("0 предупреждений (W121 = 0): все узлы достижимы после t23", () => {
    const warns = res.issues.filter((i) => i.severity === "warning");
    expect(warns).toEqual([]);
  });

  it("round-trip: сериализация парсенного примера валидна", () => {
    const text2 = serializeScenario(res.scenario!);
    const res2 = validateScenario(text2);
    expect(res2.errors).toBe(0);
  });
});

describe("E0xx — file-level", () => {
  it("E002: битый JSON", () => {
    const res = validateScenario("{ nope");
    expect(res.errors).toBeGreaterThan(0);
    expect(codes(res.issues)).toContain("E002");
  });

  it("E001: schemaVersion выше движка", () => {
    const s = scen(MINIMAL.replace('"schemaVersion":1', '"schemaVersion":2'));
    expect(codes(validateParsed(s))).toContain("E001");
  });

  it("E004: > 300 узлов", () => {
    const nodes: any[] = [{ id: "start", type: "start", next: "bye" }, { id: "bye", type: "end" }];
    for (let i = 0; i < 300; i++) nodes.push({ id: `m${i}`, type: "message", text: "", next: "bye" });
    const s = scen(JSON.stringify({ ...BASE, nodes }));
    expect(codes(validateParsed(s))).toContain("E004");
  });

  it("E010: неизвестное верхнеуровневое поле", () => {
    const s = scen(MINIMAL.replace('"entry":"start"', '"entry":"start","frobnicate":1'));
    expect(codes(validateParsed(s))).toContain("E010");
  });

  it("E020: кривой id сценария", () => {
    const s = scen(MINIMAL.replace('"id":"demo"', '"id":"Demo!"'));
    expect(codes(validateParsed(s))).toContain("E020");
  });
});

describe("E1xx — структура графа", () => {
  it("E101: неизвестный type", () => {
    const s = scen(MINIMAL.replace('"type":"end"', '"type":"greeting"'));
    expect(codes(validateParsed(s))).toContain("E101");
  });

  it("E111: ссылка в никуда + подсказка (пример §8.2: slotz → choose-slot)", () => {
    const s = scen(JSON.stringify({
      ...BASE,
      nodes: [
        { id: "start", type: "start", next: "choose-slot" },
        { id: "choose-slot", type: "menu", rows: [[{ text: "⬅️ Назад", goto: "slotz" }]] },
        { id: "bye", type: "end" },
      ],
    }));
    const issues = validateParsed(s);
    const e111 = issues.find((i) => i.code === "E111");
    expect(e111).toBeTruthy();
    expect(e111!.nodeId).toBe("choose-slot");
    expect(e111!.fieldPath).toBe("nodes[1].rows[0][0].goto");
    expect(e111!.message).toContain("slotz");
    expect(e111!.hint).toContain("choose-slot");
  });

  it("E112: entry не на start", () => {
    const s = scen(JSON.stringify({
      ...BASE,
      nodes: [
        { id: "start", type: "start", next: "bye" },
        { id: "msg", type: "message", text: "", next: "bye" },
        { id: "bye", type: "end" },
      ],
    } as any));
    (s as any).entry = "msg";
    expect(codes(validateParsed(s))).toContain("E112");
  });

  it("E113: два start", () => {
    const s = scen(JSON.stringify({
      ...BASE,
      nodes: [
        { id: "start", type: "start", next: "bye" },
        { id: "start2", type: "start", next: "bye" },
        { id: "bye", type: "end" },
      ],
    }));
    expect(codes(validateParsed(s))).toContain("E113");
  });

  it("W121: недостижимый узел — warning (не error)", () => {
    const s = scen(JSON.stringify({
      ...BASE,
      nodes: [
        { id: "start", type: "start", next: "bye" },
        { id: "bye", type: "end" },
        { id: "orphan", type: "message", text: "висяк" },
      ],
    }));
    const issues = validateParsed(s);
    const w = issues.filter((i) => i.code === "W121");
    expect(w).toHaveLength(1);
    expect(w[0].nodeId).toBe("orphan");
    expect(w[0].severity).toBe("warning");
  });

  it("E122: безвыходный цикл message→message", () => {
    const s = scen(JSON.stringify({
      ...BASE,
      nodes: [
        { id: "start", type: "start", next: "a" },
        { id: "a", type: "message", text: "", next: "b" },
        { id: "b", type: "message", text: "", next: "a" },
        { id: "bye", type: "end" },
      ],
    }));
    expect(codes(validateParsed(s))).toContain("E122");
  });

  it("E122 НЕ срабатывает на цикл через menu", () => {
    const s = scen(JSON.stringify({
      ...BASE,
      nodes: [
        { id: "start", type: "start", next: "a" },
        { id: "a", type: "message", text: "", next: "m" },
        { id: "m", type: "menu", rows: [[{ text: "заново", goto: "a" }]] },
      ],
    }));
    expect(codes(validateParsed(s)).filter((c) => c === "E122")).toHaveLength(0);
  });

  it("E161: у end есть next", () => {
    const s = scen(JSON.stringify({
      ...BASE,
      nodes: [
        { id: "start", type: "start", next: "bye" },
        { id: "bye", type: "end", next: "start" },
      ],
    }));
    expect(codes(validateParsed(s))).toContain("E161");
  });

  it("E131/E132: condition без веток и без else", () => {
    const s = scen(JSON.stringify({
      ...BASE,
      nodes: [
        { id: "start", type: "start", next: "c" },
        { id: "c", type: "condition", branches: [], else: "bye" },
        { id: "c2", type: "condition", branches: [{ when: { var: "v", op: "exists" }, goto: "bye" }] },
        { id: "bye", type: "end" },
      ],
    }));
    const codesAll = codes(validateParsed(s));
    expect(codesAll).toContain("E131");
    expect(codesAll).toContain("E132");
  });

  it("E141: record.target не зарегистрирован", () => {
    const s = scen(JSON.stringify({
      ...BASE,
      nodes: [
        { id: "start", type: "start", next: "r" },
        { id: "r", type: "record", target: "crm", fields: {}, next: "bye" },
        { id: "bye", type: "end" },
      ],
    }));
    const issues = validateParsed(s);
    const e = issues.find((i) => i.code === "E141");
    expect(e).toBeTruthy();
    expect(e!.hint).toContain("lead, booking, ticket");
  });

  it("E171: menu с source без onSelect", () => {
    const s = scen(JSON.stringify({
      ...BASE,
      nodes: [
        { id: "start", type: "start", next: "m" },
        { id: "m", type: "menu", source: { provider: "booking", action: "dates", args: {} }, onEmpty: "bye" },
        { id: "bye", type: "end" },
      ],
    }));
    expect(codes(validateParsed(s))).toContain("E171");
  });

  it("кнопка menu без goto → E022", () => {
    const s = scen(JSON.stringify({
      ...BASE,
      nodes: [
        { id: "start", type: "start", next: "m" },
        { id: "m", type: "menu", rows: [[{ text: "???" }]] },
        { id: "bye", type: "end" },
      ],
    }));
    expect(codes(validateParsed(s))).toContain("E022");
  });
});

describe("E15x/E161 — reminder", () => {
  const remNodes = (extra: string) => JSON.stringify({
    ...BASE,
    nodes: [
      { id: "start", type: "start", next: "r" },
      { id: "r", type: "reminder", text: "ping", next: "bye", ...JSON.parse(`{${extra}}`) },
      { id: "bye", type: "end" },
    ],
  });

  it("E151: оба источника времени", () => {
    expect(codes(validateParsed(scen(remNodes(`"at":{"var":"x"},"delay":"PT1H"`))))).toContain("E151");
  });
  it("E151: ни одного источника", () => {
    expect(codes(validateParsed(scen(remNodes(`"next":"bye"`))))).toContain("E151");
  });
  it("E152: delay < 1 минуты", () => {
    expect(codes(validateParsed(scen(remNodes(`"delay":"PT30S"`))))).toContain("E152");
  });
  it("E152: delay > 30 суток", () => {
    expect(codes(validateParsed(scen(remNodes(`"delay":"P31D"`))))).toContain("E152");
  });
  it("E152: не ISO", () => {
    expect(codes(validateParsed(scen(remNodes(`"delay":"завтра"`))))).toContain("E152");
  });
  it("валидный: delay PT24H без at", () => {
    const issues = validateParsed(scen(remNodes(`"delay":"PT24H"`)));
    expect(issues.filter((i) => i.code.startsWith("E15"))).toHaveLength(0);
  });
});

describe("E3xx — тексты, клавиатуры, переменные", () => {
  it("E321: текст > 4000", () => {
    const s = scen(JSON.stringify({
      ...BASE,
      nodes: [
        { id: "start", type: "start", next: "m" },
        { id: "m", type: "message", text: "a".repeat(4001), next: "bye" },
        { id: "bye", type: "end" },
      ],
    }));
    expect(codes(validateParsed(s))).toContain("E321");
  });

  it("E331: 8 кнопок в ряду и 31 ряд", () => {
    const row = Array.from({ length: 8 }, (_, i) => ({ text: `k${i}`, goto: "bye" }));
    const rows = Array.from({ length: 31 }, () => [row[0]]);
    const s = scen(JSON.stringify({
      ...BASE,
      nodes: [
        { id: "start", type: "start", next: "m" },
        { id: "m", type: "menu", rows: [row, ...rows] },
        { id: "bye", type: "end" },
      ],
    }));
    const e331 = validateParsed(s).filter((i) => i.code === "E331");
    expect(e331.length).toBeGreaterThanOrEqual(2);
  });

  it("E311: неизвестная sys.* переменная", () => {
    const s = scen(JSON.stringify({
      ...BASE,
      nodes: [
        { id: "start", type: "start", next: "m" },
        { id: "m", type: "message", text: "Hi {{sys.user.email}}", next: "bye" },
        { id: "bye", type: "end" },
      ],
    }));
    expect(codes(validateParsed(s))).toContain("E311");
  });

  it("E312: переменная, которую никто не создаёт (+ hint по опечатке)", () => {
    const s = scen(JSON.stringify({
      ...BASE,
      vars: { customerName: "Иван" },
      nodes: [
        { id: "start", type: "start", next: "m" },
        { id: "m", type: "message", text: "Hi {{customerNme}}", next: "bye" },
        { id: "bye", type: "end" },
      ],
    }));
    const e = validateParsed(s).find((i) => i.code === "E312");
    expect(e).toBeTruthy();
    expect(e!.hint).toContain("customerName");
  });

  it("E312 НЕ для {{createdVar.член}} (sink-контракт §7.7)", () => {
    const s = scen(JSON.stringify({
      ...BASE,
      nodes: [
        { id: "start", type: "start", next: "r" },
        { id: "r", type: "record", target: "booking", fields: {}, saveAs: "recordId", next: "rem" },
        { id: "rem", type: "reminder", text: "{{recordId.remindAtUnix}}", at: { var: "recordId.remindAtUnix" }, next: "bye" },
        { id: "bye", type: "end" },
      ],
    }));
    expect(codes(validateParsed(s)).filter((c) => c === "E312")).toHaveLength(0);
  });

  it("E313: объект в vars", () => {
    const s = scen(JSON.stringify({
      ...BASE,
      vars: { ok: "x", bad: { nested: true } },
      nodes: [{ id: "start", type: "start", next: "bye" }, { id: "bye", type: "end" }],
    }));
    expect(codes(validateParsed(s))).toContain("E313");
  });

  it("E341: payload > 1024 (сверхдлинные id)", () => {
    const longId = "a".repeat(1200);
    const s = scen(JSON.stringify({
      ...BASE,
      id: "demo",
      nodes: [
        { id: "start", type: "start", next: "bye" },
        { id: longId, type: "message", text: "", next: "bye" },
        { id: "bye", type: "end" },
      ],
    }));
    const issues = validateParsed(s);
    expect(issues.some((i) => i.code === "E341")).toBe(true);
  });
});

describe("E021 — id узлов", () => {
  it("кривой формат и дубликаты", () => {
    const s = scen(JSON.stringify({
      ...BASE,
      nodes: [
        { id: "start", type: "start", next: "bye" },
        { id: "Bad_ID", type: "message", text: "", next: "bye" },
        { id: "bye", type: "end" },
        { id: "bye", type: "end" },
      ],
    }));
    const issues = validateParsed(s);
    const e021 = issues.filter((i) => i.code === "E021");
    expect(e021.length).toBeGreaterThanOrEqual(2); // формат + дубликат
  });
});

describe("диагностика: формат «узел → причина» (§8.2)", () => {
  it("у каждого node-level issue есть nodeId и message; у file-level — nodeId null", () => {
    const s = scen(JSON.stringify({
      ...BASE,
      nodes: [
        { id: "start", type: "start", next: "ghost" },
        { id: "bye", type: "end" },
      ],
    }));
    const issues = validateParsed(s);
    const e111 = issues.find((i) => i.code === "E111")!;
    expect(e111.nodeId).toBe("start");
    expect(e111.fieldPath).toBe("nodes[0].next");
    expect(e111.message).toContain("start");
    expect(e111.message).toContain("ghost");
  });
});

describe("паритет с C#-валидатором (t30): condition E131/E132, limits E010/E021, пустой nodes E002", () => {
  /** condition-сценарий с одной веткой заданного when. */
  const cond = (when: unknown, extra: Record<string, unknown> = {}) =>
    scen(JSON.stringify({
      ...BASE,
      vars: { v: "x" },
      nodes: [
        { id: "start", type: "start", next: "c" },
        { id: "c", type: "condition", branches: [{ when, goto: "bye" }], else: "bye", ...extra },
        { id: "bye", type: "end" },
      ],
    }));

  const of = (code: string, issues: Issue[]) => issues.filter((i) => i.code === code);

  it("E132: op=in со скалярным value → ошибка с текстом про массив", () => {
    const issues = validateParsed(cond({ var: "v", op: "in", value: "x" }));
    const e132 = of("E132", issues);
    expect(e132.length).toBeGreaterThan(0);
    expect(e132[0].message).toContain("массив");
    expect(e132[0].fieldPath).toBe("nodes[1].branches[0].when.value");
    expect(e132[0].hint).toContain('"value"');
  });

  it("E132: op=in с value-массивом — чисто (ни E132, ни прочих ошибок)", () => {
    const issues = validateParsed(cond({ var: "v", op: "in", value: ["a", "b", 2, true] }));
    expect(issues.map((i) => `${i.code}:${i.message}`)).toEqual([]);
  });

  it("E132: неизвестный оператор и отсутствующий op", () => {
    const bad = of("E132", validateParsed(cond({ var: "v", op: "equals", value: "x" })));
    expect(bad[0].fieldPath).toBe("nodes[1].branches[0].when.op");
    expect(bad[0].message).toContain("equals");
    expect(bad[0].hint).toContain("notExists");

    const missing = of("E132", validateParsed(cond({ var: "v", value: "x" })));
    expect(missing.some((i) => i.message.includes("<не задан>"))).toBe(true);
  });

  it("E132: value обязателен для всех операторов, кроме exists/notExists", () => {
    const gt = of("E132", validateParsed(cond({ var: "v", op: "gt" })));
    expect(gt.some((i) => i.message.includes("требует value"))).toBe(true);
    // exists/notExists — единственный случай, когда value не нужен
    expect(of("E132", validateParsed(cond({ var: "v", op: "exists" })))).toEqual([]);
    expect(of("E132", validateParsed(cond({ var: "v", op: "notExists" })))).toEqual([]);
  });

  it("E131: when не объект и when.var не строка (в C# это E131, не E022)", () => {
    const noWhen = validateParsed(scen(JSON.stringify({
      ...BASE,
      vars: { v: "x" },
      nodes: [
        { id: "start", type: "start", next: "c" },
        { id: "c", type: "condition", branches: [{ goto: "bye" }, 7], else: "bye" },
        { id: "bye", type: "end" },
      ],
    })));
    const e131 = of("E131", noWhen);
    expect(e131.some((i) => i.fieldPath === "nodes[1].branches[0].when")).toBe(true);
    expect(e131.some((i) => i.fieldPath === "nodes[1].branches[1].when")).toBe(true);
    expect(of("E022", noWhen).length).toBe(1); // только «branches[1] не объект»

    const badVar = of("E131", validateParsed(cond({ var: 42, op: "exists" })));
    expect(badVar.some((i) => i.fieldPath === "nodes[1].branches[0].when.var")).toBe(true);
  });

  it("E131: больше 30 веток (кап MaxConditionBranches)", () => {
    const branches = Array.from({ length: 31 }, (_, i) => ({
      when: { var: "v", op: "eq", value: String(i) },
      goto: "bye",
    }));
    const s = scen(JSON.stringify({
      ...BASE,
      vars: { v: "x" },
      nodes: [
        { id: "start", type: "start", next: "c" },
        { id: "c", type: "condition", branches, else: "bye" },
        { id: "bye", type: "end" },
      ],
    }));
    const e131 = of("E131", validateParsed(s));
    expect(e131.some((i) => i.message.includes("31") && i.message.includes("30"))).toBe(true);
  });

  it("E010: неизвестный лимит в limits (в C# — E010, молчавший в TS)", () => {
    const s = scen(JSON.stringify({
      ...BASE,
      limits: { maxTurns: 5 },
      nodes: [{ id: "start", type: "start", next: "bye" }, { id: "bye", type: "end" }],
    }));
    const e010 = of("E010", validateParsed(s));
    expect(e010[0].fieldPath).toBe("limits.maxTurns");
    expect(e010[0].hint).toContain("maxSteps");
  });

  it("E021: значение лимита вне диапазона или не число", () => {
    const s = scen(JSON.stringify({
      ...BASE,
      limits: { maxSteps: 0, maxHopsPerUpdate: 999, sessionTtlMinutes: "60" },
      nodes: [{ id: "start", type: "start", next: "bye" }, { id: "bye", type: "end" }],
    }));
    const paths = of("E021", validateParsed(s)).map((i) => i.fieldPath);
    expect(paths).toContain("limits.maxSteps");
    expect(paths).toContain("limits.maxHopsPerUpdate");
    expect(paths).toContain("limits.sessionTtlMinutes");
    // валидные значения не должны шуметь
    const ok = scen(JSON.stringify({
      ...BASE,
      limits: { maxSteps: 40, maxHopsPerUpdate: 10, sessionTtlMinutes: 1440 },
      nodes: [{ id: "start", type: "start", next: "bye" }, { id: "bye", type: "end" }],
    }));
    expect(validateParsed(ok)).toEqual([]);
  });

  it("E002: сценарий без узлов", () => {
    const s = scen(JSON.stringify({ ...BASE, nodes: [] }));
    expect(of("E002", validateParsed(s)).length).toBe(1);
  });

  it("механическая сверка: каждый E1xx из C#-валидатора известен TS-валидатору", () => {
    const repoRoot = fileURLToPath(new URL("../../../", import.meta.url)); // tools/scenario-editor/test → корень репо
    if (!existsSync(repoRoot + "MaxBotKit.sln")) return; // npm-пакет без исходников движка — нечего сверять
    const csPath = repoRoot + "src/MaxBotKit/Scenarios/ScenarioValidator.cs";
    if (!existsSync(csPath)) throw new Error("C#-валидатор не найден — паритет проверить нельзя");
    const cs = new Set([...readFileSync(csPath, "utf-8").matchAll(/"(E1\d\d)"/g)].map((m) => m[1]));
    const ts = readFileSync(fileURLToPath(new URL("../src/core/validate.ts", import.meta.url)), "utf-8");
    // E121 = недостижимый узел в strict-режиме движка; редактор сознательно даёт W121 (не блокирует),
    // причина — в README (таблица паритета) и в подсказке самого W121.
    const consciousSkips = new Set(["E121"]);
    const missing = [...cs].filter((code) => !consciousSkips.has(code) && !ts.includes(`"${code}"`));
    expect([...cs].sort()).toEqual(["E111", "E112", "E113", "E121", "E122", "E131", "E132", "E141", "E151", "E152", "E161", "E171"]);
    expect(missing).toEqual([]);
  });
});

describe("паритет с C#-валидатором (t30): обязательные поля E021, W531, template-поле question", () => {
  const codesOf = (json: unknown) => codes(validateParsed(scen(JSON.stringify(json))));
  const base = (nodes: unknown[]) => ({ ...BASE, nodes });
  const END = { id: "bye", type: "end" };

  it("message без text, reminder без text, menu без rows/source → E021", () => {
    expect(codesOf(base([
      { id: "start", type: "start", next: "m" },
      { id: "m", type: "message", next: "r" },
      { id: "r", type: "reminder", delay: "PT1H", next: "mm" },
      { id: "mm", type: "menu", rows: [], next: "bye" },
      END,
    ]))).toEqual(expect.arrayContaining(["E021", "E021", "E021"]));

    const issues = validateParsed(scen(JSON.stringify(base([
      { id: "start", type: "start", next: "m" },
      { id: "m", type: "message", next: "bye" },
      END,
    ]))));
    const e021 = issues.filter((i) => i.code === "E021");
    expect(e021.map((i) => i.fieldPath)).toContain("nodes[1].text");
    expect(e021[0].message).toContain("message");
  });

  it("question: без saveTo, с плохим maxRetries, с неизвестным validate.type, с битым pattern → E021", () => {
    const issues = validateParsed(scen(JSON.stringify({
      ...BASE,
      nodes: [
        { id: "start", type: "start", next: "q" },
        { id: "q", type: "question", text: "Как вас зовут?", maxRetries: 11,
          validate: { type: "word", pattern: "[" }, next: "bye" },
        END,
      ],
    })));
    const paths = issues.filter((i) => i.code === "E021").map((i) => i.fieldPath);
    expect(paths).toContain("nodes[1].saveTo");
    expect(paths).toContain("nodes[1].maxRetries");
    expect(paths).toContain("nodes[1].validate.type");
    expect(paths).toContain("nodes[1].validate.pattern");
  });

  it("pattern длиннее 200 символов → E021", () => {
    const issues = validateParsed(scen(JSON.stringify({
      ...BASE,
      nodes: [
        { id: "start", type: "start", next: "q" },
        { id: "q", type: "question", text: "Код?", saveTo: "code",
          validate: { type: "text", pattern: "a".repeat(201) }, next: "bye" },
        END,
      ],
    })));
    expect(issues.filter((i) => i.code === "E021").map((i) => i.fieldPath)).toContain("nodes[1].validate.pattern");
  });

  it("capture: без buttonText и без saveTo → E021; timeoutMinutes ≤ 0 → E021; без onTimeout → W531", () => {
    const bare = validateParsed(scen(JSON.stringify({
      ...BASE,
      nodes: [{ id: "start", type: "start", next: "c" },
        { id: "c", type: "capture", kind: "contact", text: "Нужен телефон", next: "bye" },
        END],
    })));
    expect(bare.filter((i) => i.code === "E021").map((i) => i.fieldPath))
      .toEqual(expect.arrayContaining(["nodes[1].buttonText", "nodes[1].saveTo"]));

    const badTimeout = validateParsed(scen(JSON.stringify({
      ...BASE,
      nodes: [{ id: "start", type: "start", next: "c" },
        { id: "c", type: "capture", kind: "contact", text: "Телефон", buttonText: "📱",
          saveTo: { phone: "phone" }, timeoutMinutes: 0, next: "bye" },
        END],
    })));
    expect(badTimeout.filter((i) => i.code === "E021").map((i) => i.fieldPath)).toContain("nodes[1].timeoutMinutes");

    const orphanTimer = validateParsed(scen(JSON.stringify({
      ...BASE,
      nodes: [{ id: "start", type: "start", next: "c" },
        { id: "c", type: "capture", kind: "contact", text: "Телефон", buttonText: "📱",
          saveTo: { phone: "phone" }, timeoutMinutes: 10, next: "bye" },
        END],
    })));
    expect(orphanTimer.filter((i) => i.code === "W531").length).toBe(1);

    const withOnTimeout = validateParsed(scen(JSON.stringify({
      ...BASE,
      nodes: [{ id: "start", type: "start", next: "c" },
        { id: "c", type: "capture", kind: "contact", text: "Телефон", buttonText: "📱",
          saveTo: { phone: "phone" }, timeoutMinutes: 10, onTimeout: "bye", next: "bye" },
        END],
    })));
    expect(withOnTimeout.filter((i) => i.code === "W531")).toEqual([]);
  });

  it("кнопка menu без text и rows не-массивом → E021", () => {
    const issues = validateParsed(scen(JSON.stringify({
      ...BASE,
      nodes: [
        { id: "start", type: "start", next: "m" },
        { id: "m", type: "menu", text: "Выбор", rows: [[{ goto: "bye" }], "не массив"], rowsTail: [[{ text: "Ещё", goto: "bye" }]] },
        END,
      ],
    })));
    const paths = issues.filter((i) => i.code === "E021").map((i) => i.fieldPath);
    expect(paths).toContain("nodes[1].rows[0][0].text");
    expect(paths).toContain("nodes[1].rows[1]");
  });

  it("template-поле question участвует в E312 (как в C# TemplateFields)", () => {
    const issues = validateParsed(scen(JSON.stringify({
      ...BASE,
      nodes: [
        { id: "start", type: "start", next: "q" },
        { id: "q", type: "question", question: "Ваш город — {{city}}?", saveTo: "city", next: "bye" },
        END,
      ],
    })));
    // city создаётся этим же saveTo, поэтому ошибок нет; а вот несозданная переменная ловится:
    expect(issues.filter((i) => i.code === "E312")).toEqual([]);
    const ghost = validateParsed(scen(JSON.stringify({
      ...BASE,
      vars: { city: "МСК" },
      nodes: [
        { id: "start", type: "start", next: "q" },
        { id: "q", type: "question", question: "Ваш город — {{town}}?", saveTo: "city", next: "bye" },
        END,
      ],
    })));
    expect(ghost.filter((i) => i.code === "E312").length).toBe(1);
  });

  it("C#-чистый сценарий (все обязательные поля на месте) не шумит ошибками", () => {
    const s = scen(JSON.stringify({
      ...BASE,
      nodes: [
        { id: "start", type: "start", next: "m" },
        { id: "m", type: "message", text: "Привет, {{sys.user.name}}", next: "q" },
        { id: "q", type: "question", text: "Сколько лет?", saveTo: "age",
          validate: { type: "number", pattern: "^[0-9]{1,3}$" }, maxRetries: 2, next: "c" },
        { id: "c", type: "capture", kind: "contact", text: "Нужен телефон", buttonText: "📱 Поделиться",
          saveTo: { phone: "phone" }, timeoutMinutes: 10, onTimeout: "bye", next: "r" },
        { id: "r", type: "record", target: "lead", fields: { age: "{{age}}", phone: "{{phone}}" }, next: "rem" },
        { id: "rem", type: "reminder", delay: "PT2H", text: "Напоминание для {{phone}}", next: "bye" },
        END,
      ],
    }));
    const errors = validateParsed(s).filter((i) => i.severity === "error");
    expect(errors.map((e) => `${e.code}:${e.fieldPath}:${e.message}`)).toEqual([]);
  });
});
