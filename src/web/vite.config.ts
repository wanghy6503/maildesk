import { defineConfig } from 'vitest/config';

// 閱讀頁與編輯器是兩個信任區，各自建置成獨立的資料夾，彼此不共用任何輸出檔案。
// 以 --mode 選擇要建置的入口；測試時（mode 為 test）以套件根目錄為根。
const entries = new Set(['reader', 'editor']);

export default defineConfig(({ mode }) => {
  // 信內尋找的代理：主機把它放進每封郵件框架的隔離環境執行，所以是不依賴任何其他檔案的單一指令碼，
  // 放在閱讀頁的輸出資料夾中（在閱讀頁之後建置，不清空資料夾）。主機讀取檔案內容，頁面不載入它。
  if (mode === 'reader-agent') {
    return {
      publicDir: false,
      build: {
        outDir: 'dist/reader',
        emptyOutDir: false,
        sourcemap: false,
        lib: {
          entry: 'src/reader/find/agent.ts',
          name: 'MailDeskFindAgent',
          formats: ['iife'],
          fileName: () => 'find-agent.js',
        },
      },
    };
  }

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
