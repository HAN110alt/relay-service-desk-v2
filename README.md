# Relay 内部服务台

一个本地运行的服务台示例：仓储、财务和客服可以提交工单并跟踪进度，客服接单和办结，管理员重开工单、查看审计记录。项目用 ASP.NET Core 10、Vue 3 和 SQLite 实现，重点处理角色权限、并发更新、幂等创建和可查询的操作审计。

> 项目使用合成数据，提供本地演示。演示凭据只用于本机运行。

![Relay 内部服务台操作台](docs/操作台预览.png)

其他界面：[登录页](docs/登录页预览.png) · [工单详情弹窗](docs/详情弹窗预览.png)

## 核心能力

- **账号与角色**：申请人、客服、管理员三种角色，登录后按角色返回数据范围。
- **工单流转**：支持“待接单 → 处理中 → 已办结”和“已办结 → 处理中”重开。
- **并发更新保护**：每次推进工单都校验版本号，冲突请求返回 HTTP 409。
- **幂等创建**：通过 `Idempotency-Key` 避免网络重试产生重复工单。
- **工单查询**：支持分页、按状态/部门/优先级/负责人筛选，以及关键词搜索。
- **审计时间线**：创建、接单、办结、重开都会写入事件，记录操作人、前后状态和版本。
- **其他功能**：知识库关键词检索、带当前筛选条件的 CSV 导出、按角色展示的数量统计。

## 并发与幂等

### 用版本号解决并发更新

每张工单有一个 `version` 字段，每次推进都会递增。动作请求必须带上客户端读到的版本号：

```sql
UPDATE tickets
SET stage = @stage, version = version + 1, assignee_id = @assignee, updated_at = @now
WHERE id = @id AND version = @expected_version
```

两个客服同时拿同一个版本号接单时，只有一条更新能命中，另一条返回 409。旧页面提交过期版本也会得到 409，刷新后再读取最新状态。因为重开也会递增版本，所以不能用“只比较状态”代替版本号。

### 用幂等键避免重复创建

`POST /api/tickets` 接受 `Idempotency-Key` 请求头（8～80 个字符），按“用户 + key”区分：

- 同一用户、同一 key、相同请求内容：返回已创建的工单，响应头带 `X-Idempotent-Replay: true`。
- 同一用户、同一 key、不同请求内容：返回 409。
- 不同用户使用相同 key 时互不影响。

前端在打开新建表单时生成 key；内容变化后换新 key，网络失败后不改内容直接重试则复用原 key。

## 架构与数据流

```text
wwwroot/index.html + app.js + style.css
        │  fetch + Authorization: Bearer <token>
        ▼
Program.cs（Minimal API、认证、异常处理）
        │
        ▼
Store.cs（参数化 SQL、事务、版本条件更新、幂等记录）
        │
        ▼
SQLite（relay.db；首次启动自动建表并写入演示账号）
```

- **后端**：ASP.NET Core 10 Minimal API。
- **数据库**：SQLite，使用 `Microsoft.Data.Sqlite` 直接执行参数化 SQL。
- **前端**：Vue 3 全局构建，无打包步骤。
- **测试**：Node.js 24 内置 `node:test`。

## 权限与审计

- **申请人**：只能查看和创建自己的工单；查询他人的工单返回 404，不泄露资源是否存在。
- **客服**：可以查看全部工单、接单、办结和重开；办结要求是当前负责人或管理员。
- **管理员**：可以查看全部工单、接单、办结、重开，并访问 `/api/audit`。
- **审计事件**：每次操作写入 `ticket_events`，包括操作人、动作、前后阶段、前后版本和时间。工单详情页展示时间线，管理员另有全局审计接口。

## 快速开始

需要 .NET 10 SDK；运行测试还需要 Node.js 24。

```bash
dotnet build
dotnet run --urls http://127.0.0.1:5179
```

浏览器打开 <http://127.0.0.1:5179>。Windows 下也可以执行 `start.cmd`。首次启动会创建 `relay.db`，初始化表结构、演示账号和示例工单。

### 演示账号

| 用户名 | 角色 | 权限 |
|---|---|---|
| `requester` | 申请人 | 查看和创建自己的工单 |
| `agent1` | 客服 | 接单、办结、重开；可与 `agent2` 做并发演示 |
| `agent2` | 客服 | 接单、办结、重开；可与 `agent1` 做并发演示 |
| `admin` | 管理员 | 重开、查看全局审计 |

统一演示密码：`demo1234`。该密码只适用于本地演示，不应在生产环境使用。

## HTTP API

| 方法 | 路径 | 权限 | 用途 |
|---|---|---|---|
| GET | `/healthz` | 公开 | 健康检查 |
| POST | `/api/auth/login` | 公开 | 登录并返回令牌 |
| POST | `/api/auth/logout` | 登录 | 注销当前会话 |
| GET | `/api/auth/me` | 登录 | 当前用户信息 |
| GET | `/api/tickets` | 登录 | 分页、筛选和搜索工单 |
| POST | `/api/tickets` | 登录 | 创建工单，支持 `Idempotency-Key` |
| GET | `/api/tickets/{id}` | 登录 | 工单详情 |
| POST | `/api/tickets/{id}/actions` | 客服/管理员 | `claim`、`resolve` 或 `reopen`，必须带 `version` |
| GET | `/api/tickets/{id}/events` | 登录 | 工单处理时间线 |
| GET | `/api/audit` | 管理员 | 全局审计 |
| GET | `/api/knowledge?q=` | 登录 | 知识库关键词检索 |
| GET | `/api/stats` | 登录 | 按角色范围统计 |
| GET | `/api/tickets/export.csv` | 客服/管理员 | 按当前筛选条件导出 CSV |

## 测试

`node --test tests/api.test.mjs` 会启动真实后端，使用临时 SQLite 数据库，并在结束后删除临时目录。覆盖范围包括：

- 登录成功与失败、四个演示账号、退出登录后令牌失效；
- 申请人、客服、管理员之间的数据隔离和越权检查；
- 工单创建、参数校验、幂等重放，以及同键不同内容返回 409；
- 分页、筛选和搜索；
- 两个客服并发接单时恰好一个成功；
- 旧版本冲突、非负责人办结返回 403、重开、未知动作和缺失版本号；
- 审计时间线、知识检索、统计和 CSV 导出；
- 前端页面和脚本可正常加载。

手工验收步骤见 [本地验收清单](docs/验收清单.md)，本地执行结果见 [验证记录](docs/验证记录.md)，并发、幂等、认证和测试的设计取舍见 [设计说明](docs/设计说明.md)。

## 安全与边界

- 密码使用 PBKDF2-SHA256 哈希（120,000 次迭代、随机盐），数据库不保存明文密码。
- 会话令牌是随机 32 字节值；数据库只保存令牌的 SHA-256，浏览器将令牌放在 `sessionStorage`。
- 使用 Bearer 令牌避免了 Cookie CSRF；但页面一旦被 XSS 注入，脚本仍可能读取令牌。项目没有配置 CSP，Vue 全局构建也需要在浏览器中编译模板。
- 项目没有速率限制、验证码、登录失败锁定、密码找回、附件、评论、SLA 或通知；SQLite 也只适合单机演示，多实例部署需要更换数据库并重新设计并发策略。
- 项目没有公网部署地址。`publish.cmd` 只负责生成发布目录，实际部署还需要配置 HTTPS、CSP、反向代理和更严格的会话策略。

## 目录结构

```text
relay-service-desk-v2/
├─ Program.cs              # 入口、中间件和接口
├─ Store.cs                # SQLite、事务、版本控制、幂等、审计
├─ Auth.cs                 # 密码哈希、令牌和请求认证
├─ Models.cs               # 请求与响应模型
├─ schema.sql              # 表结构、约束和索引
├─ wwwroot/                # Vue 前端
├─ tests/api.test.mjs      # Node 24 集成测试
├─ docs/                   # 设计说明、验收清单、验证记录和界面截图
├─ start.cmd               # 本地启动
└─ publish.cmd             # 生成发布目录
```

## 许可证

本项目采用 [MIT 许可证](LICENSE)。
