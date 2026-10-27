'use strict';
// 沙箱兼容的测试 runner：node:test RUN 进程内执行（isolation: 'none'，不 spawn 子进程）。
// 用法：node test/run.js（package.json 的 npm test 指向这里）。
const { run } = require('node:test');
const { spec } = require('node:test/reporters');
const path = require('node:path');
const fs = require('node:fs');

const files = fs
  .readdirSync(__dirname)
  .filter((f) => f.endsWith('.test.js'))
  .map((f) => path.join(__dirname, f));

if (files.length === 0) {
  console.error('no test files found in test/');
  process.exit(1);
}

run({ files, isolation: 'none', concurrency: false })
  .on('test:fail', () => {
    process.exitCode = 1;
  })
  .pipe(spec());