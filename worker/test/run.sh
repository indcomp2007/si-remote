#!/bin/sh
# Runs the Worker against mocked provider APIs, KV, D1 and email. Needs Node 22.5+ (node:sqlite).
cd "$(dirname "$0")"
node ../build.mjs >/dev/null
sed -e 's#^import { EmailMessage } from "cloudflare:email";#class EmailMessage{constructor(f,t,r){this.from=f;this.to=t;this.raw=r;}}#' \
    -e 's#^import { connect } from "cloudflare:sockets";#const connect = (a, o) => { throw new Error("no sockets in the test build: set globalThis.__sirConnect"); };#' ../worker.js > worker.test-build.mjs
node --no-warnings worker.test.mjs
