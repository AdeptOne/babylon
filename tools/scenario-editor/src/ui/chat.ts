/**
 * Панель предпросмотра (R5): UI-отражение PreviewEngine. Состояние — только в
 * движке; здесь рендер: бот-сообщения (markdown-lite), inline-кнопки (клик →
 * callback в движок), системные заметки, ручные часы.
 */

import { PreviewEngine, type EngineEvent } from "../engine/engine";

export interface ChatHost {
  /** Текущий текст сценария (serializeScenario) — движок создаётся заново при refresh. */
  getScenarioText(): string;
}

const MOCK_CONTACT = { name: "Пользователь", phone: "+79000000000" };

function el<K extends keyof HTMLElementTagNameMap>(
  tag: K,
  className?: string,
  text?: string,
): HTMLElementTagNameMap[K] {
  const e = document.createElement(tag);
  if (className) e.className = className;
  if (text !== undefined) e.textContent = text;
  return e;
}

/** markdown-lite: экранирование + *жирный*, _курсив_, `код`, переносы строк. */
function renderMarkdown(src: string): string {
  const esc = src
    .replace(/&/g, "&amp;")
    .replace(/</g, "&lt;")
    .replace(/>/g, "&gt;");
  return esc
    .replace(/\*([^*\n]+)\*/g, "<b>$1</b>")
    .replace(/_([^_\n]+)_/g, "<i>$1</i>")
    .replace(/`([^`\n]+)`/g, "<code>$1</code>")
    .replace(/\n/g, "<br>");
}

interface KbButtonView {
  text: string;
  row: number;
  col: number;
}

export class ChatPanel {
  private host: ChatHost;
  private root: HTMLElement;
  private transcript: HTMLElement;
  private inputBox: HTMLInputElement;
  private contactBtn: HTMLButtonElement;
  private statusDot: HTMLElement;
  private statusText: HTMLElement;
  private loadBox: HTMLElement;
  private engine: PreviewEngine | null = null;
  private kbVersion = 0; // только «активная» (последняя) клавиатура кликабельна
  private activeKbVersion = -1;

  constructor(container: HTMLElement, host: ChatHost) {
    this.host = host;
    this.root = container;
    this.root.className = "chat-panel";

    const header = el("div", "chat-header");
    this.statusDot = el("span", "chat-dot");
    this.statusText = el("span", "chat-status", "остановлен");
    const restart = el("button", "chat-btn", "⟲ заново");
    restart.title = "Перезапустить сценарий с entry";
    restart.addEventListener("click", () => this.refresh());
    const clockBtn = el("button", "chat-btn", "⏱ +10 мин");
    clockBtn.title = "Продвинуть ручные часы на 10 минут (таймауты и напоминания)";
    clockBtn.addEventListener("click", () => this.advanceTime(10));
    header.append(this.statusDot, this.statusText, el("span", "chat-spacer"), restart, clockBtn);
    this.root.appendChild(header);

    this.loadBox = el("div", "chat-loadbox");
    this.root.appendChild(this.loadBox);

    this.transcript = el("div", "chat-transcript");
    this.root.appendChild(this.transcript);

    const inputRow = el("div", "chat-inputrow");
    this.inputBox = el("input", "chat-input");
    this.inputBox.placeholder = "Написать… (Enter — отправить)";
    this.inputBox.addEventListener("keydown", (ev) => {
      if (ev.key === "Enter") this.sendInput();
    });
    const sendBtn = el("button", "chat-btn chat-send", "➤");
    sendBtn.title = "Отправить текст";
    sendBtn.addEventListener("click", () => this.sendInput());
    this.contactBtn = el("button", "chat-btn", "📱 Поделиться телефоном");
    this.contactBtn.title = "Симулировать contact-вложение (кнопка MAX)";
    this.contactBtn.addEventListener("click", () => {
      this.engine?.sendContact(MOCK_CONTACT);
    });
    inputRow.append(this.contactBtn, this.inputBox, sendBtn);
    this.root.appendChild(inputRow);

    this.setContactVisible(false);
  }

  /** (Пере)создать движок из текущего текста сценария и запустить. */
  refresh(): void {
    this.transcript.innerHTML = "";
    this.kbVersion++;
    this.activeKbVersion = -1;
    const text = this.host.getScenarioText();
    this.loadBox.innerHTML = "";
    this.loadBox.style.display = "none";
    try {
      this.engine = new PreviewEngine(text, {
        userName: "Пользователь предпросмотра",
        onEvent: (e) => this.onEvent(e),
      });
      this.engine.start();
    } catch (ex: any) {
      this.engine = null;
      this.loadBox.style.display = "";
      this.loadBox.className = "chat-loadbox error";
      this.loadBox.textContent = "❌ Предпросмотр недоступен: " + (ex?.message ?? ex);
      this.setActive(false, "ошибка сценария");
      return;
    }
    this.system("— сценарий «" + this.engine.id + "» запущен —");
  }

  /** Продвинуть ручные часы движка (таймауты capture, доставка reminder'ов). */
  advanceTime(minutes: number): void {
    this.engine?.advanceMinutes(minutes);
    this.updateStatus();
  }

  // ---- события движка → рендер

  private onEvent(e: EngineEvent): void {
    switch (e.kind) {
      case "bot-message": {
        const kb = e.keyboard;
        if (kb) {
          this.activeKbVersion = ++this.kbVersion; // новые кнопки — только последние активны
          this.addBotMessage(e.text, kb, this.kbVersion);
        } else {
          // любое сообщение без клавиатуры гасит прежние кнопки
          this.kbVersion++;
          this.activeKbVersion = -1;
          this.addBotMessage(e.text, null, -1);
        }
        break;
      }
      case "record":
        this.system("📋 Заявка создана: " + e.target + " (" + Object.keys(e.fields).length + " полей)");
        break;
      case "reminder":
        this.system(
          e.delivered
            ? "⏰ Напоминание доставлено"
            : "⏰ Напоминание поставлено (на ручных часах, узел " + e.nodeId + ")",
        );
        break;
      case "note":
        this.system("⚠️ " + e.code + ": " + e.message);
        break;
      case "closed": {
        const reason: Record<string, string> = {
          end: "сценарий завершён",
          silent: "сессия закрыта (тихо)",
          budget: "исчерпан бюджет шагов",
          error: "ошибка движка",
          restarted: "перезапуск",
        };
        this.system("— " + (reason[e.reason] ?? e.reason) + " —");
        break;
      }
    }
    this.updateStatus();
  }

  private addBotMessage(text: string, kb: KbButtonView[][] | null, version: number): void {
    const row = el("div", "chat-row bot");
    const bubble = el("div", "chat-bubble");
    bubble.innerHTML = renderMarkdown(text);
    row.appendChild(bubble);
    if (kb) {
      const panel = el("div", "chat-keyboard");
      const versionAtRender = version;
      for (const buttons of kb) {
        const kbRow = el("div", "chat-kbrow");
        for (const b of buttons) {
          const btn = el("button", "chat-kbbtn", b.text);
          btn.addEventListener("click", () => {
            // кнопки устарились, если пришла новая панель — честно игнорируем
            if (versionAtRender !== this.activeKbVersion || !this.engine) return;
            this.engine.pressButton(b.row, b.col);
          });
          kbRow.appendChild(btn);
        }
        panel.appendChild(kbRow);
      }
      row.appendChild(panel);
    }
    this.transcript.appendChild(row);
    this.scrollDown();
  }

  private addUserMessage(text: string): void {
    const row = el("div", "chat-row user");
    row.appendChild(el("div", "chat-bubble", text));
    this.transcript.appendChild(row);
    this.scrollDown();
  }

  private system(text: string): void {
    const row = el("div", "chat-row system");
    row.appendChild(el("div", "chat-sysline", text));
    this.transcript.appendChild(row);
    this.scrollDown();
  }

  private scrollDown(): void {
    this.transcript.scrollTop = this.transcript.scrollHeight;
  }

  // ---- входы

  private sendInput(): void {
    const text = this.inputBox.value.trim();
    if (!text || !this.engine) return;
    this.inputBox.value = "";
    this.addUserMessage(text);
    this.engine.sendText(text);
  }

  private setContactVisible(visible: boolean): void {
    this.contactBtn.style.display = visible ? "" : "none";
  }

  private setActive(active: boolean, label: string): void {
    this.statusDot.className = "chat-dot " + (active ? "on" : "off");
    this.statusText.textContent = label;
    this.setContactVisible(false);
    this.inputBox.disabled = !active;
  }

  private updateStatus(): void {
    const eng = this.engine;
    if (!eng) {
      this.setActive(false, "нет сценария");
      return;
    }
    if (!eng.active) {
      this.setActive(false, "завершён — ⟲ для повтора");
      return;
    }
    const waiting = eng.waitingOn;
    if (waiting === null) {
      this.setActive(true, "выполняется…");
      return;
    }
    this.setActive(true, eng.waitingCapture ? "ждёт контакт" : "ждёт: " + waiting);
    this.setContactVisible(eng.waitingCapture);
  }
}
