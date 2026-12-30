// node --test relay/
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { beforeEach, test } from "node:test";

const { default: worker } = await import("data:text/javascript," + encodeURIComponent(readFileSync(new URL("worker.js", import.meta.url), "utf8")));
const env = { GITHUB_KEY: "secret-key" };
let isPrivate, issues, made, accepts;

beforeEach(() => {
  isPrivate = true; issues = []; made = []; accepts = true;
  globalThis.fetch = async (url, { method, headers, body }) => {
    assert.ok(url.startsWith("https://api.github.com/repos/INXXANE/hey-claude"));
    assert.equal(headers.Authorization, "Bearer secret-key");
    if (!accepts) return new Response("{}", { status: 401 });
    if (method === "POST") { made.push(JSON.parse(body)); return Response.json({ number: 7 }, { status: 201 }); }
    return Response.json(url.includes("/issues") ? issues : { private: isPrivate });
  };
});

const post = (body, headers = {}) => {
  const text = typeof body === "string" ? body : JSON.stringify(body);
  return worker.fetch(new Request("https://relay.test/", { method: "POST", body: text, headers: { "content-length": String(Buffer.byteLength(text)), ...headers } }), env);
};
const good = { app: "phone", version: "1.0.47", log: "12-29 23:09:32.5  Listening is on" };
const old = (minutes, title = "Log: phone 1.0.46") => ({ title, created_at: new Date(Date.now() - minutes * 60_000).toISOString() });

test("files a log as a block of code", async () => {
  const r = await post({ ...good, log: "a ``` @someone" });
  assert.equal(r.status, 201);
  assert.equal(await r.text(), "7");
  assert.deepEqual(made, [{ title: "Log: phone 1.0.47", body: "```\na ''' @someone\n```" }]);
});

test("puts what the user wrote before the log", async () => {
  await post({ ...good, why: " It missed me ``` @someone\n" });
  assert.equal(made[0].body, "```\nIt missed me ''' @someone\n```\n\n```\n" + good.log + "\n```");
});

test("takes nothing that isn't a log", async () => {
  for (const bad of ["x", "null", { ...good, app: "other" }, { ...good, version: "1.0 @someone" }, { ...good, log: "  " }, { ...good, log: 5 }, { ...good, why: 5 }]) {
    assert.equal((await post(bad)).status, 400);
  }
  assert.equal((await post({ ...good, log: "x".repeat(60_001) })).status, 413);
  assert.equal((await post({ ...good, why: "x".repeat(2_001) })).status, 413);
  assert.equal((await post(good, { "content-length": "9999999" })).status, 413);
  assert.equal((await worker.fetch(new Request("https://relay.test/", { method: "DELETE" }), env)).status, 405);
  assert.equal(made.length, 0);
});

test("stops at 30 logs an hour", async () => {
  issues = [...Array(29).fill(old(5)), old(5, "A bug"), ...Array(20).fill(old(61))];
  assert.equal((await post(good)).status, 201);
  issues.unshift(old(1));
  assert.equal((await post(good)).status, 429);
  assert.equal(made.length, 1);
});

test("stores nothing in a public repository", async () => {
  isPrivate = false;
  assert.equal((await post(good)).status, 502);
  assert.equal(made.length, 0);
});

test("says whether the setup is right, without telling the key", async () => {
  const look = (e = env) => worker.fetch(new Request("https://relay.test/"), e);
  assert.equal(await (await look()).text(), "Ready. Logs can be sent.");
  assert.match(await (await look({})).text(), /GITHUB_KEY is missing/);
  accepts = false;
  const r = await look();
  assert.equal(r.status, 500);
  assert.ok(!(await r.text()).includes("secret-key"));
});
