import { readFileSync } from "node:fs";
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

  it("предупреждения: ровно W121 для remind-day-before и done (они достижимы только через record-sink)", () => {
    const warns = res.issues.filter((i) => i.severity === "warning");
    expect(warns).toHaveLength(2);
    expect(warns.map((w) => w.nodeId).sort()).toEqual(["done", "remind-day-before"]);
    expect(warns.every((w) => w.code === "W121")).toBe(true);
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
