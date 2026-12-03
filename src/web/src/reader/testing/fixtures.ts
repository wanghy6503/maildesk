/// <reference types="vite/client" />
// 協定範例檔：每種訊息一份 JSON，主機送出的檔名以 host. 開頭，頁面送出的以 page. 開頭。
// 範例是頁面與主機兩端共用的契約，測試讀取它們確認兩端的實作都接受。只供測試使用，不在頁面中載入。

const files = import.meta.glob<unknown>('../fixtures/*.json', { eager: true, import: 'default' });

/** 範例檔的名稱（不含資料夾與副檔名）與內容；每次取得都是新的複本，可以放心修改。 */
export function fixtures(prefix: 'host.' | 'page.'): [string, Record<string, unknown>][] {
  return Object.entries(files)
    .map(([path, value]): [string, Record<string, unknown>] => [path.replace('../fixtures/', '').replace('.json', ''), structuredClone(value) as Record<string, unknown>])
    .filter(([name]) => name.startsWith(prefix))
    .sort(([a], [b]) => a.localeCompare(b));
}

export function fixture(name: string): Record<string, unknown> {
  const found = Object.entries(files).find(([path]) => path === `../fixtures/${name}.json`);
  if (found === undefined) {
    throw new Error(`Unknown fixture '${name}'.`);
  }
  return structuredClone(found[1]) as Record<string, unknown>;
}
