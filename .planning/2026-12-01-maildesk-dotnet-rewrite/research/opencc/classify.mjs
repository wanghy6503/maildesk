// 把 OpenCCNET 與黃金樣本不一致的行分類到原因。
//
//   node classify.mjs <corpus.txt> <corpus-meta.tsv> <結果目錄> <摘要輸出目錄>
//
// 需要的輸出（<結果目錄>/<name>.<config>.txt）：
//   golden              官方命令列工具＋官方 1.4.2 字典
//   openccnet-jieba     OpenCCNET 預設（Jieba 分詞）
//   openccnet-maxmatch  OpenCCNET 的最大匹配模式
//   opencc-netdict      官方引擎（自建的 opencc.exe）載入 OpenCCNET 內附的字典與 1.1 時代的轉換鏈
// 判斷規則（逐行）：
//   字典版本：maxmatch ≠ 黃金，且 netdict = maxmatch（同一份字典下兩個引擎結果相同，差異來自字典與設定）
//   演算法：  maxmatch ≠ 黃金，且 netdict = 黃金（同一份字典下官方引擎得到黃金結果）
//   字典＋演算法：maxmatch、netdict、黃金三者都不同
//   分詞（Jieba）：jieba ≠ maxmatch；若 maxmatch 也不等於黃金，記為「分詞＋…」
// 輸出 classification.json 與 causes.<engine>.<config>.tsv。

import { readFileSync, writeFileSync } from "node:fs";
import { join } from "node:path";

const [corpusPath, metaPath, resultsDir, outDir] = process.argv.slice(2);
const readLines = (p) => readFileSync(p, "utf8").replace(/\r/g, "").replace(/\n$/, "").split("\n");
const corpus = readLines(corpusPath);
const meta = readLines(metaPath).slice(1).map((l) => l.split("\t"));

function seg(a, b) {
  const x = [...a];
  const y = [...b];
  let i = 0;
  while (i < x.length && i < y.length && x[i] === y[i]) i++;
  let j = 0;
  while (j < x.length - i && j < y.length - i && x[x.length - 1 - j] === y[y.length - 1 - j]) j++;
  const from = Math.max(0, i - 4);
  return `${x.slice(from, x.length - j + 2).join("")} → ${y.slice(from, y.length - j + 2).join("")}`;
}

const result = {};
for (const config of ["s2tw", "s2twp"]) {
  const g = readLines(join(resultsDir, `golden.${config}.txt`));
  const jb = readLines(join(resultsDir, `openccnet-jieba.${config}.txt`));
  const mm = readLines(join(resultsDir, `openccnet-maxmatch.${config}.txt`));
  const nd = readLines(join(resultsDir, `opencc-netdict.${config}.txt`));

  const mmCause = (i) => (mm[i] === g[i] ? null : nd[i] === mm[i] ? "字典版本" : nd[i] === g[i] ? "演算法" : "字典＋演算法");
  for (const [engine, out] of [["openccnet-maxmatch", mm], ["openccnet-jieba", jb]]) {
    const counts = {};
    const rows = ["line\tcategory\tcause\tgolden → candidate\tinput"];
    out.forEach((line, i) => {
      if (line === g[i]) return;
      let cause;
      if (engine === "openccnet-maxmatch") cause = mmCause(i);
      else if (jb[i] === mm[i]) cause = mmCause(i);
      else cause = mm[i] === g[i] ? "分詞（Jieba）" : `分詞（Jieba）＋${mmCause(i)}`;
      counts[cause] = (counts[cause] ?? 0) + 1;
      rows.push([i + 1, meta[i][1], cause, seg(g[i], line), corpus[i]].join("\t"));
    });
    result[`${engine}.${config}`] = counts;
    writeFileSync(join(outDir, `causes.${engine}.${config}.tsv`), rows.join("\n") + "\n", "utf8");
  }
}
writeFileSync(join(outDir, "classification.json"), JSON.stringify(result, null, 1) + "\n", "utf8");
console.log(JSON.stringify(result, null, 1));
