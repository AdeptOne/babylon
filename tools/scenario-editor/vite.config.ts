import { defineConfig, type Plugin } from "vite";

/**
 * Пост-плагин: превращает module-скрипт в обычный <script>, чтобы сборка
 * открывалась прямо из file:// (Chrome блокирует ES-модули из file://).
 * Формат бандла — iife (rollupOptions ниже), внешних импортов нет.
 */
function fileProtocolFix(): Plugin {
  return {
    name: "file-protocol-fix",
    enforce: "post",
    transformIndexHtml(html) {
      return html
        .replace(/<script type="module" crossorigin/g, "<script")
        .replace(/<link rel="modulepreload"[^>]*>/g, "");
    },
  };
}

export default defineConfig({
  base: "./",
  plugins: [fileProtocolFix()],
  build: {
    outDir: "dist",
    target: "es2022",
    rollupOptions: {
      output: { format: "iife", inlineDynamicImports: true },
    },
  },
});
