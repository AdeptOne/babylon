import { describe, expect, it } from "vitest";
import {
  ID_REGEX,
  MAX_FILE_BYTES,
  isoDurationToMinutes,
  parseScenario,
  serializeScenario,
  type Scenario,
} from "../src/core/model";

const SAMPLE = `{
  "schemaVersion": 1,
  "id": "demo",
  "name": "Демо",
  "entry": "start",
  "customField": { "keep": [1, 2, 3], "n": null },
  "vars": { "a": 1, "b": true, "c": null },
  "nodes": [
    { "id": "start", "type": "start", "next": "msg", "meta": "сохранить" },
    { "id": "msg", "type": "message", "text": "Привет, {{a}}", "next": "done" },
    { "id": "done", "type": "end" }
  ]
}`;

describe("model: round-trip", () => {
  it("parse → serialize → parse даёт идентичный объект (deep equal)", () => {
    const r1 = parseScenario(SAMPLE);
    expect(r1.errors).toEqual([]);
    const text2 = serializeScenario(r1.scenario!);
    const r2 = parseScenario(text2);
    expect(r2.errors).toEqual([]);
    expect(r2.scenario).toEqual(r1.scenario);
    // и ещё раз — стабильность сериализации
    expect(serializeScenario(r2.scenario!)).toBe(text2);
  });

  it("неизвестные поля верхнего уровня и узлов не теряются", () => {
    const r = parseScenario(SAMPLE);
    const text = serializeScenario(r.scenario!);
    expect(JSON.parse(text).customField).toEqual({ keep: [1, 2, 3], n: null });
    const nodes = (JSON.parse(text) as any).nodes;
    expect(nodes[0].meta).toBe("сохранить");
  });

  it("mutate → serialize сохраняет изменения без потери прочих полей", () => {
    const r = parseScenario(SAMPLE);
    const s = r.scenario! as Scenario;
    (s.nodes as any[])[1].text = "Новый текст";
    const text = serializeScenario(s);
    const back = parseScenario(text).scenario!;
    expect((back.nodes as any[])[1].text).toBe("Новый текст");
    expect(back.customField).toEqual({ keep: [1, 2, 3], n: null });
  });

  it("сериализация: 2 пробела, завершающий newline, UTF-8", () => {
    const r = parseScenario(SAMPLE);
    const text = serializeScenario(r.scenario!);
    expect(text.endsWith("\n")).toBe(true);
    expect(text.includes('  "schemaVersion"')).toBe(true);
  });
});

describe("model: parse errors (E002)", () => {
  it("битый JSON", () => {
    const r = parseScenario("{ не json");
    expect(r.scenario).toBeNull();
    expect(r.errors[0]).toContain("E002");
  });

  it("верхний уровень не объект", () => {
    const r = parseScenario("[1,2,3]");
    expect(r.scenario).toBeNull();
    expect(r.errors[0]).toContain("E002");
  });

  it("файл > 512 КБ", () => {
    const big = JSON.stringify({ schemaVersion: 1, id: "x", name: "x", entry: "start", nodes: [{ id: "start", type: "start" }], pad: "a".repeat(MAX_FILE_BYTES) });
    const r = parseScenario(big);
    expect(r.scenario).toBeNull();
    expect(r.errors[0]).toContain("E002");
  });
});

describe("model: ISO-8601 duration", () => {
  it("PT24H → 1440 мин", () => expect(isoDurationToMinutes("PT24H")).toBe(1440));
  it("P1D → 1440 мин", () => expect(isoDurationToMinutes("P1D")).toBe(1440));
  it("PT1M → 1 мин", () => expect(isoDurationToMinutes("PT1M")).toBe(1));
  it("P30D → 43200 мин", () => expect(isoDurationToMinutes("P30D")).toBe(43200));
  it("PT1H30M → 90 мин", () => expect(isoDurationToMinutes("PT1H30M")).toBe(90));
  it("PW1 → 10080 мин", () => expect(isoDurationToMinutes("P1W")).toBe(7 * 24 * 60));
  it("не ISO → null", () => {
    expect(isoDurationToMinutes("24H")).toBeNull();
    expect(isoDurationToMinutes("tomorrow")).toBeNull();
    expect(isoDurationToMinutes("P1Y")).toBeNull(); // годы не парсим (лимит 30 суток всё равно сработает)
  });
});

describe("model: id format", () => {
  it("валидные", () => {
    for (const id of ["a", "start", "choose-service", "x1_-2", "a".repeat(64)]) expect(ID_REGEX.test(id)).toBe(true);
  });
  it("невалидные", () => {
    for (const id of ["", "A", "1abc", "with space", "colon:id", "a".repeat(65), ""]) expect(ID_REGEX.test(id)).toBe(false);
  });
});
