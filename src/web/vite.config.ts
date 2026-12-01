import { defineConfig } from 'vitest/config';

// 閱讀頁與編輯器是兩個信任區，各自建置成獨立的資料夾，彼此不共用任何輸出檔案。
// 以 --mode 選擇要建置的入口；測試時（mode 為 test）以套件根目錄為根。
const entries = new Set(['reader', 'editor']);

export default defineConfig(({ mode }) => {
  if (!entries.has(mode)) {
    return {
      test: {
        include: ['src/**/*.test.ts'],
        environment: 'node',
      },
    };
  }

  return {
    root: `src/${mode}`,
    // 相對路徑讓輸出資料夾不論由哪個虛擬主機名稱提供都能運作
    base: './',
    publicDir: false,
    build: {
      outDir: `../../dist/${mode}`,
      emptyOutDir: true,
      // 只在 WebView2（Chromium）執行，不需要模組預載的 polyfill
      modulePreload: { polyfill: false },
      // 不把資產內嵌成 data: 網址，內容安全政策才能維持只允許本機來源
      assetsInlineLimit: 0,
      sourcemap: false,
    },
  };
});
