/**
 * Панель диагностики: список проблем «[код] узел → причина» (R1/R6/R7:
 * клик по проблеме открывает узел; тексты message+hint из §8.2).
 */

import type { Issue } from "../core/validate";

export function renderIssuePanel(container: HTMLElement, issues: Issue[], onSelect: (id: string | null) => void): void {
  container.innerHTML = "";
  if (issues.length === 0) {
    const ok = document.createElement("div");
    ok.className = "issue-ok";
    ok.textContent = "✓ сценарий валиден — ошибок и предупреждений нет";
    container.appendChild(ok);
    return;
  }
  const sorted = [...issues].sort((a, b) =>
    a.severity === b.severity ? 0 : a.severity === "error" ? -1 : 1,
  );
  for (const iss of sorted) {
    const item = document.createElement("div");
    item.className = `issue issue-${iss.severity}`;

    const head = document.createElement("span");
    head.className = "issue-head";
    head.textContent = `[${iss.code}] ${iss.severity === "error" ? "⛔" : "⚠️"} ${iss.nodeId ? `узел «${iss.nodeId}»` : "файл"}`;
    item.appendChild(head);

    const msg = document.createElement("span");
    msg.className = "issue-msg";
    msg.textContent = ` — ${iss.message}`;
    item.appendChild(msg);

    if (iss.fieldPath) {
      const fp = document.createElement("span");
      fp.className = "issue-fieldpath";
      fp.textContent = ` (${iss.fieldPath})`;
      item.appendChild(fp);
    }
    if (iss.hint) {
      const hint = document.createElement("div");
      hint.className = "issue-hint";
      hint.textContent = `💡 ${iss.hint}`;
      item.appendChild(hint);
    }
    if (iss.nodeId) {
      item.addEventListener("click", () => onSelect(iss.nodeId));
      item.title = "Клик — открыть узел";
    }
    container.appendChild(item);
  }
}

export function renderStatusBadge(badge: HTMLElement, errors: number, warnings: number, hasScenario: boolean): void {
  badge.innerHTML = "";
  if (!hasScenario) {
    badge.textContent = "сценарий не открыт";
    badge.className = "status-badge status-idle";
    return;
  }
  if (errors > 0) {
    badge.textContent = `⛔ ${errors} ошиб.`;
    badge.className = "status-badge status-error";
  } else if (warnings > 0) {
    badge.textContent = `⚠️ ${warnings} предупр.`;
    badge.className = "status-badge status-warn";
  } else {
    badge.textContent = "✓ валиден";
    badge.className = "status-badge status-ok";
  }
}
