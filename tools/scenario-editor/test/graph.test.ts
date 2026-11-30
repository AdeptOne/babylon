import { describe, expect, it } from "vitest";
import {
  buildIndex,
  deadEndCycles,
  interpolatedVars,
  levenshtein,
  outgoingRefs,
  reachableFrom,
  suggestClosest,
  worstPayloadBytes,
} from "../src/core/graph";
import { parseScenario, type Scenario } from "../src/core/model";

function scen(json: string): Scenario {
  const r = parseScenario(json);
  if (!r.scenario) throw new Error(r.errors.join("; "));
  return r.scenario;
}

const BASE = {
  schemaVersion: 1,
  id: "demo",
  name: "Демо",
  entry: "start",
};

describe("graph: outgoingRefs", () => {
  it("menu: rows + rowsTail goto, onSelect/onEmpty", () => {
    const node = {
      id: "m", type: "menu",
      rows: [[{ text: "A", goto: "a" }, { text: "B", goto: "b" }]],
      rowsTail: [[{ text: "back", goto: "c" }]],
      onSelect: "sel", onEmpty: "emp",
    };
    const refs = requireRefs(node);
    expect(refs.map((r) => [r.path, r.target]).sort()).toEqual(
      [
        ["onEmpty", "emp"],
        ["onSelect", "sel"],
        ["rows[0][0].goto", "a"],
        ["rows[0][1].goto", "b"],
        ["rowsTail[0][0].goto", "c"],
      ].sort(),
    );
    expect(refs.find((r) => r.path === "rows[0][0].goto")!.label).toBe("A");
  });

  it("condition: branches[].goto + else; question: next/onFail; reminder: then/next", () => {
    const cond = { id: "c", type: "condition", branches: [{ when: {}, goto: "x" }, { when: {}, goto: "y" }], else: "z" };
    expect(requireRefs(cond).map((r) => r.path).sort()).toEqual(["branches[0].goto", "branches[1].goto", "else"]);
    const q = { id: "q", type: "question", next: "n", onFail: "f" };
    expect(requireRefs(q).map((r) => r.path).sort()).toEqual(["next", "onFail"]);
    const rem = { id: "r", type: "reminder", next: "n", then: "t" };
    expect(requireRefs(rem).map((r) => r.path).sort()).toEqual(["next", "then"]);
    const end = { id: "e", type: "end", next: "n" };
    expect(requireRefs(end).map((r) => r.path)).toEqual(["next"]); // E161 ловит валидатор
  });

  it("null/пустые ссылки не считаются исходящими", () => {
    expect(requireRefs({ id: "m", type: "menu", rows: [[{ text: "A", goto: null }]], onSelect: null })).toEqual([]);
  });

  it("capture: алиас success наряду с next (§7.6, t23) рисует своё ребро", () => {
    const both = requireRefs({ id: "c", type: "capture", kind: "contact", text: "", buttonText: "", next: "n", success: "s" });
    expect(both.map((r) => [r.path, r.target]).sort()).toEqual([["next", "n"], ["success", "s"]].sort());
    const aliasOnly = requireRefs({ id: "c", type: "capture", kind: "contact", text: "", buttonText: "", success: "s" });
    expect(aliasOnly.map((r) => [r.path, r.target])).toEqual([["success", "s"]]);
  });

  function requireRefs(node: any) {
    return outgoingRefs(node);
  }
});

describe("graph: reachability via capture success alias", () => {
  it("узел после success-алиаса достижим (W121 не возникает)", () => {
    const s = scen(JSON.stringify({
      ...BASE,
      nodes: [
        { id: "start", type: "start", next: "ask" },
        { id: "ask", type: "capture", kind: "contact", text: "", buttonText: "", success: "ok" },
        { id: "ok", type: "end" },
      ],
    }));
    expect(reachableFrom(s, "start").has("ok")).toBe(true);
  });
});

describe("graph: reachability", () => {
  it("достижимы все узлы цепочки с ветками", () => {
    const s = scen(JSON.stringify({
      ...BASE,
      nodes: [
        { id: "start", type: "start", next: "a" },
        { id: "a", type: "message", text: "", next: "b" },
        { id: "b", type: "menu", rows: [[{ text: "x", goto: "c" }]] },
        { id: "c", type: "end" },
        { id: "orphan", type: "end" },
      ],
    }));
    const reach = reachableFrom(s, "start");
    expect(reach.has("start")).toBe(true);
    expect(reach.has("c")).toBe(true);
    expect(reach.has("orphan")).toBe(false);
  });
});

describe("graph: deadEndCycles (E122)", () => {
  it("message→condition→message — безвыходный цикл", () => {
    const s = scen(JSON.stringify({
      ...BASE,
      nodes: [
        { id: "start", type: "start", next: "m1" },
        { id: "m1", type: "message", text: "", next: "c1" },
        { id: "c1", type: "condition", branches: [{ when: { var: "v", op: "exists" }, goto: "m1" }], else: "m1" },
        { id: "exit", type: "end" },
      ],
    }));
    const cycles = deadEndCycles(s);
    expect(cycles).toHaveLength(1);
    expect(cycles[0].sort()).toEqual(["c1", "m1"]);
  });

  it("цикл через menu — НЕ безвыходный (кнопка = выход)", () => {
    const s = scen(JSON.stringify({
      ...BASE,
      nodes: [
        { id: "start", type: "start", next: "m1" },
        { id: "m1", type: "message", text: "", next: "menu" },
        { id: "menu", type: "menu", rows: [[{ text: "ещё", goto: "m1" }]] },
      ],
    }));
    expect(deadEndCycles(s)).toHaveLength(0);
  });

  it("самоцикл message→message", () => {
    const s = scen(JSON.stringify({
      ...BASE,
      nodes: [
        { id: "start", type: "start", next: "m1" },
        { id: "m1", type: "message", text: "", next: "m1" },
      ],
    }));
    const cycles = deadEndCycles(s);
    expect(cycles).toHaveLength(1);
    expect(cycles[0]).toEqual(["m1"]);
  });

  it("цикл из двух condition — безвыходный", () => {
    const s = scen(JSON.stringify({
      ...BASE,
      nodes: [
        { id: "start", type: "start", next: "c1" },
        { id: "c1", type: "condition", branches: [{ when: { var: "v", op: "exists" }, goto: "c2" }], else: "c2" },
        { id: "c2", type: "condition", branches: [{ when: { var: "v", op: "exists" }, goto: "c1" }], else: "c1" },
      ],
    }));
    const cycles = deadEndCycles(s);
    expect(cycles).toHaveLength(1);
    expect(cycles[0].sort()).toEqual(["c1", "c2"]);
  });
});

describe("graph: variables", () => {
  it("interpolatedVars", () => {
    expect(interpolatedVars("Привет, {{ name }} и {{a.b}}!")).toEqual(["name", "a.b"]);
    expect(interpolatedVars(123 as unknown as string)).toEqual([]);
  });
});

describe("graph: suggestClosest", () => {
  const ids = ["choose-slot", "choose-date", "start", "bye"];
  it("опечатка 'slotz' → 'choose-slot' (как в §8.2)", () => {
    expect(suggestClosest("slotz", ids)).toBe("choose-slot");
  });
  it("'customeName' → 'customerName'", () => {
    expect(suggestClosest("customeName", ["customerName", "phone"])).toBe("customerName");
  });
  it("не похожее → null", () => {
    expect(suggestClosest("qqqqqq", ids)).toBeNull();
  });
});

describe("graph: payload bytes", () => {
  it("worst case для id по 64 символа ≈ 148 байт", () => {
    expect(worstPayloadBytes("a".repeat(64), "b".repeat(64))).toBe(4 + 64 + 1 + 8 + 1 + 64 + 1 + 5);
  });
});

describe("graph: levenshtein", () => {
  it("базовые", () => {
    expect(levenshtein("kitten", "sitting")).toBe(3);
    expect(levenshtein("slotz", "slot")).toBe(1);
    expect(levenshtein("", "abc")).toBe(3);
  });
});

describe("graph: buildIndex", () => {
  it("дубликаты считаются", () => {
    const s = scen(JSON.stringify({
      ...BASE,
      nodes: [
        { id: "x", type: "message", text: "" },
        { id: "x", type: "message", text: "" },
        { id: "y", type: "end" },
      ],
    }));
    const idx = buildIndex(s);
    expect(idx.counts.get("x")).toBe(2);
    expect(idx.byId.get("x")!.index).toBe(0); // первое вхождение
  });
});
