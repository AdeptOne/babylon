import { readFileSync } from "node:fs";
import { fileURLToPath } from "node:url";
import { describe, expect, it } from "vitest";
import { parseScenario, serializeScenario } from "../src/core/model";
import { validateScenario } from "../src/core/validate";

/**
 * Приёмочный сценарий t15: «Открывается пример сценария из s1 и после
 * перестановки узла/правки параметров сохранённый файл проходит валидатор
 * и round-trip без потери данных».
 * Перестановка узла = изменение layout (вне файла, §3.3); правка параметров =
 * мутация raw-объекта UI'ом; сохранение = serializeScenario (+ revision в UI).
 */
describe("e2e: пример §11 → правка → сохранение → round-trip", () => {
  const origText = readFileSync(
    fileURLToPath(new URL("../example-scenario.json", import.meta.url)),
    "utf-8",
  );

  it("полный цикл без потери данных", () => {
    // 1) открыть пример
    const parsed = parseScenario(origText);
    expect(parsed.errors).toEqual([]);
    const scenario = parsed.scenario!;
    let res = validateScenario(serializeScenario(scenario));
    expect(res.errors).toBe(0);

    // 2) «перестановка узла» — layout меняется, файл нет
    const textAfterMove = serializeScenario(scenario);
    expect(textAfterMove).toBe(serializeScenario(scenario));

    // 3) правка параметров (как это делает инлайн-форма)
    const greet = (scenario.nodes as any[]).find((n) => n.id === "greet");
    greet.text = greet.text + "\n(отредактировано в редакторе)";
    // «сохранение» UI: revision+1
    scenario.revision = Number(scenario.revision ?? 0) + 1;
    const savedText = serializeScenario(scenario);
    const res2 = validateScenario(savedText);
    expect(res2.errors).toBe(0);

    // 4) round-trip: parse(saved) → serialize → идентично
    const r2 = parseScenario(savedText);
    expect(serializeScenario(r2.scenario!)).toBe(savedText);
    const r3 = parseScenario(serializeScenario(r2.scenario!));
    expect(JSON.stringify(r3.scenario)).toBe(JSON.stringify(r2.scenario));

    // 5) данные не потеряны
    const back = JSON.parse(savedText) as any;
    expect(back.nodes).toHaveLength(18);
    expect(back.vars.businessName).toBe("Барбершоп «Топор»");
    expect(back.nodes.find((n: any) => n.id === "greet").text).toContain("отредактировано");
    expect(back.revision).toBe(1);
  });

  it("удаление узла: валидатор честно подсвечивает висячие ссылки", () => {
    const scenario = parseScenario(origText).scenario!;
    (scenario.nodes as any[]).splice(
      (scenario.nodes as any[]).findIndex((n) => n.id === "no-slots"),
      1,
    );
    const res = validateScenario(serializeScenario(scenario));
    const dangling = res.issues.filter((i) => i.code === "E111");
    expect(dangling.length).toBeGreaterThan(0); // choose-date/choose-slot вешали на no-slots
    expect(dangling.every((i) => i.nodeId === "choose-date" || i.nodeId === "choose-slot")).toBe(true);
  });
});
