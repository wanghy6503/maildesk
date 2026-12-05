// 以官方命令列工具的輸出為黃金樣本，逐行比較候選方案的輸出。
//
//   node compare.mjs <corpus.txt> <corpus-meta.tsv> <結果目錄> <摘要輸出目錄> <不一致明細輸出目錄> <candidate>...
//
// 結果目錄裡應有 golden.<config>.txt 與 <candidate>.<config>.txt（config 為 s2tw、s2twp）。
// 在摘要目錄輸出 summary.json（每個候選、每個設定的整體與各類別一致率），在明細目錄輸出
// mismatches.<candidate>.<config>.tsv（不一致的每一行，含第一個差異的位置與前後文）。
// 比較時忽略行尾的 CR。

import { readFileSync, writeFileSync, mkdirSync, existsSync } from "node:fs";
import { join } from "node:path";

const [corpusPath, metaPath, resultsDir, outDir, detailDir, ...candidates] = process.argv.slice(2);
const readLines = (p) => readFileSync(p, "utf8").replace(/\r/g, "").replace(/\n$/, "").split("\n");
const corpus = readLines(corpusPath);
const meta = readLines(metaPath).slice(1).map((l) => l.split("\t"));
const categories = [...new Set(meta.map((m) => m[1]))];

function firstDiff(a, b) {
  const x = [...a];
  const y = [...b];
  let i = 0;
  while (i < x.length && i < y.length && x[i] === y[i]) i++;
  let j = 0;
  while (j < x.length - i && j < y.length - i && x[x.length - 1 - j] === y[y.length - 1 - j]) j++;
  return { pos: i, golden: x.slice(i, x.length - j).join(""), candidate: y.slice(i, y.length - j).join("") };
}

mkdirSync(outDir, { recursive: true });
mkdirSync(detailDir, { recursive: true });
const summary = { lines: corpus.length, categories: Object.fromEntries(categories.map((c) => [c, meta.filter((m) => m[1] === c).length])), results: {} };
for (const config of ["s2tw", "s2twp"]) {
  const golden = readLines(join(resultsDir, `golden.${config}.txt`));
  if (golden.length !== corpus.length) throw new Error(`golden.${config} has ${golden.length} lines, corpus has ${corpus.length}`);
  for (const cand of candidates) {
    const file = join(resultsDir, `${cand}.${config}.txt`);
    if (!existsSync(file)) continue;
    const out = readLines(file);
    if (out.length !== corpus.length) throw new Error(`${file} has ${out.length} lines`);
    const perCat = Object.fromEntries(categories.map((c) => [c, { lines: 0, same: 0 }]));
    const rows = ["line\tcategory\tsegment_golden\tsegment_candidate\tinput\tgolden\tcandidate"];
    let same = 0;
    let diffChars = 0;
    out.forEach((line, i) => {
      const cat = meta[i][1];
      perCat[cat].lines++;
      if (line === golden[i]) {
        same++;
        perCat[cat].same++;
        return;
      }
      const d = firstDiff(golden[i], line);
      diffChars += Math.max([...d.golden].length, [...d.candidate].length);
      rows.push([i + 1, cat, d.golden, d.candidate, corpus[i], golden[i], line].join("\t"));
    });
    for (const c of categories) perCat[c].rate = +(perCat[c].same / perCat[c].lines * 100).toFixed(2);
    summary.results[`${cand}.${config}`] = { same, total: corpus.length, rate: +(same / corpus.length * 100).toFixed(2), approxDiffChars: diffChars, perCategory: perCat };
    writeFileSync(join(detailDir, `mismatches.${cand}.${config}.tsv`), rows.join("\n") + "\n", "utf8");
  }
}
writeFileSync(join(outDir, "summary.json"), JSON.stringify(summary, null, 1) + "\n", "utf8");
for (const [k, v] of Object.entries(summary.results)) console.log(`${k.padEnd(32)} ${v.same}/${v.total}  ${v.rate}%`);
