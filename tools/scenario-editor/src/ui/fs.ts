/** Минимальные типы File System Access API (нет @types/wicg в офлайн-стеке). */
interface FsWritableStream {
  write(data: string): Promise<void>;
  close(): Promise<void>;
}
interface FsFileHandle {
  readonly name: string;
  getFile(): Promise<File>;
  createWritable(): Promise<FsWritableStream>;
}
interface WindowWithFS extends Window {
  showOpenFilePicker?(opts?: { multiple?: boolean; types?: Array<{ description: string; accept: Record<string, string[]> }> }): Promise<FsFileHandle[]>;
}

declare global {
  interface Window {
    showOpenFilePicker?: WindowWithFS["showOpenFilePicker"];
  }
}

export function hasFsAccess(): boolean {
  return typeof window !== "undefined" && typeof window.showOpenFilePicker === "function";
}

export async function pickScenarioFile(): Promise<{ handle: FsFileHandle; text: string } | null> {
  if (!window.showOpenFilePicker) return null;
  const [handle] = await window.showOpenFilePicker({
    types: [{ description: "Scenario JSON", accept: { "application/json": [".json"] } }],
  });
  const file = await handle.getFile();
  return { handle: handle as FsFileHandle, text: await file.text() };
}

/** Запись «tmp → rename» семантики §9: createWritable пишет во временный файл
 * и переименовывает в целевой при close(). */
export async function writeFileAtomic(handle: FsFileHandle, text: string): Promise<void> {
  const writable = await handle.createWritable();
  await writable.write(text);
  await writable.close();
}

export function downloadFile(name: string, text: string): void {
  const blob = new Blob([text], { type: "application/json" });
  const url = URL.createObjectURL(blob);
  const a = document.createElement("a");
  a.href = url;
  a.download = name;
  document.body.appendChild(a);
  a.click();
  a.remove();
  setTimeout(() => URL.revokeObjectURL(url), 5000);
}

export type { FsFileHandle };
