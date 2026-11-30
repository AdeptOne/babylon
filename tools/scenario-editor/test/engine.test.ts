import { readFileSync } from "node:fs";
import { fileURLToPath } from "node:url";
import { describe, expect, it } from "vitest";
import { PreviewEngine, type EngineEvent } from "../src/engine/engine";
import { SLOT1_UNIX } from "../src/engine/providers";

const NOW = 1_700_000_000; // фиксированные часы для детерминизма

function makeEngine(json: string, onEvent?: (e: EngineEvent) => void): PreviewEngine {
  return new PreviewEngine(json, { nowUnix: NOW, onEvent });
}

function collect(): { events: EngineEvent[]; engine: (json: string) => PreviewEngine } {
  const events: EngineEvent[] = [];
  return { events, engine: (json) => makeEngine(json, (e) => events.push(e)) };
}

const botTexts = (events: EngineEvent[]): string[] =>
  events.filter((e) => e.kind === "bot-message").map((e) => (e as any).text);
const includesText = (events: EngineEvent[], substr: string): boolean =>
  botTexts(events).some((t) => t.includes(substr));
const lastKeyboard = (events: EngineEvent[]): any[] | undefined => {
  const withKb = events.filter((e) => e.kind === "bot-message" && (e as any).keyboard);
  return withKb.length > 0 ? (withKb[withKb.length - 1] as any).keyboard : undefined;
};

const EXAMPLE = readFileSync(fileURLToPath(new URL("../example-scenario.json", import.meta.url)), "utf-8");

describe("preview engine: сценарий §11 до записи (D2-аналог)", () => {
  it("полный путь: меню → слот → подтверждение → record + reminder + done", () => {
    const { events, engine } = collect();
    const eng = engine(EXAMPLE);
    eng.start();

    // greet → main-menu (2 ряда по 1 кнопке — разметка как в MAX)
    expect(includesText(events, "💈 Барбершоп «Топор» — онлайн-запись")).toBe(true);
    expect(lastKeyboard(events)!.flat().map((b: any) => b.text)).toEqual(["🗓 Записаться", "ℹ️ О нас"]);

    // Записаться → choose-service (4 ряда)
    eng.pressButton(0, 0);
    expect(lastKeyboard(events)!.flat().length).toBe(4);

    // Стрижка (save serviceId=haircut) → choose-master
    eng.pressButton(0, 0);
    // Анна (save masterId=anna) → choose-date: provider «booking» даёт 2 даты одним рядом
    eng.pressButton(0, 0);
    expect(lastKeyboard(events)!.length).toBe(1);
    expect(lastKeyboard(events)![0].length).toBe(2);

    // дата → choose-slot: 2 слота + rowsTail «⬅️ Другой день» = 2 ряда
    eng.pressButton(0, 0);
    expect(lastKeyboard(events)!.length).toBe(2);
    expect(lastKeyboard(events)![1].map((b: any) => b.text)).toEqual(["⬅️ Другой день"]);

    // 10:00 (save date/time/slotUnix) → confirm-booking
    eng.pressButton(0, 0);
    expect(botTexts(events).some((t) => t.includes("10:00"))).toBe(true);

    // Подтвердить → save-booking (record) → is-returning (else) → ask-name
    eng.pressButton(0, 0);
    expect(eng.records).toHaveLength(1);
    expect(eng.records[0].target).toBe("booking");
    expect(eng.records[0].fields).toMatchObject({ service: "haircut", master: "anna", startUnix: String(SLOT1_UNIX) });
    expect(botTexts(events)).toContain("Как вас зовут?");

    // имя → ask-phone (capture, 1 кнопка)
    eng.sendText("Иван Петров");
    expect(lastKeyboard(events)!.flat().map((b: any) => b.text)).toEqual(["📱 Поделиться телефоном"]);
    expect(eng.waitingCapture).toBe(true);

    // контакт → next (t23) → reminder scheduled → done
    eng.sendContact({ name: "Иван", phone: "+79991234567" });
    expect(eng.reminders).toHaveLength(1);
    expect(eng.reminders[0].dueUnix).toBe(SLOT1_UNIX - 24 * 3600); // remindOffsetHours: 24
    expect(botTexts(events).at(-1)).toBe("⏳ Заявка отправлена! Мастер подтвердит, и мы напомним о визите.");
    expect(eng.active).toBe(false);
    const closed = events.find((e) => e.kind === "closed");
    expect((closed as any)?.reason).toBe("end");
  });
});

describe("preview engine: кнопка-выбор и ветки", () => {
  it("«О нас» → about → back to main-menu; rowsTail возвращает назад", () => {
    const { events, engine } = collect();
    const eng = engine(EXAMPLE);
    eng.start();
    eng.pressButton(1, 0); // ℹ️ О нас (второй ряд)
    expect(includesText(events, "Мы каждый день 9:00–20:00. Запись — кнопками, напоминание — за сутки.")).toBe(true);
    // about → main-menu снова
    expect(lastKeyboard(events)!.flat().map((b: any) => b.text)).toEqual(["🗓 Записаться", "ℹ️ О нас"]);

    eng.pressButton(0, 0); // Записаться → choose-service
    eng.pressButton(3, 0); // ✖️ Отмена → bye
    expect(botTexts(events).at(-1)).toBe("До встречи! 👋 Новая запись — /start");
    expect(eng.active).toBe(false);
  });

  it("rowsTail «Другой день» ведёт на choose-date", () => {
    const { events, engine } = collect();
    const eng = engine(EXAMPLE);
    eng.start();
    eng.pressButton(0, 0); // записаться
    eng.pressButton(0, 0); // стрижка
    eng.pressButton(0, 0); // анна → даты
    eng.pressButton(0, 0); // дата → слоты
    eng.pressButton(1, 0); // «⬅️ Другой день» (rowsTail) → choose-date
    expect(lastKeyboard(events)!.length).toBe(1); // снова 2 даты
    expect(botTexts(events).at(-1)).toContain("Когда удобно? (мастер anna)");
  });

  it("onEmpty: дата без слотов → no-slots → choose-date", () => {
    // 2026-03-06 в данных нет слотов → provider пустой список → onEmpty
    const { events, engine } = collect();
    const eng = engine(EXAMPLE);
    eng.start();
    eng.pressButton(0, 0);
    eng.pressButton(0, 0);
    eng.pressButton(0, 0);
    eng.pressButton(0, 1); // 2026-03-06 → slots empty → onEmpty → no-slots
    expect(botTexts(events)).toContain("В этот день свободных окон нет 🙏 Выберите другое:");
    expect(lastKeyboard(events)!.length).toBe(1);
  });
});

describe("preview engine: timeout-развилка capture (D7-аналог)", () => {
  it("молчание > timeoutMinutes → onTimeout → give-up", () => {
    const { events, engine } = collect();
    const eng = engine(EXAMPLE);
    eng.start();
    eng.pressButton(0, 0);
    eng.pressButton(0, 0);
    eng.pressButton(0, 0);
    eng.pressButton(0, 0);
    eng.pressButton(0, 0);
    eng.pressButton(0, 0);
    eng.sendText("Иван Петров");
    expect(eng.waitingOn).toBe("ask-phone");
    // +11 мин — таймаут 10 мин наступил
    eng.advanceClock(NOW + 11 * 60);
    expect(botTexts(events).at(-1)).toBe("Не получилось записать 🙏 Напишите /start, когда будете готовы.");
    expect(eng.active).toBe(false);
  });

  it("W531: контакт без пригодных полей — ждём, затем таймаут", () => {
    const { events, engine } = collect();
    const eng = engine(EXAMPLE);
    eng.start();
    eng.pressButton(0, 0);
    eng.pressButton(0, 0);
    eng.pressButton(0, 0);
    eng.pressButton(0, 0);
    eng.pressButton(0, 0);
    eng.pressButton(0, 0);
    eng.sendText("Иван Петров");
    eng.sendContact({ name: "" , phone: "" }); // пустой контакт
    expect(eng.waitingOn).toBe("ask-phone"); // ещё ждём
    expect(events.some((e) => e.kind === "note" && (e as any).code === "W531")).toBe(true);
    eng.advanceClock(NOW + 11 * 60);
    expect(eng.active).toBe(false);
  });

  it("напоминание доставляется ручными часами (due = start − 24 ч)", () => {
    const { events, engine } = collect();
    const eng = engine(EXAMPLE);
    eng.start();
    eng.pressButton(0, 0);
    eng.pressButton(0, 0);
    eng.pressButton(0, 0);
    eng.pressButton(0, 0);
    eng.pressButton(0, 0);
    eng.pressButton(0, 0);
    eng.sendText("Иван Петров");
    eng.sendContact({ name: "Иван", phone: "+79991234567" });
    const due = eng.reminders[0].dueUnix;
    expect(eng.reminders[0].sent).toBe(false);
    eng.advanceClock(due);
    expect(eng.reminders[0].sent).toBe(true);
    const delivered = botTexts(events).filter((t) => t.startsWith("⏰ Завтра запись"));
    expect(delivered).toHaveLength(1);
  });
});

describe("preview engine: question retry/onFail и capture onSkip", () => {
  const Q = JSON.stringify({
    schemaVersion: 1, id: "q", entry: "start",
    nodes: [
      { id: "start", type: "start", next: "ask" },
      { id: "ask", type: "question", text: "Имя?", saveTo: "name",
        validate: { type: "text", minLength: 2, pattern: "^[^0-9]+$" },
        retryText: "ещё раз", maxRetries: 2, onFail: "fail", next: "ok" },
      { id: "ok", type: "end", text: "Привет, {{name}}" },
      { id: "fail", type: "end", text: "мало" },
    ],
  });

  it("невалидный ответ → retryText с причиной; после maxRetries → onFail", () => {
    const { events, engine } = collect();
    const eng = engine(Q);
    eng.start();
    eng.sendText("123"); // цифры против pattern
    expect(botTexts(events).at(-1)).toBe("ещё раз\n(не соответствует формату)");
    expect(eng.active).toBe(true);
    eng.sendText("456");
    expect(eng.active).toBe(true);
    eng.sendText("789"); // третий провал > maxRetries=2
    expect(botTexts(events).at(-1)).toBe("мало");
    expect(eng.active).toBe(false);
  });

  it("валидный ответ пишет переменную и идёт в next", () => {
    const { events, engine } = collect();
    const eng = engine(Q);
    eng.start();
    eng.sendText("Мария");
    expect(botTexts(events).at(-1)).toBe("Привет, Мария");
  });
});

describe("preview engine: бюджеты и ошибки загрузки", () => {
  it("W221: исчерпан maxSteps → служебный текст и закрытие", () => {
    const { events, engine } = collect();
    const eng = engine(JSON.stringify({
      schemaVersion: 1, id: "spin2", entry: "start",
      limits: { maxSteps: 3 },
      nodes: [
        { id: "start", type: "start", next: "m" },
        { id: "m", type: "menu", text: "крутим", rows: [[{ text: "ещё", goto: "m" }]] },
      ],
    }));
    eng.start(); // шаги 1 (start), 2 (menu) → парковка
    expect(eng.active).toBe(true);
    eng.pressButton(0, 0); // шаг 3 → парковка
    expect(eng.active).toBe(true);
    eng.pressButton(0, 0); // шаг 4 > 3 → W221
    expect(eng.active).toBe(false);
    expect(events.some((e) => e.kind === "note" && (e as any).code === "W221")).toBe(true);
    expect(botTexts(events).at(-1)).toBe("Сценарий слишком длинный, начнём заново 🙏 /start");
  });

  it("инвалидный сценарий не загружается (ошибка с кодами)", () => {
    const bad = JSON.stringify({
      schemaVersion: 1, id: "bad", entry: "nope",
      nodes: [{ id: "start", type: "start", next: "ghost" }],
    });
    expect(() => makeEngine(bad)).toThrow(/E111|E112/);
  });
});

describe("t29: condition op=\"in\" матчится с value-массивом (док §7.5 == движок == golden)", () => {
  const condJson = (v: string) => JSON.stringify({
    schemaVersion: 1, id: "cin", entry: "start", vars: { v },
    nodes: [
      { id: "start", type: "start", next: "c" },
      { id: "c", type: "condition", text: "",
        branches: [{ when: { var: "v", op: "in", value: ["a", "b", 2, true] }, goto: "hit" }],
        else: "els" },
      { id: "hit", type: "end", text: "HIT" },
      { id: "els", type: "end", text: "ELSE" },
    ],
  });

  it("массив [a,b,2,true] матчит строку/число/булев строковое представление, c — нет", () => {
    for (const [v, branch] of [["b", "HIT"], ["c", "ELSE"], ["2", "HIT"], ["true", "HIT"]] as const) {
      const { events, engine } = collect();
      engine(condJson(v)).start();
      expect(botTexts(events).at(-1), `v=${v}`).toBe(branch);
    }
  });

  it("скалярный in отвергается валидатором (E132 — паритет с C#, t30)", () => {
    const json = JSON.stringify({
      schemaVersion: 1, id: "cineq", entry: "start", vars: { v: "x" },
      nodes: [
        { id: "start", type: "start", next: "c" },
        { id: "c", type: "condition", text: "",
          branches: [{ when: { var: "v", op: "in", value: "x" }, goto: "hit" }],
          else: "els" },
        { id: "hit", type: "end", text: "HIT" },
        { id: "els", type: "end", text: "ELSE" },
      ],
    });
    // C#-валидатор такой файл не грузит (E132 «in требует value-массив»); с t30 TS-валидатор
    // тоже, и PreviewEngine (он валидирует в конструкторе) не стартует. Оборотный eq в
    // матчере зеркала остаётся как защита на случай ручной загрузки — но coverage этой ветки
    // теперь требует белого теста на матчер, а не сценария валидаторского прогона.
    const { engine } = collect();
    expect(() => engine(json)).toThrow(/E132/);
  });
});
