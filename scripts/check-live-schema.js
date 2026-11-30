#!/usr/bin/env node
'use strict';
// Compares the bundled recipe schema with the published one at https://crossly.net/schemas/.
// Fails on a difference (copy the published schema into schemas/ and run node scripts/gen-snippets.js);
// only warns when the site is unreachable, so an outage never blocks a build. workflow-v1.json is not
// published yet, so it is not checked.
const fs = require('fs');
const path = require('path');

const files = ['automation-recipe-v1.json'];

(async () => {
  let failed = false;
  for (const f of files) {
    const url = `https://crossly.net/schemas/${f}`;
    let live;
    try {
      const res = await fetch(url, { signal: AbortSignal.timeout(20000) });
      if (!res.ok) throw new Error(`HTTP ${res.status}`);
      live = await res.json();
    } catch (e) {
      console.log(`::warning::${url} not reachable (${e.message}); live schema check skipped.`);
      continue;
    }
    const bundled = JSON.parse(fs.readFileSync(path.join(__dirname, '..', 'schemas', f), 'utf8'));
    if (JSON.stringify(live) !== JSON.stringify(bundled)) {
      console.log(`::error::schemas/${f} differs from ${url}. Copy the published schema and run node scripts/gen-snippets.js.`);
      failed = true;
    } else {
      console.log(`OK: schemas/${f} matches ${url}.`);
    }
  }
  process.exit(failed ? 1 : 0);
})();
