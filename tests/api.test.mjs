import test, { after } from "node:test";
import assert from "node:assert/strict";
import { spawn } from "node:child_process";
import { randomUUID } from "node:crypto";
import { existsSync, mkdtempSync, rmSync } from "node:fs";
import { tmpdir } from "node:os";
import { join, resolve } from "node:path";

const root = resolve(import.meta.dirname, "..");
const dotnet = process.env.RELAY_DOTNET || "dotnet";
const dll = join(root, "bin", "Debug", "net10.0", "RelayDesk.dll");
const port = Number(process.env.RELAY_TEST_PORT || 5190);
const base = `http://127.0.0.1:${port}`;
const tempDir = mkdtempSync(join(tmpdir(), "relay-test-"));
const dbPath = join(tempDir, "relay-test.db");

if (!existsSync(dll)) {
  console.error(`找不到 ${dll}，请先执行 dotnet build。`);
  process.exit(1);
}

const child = spawn(dotnet, [dll, "--urls", base], {
  cwd: root,
  env: { ...process.env, RELAY_DB: dbPath, ASPNETCORE_ENVIRONMENT: "Development" },
  stdio: ["ignore", "pipe", "pipe"],
  windowsHide: true,
});

let output = "";
child.stdout.on("data", (chunk) => { output += chunk.toString(); });
child.stderr.on("data", (chunk) => { output += chunk.toString(); });

async function waitForServer(timeoutMs = 20000) {
  const started = Date.now();
  while (Date.now() - started < timeoutMs) {
    if (child.exitCode !== null) {
      throw new Error(`后端提前退出，输出：\n${output}`);
    }
    try {
      const response = await fetch(`${base}/healthz`);
      if (response.ok) return;
    } catch {
      // 还没启动好，继续等。
    }
    await new Promise((resolveDelay) => setTimeout(resolveDelay, 150));
  }
  throw new Error(`等待后端超时，输出：\n${output}`);
}

async function api(path, options = {}) {
  const headers = { ...(options.headers || {}) };
  if (options.token) headers.Authorization = `Bearer ${options.token}`;
  if (options.body !== undefined) headers["Content-Type"] = "application/json";
  const response = await fetch(base + path, {
    method: options.method || "GET",
    headers,
    body: options.body === undefined ? undefined : JSON.stringify(options.body),
  });
  const text = await response.text();
  let data = null;
  try { data = text ? JSON.parse(text) : null; } catch { data = text; }
  return { status: response.status, data, text, headers: response.headers };
}

async function login(username) {
  const response = await api("/api/auth/login", {
    method: "POST",
    body: { username, password: "demo1234" },
  });
  assert.equal(response.status, 200, response.text);
  return response.data;
}

await waitForServer();

after(async () => {
  if (child.exitCode === null) {
    child.kill();
    await new Promise((resolveExit) => child.once("exit", resolveExit));
  }
  rmSync(tempDir, { recursive: true, force: true });
});

test("Relay 2.0 API", async (t) => {
  const requester = await login("requester");
  const agent1 = await login("agent1");
  const agent2 = await login("agent2");
  const admin = await login("admin");

  await t.test("健康检查和基础安全响应头", async () => {
    const response = await api("/healthz");
    assert.equal(response.status, 200);
    assert.equal(response.data.status, "ok");
    assert.equal(response.headers.get("x-content-type-options"), "nosniff");
    assert.equal(response.headers.get("x-frame-options"), "DENY");
  });

  await t.test("前端页面和脚本可加载", async () => {
    const page = await fetch(`${base}/`);
    assert.equal(page.status, 200);
    const html = await page.text();
    assert.ok(html.includes("Relay 内部服务台"));
    const script = await fetch(`${base}/app.js`);
    assert.equal(script.status, 200);
  });

  await t.test("未登录访问被拒绝", async () => {
    const response = await api("/api/tickets");
    assert.equal(response.status, 401);
  });

  await t.test("错误密码登录失败，四个演示账号可登录", async () => {
    const bad = await api("/api/auth/login", {
      method: "POST",
      body: { username: "requester", password: "wrong" },
    });
    assert.equal(bad.status, 401);
    assert.equal(requester.user.role, "requester");
    assert.equal(agent1.user.role, "agent");
    assert.equal(agent2.user.role, "agent");
    assert.equal(admin.user.role, "admin");
  });

  let requesterTicketId;
  const idempotencyKey = randomUUID();
  const createBody = {
    title: `幂等测试工单 ${Date.now()}`,
    description: "同一个 Idempotency-Key 重试，应该只产生一张工单。",
    team: "仓储",
    priority: "normal",
  };

  await t.test("创建工单与幂等重放", async () => {
    const first = await api("/api/tickets", {
      method: "POST",
      token: requester.token,
      headers: { "Idempotency-Key": idempotencyKey },
      body: createBody,
    });
    assert.equal(first.status, 201, first.text);
    assert.equal(first.data.title, createBody.title);
    assert.equal(first.data.stage, 0);
    assert.equal(first.data.version, 1);
    assert.equal(first.data.assigneeId, null);
    assert.equal(first.data.createdBy, requester.user.id);
    requesterTicketId = first.data.id;

    const replay = await api("/api/tickets", {
      method: "POST",
      token: requester.token,
      headers: { "Idempotency-Key": idempotencyKey },
      body: createBody,
    });
    assert.equal(replay.status, 201, replay.text);
    assert.equal(replay.data.id, requesterTicketId);
    assert.equal(replay.headers.get("x-idempotent-replay"), "true");

    const conflict = await api("/api/tickets", {
      method: "POST",
      token: requester.token,
      headers: { "Idempotency-Key": idempotencyKey },
      body: { ...createBody, title: `${createBody.title} 改过` },
    });
    assert.equal(conflict.status, 409);

    const shortKey = await api("/api/tickets", {
      method: "POST",
      token: requester.token,
      headers: { "Idempotency-Key": "abc" },
      body: { ...createBody, title: `短键 ${Date.now()}` },
    });
    assert.equal(shortKey.status, 400);

    const another = await api("/api/tickets", {
      method: "POST",
      token: requester.token,
      body: { ...createBody, title: `新请求 ${Date.now()}` },
    });
    assert.equal(another.status, 201);
    assert.notEqual(another.data.id, requesterTicketId);
  });

  await t.test("输入校验", async () => {
    const shortTitle = await api("/api/tickets", {
      method: "POST",
      token: requester.token,
      body: { title: "abc", description: "", team: "仓储", priority: "normal" },
    });
    assert.equal(shortTitle.status, 400);
    const badTeam = await api("/api/tickets", {
      method: "POST",
      token: requester.token,
      body: { title: "非法部门工单", description: "", team: "未知", priority: "normal" },
    });
    assert.equal(badTeam.status, 400);
    const badPriority = await api("/api/tickets", {
      method: "POST",
      token: requester.token,
      body: { title: "非法优先级工单", description: "", team: "仓储", priority: "urgent" },
    });
    assert.equal(badPriority.status, 400);
  });

  let agentTicketId;
  await t.test("角色数据隔离和权限", async () => {
    const createdByAgent = await api("/api/tickets", {
      method: "POST",
      token: agent1.token,
      body: {
        title: `客服创建工单 ${Date.now()}`,
        description: "申请人不应看到这张工单。",
        team: "客服",
        priority: "low",
      },
    });
    assert.equal(createdByAgent.status, 201);
    agentTicketId = createdByAgent.data.id;

    const requesterGet = await api(`/api/tickets/${agentTicketId}`, { token: requester.token });
    assert.equal(requesterGet.status, 404);

    const requesterList = await api("/api/tickets?pageSize=50&q=" + encodeURIComponent("客服创建工单"), {
      token: requester.token,
    });
    assert.equal(requesterList.status, 200);
    assert.equal(requesterList.data.total, 0);

    const agentGet = await api(`/api/tickets/${agentTicketId}`, { token: agent1.token });
    assert.equal(agentGet.status, 200);

    const requesterExport = await api("/api/tickets/export.csv", { token: requester.token });
    assert.equal(requesterExport.status, 403);

    const agentAudit = await api("/api/audit", { token: agent1.token });
    assert.equal(agentAudit.status, 403);
  });

  await t.test("分页、筛选和搜索", async () => {
    const page1 = await api("/api/tickets?page=1&pageSize=2", { token: agent1.token });
    assert.equal(page1.status, 200);
    assert.equal(page1.data.items.length, 2);
    assert.ok(page1.data.total >= 7);
    const page2 = await api("/api/tickets?page=2&pageSize=2", { token: agent1.token });
    assert.equal(page2.status, 200);
    assert.notEqual(page1.data.items[0].id, page2.data.items[0].id);

    const filtered = await api(
      "/api/tickets?stage=0&team=" + encodeURIComponent("仓储") + "&q=" + encodeURIComponent("库存"),
      { token: agent1.token },
    );
    assert.equal(filtered.status, 200);
    assert.ok(filtered.data.items.every((item) => item.stage === 0 && item.team === "仓储"));

    const badStage = await api("/api/tickets?stage=9", { token: agent1.token });
    assert.equal(badStage.status, 400);
  });

  await t.test("两个客服并发接单，只有一个成功", async () => {
    const created = await api("/api/tickets", {
      method: "POST",
      token: requester.token,
      body: {
        title: `并发接单 ${Date.now()}`,
        description: "两个客服同时拿旧版本接单。",
        team: "仓储",
        priority: "high",
      },
    });
    assert.equal(created.status, 201);
    const { id, version } = created.data;
    assert.equal(version, 1);

    const [one, two] = await Promise.all([
      api(`/api/tickets/${id}/actions`, { method: "POST", token: agent1.token, body: { action: "claim", version } }),
      api(`/api/tickets/${id}/actions`, { method: "POST", token: agent2.token, body: { action: "claim", version } }),
    ]);
    assert.deepEqual([one.status, two.status].sort(), [200, 409]);

    const current = await api(`/api/tickets/${id}`, { token: agent1.token });
    assert.equal(current.status, 200);
    assert.equal(current.data.stage, 1);
    assert.equal(current.data.version, 2);
    assert.ok([agent1.user.id, agent2.user.id].includes(current.data.assigneeId));

    const stale = await api(`/api/tickets/${id}/actions`, {
      method: "POST",
      token: agent1.token,
      body: { action: "claim", version: 1 },
    });
    assert.equal(stale.status, 409);

    const winnerIsAgent1 = current.data.assigneeId === agent1.user.id;
    const winner = winnerIsAgent1 ? agent1 : agent2;
    const wrong = winnerIsAgent1 ? agent2 : agent1;

    const wrongResolve = await api(`/api/tickets/${id}/actions`, {
      method: "POST",
      token: wrong.token,
      body: { action: "resolve", version: 2 },
    });
    assert.equal(wrongResolve.status, 403);

    const resolved = await api(`/api/tickets/${id}/actions`, {
      method: "POST",
      token: winner.token,
      body: { action: "resolve", version: 2 },
    });
    assert.equal(resolved.status, 200, resolved.text);
    assert.equal(resolved.data.stage, 2);
    assert.equal(resolved.data.version, 3);

    const requesterReopen = await api(`/api/tickets/${id}/actions`, {
      method: "POST",
      token: requester.token,
      body: { action: "reopen", version: 3 },
    });
    assert.equal(requesterReopen.status, 403);

    const reopened = await api(`/api/tickets/${id}/actions`, {
      method: "POST",
      token: admin.token,
      body: { action: "reopen", version: 3 },
    });
    assert.equal(reopened.status, 200, reopened.text);
    assert.equal(reopened.data.stage, 1);
    assert.equal(reopened.data.version, 4);

    const events = await api(`/api/tickets/${id}/events`, { token: admin.token });
    assert.equal(events.status, 200);
    assert.deepEqual(events.data.map((item) => item.action), ["created", "claim", "resolve", "reopen"]);

    const claimAgain = await api(`/api/tickets/${id}/actions`, {
      method: "POST",
      token: admin.token,
      body: { action: "claim", version: 4 },
    });
    assert.equal(claimAgain.status, 409);
  });

  await t.test("审计、知识和统计", async () => {
    const audit = await api("/api/audit?pageSize=5", { token: admin.token });
    assert.equal(audit.status, 200);
    assert.ok(audit.data.total >= 4);
    assert.ok(Array.isArray(audit.data.items));

    const knowledge = await api("/api/knowledge?q=" + encodeURIComponent("库存"), { token: requester.token });
    assert.equal(knowledge.status, 200);
    assert.ok(knowledge.data.some((item) => item.code === "KB-01"));

    const stats = await api("/api/stats", { token: agent1.token });
    assert.equal(stats.status, 200);
    assert.ok(stats.data.total >= 7);
    assert.ok(stats.data.byTeam["仓储"] >= 1);

    const requesterStats = await api("/api/stats", { token: requester.token });
    assert.equal(requesterStats.status, 200);
    assert.ok(requesterStats.data.total >= 1);
  });

  await t.test("CSV 导出", async () => {
    const response = await api("/api/tickets/export.csv", { token: agent1.token });
    assert.equal(response.status, 200);
    assert.match(response.headers.get("content-type"), /text\/csv/);
    assert.ok(response.text.includes("ID,标题,描述,部门,优先级,状态"));
    assert.ok(response.text.includes("幂等测试工单"));
  });

  await t.test("退出登录后令牌失效", async () => {
    const temp = await login("agent1");
    const logout = await api("/api/auth/logout", { method: "POST", token: temp.token });
    assert.equal(logout.status, 204);
    const me = await api("/api/auth/me", { token: temp.token });
    assert.equal(me.status, 401);
    const list = await api("/api/tickets", { token: temp.token });
    assert.equal(list.status, 401);
  });

  await t.test("未知动作和缺失 version 返回 400", async () => {
    const unknown = await api(`/api/tickets/${requesterTicketId}/actions`, {
      method: "POST",
      token: agent1.token,
      body: { action: "delete", version: 1 },
    });
    assert.equal(unknown.status, 400);

    const missingVersion = await api(`/api/tickets/${requesterTicketId}/actions`, {
      method: "POST",
      token: agent1.token,
      body: { action: "claim" },
    });
    assert.equal(missingVersion.status, 400);
  });
});
