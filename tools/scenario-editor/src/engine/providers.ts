/**
 * Порт встроенного провайдера `booking` (src/MaxBotKit/Scenarios/BookingMenuProvider.cs)
 * + офлайн-фикстуры данных (DemoBookingData из тестов кита) — для предпросмотра §11.
 * Контракт переменных (§7.4): dates пишет `date`; slots пишет `date`, `time`, `slotUnix`.
 */

export interface MenuButtonSpec {
  text: string;
  goto?: string | null;
  saves?: Record<string, string | null> | null;
}

export interface MenuSourceProvider {
  readonly name: string;
  /** Возвращает кнопки (может бросать Error — движок честно сообщит о падении). */
  resolve(action: string | null, args: Record<string, string>): MenuButtonSpec[];
}

const SLOT1 = Math.floor(Date.UTC(2026, 2, 5, 7, 0, 0) / 1000); // 10:00 UTC+3
const SLOT2 = Math.floor(Date.UTC(2026, 2, 5, 8, 30, 0) / 1000); // 11:30 UTC+3

/** Офлайн-данные, зеркало DemoBookingData из MaxBotKit.Tests (одни и те же окна). */
class DemoBookingData {
  masters = [
    { id: "anna", name: "Анна" },
    { id: "pavel", name: "Павел" },
  ];
  freeDates = ["2026-03-05", "2026-03-06"];
  slotsByDate: Record<string, { date: string; time: string; startUnix: number }[]> = {
    "2026-03-05": [
      { date: "2026-03-05", time: "10:00", startUnix: SLOT1 },
      { date: "2026-03-05", time: "11:30", startUnix: SLOT2 },
    ],
  };
}

const WEEKDAYS_RU = ["вс", "пн", "вт", "ср", "чт", "пт", "сб"];

/** Формат даты как в BookingMenuProvider.FormatDate (Сегодня/Завтра/dd.MM (ddd), ru-RU). */
function formatDate(isoDate: string, now: Date): string {
  const m = isoDate.match(/^(\d{4})-(\d{2})-(\d{2})$/);
  if (!m) return isoDate;
  const d = new Date(Number(m[1]), Number(m[2]) - 1, Number(m[3]));
  const today = new Date(now.getFullYear(), now.getMonth(), now.getDate());
  const tomorrow = new Date(today);
  tomorrow.setDate(tomorrow.getDate() + 1);
  if (d.getTime() === today.getTime()) return "Сегодня";
  if (d.getTime() === tomorrow.getTime()) return "Завтра";
  const dd = String(d.getDate()).padStart(2, "0");
  const mm = String(d.getMonth() + 1).padStart(2, "0");
  return `${dd}.${mm} (${WEEKDAYS_RU[d.getDay()]})`;
}

function requireArg(args: Record<string, string>, name: string, action: string): string {
  const v = args[name];
  if (!v) throw new Error(`booking source "${action}" is missing rendered arg "${name}"`);
  return v;
}

/** Провайдер `booking`: masters/dates/slots (как в ките, §10). */
export function createBookingProvider(now: () => Date = () => new Date()): MenuSourceProvider {
  const data = new DemoBookingData();
  return {
    name: "booking",
    resolve(action, args) {
      switch (action) {
        case "masters": {
          const service = requireArg(args, "service", "masters");
          void service;
          return data.masters.map((m) => ({ text: `👤 ${m.name}`, saves: { masterId: m.id } }));
        }
        case "dates": {
          const service = requireArg(args, "service", "dates");
          const master = requireArg(args, "master", "dates");
          void service; void master;
          return data.freeDates.map((d) => ({
            text: formatDate(d, now()),
            saves: { date: d },
          }));
        }
        case "slots": {
          const master = requireArg(args, "master", "slots");
          const date = requireArg(args, "date", "slots");
          void master;
          const slots = data.slotsByDate[date] ?? [];
          return slots.map((s) => ({
            text: `🕒 ${s.time}`,
            saves: { date: s.date, time: s.time, slotUnix: String(s.startUnix) },
          }));
        }
        default:
          return [];
      }
    },
  };
}

export const SLOT1_UNIX = SLOT1;
export const SLOT2_UNIX = SLOT2;
