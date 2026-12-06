// OpenCC 的字典建置工具。官方的 CMake 建置以 Python 指令稿產生兩份衍生字典；這個存放庫的建置不執行 Python，
// 因此在這裡以 Node 重寫同樣的規則，編譯後的 .ocd2 必須與官方可攜包的同名檔案逐位元組相同
// （build-opencc.ps1 會比對雜湊）。另外提供建置期攤平字典群組所需的合併與等價檢查。
//
//   node gen-dicts.mjs tofu <TSCharacters.txt> <TSCharactersExt.txt>
//     取出每個「# @tofu-risk:」註記下一行的對應，去掉與鍵相同的第一個值。
//
//   node gen-dicts.mjs regional --opencc <opencc.exe> --config <t2s.json> --dict-dir <dir>
//     --output <STPhrases_GeneratedFromRegionalPhrases.txt> --input <HKPhrases.txt> --input <TWPhrases.txt>
//     把地區詞彙表的鍵以 t2s 轉成簡體；長度至少三個字的投影成為 s2tw／s2twp 分詞用的詞條，
//     讓簡體輸入在套用地區詞彙前不被較短的詞切開。不同原詞投影到同一個簡體鍵時視為錯誤。
//
//   node gen-dicts.mjs merge <輸出.txt> <輸入1.txt> <輸入2.txt>...
//     把多份文字字典合成一份，同一個鍵以先出現者為準。OpenCC 的 union 群組取各字典中最長的匹配、
//     等長時取第一份字典，因此合併後的單一字典與 union 群組的匹配結果相同；
//     單一字典走 OpenCC 的快速路徑，不必在記憶體中另建匹配表。
//
//   node gen-dicts.mjs check-flat <群組> [<群組>...]
//     檢查把 short_circuit 群組攤平成單一字典是否可能改變結果。每個 <群組> 依 short_circuit 的順序
//     列出成員、以逗號分隔；一個成員若本身是 union 群組，它的字典檔以 + 連接（視為同一份字典）。
//     short_circuit 取「第一份有匹配的字典」，攤平後取「所有字典中最長的匹配」；兩者只在後面字典的
//     某個鍵以前面字典的鍵為真前綴、或兩份字典有相同的鍵時可能不同（合併時同鍵以前者為準，
//     結果其實相同，但仍保守地列為例外）。有任何一例就以非零代碼結束。

import { readFileSync, writeFileSync } from "node:fs";
import { spawnSync } from "node:child_process";
import { basename } from "node:path";

const TOFU_RISK_PREFIX = "# @tofu-risk:";

function readLines(file) {
  // 與 Python 的通用換行讀取一致：\r\n 視為 \n，每行保留結尾的 \n
  const text = readFileSync(file, "utf8").replace(/\r\n/g, "\n");
  const lines = text.split("\n").map((l) => l + "\n");
  if (lines.length > 0 && lines[lines.length - 1] === "\n") lines.pop();
  if (!text.endsWith("\n") && lines.length > 0) {
    lines[lines.length - 1] = lines[lines.length - 1].slice(0, -1);
  }
  return lines;
}

function isBlank(line) {
  // Python 的 str.strip() 不會移除 U+FEFF，這裡排除它以維持相同判斷
  return line.replace(/[\s]/g, (c) => (c === "﻿" ? c : "")).length === 0;
}

function iterDict(file) {
  const entries = [];
  for (const line of readLines(file)) {
    if (line.startsWith("#") || isBlank(line)) continue;
    const body = line.replace(/[\r\n]+$/, "");
    const tab = body.indexOf("\t");
    if (tab < 0) throw new Error(`Invalid dictionary line in ${file}: ${body}`);
    entries.push({ key: body.slice(0, tab), values: body.slice(tab + 1).split(" ") });
  }
  return entries;
}

function compareCodePoints(a, b) {
  // Python 以碼位比較字串；JavaScript 預設以 UTF-16 碼元比較，擴充區漢字會排錯
  const x = [...a];
  const y = [...b];
  const n = Math.min(x.length, y.length);
  for (let i = 0; i < n; i++) {
    const d = x[i].codePointAt(0) - y[i].codePointAt(0);
    if (d !== 0) return d;
  }
  return x.length - y.length;
}

function tofu(input, output) {
  const lines = readLines(input);
  const out = [];
  lines.forEach((line, index) => {
    if (!line.startsWith(TOFU_RISK_PREFIX)) return;
    if (index + 1 >= lines.length) throw new Error(`Missing mapping after ${TOFU_RISK_PREFIX} at line ${index + 1}`);
    const mapping = lines[index + 1];
    if (isBlank(mapping) || mapping.startsWith("#")) throw new Error(`Expected mapping after ${TOFU_RISK_PREFIX} at line ${index + 1}`);
    const body = mapping.replace(/\n$/, "");
    const tab = body.indexOf("\t");
    const key = body.slice(0, tab);
    let values = body.slice(tab + 1).split(/\s+/).filter((v) => v.length > 0);
    if (values.length > 0 && values[0] === key) values = values.slice(1);
    if (values.length === 0) throw new Error(`Expected extension mapping after ${TOFU_RISK_PREFIX} at line ${index + 1}`);
    out.push(`${key}\t${values.join(" ")}\n`);
  });
  writeFileSync(output, out.join(""), "utf8");
}

function parseArgs(argv) {
  const args = { input: [] };
  for (let i = 0; i < argv.length; i += 2) {
    const name = argv[i].replace(/^--/, "").replace(/-([a-z])/g, (_, c) => c.toUpperCase());
    const value = argv[i + 1];
    if (value === undefined) throw new Error(`Missing value for ${argv[i]}`);
    if (name === "input") args.input.push(value);
    else args[name] = value;
  }
  for (const required of ["opencc", "config", "dictDir", "output"]) {
    if (!args[required]) throw new Error(`--${required} is required`);
  }
  if (args.input.length === 0) throw new Error("--input is required");
  return args;
}

function convertKeys(opencc, config, dictDir, keys) {
  const result = spawnSync(
    opencc,
    ["-c", config, "--path", dictDir, "--include-tofu-risk-dictionaries"],
    { input: keys.join("\n") + "\n", encoding: "utf8", maxBuffer: 256 * 1024 * 1024 }
  );
  if (result.error) throw result.error;
  if (result.status !== 0) {
    process.stderr.write(result.stderr ?? "");
    throw new Error(`opencc exited with ${result.status}`);
  }
  const converted = result.stdout.split(/\r?\n/);
  if (converted.length > 0 && converted[converted.length - 1] === "") converted.pop();
  if (converted.length !== keys.length) {
    throw new Error(`Converted key count mismatch: expected ${keys.length}, got ${converted.length}`);
  }
  return converted;
}

function regional(argv) {
  const args = parseArgs(argv);
  const collisions = new Map();
  for (const input of args.input) {
    const keys = iterDict(input).map((e) => e.key);
    const converted = convertKeys(args.opencc, args.config, args.dictDir, keys);
    converted.forEach((convertedKey, i) => {
      if ([...convertedKey].length < 3) return;
      if (!collisions.has(convertedKey)) collisions.set(convertedKey, []);
      collisions.get(convertedKey).push(keys[i]);
    });
  }

  const conflicts = [...collisions].filter(([, values]) => new Set(values).size > 1);
  if (conflicts.length > 0) {
    conflicts.sort((a, b) => compareCodePoints(a[0], b[0]));
    process.stderr.write("Conflicting regional phrase simplified projections:\n");
    for (const [key, values] of conflicts) process.stderr.write(`  ${key}: ${values.join(" ")}\n`);
    process.exit(1);
  }

  const generated = [...collisions].map(([key, values]) => ({ key, values: [values[0]] }));
  generated.sort((a, b) => compareCodePoints(a.key, b.key));

  const header = [
    "# Open Chinese Convert (OpenCC) Dictionary",
    `# File: ${basename(args.output)}`,
    "# Format: key\tvalue(s) (values separated by spaces)",
    "# License: Apache-2.0 (see LICENSE)",
    `# Source: generated from ${args.input.map((p) => basename(p)).join(", ")} keys via t2s.json`,
    "# Used in configs: s2hkp.json, s2twp.json",
    "#",
    "# This generated ST phrase dictionary preserves Simplified-input spans",
    "# before applying regional phrase vocabulary.",
    "",
  ];
  const body = generated.map((e) => `${e.key}\t${e.values.join(" ")}\n`).join("");
  writeFileSync(args.output, header.join("\n") + "\n" + body, "utf8");
}

function merge(output, inputs) {
  const seenKeys = new Set();
  const out = [];
  for (const input of inputs) {
    for (const e of iterDict(input)) {
      if (seenKeys.has(e.key)) continue;
      seenKeys.add(e.key);
      out.push(`${e.key}\t${e.values.join(" ")}\n`);
    }
  }
  writeFileSync(output, out.join(""), "utf8");
}

function checkFlat(groupArgs) {
  const keysOf = (member) => new Set(member.split("+").flatMap((file) => iterDict(file).map((e) => e.key)));
  let problems = 0;
  for (const groupArg of groupArgs) {
    const members = groupArg.split(",");
    const names = members.map((m) => m.split("+").map((f) => basename(f)).join("+"));
    const sets = members.map(keysOf);
    for (let later = 1; later < members.length; later++) {
      for (const k of sets[later]) {
        const cps = [...k];
        for (let earlier = 0; earlier < later; earlier++) {
          if (sets[earlier].has(k)) { problems++; console.log(`同鍵：${names[earlier]} 與 ${names[later]}：${k}`); }
          for (let n = 1; n < cps.length; n++) {
            if (sets[earlier].has(cps.slice(0, n).join(""))) { problems++; console.log(`前綴：${names[later]} 的 ${k} 以 ${names[earlier]} 的鍵為前綴`); }
          }
        }
      }
    }
    console.log(`check-flat：${names.join(" → ")}`);
  }
  console.log(`check-flat：${problems} 個可能改變結果的鍵`);
  if (problems > 0) process.exit(1);
}

const [command, ...rest] = process.argv.slice(2);
if (command === "tofu" && rest.length === 2) tofu(rest[0], rest[1]);
else if (command === "regional") regional(rest);
else if (command === "merge" && rest.length >= 3) merge(rest[0], rest.slice(1));
else if (command === "check-flat" && rest.length >= 1) checkFlat(rest);
else {
  process.stderr.write("usage: gen-dicts.mjs tofu <input> <output> | regional --opencc ... --config ... --dict-dir ... --output ... --input ... | merge <output> <input>... | check-flat <group>...\n");
  process.exit(2);
}
