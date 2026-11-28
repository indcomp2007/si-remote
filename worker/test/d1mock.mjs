// Minimal Cloudflare D1 stand-in backed by node:sqlite, for tests only.
import { DatabaseSync } from "node:sqlite";
export function makeD1() {
  const db = new DatabaseSync(":memory:");
  const stmt = (sql, args = []) => ({
    bind: (...a) => { if (a.length > 100) throw new Error("D1_ERROR: too many SQL variables"); return stmt(sql, a); },   // as the real D1
    first: async () => db.prepare(sql).get(...args) ?? null,
    all: async () => ({ results: db.prepare(sql).all(...args) }),
    run: async () => { db.prepare(sql).run(...args); return { success: true }; },
    _exec: () => db.prepare(sql).run(...args),
  });
  return { prepare: (sql) => stmt(sql), batch: async (list) => list.map((s) => s._exec()) };
}
